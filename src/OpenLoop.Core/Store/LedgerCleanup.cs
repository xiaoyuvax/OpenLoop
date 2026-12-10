using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace OpenLoop.Core.Store
{
    /// <summary>一条可清理的账本条目（问题账本里已标记删除 = dropped）。</summary>
    public sealed class LedgerCleanupItem
    {
        /// <summary>条目属于哪个工作区（跨工作区盘点时用来分组清理）。</summary>
        public string Workspace { get; init; }
        public string Id { get; init; }
        public string At { get; init; }
        public string Summary { get; init; }

        /// <summary>这条条目在 findings.jsonl 与 triage.jsonl 里占的字节数。</summary>
        public long Bytes { get; init; }
    }

    /// <summary>清理前的盘点：能删哪些、删掉回收多少磁盘。</summary>
    public sealed class LedgerCleanupPlan
    {
        public IReadOnlyList<LedgerCleanupItem> Items { get; init; } = [];

        public long FindingsBytes { get; init; }
        public long TriageBytes { get; init; }
        public long FindingsFreeBytes { get; init; }
        public long TriageFreeBytes { get; init; }

        public int Count => Items.Count;
        public long FreeBytes => FindingsFreeBytes + TriageFreeBytes;
        public long TotalBytes => FindingsBytes + TriageBytes;
    }

    /// <summary>清理结果：删了几条、文件小了多少字节。</summary>
    public sealed class LedgerCleanupResult
    {
        public int Removed { get; init; }
        public long FreedBytes { get; init; }
    }

    /// <summary>
    /// 账本清理：把最后状态是 dropped（用户删除 / 清理已处理）的 findings 从
    /// findings.jsonl 与 triage.jsonl 里整行移除，回收磁盘。
    /// 两侧都是只追加的账，这里一次性重写成新文件（临时文件 + 替换），失败不落半成品。
    /// </summary>
    public static class LedgerCleanup
    {
        private static readonly object Gate = new();

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        /// <summary>盘点可清理条目与磁盘占用；只读，不建目录、不改文件。</summary>
        public static LedgerCleanupPlan Plan(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace))
                throw new ArgumentException("工作区不能为空", nameof(workspace));
            return PlanMany([workspace], workspace);
        }

        /// <summary>
        /// 跨工作区盘点：依次读每个工作区的两本账，合成一份清单（条目带 Workspace，用来分组清理）。
        /// 只读，不建目录；某个工作区读失败不影响其它工作区。
        /// </summary>
        public static LedgerCleanupPlan PlanMany(IEnumerable<string> workspaces, string primary = null)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var items = new List<LedgerCleanupItem>();
            long findingsBytes = 0, triageBytes = 0, findingsFree = 0, triageFree = 0;

            foreach (string workspace in workspaces ?? [])
            {
                if (string.IsNullOrWhiteSpace(workspace)) continue;
                string full;
                try { full = Path.GetFullPath(workspace.Trim()).TrimEnd('\\', '/'); }
                catch { full = workspace.Trim().TrimEnd('\\', '/'); }
                if (full.Length == 0 || !seen.Add(full)) continue;

                LedgerCleanupPlan plan;
                try { plan = PlanSingle(full); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }

                items.AddRange(plan.Items);
                findingsBytes += plan.FindingsBytes;
                triageBytes += plan.TriageBytes;
                findingsFree += plan.FindingsFreeBytes;
                triageFree += plan.TriageFreeBytes;
            }

            items.Sort((a, b) => string.Compare(b.At ?? "", a.At ?? "", StringComparison.Ordinal));
            return new LedgerCleanupPlan
            {
                Items = items,
                FindingsBytes = findingsBytes,
                TriageBytes = triageBytes,
                FindingsFreeBytes = findingsFree,
                TriageFreeBytes = triageFree
            };
        }

        /// <summary>单个工作区的盘点。</summary>
        private static LedgerCleanupPlan PlanSingle(string workspace)
        {

            string findingsText = ReadText(FindingsLog.FilePath(workspace));
            string triageText = ReadText(FindingTriage.FilePath(workspace));

            // 每个 id 的最后一条处置记录决定它删没删；同一 id 的处置行也一并回收
            var lastStatus = new Dictionary<string, string>(StringComparer.Ordinal);
            var triageBytes = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (string line in SplitLines(triageText))
            {
                var record = TryParse<TriageRecord>(line);
                if (record?.Id == null) continue;
                lastStatus[record.Id] = record.Status ?? FindingTriage.Open;
                triageBytes[record.Id] = triageBytes.GetValueOrDefault(record.Id) + Bytes(line) + 1;
            }

            var items = new List<LedgerCleanupItem>();
            long findingsFree = 0, triageFree = 0;
            foreach (string line in SplitLines(findingsText))
            {
                var record = TryParse<FindingRecord>(line);
                if (record?.Id == null) continue;
                if (!lastStatus.TryGetValue(record.Id, out string status)) continue;
                if (!string.Equals(status, FindingTriage.Dropped, StringComparison.Ordinal)) continue;

                long own = Bytes(line) + 1;
                long triage = triageBytes.GetValueOrDefault(record.Id);
                findingsFree += own;
                triageFree += triage;
                items.Add(new LedgerCleanupItem
                {
                    Workspace = workspace,
                    Id = record.Id,
                    At = record.At,
                    Summary = record.Summary,
                    Bytes = own + triage
                });
            }

            return new LedgerCleanupPlan
            {
                Items = items,
                FindingsBytes = Bytes(findingsText),
                TriageBytes = Bytes(triageText),
                FindingsFreeBytes = findingsFree,
                TriageFreeBytes = triageFree
            };
        }

        /// <summary>
        /// 真删：重写两个账，返回删除条数与实际回收字节。
        /// 读取与替换之间账本被追加（另一进程的 RecordFinding）时重来，最多试 3 次。
        /// </summary>
        public static LedgerCleanupResult Apply(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace))
                throw new ArgumentException("工作区不能为空", nameof(workspace));

            lock (Gate)
            {
                for (int attempt = 1; ; attempt++)
                {
                    // 先只读盘点：没有可清理条目就不碰盘（不建目录、不建锁文件）
                    if (Plan(workspace).Count == 0) return new LedgerCleanupResult();

                    // 与 FindingsLog.Append / FindingTriage.Append 共用一把跨进程锁：
                    // 读盘与替换之间的空档里别人插一条进去会被丢掉（长度校验只是兜底）
                    using var fileLock = LedgerFileLock.Acquire(FindingsLog.DirectoryPath(workspace));
                    var plan = Plan(workspace);
                    if (plan.Count == 0) return new LedgerCleanupResult();

                    var ids = new HashSet<string>(
                        plan.Items.Select(item => item.Id), StringComparer.Ordinal);
                    try
                    {
                        long freed = Rewrite(FindingsLog.FilePath(workspace), line =>
                        {
                            var record = TryParse<FindingRecord>(line);
                            return record?.Id != null && ids.Contains(record.Id);
                        });
                        freed += Rewrite(FindingTriage.FilePath(workspace), line =>
                        {
                            var record = TryParse<TriageRecord>(line);
                            return record?.Id != null && ids.Contains(record.Id);
                        });
                        return new LedgerCleanupResult { Removed = plan.Count, FreedBytes = freed };
                    }
                    catch (IOException) when (attempt < 3)
                    {
                        Thread.Sleep(50);
                    }
                }
            }
        }

        /// <summary>
        /// 跨工作区真删：按条目所属工作区分组，逐个工作区重写账本，返回合计删除条数与回收字节。
        /// </summary>
        public static LedgerCleanupResult ApplyMany(IEnumerable<string> workspaces)
        {
            int removed = 0;
            long freed = 0;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string workspace in workspaces ?? [])
            {
                if (string.IsNullOrWhiteSpace(workspace)) continue;
                string full;
                try { full = Path.GetFullPath(workspace.Trim()).TrimEnd('\\', '/'); }
                catch { full = workspace.Trim().TrimEnd('\\', '/'); }
                if (full.Length == 0 || !seen.Add(full)) continue;

                var result = Apply(full);
                removed += result.Removed;
                freed += result.FreedBytes;
            }
            return new LedgerCleanupResult { Removed = removed, FreedBytes = freed };
        }

        /// <summary>把 path 里 drop 命中的行去掉；文件没命中就不动。返回实际回收的字节。</summary>
        private static long Rewrite(string path, Func<string, bool> drop)
        {
            if (!File.Exists(path)) return 0;

            string text = ReadText(path);
            long lengthAtRead = new FileInfo(path).Length;

            string[] lines = SplitLines(text);
            // 末行换行会切出一个空串：它是行尾不是空行，直接丢掉，免得每次清理都多留一行空行
            if (lines.Length > 0 && lines[^1].Length == 0)
                lines = lines[..^1];

            var kept = new List<string>();
            int removed = 0;
            foreach (string line in lines)
            {
                if (line.Length > 0 && drop(line)) { removed++; continue; }
                kept.Add(line);
            }
            if (removed == 0) return 0;

            string output = kept.Count == 0 ? "" : string.Join("\n", kept) + "\n";
            if (new FileInfo(path).Length != lengthAtRead)
                throw new IOException("账本在读取期间被追加：" + Path.GetFileName(path));

            WriteAtomic(path, output);
            return lengthAtRead - new FileInfo(path).Length;
        }

        private static void WriteAtomic(string path, string text)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string temp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            File.WriteAllText(temp, text, new UTF8Encoding(false));
            try
            {
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }

        private static string ReadText(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : ""; }
            catch (FileNotFoundException) { return ""; }
        }

        private static string[] SplitLines(string text)
            => (text ?? "").Split('\n');

        private static long Bytes(string text) => Encoding.UTF8.GetByteCount(text ?? "");

        private static T TryParse<T>(string line) where T : class
        {
            if (string.IsNullOrWhiteSpace(line)) return null;
            try { return JsonSerializer.Deserialize<T>(line.TrimEnd('\r'), Json); }
            catch (JsonException) { return null; }
        }
    }
}
