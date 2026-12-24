using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace OpenLoop.Core.Store
{
    /// <summary>一条 findings 的处置状态（追加式，按 id 取最后一条）。</summary>
    public sealed class TriageRecord
    {
        public string Id { get; init; }
        public string At { get; init; }
        public string Status { get; init; }

        /// <summary>分诊改判的方向（harness/source/unknown）；没改判过为 null。</summary>
        public string Target { get; init; }

        /// <summary>
        /// 回归核验的归属与结果（只对 <see cref="FindingRecord.Regression"/> 条目有意义）：
        /// manual（必须人工）/ puppet（可 Puppet）/ passed（已通过）/ failed（未通过）；没分类过为 null。
        /// </summary>
        public string Verify { get; init; }

        /// <summary>
        /// 核验类型标签（第 1 轮分类，只打标签不决定条目归属；sticky）：
        /// visual（视觉核验）/ 空 = 非视觉（默认，不显式落标签）。
        /// </summary>
        public string VerifyKind { get; init; }

        /// <summary>
        /// 换版门槛标签（第 2 轮分类，只打标签不决定条目归属、也不设置版本号；sticky）：
        /// versiongate（换版后核验）/ 空 = 可即刻核验（默认）。
        /// </summary>
        public string VerifyGate { get; init; }

        /// <summary>
        /// 换版目标版本号（只对回归核验条目有意义）：当前运行版本低于它时该条目被冻结——
        /// 不能核验、不能改状态（可删除放弃）。留空 / null = 没有版本门槛，随时可核验。
        /// </summary>
        public string VerifyVersion { get; init; }

        public string Batch { get; init; }
        public string Note { get; init; }
        public string By { get; init; }
    }

    /// <summary>一条 finding 加上它最后的处置状态（记忆账本列表用）。</summary>
    public sealed class FindingEntry
    {
        public FindingRecord Finding { get; init; }

        /// <summary>有效方向：最后一次分诊改判优先，否则用 finding 落账时自报的 target。</summary>
        public string Target { get; init; }

        /// <summary>是否已经正式分诊过（triage.jsonl 里有带 target 的记录）。自报的 target 只是初判。</summary>
        public bool Triaged { get; init; }

        public string Status { get; init; } = FindingTriage.Open;
        public string Batch { get; init; }
        public string Note { get; init; }

        /// <summary>回归核验归属与结果（manual/puppet/passed/failed）；非回归条目恒为 null。</summary>
        public string Verify { get; init; }

        /// <summary>换版目标版本号（triage 里最后一条非空，sticky）；非回归条目恒为 null。</summary>
        public string VerifyVersion { get; init; }

        /// <summary>核验类型标签（visual / null=非视觉，sticky）；非回归条目恒为 null。</summary>
        public string VerifyKind { get; init; }

        /// <summary>换版门槛标签（versiongate / null=可即刻核验，sticky）；非回归条目恒为 null。</summary>
        public string VerifyGate { get; init; }
    }

    /// <summary>
    /// findings 的分诊账：.openloop/loop/triage.jsonl。
    /// findings.jsonl 只追加不改，状态另记在这里，按 id 取最后一条。
    /// </summary>
    public static class FindingTriage
    {
        public const string Open = "open";
        public const string Triaged = "triaged";
        public const string Dispatched = "dispatched";
        public const string Processing = "processing";
        public const string Done = "done";
        public const string Dropped = "dropped";

        /// <summary>回归核验项通过后的终态（只用于 Regression 条目）。</summary>
        public const string Verified = "verified";

        /// <summary>记忆类（M-）过期：不再纳入摘要，但不删记录；可恢复为 open。</summary>
        public const string Expired = "expired";

        public const string VerifyManual = "manual";
        public const string VerifyPuppet = "puppet";
        public const string VerifyPassed = "passed";
        public const string VerifyFailed = "failed";

        /// <summary>核验类型标签（第 1 轮分类）：视觉核验；空 = 非视觉（默认）。</summary>
        public const string VerifyKindVisual = "visual";

        /// <summary>换版门槛标签（第 2 轮分类）：换版后核验；空 = 可即刻核验（默认）。</summary>
        public const string VerifyGateVersion = "versiongate";

        public const string Harness = "harness";
        public const string Source = "source";
        public const string Unknown = "unknown";

        /// <summary>
        /// 安全审查项（<see cref="FindingRecord.Security"/> 非空）的方向标记：不进 harness / source 分诊，
        /// 单列在账本「安全审查」栏，处置流程与源码类相同（起处理会话，由 MarkFinding 回写）。
        /// </summary>
        public const string Security = "security";

        /// <summary>安全审查结论的三档：高（宿主立即问用户是否处理）/ 中 / 低（只发通知存档）。</summary>
        public const string SecurityHigh = "high";
        public const string SecurityMedium = "medium";
        public const string SecurityLow = "low";

        /// <summary>
        /// 回归核验条目是否被「换版目标版本号」冻结：
        /// <paramref name="verifyVersion"/> 非空且能解析、且 <paramref name="runningVersion"/> 低于它时返回 true。
        /// 版本号只取纯数字部分（1.2.3-build4 → 1.2.3），无法解析时视为未设门槛（不冻结）。
        /// 冻结期：不能核验、不能改状态（删除即放弃核验除外）；当前版本达标后自动解冻。
        /// </summary>
        public static bool FrozenByVersion(string verifyVersion, string runningVersion)
        {
            if (string.IsNullOrWhiteSpace(verifyVersion)) return false;
            if (!Version.TryParse(CleanVersion(verifyVersion), out var want)) return false;
            if (string.IsNullOrWhiteSpace(runningVersion)) return false;   // 读不到运行版本：不拦（宁放行不误冻）
            if (!Version.TryParse(CleanVersion(runningVersion), out var have)) return false;
            return have < want;
        }

        /// <summary>版本号清理：去掉 + 后缀、去掉 -xxx 预发布段，只留数字点分段。</summary>
        public static string CleanVersion(string value)
        {
            string text = (value ?? "").Trim();
            int plus = text.IndexOf('+');
            if (plus >= 0) text = text[..plus];
            int dash = text.IndexOf('-');
            if (dash > 0 && Version.TryParse(text[..dash], out _)) text = text[..dash];
            return text;
        }

        /// <summary>这条 finding 是不是安全审查项。</summary>
        public static bool IsSecurity(FindingRecord finding)
            => !string.IsNullOrWhiteSpace(finding?.Security);

        /// <summary>这条 finding 是不是记忆类条目（M-）。</summary>
        public static bool IsMemory(FindingRecord finding)
            => finding?.Memory == true;

        /// <summary>安全审查等级是否合法（空 = 不是安全审查项，也接受）。</summary>
        public static bool IsSecurityLevel(string level)
            => string.IsNullOrWhiteSpace(level)
               || level.Trim().ToLowerInvariant() is SecurityHigh or SecurityMedium or SecurityLow;

        private static readonly object Gate = new();

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string FilePath(string workspace)
            => Path.Combine(FindingsLog.DirectoryPath(workspace), "triage.jsonl");

        public static string DispatchDir(string workspace)
            => Path.Combine(FindingsLog.DirectoryPath(workspace), "dispatch");

        public static void Append(
            string workspace, string id, string status,
            string batch = null, string note = null, string by = "loop", string target = null,
            string verify = null, string verifyVersion = null,
            string verifyKind = null, string verifyGate = null)
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("工作区与 finding id 不能为空");

            string line = JsonSerializer.Serialize(new
            {
                id = id.Trim(),
                at = DateTimeOffset.UtcNow.ToString("O"),
                status = string.IsNullOrWhiteSpace(status) ? Open : status.Trim(),
                target = string.IsNullOrWhiteSpace(target) ? null : target.Trim(),
                verify = string.IsNullOrWhiteSpace(verify) ? null : verify.Trim(),
                verifyVersion = string.IsNullOrWhiteSpace(verifyVersion) ? null : verifyVersion.Trim(),
                verifyKind = string.IsNullOrWhiteSpace(verifyKind) ? null : verifyKind.Trim(),
                verifyGate = string.IsNullOrWhiteSpace(verifyGate) ? null : verifyGate.Trim(),
                batch,
                note,
                by = string.IsNullOrWhiteSpace(by) ? "loop" : by.Trim()
            }, Json);

            lock (Gate)
            {
                using (LedgerFileLock.Acquire(FindingsLog.DirectoryPath(workspace)))
                {
                    Directory.CreateDirectory(FindingsLog.DirectoryPath(workspace));
                    File.AppendAllText(FilePath(workspace), line + "\n", new UTF8Encoding(false));
                }
            }
            StateWriteNotify.Raise(workspace, "triage");
        }

        /// <summary>
        /// 候选落盘后把它针对的 findings 标「处理中」（batch 记候选 id）：账本状态跟上「已入候选、待评测/采纳」，
        /// 不再停在待处置；已收尾（done/dropped/verified）的不覆盖。
        /// </summary>
        public static void MarkInCandidate(string workspace, string candidateId, IEnumerable<string> findingIds)
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(candidateId)) return;
            var latest = new Dictionary<string, TriageRecord>(StringComparer.Ordinal);
            foreach (var record in Read(workspace))
                if (record?.Id != null) latest[record.Id] = record;
            foreach (string id in (findingIds ?? [])
                         .Where(x => !string.IsNullOrWhiteSpace(x))
                         .Select(x => x.Trim())
                         .Distinct(StringComparer.Ordinal))
            {
                latest.TryGetValue(id, out var record);
                string status = record?.Status ?? Open;
                if (status is Done or Dropped or Verified) continue;
                if (string.Equals(status, Processing, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(record?.Batch, candidateId, StringComparison.OrdinalIgnoreCase))
                    continue;
                Append(workspace, id, Processing, candidateId, $"已入候选 {candidateId}，待评测/采纳");
            }
        }

        /// <summary>
        /// 候选作废（stale / 孤儿占位 dropped）时把它标过「处理中」的 findings 退回待处置：
        /// 只退本候选标的那批（最后一条记录 status=processing 且 batch=候选 id），别的处理会话/新候选标的不动。
        /// </summary>
        public static void ReleaseFromCandidate(string workspace, string candidateId, IEnumerable<string> findingIds,
            string note = null)
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(candidateId)) return;
            var latest = new Dictionary<string, TriageRecord>(StringComparer.Ordinal);
            foreach (var record in Read(workspace))
                if (record?.Id != null) latest[record.Id] = record;
            foreach (string id in (findingIds ?? [])
                         .Where(x => !string.IsNullOrWhiteSpace(x))
                         .Select(x => x.Trim())
                         .Distinct(StringComparer.Ordinal))
            {
                if (!latest.TryGetValue(id, out var record)) continue;
                if (!string.Equals(record.Status, Processing, StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.Equals(record.Batch, candidateId, StringComparison.OrdinalIgnoreCase)) continue;
                Append(workspace, id, Open, note: note ?? $"候选 {candidateId} 已作废，退回待处置");
            }
        }

        public static IReadOnlyList<TriageRecord> Read(string workspace)
        {
            string path = FilePath(workspace);
            if (!File.Exists(path)) return [];
            var list = new List<TriageRecord>();
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var record = JsonSerializer.Deserialize<TriageRecord>(line, Json);
                    if (record?.Id != null) list.Add(record);
                }
                catch (JsonException)
                {
                }
            }
            return list;
        }

        /// <summary>该 finding 的最后状态；从没分诊过返回 open（账本口径：无记录 = 未分诊 = open）。</summary>
        public static string StatusOf(string workspace, string id)
            => Read(workspace).LastOrDefault(r => string.Equals(r.Id, id, StringComparison.Ordinal))?.Status
               ?? Open;

        /// <summary>还没被处置的 findings（从没分诊过，或最后状态是 open）。回归核验项不算问题，不进这个队列。</summary>
        public static IReadOnlyList<FindingRecord> OpenFindings(string workspace)
        {
            var status = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var record in Read(workspace)) status[record.Id] = record.Status ?? Open;
            return FindingsLog.Read(workspace)
                .Where(f => !f.Regression)
                .Where(f => !status.TryGetValue(f.Id, out var s) || s == Open)
                .ToList();
        }

        /// <summary>全部 findings 加上各自最后状态（记忆账本窗口直接列这个）。</summary>
        public static IReadOnlyList<FindingEntry> Entries(string workspace)
        {
            var latest = new Dictionary<string, TriageRecord>(StringComparer.Ordinal);
            // 方向与「是否分诊过」取历史里最后一条带 target 的记录（sticky）：
            // processing/done 这类不带 target 的后续记录不该把之前判过的方向遮蔽掉，
            // 否则条目会在账本「源码」栏与「未分诊」栏之间跳（AGENTS.md：triage.jsonl 里
            // 有带 target 的记录就算分诊过）；显式改判（带 target）仍以最后一次为准。
            var targetOf = new Dictionary<string, string>(StringComparer.Ordinal);
            var verifyOf = new Dictionary<string, string>(StringComparer.Ordinal);
            var verifyVersionOf = new Dictionary<string, string>(StringComparer.Ordinal);
            var verifyKindOf = new Dictionary<string, string>(StringComparer.Ordinal);
            var verifyGateOf = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var record in Read(workspace))
            {
                latest[record.Id] = record;
                if (!string.IsNullOrWhiteSpace(record.Target)) targetOf[record.Id] = record.Target;
                if (!string.IsNullOrWhiteSpace(record.Verify)) verifyOf[record.Id] = record.Verify;
                if (!string.IsNullOrWhiteSpace(record.VerifyVersion)) verifyVersionOf[record.Id] = record.VerifyVersion;
                if (!string.IsNullOrWhiteSpace(record.VerifyKind)) verifyKindOf[record.Id] = record.VerifyKind;
                if (!string.IsNullOrWhiteSpace(record.VerifyGate)) verifyGateOf[record.Id] = record.VerifyGate;
            }
            return FindingsLog.Read(workspace).Select(f =>
            {
                latest.TryGetValue(f.Id, out var record);
                targetOf.TryGetValue(f.Id, out var target);
                verifyOf.TryGetValue(f.Id, out var verify);
                verifyVersionOf.TryGetValue(f.Id, out var verifyVersion);
                verifyKindOf.TryGetValue(f.Id, out var verifyKind);
                verifyGateOf.TryGetValue(f.Id, out var verifyGate);
                // target=unknown 不算正式分诊：决策引擎判 unknown、以及账本「重置为未分诊」
                // 都写 target=unknown，条目据此回到未分诊栏重新分诊（否则三栏都不显示）
                // 安全审查项例外：落账即归「安全审查」栏，不需要再过 harness/source 分诊
                bool triaged = IsSecurity(f)
                    || (!string.IsNullOrWhiteSpace(target)
                        && !string.Equals(target, Unknown, StringComparison.OrdinalIgnoreCase));
                return new FindingEntry
                {
                    Finding = f,
                    Target = IsSecurity(f) && string.IsNullOrWhiteSpace(target) ? Security
                        : string.IsNullOrWhiteSpace(target) ? f.Target : target,
                    Triaged = triaged,
                    Status = record?.Status ?? Open,
                    Batch = record?.Batch,
                    Note = record?.Note,
                    Verify = verify,
                    VerifyVersion = verifyVersion ?? f.VerifyVersion,
                    VerifyKind = verifyKind,
                    VerifyGate = verifyGate
                };
            }).ToList();
        }

        /// <summary>还没被处置的 findings（带有效方向）：分诊与派单按它过滤。回归核验项与安全审查项都不参与 harness/source 分诊。</summary>
        public static IReadOnlyList<FindingEntry> OpenEntries(string workspace)
            => Entries(workspace)
                .Where(e => IsFinding(e) && e.Status == Open)
                .ToList();

        /// <summary>
        /// 普通 finding（F-）：不是回归核验项（V-）、安全审查项（S-），也不是记忆类（M-）。
        /// 「未分诊」栏与「启动分诊」只处理这一类，两处共用本判据。
        /// </summary>
        public static bool IsFinding(FindingEntry entry)
            => entry != null && !entry.Finding.Regression && !IsMemory(entry.Finding) && !IsSecurityEntry(entry);

        /// <summary>这条账本条目是安全审查项（落账带 security 等级，或方向被改判成 security）。</summary>
        public static bool IsSecurityEntry(FindingEntry entry)
            => entry != null
               && (IsSecurity(entry.Finding)
                   || string.Equals(entry.Target, Security, StringComparison.OrdinalIgnoreCase));

        /// <summary>把源码类 findings 写成交给下一次 Loop 会话处理的派单。</summary>
        // shortcut: 派单只写一次、处理完不回收，队列随批次累积；要清理时再加「处理完回写 done」
        public static string WriteDispatch(
            string workspace, string batch, IEnumerable<FindingRecord> findings)
        {
            var list = findings?.ToList() ?? [];
            if (list.Count == 0) return null;

            var sb = new StringBuilder();
            sb.AppendLine("# 源码待办 " + batch);
            sb.AppendLine();
            foreach (var finding in list)
            {
                sb.Append("- [").Append(finding.Object ?? "other").Append("] ")
                  .AppendLine(finding.Summary);
                if (!string.IsNullOrWhiteSpace(finding.Evidence))
                    sb.Append("  证据：").AppendLine(finding.Evidence);
                if (!string.IsNullOrWhiteSpace(finding.Suggestion))
                    sb.Append("  建议：").AppendLine(finding.Suggestion);
            }

            string dir = DispatchDir(workspace);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, batch + ".md");
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
            return path;
        }

        /// <summary>
        /// /report 的唯一落账入口：先解析可选的工作区名（默认本工作区，host = OpenLoop 自身工作区），
        /// 再解析类型前缀，追加 findings；不触发演进。
        /// </summary>
        public static (bool Ok, string Message) Report(
            string workspace, string text,
            string hostWorkspace = null, IEnumerable<string> workspaces = null)
        {
            string body = StripCommand(text);
            string targetWorkspace = workspace;
            if (TakeWorkspace(body, workspaces, hostWorkspace, out string resolved, out string remaining))
            {
                targetWorkspace = resolved;
                body = remaining;
            }

            var (target, objectKind, summary) = ParseReport(body);
            if (summary.Length == 0) return (false, "缺少内容");
            if (string.IsNullOrWhiteSpace(targetWorkspace)) return (false, "没有可写入的工作区");

            try
            {
                string id = FindingsLog.Append(targetWorkspace, summary,
                    source: "user", target: target, objectKind: objectKind);
                string where = WorkspaceNames.NameOf(targetWorkspace, workspaces);
                return (true, $"已记录 {id} 到 {where}（不立即处理，演进时分诊）");
            }
            catch (Exception ex)
            {
                return (false, "记录失败：" + ex.Message);
            }
        }

        private static string StripCommand(string text)
        {
            string body = (text ?? "").Trim();
            if (body.StartsWith("/report", StringComparison.OrdinalIgnoreCase))
                body = body[7..].Trim();
            return body;
        }

        /// <summary>
        /// 取开头的第一个词当工作区名；解析不到（或它就是类型前缀）时不消费。
        /// host 无论后面有没有内容都消费，/report host 会落到「缺少内容」而不是记一条叫 host 的观察。
        /// </summary>
        private static bool TakeWorkspace(string body, IEnumerable<string> workspaces, string hostWorkspace,
            out string workspace, out string remaining)
        {
            workspace = null;
            remaining = body;
            if (string.IsNullOrEmpty(body)) return false;

            int space = body.IndexOf(' ');
            string token = space < 0 ? body : body[..space];
            string rest = space < 0 ? "" : body[(space + 1)..].Trim();
            string resolved = WorkspaceNames.Resolve(token, workspaces, hostWorkspace);
            if (resolved == null) return false;

            workspace = resolved;
            remaining = rest;
            return true;
        }

        /// <summary>
        /// /report 的可选前缀：harness / prompt / skill / rule / limit / guard / code / source。
        /// 不写前缀就整句入账、由演进时分诊。
        /// </summary>
        public static (string Target, string ObjectKind, string Summary) ParseReport(string text)
        {
            string body = (text ?? "").Trim();
            if (body.StartsWith("/report", StringComparison.OrdinalIgnoreCase))
                body = body[7..].Trim();
            if (body.Length == 0) return (Unknown, "other", "");

            int space = body.IndexOf(' ');
            string head = (space < 0 ? body : body[..space]).ToLowerInvariant();
            string rest = space < 0 ? "" : body[(space + 1)..].Trim();
            if (rest.Length == 0) return (Unknown, "other", body);

            switch (head)
            {
                case "harness":
                    return (Harness, "other", rest);
                case "prompt":
                case "skill":
                case "rule":
                case "limit":
                case "guard":
                    return (Harness, head, rest);
                case "code":
                case "source":
                    return (Source, "code", rest);
                default:
                    return (Unknown, "other", body);
            }
        }
    }
}
