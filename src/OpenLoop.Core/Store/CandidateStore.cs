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
        public VersionNumber Version { get; set; }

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

    /// <summary>
    /// 单个候选（docs/DESIGN-HARNESS-EVOLUTION.md §4.2）：<c>&lt;workspace&gt;/.openloop/eval/candidates/&lt;candidateId&gt;/{meta.json,activation.json}</c>。
    /// 候选不占版本号、但有预配目标号（<see cref="Version"/>）；候选正文写后不改，只有状态类字段随流程更新。
    /// </summary>
    public sealed class CandidateMeta
    {
        public string Id { get; set; }
        public string CreatedAt { get; set; }

        /// <summary>draft / evaluated / adopted / dropped / stale（见 §4.2）。</summary>
        public string Status { get; set; } = "draft";

        /// <summary>候选相对哪个版本（父）：同线最新候选，或该线还没有候选时的活跃基线（§4.2 单线演进）。</summary>
        public VersionNumber ParentVersion { get; set; }

        /// <summary>候选预配的目标版本号（采纳时写 defs/v&lt;target&gt;.json 并指向它）。</summary>
        public VersionNumber Version { get; set; }

        /// <summary>相对 parent 的差异（人读）。</summary>
        public string Diff { get; set; }
        public string Model { get; set; }
        public string Effort { get; set; }
        public string Note { get; set; }
        public string Reason { get; set; }
        public string Error { get; set; }
        public string At { get; set; }

        /// <summary>本轮候选针对的 harness findings，采纳后一并标 done。</summary>
        public List<string> Findings { get; set; } = [];

        /// <summary>运行时标记（不落盘）：只有 meta.json、没有 activation.json 的孤儿占位（生成中断，F-b60241fb）。</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public bool Orphan { get; set; }
    }

    /// <summary>
    /// 候选库：<c>.openloop/eval/candidates/&lt;candidateId&gt;/{meta.json,activation.json}</c>（docs/DESIGN-HARNESS-EVOLUTION.md §4.2）。
    /// 一个工作区可保留多个候选（不可变历史），同一 major 线单线演进：新候选 parent 取该线最新候选。
    /// Prompt 类的暂存文件仍走 <see cref="PromptCatalog.CandidateDirectory"/>。
    /// 写入口只有 I（LoopService）；壳只读，用来显示状态。
    /// </summary>
    public static class CandidateStore
    {
        public const string Baseline = "baseline";
        public const string Candidate = "candidate";

        public const string StatusDraft = "draft";
        public const string StatusEvaluated = "evaluated";
        public const string StatusAdopted = "adopted";
        public const string StatusDropped = "dropped";
        public const string StatusStale = "stale";

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        // 候选状态写操作串行化，避免临时文件互相踩
        private static readonly object Gate = new();

        /// <summary>旧单包目录（只读兼容；新候选一律写 <see cref="Root"/>）。</summary>
        public static string DirectoryPath(string workspace)
            => Path.Combine(workspace, ".openloop", "eval", "candidate");

        /// <summary>多候选目录：<c>.openloop/eval/candidates/</c>。</summary>
        public static string Root(string workspace)
            => Path.Combine(workspace, ".openloop", "eval", "candidates");

        public static string CandidateDirectory(string workspace, string candidateId)
            => Path.Combine(Root(workspace), candidateId ?? "");

        public static string MetaPath(string workspace, string candidateId)
            => Path.Combine(CandidateDirectory(workspace, candidateId), "meta.json");

        public static string ActivationPath(string workspace, string candidateId)
            => Path.Combine(CandidateDirectory(workspace, candidateId), "activation.json");

        public static string ResultPath(string workspace, string role)
            => Path.Combine(DirectoryPath(workspace), "result-" + role + ".json");

        /// <summary>旧单包 meta（兼容读取；多候选模型下不再写）。</summary>
        public static CandidateMeta ReadLegacyMeta(string workspace)
            => Read<CandidateMeta>(Path.Combine(DirectoryPath(workspace), "meta.json"));

        public static ActivationRecord ReadLegacyActivation(string workspace)
            => Read<ActivationRecord>(Path.Combine(DirectoryPath(workspace), "activation.json"));

        public static EvalRoleResult ReadResult(string workspace, string role)
            => Read<EvalRoleResult>(ResultPath(workspace, role));

        /// <summary>全部候选（按目标版本号升序；坏 meta 跳过，不阻塞界面）。</summary>
        public static IReadOnlyList<CandidateMeta> List(string workspace)
        {
            string root = Root(workspace);
            if (!Directory.Exists(root)) return [];
            var list = new List<CandidateMeta>();
            foreach (string dir in Directory.GetDirectories(root))
            {
                var meta = Read<CandidateMeta>(Path.Combine(dir, "meta.json"));
                if (meta == null || string.IsNullOrWhiteSpace(meta.Id)) continue;
                meta.Orphan = IsOrphanPlaceholder(workspace, meta);
                list.Add(meta);
            }
            list.Sort((a, b) => a.Version.CompareTo(b.Version));
            return list;
        }

        /// <summary>某个候选的 meta；没有返回 null。</summary>
        public static CandidateMeta ReadMeta(string workspace, string candidateId)
        {
            if (string.IsNullOrWhiteSpace(candidateId)) return null;
            var meta = Read<CandidateMeta>(MetaPath(workspace, candidateId));
            if (meta != null && string.IsNullOrWhiteSpace(meta.Id)) meta.Id = candidateId;
            return meta;
        }

        /// <summary>某个候选的激活集正文。</summary>
        public static ActivationRecord ReadActivation(string workspace, string candidateId)
            => string.IsNullOrWhiteSpace(candidateId)
                ? null
                : Read<ActivationRecord>(ActivationPath(workspace, candidateId));

        /// <summary>
        /// 孤儿占位：PrepareCandidate 先落 meta 再写 activation.json，中途失败或进程退出留下的 draft 只有 meta。
        /// 这类占位不是可用的候选，选成 parent 会让整条演进线卡死（F-b60241fb）。
        /// </summary>
        public static bool IsOrphanPlaceholder(string workspace, CandidateMeta meta)
            => meta != null
               && string.Equals(meta.Status, StatusDraft, StringComparison.Ordinal)
               && !File.Exists(ActivationPath(workspace, meta.Id));

        /// <summary>该 major 线上最新的候选（版本号最大；没有返回 null）。</summary>
        public static CandidateMeta Latest(string workspace, int major)
            => List(workspace).Where(c => c.Version.Major == major)
                .OrderByDescending(c => c.Version).FirstOrDefault();

        /// <summary>全局最新候选（任意 major；没有返回 null）。</summary>
        public static CandidateMeta Latest(string workspace)
            => List(workspace).OrderByDescending(c => c.Version).FirstOrDefault();

        /// <summary>该 major 线上最新的有效候选：跳过没有 activation.json 的孤儿占位（界面展示用）。</summary>
        public static CandidateMeta LatestValid(string workspace, int major)
            => List(workspace).Where(c => c.Version.Major == major && !IsOrphanPlaceholder(workspace, c))
                .OrderByDescending(c => c.Version).FirstOrDefault();

        /// <summary>全局最新有效候选：跳过孤儿占位。</summary>
        public static CandidateMeta LatestValid(string workspace)
            => List(workspace).Where(c => !IsOrphanPlaceholder(workspace, c))
                .OrderByDescending(c => c.Version).FirstOrDefault();

        /// <summary>
        /// 单线演进 parent：该 major 线上版本号最大、带 activation.json 的候选；
        /// 没有有效候选返回 null（调用方回退活跃基线）。
        /// 途中遇到的孤儿占位（draft 无 activation）标 dropped 跳过（F-b60241fb）。只在写入口调用。
        /// </summary>
        public static ActivationRecord ResolveParent(string workspace, int major, string excludeId = null)
        {
            foreach (var candidate in List(workspace)
                         .Where(c => c.Version.Major == major)
                         .Where(c => excludeId == null || !string.Equals(c.Id, excludeId, StringComparison.OrdinalIgnoreCase))
                         .OrderByDescending(c => c.Version))
            {
                var activation = ReadActivation(workspace, candidate.Id);
                if (activation != null) return activation;
                if (!IsOrphanPlaceholder(workspace, candidate)) continue;
                candidate.Status = StatusDropped;
                candidate.Reason = "生成中断，占位作废";
                WriteMeta(workspace, candidate);
                FindingTriage.ReleaseFromCandidate(workspace, candidate.Id, candidate.Findings);
            }
            return null;
        }

        /// <summary>
        /// 同一 major 线内下一个空闲 minor：取 defs 里现存版本（含旧整数 vN 按 N.0）与候选（未 stale/dropped）
        /// 在该 major 下的最大 minor + 1；该 major 还没有记录时取 0。
        /// </summary>
        public static VersionNumber NextVersion(string workspace, int major)
        {
            int max = -1;
            var ledger = Ledger.Open(workspace);
            foreach (var activation in ledger.Activations())
                if (activation.Version.Major == major) max = Math.Max(max, activation.Version.Minor);
            foreach (var candidate in List(workspace))
            {
                if (candidate.Status is StatusStale or StatusDropped) continue;
                if (candidate.Version.Major == major) max = Math.Max(max, candidate.Version.Minor);
            }
            return new VersionNumber(major, max + 1);
        }

        /// <summary>
        /// 候选的 findings = 本候选 + 父候选（同版本号）的 findings：单线演进下新候选的激活集基于父候选，
        /// 采纳新候选等于一并采纳父候选的改动，父候选的 findings 也要随它标 done，不能留在「已入候选」。
        /// </summary>
        public static List<string> WithParentFindings(string workspace, CandidateMeta meta)
        {
            var ids = new List<string>();
            void Add(IEnumerable<string> list)
            {
                foreach (string id in list ?? [])
                {
                    string trimmed = (id ?? "").Trim();
                    if (trimmed.Length > 0 && !ids.Contains(trimmed, StringComparer.OrdinalIgnoreCase)) ids.Add(trimmed);
                }
            }
            if (meta == null) return ids;
            var parent = List(workspace).FirstOrDefault(c =>
                c.Version == meta.ParentVersion
                && !string.Equals(c.Id, meta.Id, StringComparison.OrdinalIgnoreCase));
            if (parent != null) Add(parent.Findings);
            Add(meta.Findings);
            return ids;
        }

        /// <summary>
        /// 落盘候选：写 <c>candidates/&lt;id&gt;/{meta.json,activation.json}</c>。
        /// 候选正文不可变（同 id 覆盖视为错误由调用方用新 id 规避）；这里只负责写。
        /// </summary>
        public static void Save(string workspace, ActivationRecord candidate, CandidateMeta meta)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));
            if (meta == null || string.IsNullOrWhiteSpace(meta.Id))
                throw new ArgumentException("候选必须有 id", nameof(meta));
            if (string.IsNullOrWhiteSpace(meta.CreatedAt))
                meta.CreatedAt = DateTimeOffset.UtcNow.ToString("O");
            if (meta.Version == VersionNumber.None && candidate.Version != VersionNumber.None)
                meta.Version = candidate.Version;
            Write(ActivationPath(workspace, meta.Id), candidate);
            Write(MetaPath(workspace, meta.Id), meta);
            StateWriteNotify.Raise(workspace, "candidate");
        }

        public static void WriteMeta(string workspace, CandidateMeta meta)
        {
            if (meta == null || string.IsNullOrWhiteSpace(meta.Id)) return;
            Write(MetaPath(workspace, meta.Id), meta);
            StateWriteNotify.Raise(workspace, "candidate");
        }

        public static void WriteResult(string workspace, EvalRoleResult result)
        {
            if (result?.Role == null) return;
            Write(ResultPath(workspace, result.Role), result);
            StateWriteNotify.Raise(workspace, "candidate");
        }

        /// <summary>新候选 id：C-&lt;yyyyMMdd-HHmmss&gt;-&lt;4 位 hex&gt;。</summary>
        public static string NewId()
            => "C-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4];

        /// <summary>候选相对 parent 的人读 diff：新增 / 去掉 / 参数（含启用状态）变更的特征。</summary>
        public static string Diff(ActivationRecord parent, ActivationRecord candidate)
        {
            var before = (parent?.Features ?? [])
                .Where(f => f?.Id != null)
                .GroupBy(f => f.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var after = (candidate?.Features ?? [])
                .Where(f => f?.Id != null)
                .GroupBy(f => f.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            var lines = new List<string>();
            foreach (var pair in after.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!before.TryGetValue(pair.Key, out var old))
                {
                    lines.Add("+ " + pair.Key + RenderParams(pair.Value.Params));
                    continue;
                }
                string oldParams = ParamsKey(old.Params);
                string newParams = ParamsKey(pair.Value.Params);
                if (!string.Equals(oldParams, newParams, StringComparison.Ordinal))
                    lines.Add("~ " + pair.Key + (newParams.Length == 0 ? " （默认参数）" : " " + newParams));
            }
            foreach (string id in before.Keys.OrderBy(k => k, StringComparer.Ordinal))
                if (!after.ContainsKey(id))
                    lines.Add("- " + id);

            return lines.Count == 0 ? "（相对 parent 无变化）" : string.Join("\n", lines);
        }

        private static string RenderParams(Dictionary<string, JsonElement> parameters)
            => parameters is not { Count: > 0 } ? "" : " " + JsonSerializer.Serialize(parameters);

        private static string ParamsKey(Dictionary<string, JsonElement> parameters)
            => parameters is not { Count: > 0 }
                ? ""
                : JsonSerializer.Serialize(parameters.OrderBy(p => p.Key, StringComparer.Ordinal)
                    .ToDictionary(p => p.Key, p => p.Value));

        /// <summary>界面上的一句话：没有候选返回空串；取最新候选的状态与聚合统计。</summary>
        public static string Summary(string workspace)
        {
            var latest = LatestValid(workspace);
            if (latest != null) return Summary(latest);
            var legacy = ReadLegacyMeta(workspace);
            if (legacy == null) return "";
            var baseline = ReadResult(workspace, Baseline);
            var candidate = ReadResult(workspace, Candidate);
            string b = baseline is { Total: > 0 } ? $"{baseline.Passed}/{baseline.Total}" : "—";
            string c = candidate is { Total: > 0 } ? $"{candidate.Passed}/{candidate.Total}" : "—";
            return legacy.Status switch
            {
                "draft" => "候选：等待评测" + Note(legacy),
                "evaluating" => $"候选：评测中（基线 {b}，候选 {c}）",
                "ready" => $"候选可采纳：基线 {b}，候选 {c}" + Note(legacy),
                "rejected" => $"候选未通过：基线 {b}，候选 {c}",
                "adopted" => $"候选已采纳 v{legacy.Version}",
                "failed" => "候选失败：" + (legacy.Error ?? ""),
                _ => ""
            };
        }

        public static string Summary(CandidateMeta meta)
        {
            if (meta == null) return "";
            string version = meta.Version == VersionNumber.None ? "" : meta.Version.Display;
            return meta.Status switch
            {
                StatusDraft => $"候选 {meta.Id}（{version}）：等待评测" + Note(meta),
                StatusEvaluated => $"候选 {meta.Id}（{version}）：已评测" + Note(meta),
                StatusAdopted => $"候选 {meta.Id}（{version}）已采纳",
                StatusStale => $"候选 {meta.Id}（{version}）已过期：目标号被占用，需基于当前线重新生成",
                StatusDropped => $"候选 {meta.Id}（{version}）已丢弃",
                _ => $"候选 {meta.Id}（{version}）：{meta.Status}"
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
                // 临时文件名必须唯一，否则并发写会互相踩
                string temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(value, Json), new UTF8Encoding(false));
                File.Move(temp, path, true);
            }
        }
    }
}
