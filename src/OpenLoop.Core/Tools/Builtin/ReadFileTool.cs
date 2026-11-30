using System.Text;
using System.Text.RegularExpressions;
using OpenLoop.Core.Agent;

namespace OpenLoop.Core.Tools.Builtin
{
    public sealed class ReadFileTool : ITool
    {
        private const long MaxBytes = 2 * 1024 * 1024;
        private const int MaxChars = 6000;
        private const int DefaultLimit = 400;

        /// <summary>骨架模式触发阈值（行数）：超过即返回骨架 + pattern 命中片段，不给全文。</summary>
        public const int SkeletonLineThreshold = 800;

        private readonly WorkspaceScope _scope;
        private readonly bool _boost;

        /// <param name="boost">ReadFile 工具强化开关：false 时走原行为（不骨架、不 pattern、不缓存）。</param>
        public ReadFileTool(WorkspaceScope scope, bool boost = false)
        {
            _scope = scope;
            _boost = boost;
        }

        public string Name => "ReadFile";
        public string Description => "读取工作目录内的文本文件，按行返回（带行号）。"
            + (_boost
                ? "大文件（超过 800 行）返回骨架：头部/尾部 + 结构行 + pattern 命中片段，要细节用 offset/limit 续读。" +
                  "pattern 参数（正则，可选）给定向骨架：命中行及其上下文优先返回，并列出全部命中行号。"
                : "");
        public string ParamsSchema => "path: string（相对工作目录的路径）; offset: number 可选（起始行，从 1 起）; " +
            "limit: number 可选（最多行数，默认 400）"
            + (_boost
                ? "; pattern: string 可选（正则，定向骨架：命中行与上下文优先，列出命中行号；与 offset 互斥）"
                : "");
        public bool IsReadOnly => true;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            string path = args.Str("path");
            if (string.IsNullOrWhiteSpace(path))
                return Task.FromResult(AgentToolResult.Failure("缺少参数 path"));

            if (!_scope.TryResolve(path, out string full, out string error))
                return Task.FromResult(AgentToolResult.Failure(error));

            if (!File.Exists(full))
                return Task.FromResult(AgentToolResult.Failure($"文件不存在：{path}"));

            var info = new FileInfo(full);
            if (info.Length > MaxBytes)
                return Task.FromResult(AgentToolResult.Failure(
                    $"文件过大（{info.Length} 字节，上限 {MaxBytes}）：{path}"));

            string pattern = _boost ? args.Str("pattern") : null;
            bool oriented = _boost && !string.IsNullOrWhiteSpace(pattern);

            // 定向骨架（pattern）与 offset 互斥：offset 是续读语义、pattern 是定向语义
            int offset = oriented ? 1 : Math.Max(1, args.Int("offset", 1));
            int limit = oriented
                ? Math.Clamp(args.Int("limit", 3), 1, 20)      // pattern 模式下 limit=命中片段上下文各取几行
                : Math.Clamp(args.Int("limit", DefaultLimit), 1, 5000);
            // 显式给了 offset 就是续读：必须按段返回，否则骨架会覆盖续读、模型永远读不到正文
            bool explicitRange = !oriented && args.Int("offset", 1) > 1;

            string[] lines = null;
            string encodingNote = null;
            string cacheKey = null;
            try
            {
                if (_boost)
                {
                    // 内存缓存：key 含 mtime/size，文件被改过就不命中
                    cacheKey = FileCacheStore.Key(_scope.Root, full, info.Length, info.LastWriteTimeUtc);
                    if (FileCacheStore.TryGet(cacheKey, out lines, out bool isUtf8, out string enc))
                    {
                        if (!isUtf8) encodingNote = $"；编码 {enc}（非 UTF-8，EditFile 按原编码写回，别整文件转存）";
                    }
                    else
                    {
                        byte[] bytes = File.ReadAllBytes(full);
                        if (TextCodec.IsBinary(bytes))
                            return Task.FromResult(AgentToolResult.Failure(
                                $"{path} 看起来是二进制文件（含 NUL 字节），不是文本，未读取。"));

                        var decoded = TextCodec.Decode(bytes);
                        if (!decoded.IsUtf8) encodingNote = $"；编码 {decoded.Name}（非 UTF-8，EditFile 按原编码写回，别整文件转存）";
                        lines = decoded.Text.Replace("\r\n", "\n").Split('\n');
                        if (lines.Length > 0 && lines[^1].Length == 0) lines = lines[..^1];
                        FileCacheStore.Put(cacheKey, lines, decoded.IsUtf8, decoded.Name, info.Length);
                    }
                }
                else
                {
                    byte[] bytes = File.ReadAllBytes(full);
                    if (TextCodec.IsBinary(bytes))
                        return Task.FromResult(AgentToolResult.Failure(
                            $"{path} 看起来是二进制文件（含 NUL 字节），不是文本，未读取。"));

                    var decoded = TextCodec.Decode(bytes);
                    if (!decoded.IsUtf8) encodingNote = $"；编码 {decoded.Name}（非 UTF-8，EditFile 按原编码写回，别整文件转存）";
                    lines = decoded.Text.Replace("\r\n", "\n").Split('\n');
                    if (lines.Length > 0 && lines[^1].Length == 0) lines = lines[..^1];
                }
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure($"读取失败：{ex.Message}"));
            }

