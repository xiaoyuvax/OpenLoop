using System.Text;
using System.Text.Json;

namespace OpenLoop.Core.Store
{
    /// <summary>case 的一条运行（候选侧）：同一 case 可重跑多个候选，往 Runs 追加（docs/DESIGN-HARNESS-EVOLUTION.md §6.4）。</summary>
    public sealed class EvalCaseRun
    {
        public string CandidateId { get; set; }
        public VersionNumber CandidateVersion { get; set; }
        public VersionNumber BaselineVersion { get; set; }

        /// <summary>running / evaluated / invalid。</summary>
        public string Status { get; set; } = "running";
        public string BSessionId { get; set; }
        public string ReportId { get; set; }
        public string StartedAt { get; set; }
        public string FinishedAt { get; set; }
        public string InvalidReason { get; set; }
    }

    /// <summary>
    /// 真实任务考题（<c>.openloop/eval/cases/&lt;caseId&gt;.json</c>，§6.4）：
    /// 任务侧（prompt/attachments/startTree/endTree/sourceSession/sourceTurn/activationAtSource）+ 候选侧的 runs[]。
    /// </summary>
    public sealed class EvalCase
    {
        public string Id { get; set; }
        public string CreatedAt { get; set; }
        public string SourceSession { get; set; }
        public int SourceTurn { get; set; }
        public string Prompt { get; set; }
        public List<string> Attachments { get; set; } = [];
        public string StartTree { get; set; }
        public string EndTree { get; set; }

        /// <summary>A 那轮运行时的活跃版本（立即评测时与 run 的 baselineVersion 相同）。</summary>
        public VersionNumber ActivationAtSource { get; set; }
        public List<EvalCaseRun> Runs { get; set; } = [];
    }

    /// <summary>case 仓库：<c>&lt;workspace&gt;/.openloop/eval/cases/</c>；只存任务侧 + runs 追加。</summary>
    public static class EvalCaseStore
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private static readonly object Gate = new();

        public static string Root(string workspace)
            => Path.Combine(workspace, ".openloop", "eval", "cases");

        public static string PathFor(string workspace, string caseId)
            => Path.Combine(Root(workspace), caseId + ".json");

        public static IReadOnlyList<EvalCase> List(string workspace)
        {
            string root = Root(workspace);
            if (!Directory.Exists(root)) return [];
            var list = new List<EvalCase>();
            foreach (string file in Directory.GetFiles(root, "*.json").OrderByDescending(f => f, StringComparer.Ordinal))
            {
                try
                {
                    var item = JsonSerializer.Deserialize<EvalCase>(File.ReadAllText(file, Encoding.UTF8), Json);
                    if (item == null || string.IsNullOrWhiteSpace(item.Id)) continue;
                    list.Add(item);
                }
                catch
                {
                    // 坏文件跳过，不阻塞列表
                }
            }
            return list;
        }

        public static EvalCase Read(string workspace, string caseId)
        {
            if (string.IsNullOrWhiteSpace(caseId)) return null;
            string path = PathFor(workspace, caseId);
            if (!File.Exists(path)) return null;
            try
            {
                return JsonSerializer.Deserialize<EvalCase>(File.ReadAllText(path, Encoding.UTF8), Json);
            }
            catch
            {
                return null;
            }
        }

        public static EvalCase Save(string workspace, EvalCase item)
        {
            if (item == null) throw new ArgumentNullException(nameof(item));
            if (string.IsNullOrWhiteSpace(item.Id)) throw new ArgumentException("case 必须有 id", nameof(item));
            if (string.IsNullOrWhiteSpace(item.CreatedAt))
                item.CreatedAt = DateTimeOffset.UtcNow.ToString("O");
            lock (Gate)
            {
                string path = PathFor(workspace, item.Id);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(item, Json), new UTF8Encoding(false));
                File.Move(temp, path, true);
            }
            StateWriteNotify.Raise(workspace, "eval-case");
            return item;
        }

        /// <summary>向 case 的 runs[] 追加一条运行（同一 case 重跑任意候选 = 追加）。</summary>
        public static EvalCase AppendRun(string workspace, string caseId, EvalCaseRun run)
        {
            if (run == null) throw new ArgumentNullException(nameof(run));
            lock (Gate)
            {
                var item = Read(workspace, caseId) ?? throw new InvalidOperationException("case 不存在：" + caseId);
                if (string.IsNullOrWhiteSpace(run.StartedAt)) run.StartedAt = DateTimeOffset.UtcNow.ToString("O");
                item.Runs.Add(run);
                return Save(workspace, item);
            }
        }

        public static EvalCase FindRun(string workspace, string caseId, string bSessionId)
        {
            var item = Read(workspace, caseId);
            return item == null || string.IsNullOrWhiteSpace(bSessionId)
                ? null
                : item.Runs.FirstOrDefault(r => string.Equals(r.BSessionId, bSessionId, StringComparison.OrdinalIgnoreCase)) == null
                    ? null
                    : item;
        }
    }
}
