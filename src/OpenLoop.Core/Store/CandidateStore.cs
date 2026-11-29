using System.Text;
using System.Text.Json;

namespace OpenLoop.Core.Store
{
    /// <summary>一道考核题在某一侧（基线 / 候选）的运行结果。</summary>
    public sealed class EvalTaskResult
    {
        public string Id { get; set; }
        public bool Passed { get; set; }
        public int Steps { get; set; }
        public decimal? Cost { get; set; }
        public string Detail { get; set; }
        public string Evidence { get; set; }
    }

    /// <summary>候选包的一侧评测：基线用当时的激活集，候选用候选包自己的激活集。</summary>
    public sealed class EvalRoleResult
    {
        /// <summary>baseline / candidate。</summary>
        public string Role { get; set; }
        public int Version { get; set; }

        /// <summary>pending / running / done / error。</summary>
        public string State { get; set; } = "pending";
        public string StartedAt { get; set; }
        public string FinishedAt { get; set; }
        public int ProgressDone { get; set; }
        public int ProgressTotal { get; set; }
        public string ProgressTask { get; set; }
        public int Passed { get; set; }
        public int Total { get; set; }
        public decimal? Cost { get; set; }
        public string Error { get; set; }
        public List<EvalTaskResult> Tasks { get; set; } = [];
    }

    /// <summary>候选包的元数据：一轮评测对应一个包，重复评测只更新它。</summary>
    public sealed class CandidateMeta
    {
        public string Id { get; set; }
        public string Batch { get; set; }
        public string CreatedAt { get; set; }

        /// <summary>preparing / draft / evaluating / ready / rejected / adopted / failed。</summary>
        public string Status { get; set; } = "preparing";
        public int BaselineVersion { get; set; }
        public int? AdoptedVersion { get; set; }
        public string Model { get; set; }
        public string Effort { get; set; }
        public string Note { get; set; }
        public string Reason { get; set; }
        public string Error { get; set; }

        /// <summary>本轮候选针对的 harness findings，采纳后一并标 done。</summary>
        public List<string> Findings { get; set; } = [];
    }

    /// <summary>
    /// 候选包：<c>.openloop/eval/candidate/</c>。只有一个包，重复评测覆盖它（不是历史列表）。
    /// Prompt 类候选仍走 <see cref="PromptCatalog.CandidateDirectory"/> 的暂存文件，这里是评测与采纳的载体。
    /// 写入口只有 I（LoopService）；壳只读，用来显示状态。
    /// </summary>
    public static class CandidateStore
    {
        public const string Baseline = "baseline";
        public const string Candidate = "candidate";

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        // 基线与候选两侧可能同时收尾：同一进程内把写操作串起来，避免临时文件互相踩
        private static readonly object Gate = new();

        public static string DirectoryPath(string workspace)
            => Path.Combine(workspace, ".openloop", "eval", "candidate");

        public static string MetaPath(string workspace)
            => Path.Combine(DirectoryPath(workspace), "meta.json");

        public static string ActivationPath(string workspace)
            => Path.Combine(DirectoryPath(workspace), "activation.json");

        public static string ResultPath(string workspace, string role)
            => Path.Combine(DirectoryPath(workspace), "result-" + role + ".json");

        public static CandidateMeta ReadMeta(string workspace)
            => Read<CandidateMeta>(MetaPath(workspace));

        public static ActivationRecord ReadActivation(string workspace)
            => Read<ActivationRecord>(ActivationPath(workspace));

        public static EvalRoleResult ReadResult(string workspace, string role)
            => Read<EvalRoleResult>(ResultPath(workspace, role));

        public static void Save(string workspace, ActivationRecord candidate, CandidateMeta meta)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));
            Write(ActivationPath(workspace), candidate);
            if (meta != null) Write(MetaPath(workspace), meta);
        }

        public static void WriteMeta(string workspace, CandidateMeta meta)
        {
            if (meta == null) return;
            Write(MetaPath(workspace), meta);
        }

        public static void WriteResult(string workspace, EvalRoleResult result)
        {
            if (result?.Role == null) return;
            Write(ResultPath(workspace, result.Role), result);
        }

        /// <summary>界面上的一句话；没有候选包返回空串。</summary>
        public static string Summary(string workspace)
        {
            var meta = ReadMeta(workspace);
            if (meta == null) return "";
            var baseline = ReadResult(workspace, Baseline);
            var candidate = ReadResult(workspace, Candidate);
            string b = baseline is { Total: > 0 } ? $"{baseline.Passed}/{baseline.Total}" : "—";
            string c = candidate is { Total: > 0 } ? $"{candidate.Passed}/{candidate.Total}" : "—";
            return meta.Status switch
            {
                "preparing" => "候选包：正在生成（Loop 提议中）",
                "draft" => "候选包：等待评测" + Note(meta),
                "evaluating" => $"候选包：评测中（基线 {b}，候选 {c}）",
                "ready" => $"上次评测生成了新的候选包（可采纳）：基线 {b}，候选 {c}" + Note(meta),
                "rejected" => $"候选包未通过：基线 {b}，候选 {c}",
                "adopted" => $"候选包已采纳 v{meta.AdoptedVersion}",
                "failed" => "候选包失败：" + (meta.Error ?? ""),
                _ => ""
            };
        }

        private static string Note(CandidateMeta meta)
            => string.IsNullOrWhiteSpace(meta.Note) ? "" : " · " + meta.Note;

        private static T Read<T>(string path) where T : class
        {
            if (!File.Exists(path)) return null;
            try
            {
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8), Json);
            }
            catch
            {
                return null;   // 半截文件 / 手工改坏：当作没有，不阻塞界面
            }
        }

        private static void Write(string path, object value)
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                // 基线 / 候选两侧可能同时收尾写 meta：临时文件名必须唯一，否则会互相踩
                string temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(value, Json), new UTF8Encoding(false));
                File.Move(temp, path, true);
            }
        }
    }
}