            string relative = _scope.Relative(full);
            return Task.FromResult(ReadInternal(_scope.Root, relative, lines, offset, limit, oriented, pattern,
                encodingNote, info.Length, _boost && !explicitRange));
        }

        /// <summary>按三种模式（普通 / 骨架 / 定向）构造返回文本。</summary>
        private static AgentToolResult ReadInternal(
            string workspace, string relative, string[] lines, int offset, int limit,
            bool oriented, string pattern, string encodingNote, long fileBytes, bool skeleton)
        {
            string enc = encodingNote ?? "";

            // 骨架/定向只回片段：把省下的字节记进常设探针（设置页「工具」页展示）
            AgentToolResult Trimmed(string text, string kind)
            {
                int outBytes = System.Text.Encoding.UTF8.GetByteCount(text);
                if (outBytes < fileBytes)
                    TokenSavingStats.Applied(workspace, "ReadFile", kind, fileBytes, outBytes);
                return AgentToolResult.Success(ClipText(text));
            }

            if (oriented)
            {
                Regex regex;
                try
                {
                    regex = new Regex(pattern, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase,
                        TimeSpan.FromSeconds(2));
                }
                catch (Exception ex)
                {
                    return AgentToolResult.Failure($"正则无效：{ex.Message}");
                }

                var hits = new List<int>();
                for (int i = 0; i < lines.Length; i++)
                {
                    try { if (regex.IsMatch(lines[i])) hits.Add(i); }
                    catch (RegexMatchTimeoutException) { break; }
                }

                var sb = new StringBuilder();
                sb.Append($"{relative}（共 {lines.Length} 行{enc}；pattern「{pattern}」命中 {hits.Count} 处：");
                sb.Append(string.Join(",", hits.Take(30).Select(h => h + 1)));
                if (hits.Count > 30) sb.Append(",…");
                sb.AppendLine(hits.Count == 0 ? "无命中）" : $" 行；用 offset={hits[0] + 1} 读第一个命中片段）");

                if (hits.Count == 0)
                {
                    sb.AppendLine();
                    AppendSkeleton(sb, lines, limit: 3);
                    return Trimmed(sb.ToString(), "pattern");
                }

                // 命中片段优先占预算：命中行 ± limit 行上下文（limit 默认 3）
                var seen = new HashSet<int>();
                int fragment = 0;
                foreach (int h in hits)
                {
                    if (sb.Length > MaxChars) break;
                    fragment++;
                    if (fragment > 5) break;   // 只给前 5 个片段，其余靠命中行号续读
                    int s = Math.Max(0, h - limit);
                    int e = Math.Min(lines.Length, h + limit + 1);
                    for (int i = s; i < e; i++)
                    {
                        if (seen.Add(i))
                            sb.Append(i + 1).Append(": ").AppendLine(lines[i]);
                    }
                    sb.AppendLine("…");
                }

                if (sb.Length < MaxChars && lines.Length > 0)
                {
                    // 预算有剩：补头部结构行（定向模式下头部最多 15 行）
                    int head = Math.Min(15, lines.Length);
                    if (!seen.Contains(0))
                    {
                        sb.AppendLine($"—— 头部 {head} 行 ——");
                        for (int i = 0; i < head; i++)
                            if (seen.Add(i)) sb.Append(i + 1).Append(": ").AppendLine(lines[i]);
                    }
                }

                sb.AppendLine($"(用 offset=<命中行号> 读指定片段；完整骨架：大文件不全文返回，按需取段)");
                return Trimmed(sb.ToString(), "pattern");
            }

            // ---- 骨架模式（大文件；仅 boost 开启且未指定 offset 时）----
            if (skeleton && lines.Length > SkeletonLineThreshold)
            {
                var sb = new StringBuilder();
                sb.Append($"{relative}（共 {lines.Length} 行{enc}；大文件骨架：头部/尾部 + 结构行）\n");
                AppendSkeleton(sb, lines, limit: 3);
                return Trimmed(sb.ToString(), "skeleton");
            }

            // ---- 普通模式（现状）----
            int start = Math.Min(offset - 1, lines.Length);
            int end = Math.Min(lines.Length, start + limit);

            var normal = new StringBuilder();
            for (int i = start; i < end; i++)
                normal.Append(i + 1).Append(": ").AppendLine(lines[i]);

            string text = normal.ToString();

            if (end < lines.Length && text.Length <= MaxChars)
                return AgentToolResult.Success(
                    $"{relative}（第 {start + 1}-{end} 行，共 {lines.Length} 行{enc}；limit 到顶，" +
                    $"第 {end + 1}-{lines.Length} 行未显示，继续读请设 offset={end + 1}）\n" + text);

            if (text.Length <= MaxChars)
                return AgentToolResult.Success(
                    $"{relative}（第 {start + 1}-{end} 行，共 {lines.Length} 行{enc}）\n" + text);

            int cut = text.LastIndexOf('\n', MaxChars);
            if (cut <= 0)
                return AgentToolResult.Success(
                    $"{relative}（第 {start + 1} 行，共 {lines.Length} 行{enc}；单行超过 {MaxChars} 字符，已截断）\n"
                    + ToolText.Truncate(text, MaxChars));

            string shown = text[..(cut + 1)];
            int shownLines = shown.Count(c => c == '\n');
            int shownEnd = start + shownLines;
            return AgentToolResult.Success(
                $"{relative}（第 {start + 1}-{shownEnd} 行，共 {lines.Length} 行{enc}；输出上限 {MaxChars} 字符，" +
                $"第 {shownEnd + 1}-{end} 行未显示，继续读请设 offset={shownEnd + 1}）\n" + shown);
        }

        /// <summary>骨架：头部 + 结构行 + 尾部（按内容类型找结构行，其余每 50 行采样 1 行）。</summary>
        private static void AppendSkeleton(StringBuilder sb, string[] lines, int limit)
        {
            int total = lines.Length;
            // 头部（limit 行）
            int head = Math.Min(limit, total);
            for (int i = 0; i < head; i++)
                sb.Append(i + 1).Append(": ").AppendLine(CutLine(lines[i]));
            if (total > head) sb.AppendLine($"…（中间 {total - head} 行略）…");

            // 结构行 + 采样（每 50 行 1 行带行号）
            int sampled = 0;
            for (int i = head; i < Math.Max(head, total - limit); i++)
            {
                string t = lines[i].Trim();
                if (t.Length == 0) continue;
                if (IsStructure(t) || IsJsonKey(lines[i]) || (i % 50 == 0 && sampled < 12))
                {
                    sb.Append(i + 1).Append(": ").AppendLine(CutLine(lines[i]));
                    sampled++;
                }
            }
            if (sampled > 0) sb.AppendLine("…");

            // 尾部（limit 行）
            int tail = Math.Min(limit, total);
            for (int i = total - tail; i < total; i++)
                if (i >= head) sb.Append(i + 1).Append(": ").AppendLine(CutLine(lines[i]));

            sb.AppendLine($"(共 {total} 行；要读某段用 offset=<行号> 续读)");
        }

        private static bool IsStructure(string line)
            => line.StartsWith("class ", StringComparison.Ordinal)
               || line.StartsWith("public ", StringComparison.Ordinal)
               || line.StartsWith("private ", StringComparison.Ordinal)
               || line.StartsWith("internal ", StringComparison.Ordinal)
               || line.StartsWith("protected ", StringComparison.Ordinal)
               || line.StartsWith("interface ", StringComparison.Ordinal)
               || line.StartsWith("enum ", StringComparison.Ordinal)
               || line.StartsWith("#region", StringComparison.Ordinal)
               || line.StartsWith("## ", StringComparison.Ordinal)
               || line.StartsWith("# ", StringComparison.Ordinal)
               || line.StartsWith("func ", StringComparison.Ordinal)
               || line.StartsWith("def ", StringComparison.Ordinal)
               || line.StartsWith("async Task", StringComparison.Ordinal)
               || line.StartsWith("void ", StringComparison.Ordinal);

        /// <summary>JSON 顶层键（缩进两格的 "key": ...）：给 JSON 骨架的结构行。</summary>
        private static bool IsJsonKey(string line)
        {
            if (!line.StartsWith("  \"", StringComparison.Ordinal)
                && !line.StartsWith("  '", StringComparison.Ordinal)) return false;
            string t = line.TrimEnd();
            return t.EndsWith(':') || t.EndsWith(',') || t.EndsWith('{') || t.EndsWith('[');
        }

        private static string CutLine(string line)
            => line.Length <= 200 ? line : line[..200] + "…";

        /// <summary>骨架/定向输出也受 MaxChars 钳制（只能收紧不能放宽）。</summary>
        private static string ClipText(string text)
            => text.Length <= MaxChars ? text : ToolText.HeadTail(text, MaxChars);
    }
}