using System.Text;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Skills;

namespace OpenLoop.Core.Tools.Builtin
{
    /// <summary>
    /// 按需读取技能（渐进披露）：不带 file 返回正文与参考文件清单，
    /// 带 file 只读技能目录内 references/ 或 scripts/ 下的文件。
    /// 与 ReadFile 同口径：超长先给骨架，任何截断都写明总量与续读 offset，省下的字节记 token 统计。
    /// </summary>
    public sealed class ReadSkillTool : ITool
    {
        private const long MaxBytes = 1024 * 1024;
        private const int MaxFiles = 100;
        private const int MaxChars = 16000;
        private const int DefaultLimit = 400;
        private const int SkeletonHeadLines = 20;
        private const int SkeletonTailLines = 10;
        private const int SkeletonMaxHeadings = 80;

        private readonly IReadOnlyList<SkillInfo> _skills;
        private readonly string _workspace;

        public ReadSkillTool(IReadOnlyList<SkillInfo> skills, string workspace = null)
        {
            _skills = skills ?? [];
            _workspace = workspace ?? "";
        }

        internal IReadOnlyList<SkillInfo> Skills => _skills;

        public string Name => "ReadSkill";
        public string Description => "读取一个可用技能：不带 file 返回做法全文与参考文件清单；带 file 读取技能内 references/ 或 scripts/ 下的文件。"
            + $"正文或文件超过单次返回上限（{MaxChars} 字符或 {ToolText.ModelLines} 行）时先返回骨架（头部/小标题/尾部）并标明续读 offset。"
            + "只在任务与技能描述相关时调用。";
        public string ParamsSchema => "name: string（技能名，见「可用技能」列表）; file: string 可选（技能内 references/… 或 scripts/… 的相对路径）; "
            + "offset: number 可选（从第几行起，1 起）; limit: number 可选（最多行数，默认 400）";
        public bool IsReadOnly => true;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            string name = args.Str("name")?.Trim();
            if (string.IsNullOrWhiteSpace(name))
                return Task.FromResult(AgentToolResult.Failure("缺少参数 name"));

            var skill = Find(name);
            if (skill == null)
            {
                string available = _skills.Count == 0 ? "（无）" : string.Join("、", _skills.Select(s => s.Name));
                return Task.FromResult(AgentToolResult.Failure($"未知技能：{name}。可用：{available}"));
            }

            string file = args.Str("file")?.Trim();
            return Task.FromResult(string.IsNullOrEmpty(file)
                ? ReadBody(skill, args)
                : ReadFile(skill, file, args));
        }

        private AgentToolResult ReadBody(SkillInfo skill, ToolArgs args)
        {
            var files = ListFiles(skill);
            string trailer = "";
            if (files.Count > 0)
            {
                var sb = new StringBuilder();
                sb.AppendLine().AppendLine("## 参考文件（用 ReadSkill(name, file) 读取）");
                foreach (string path in files) sb.Append("- ").AppendLine(path);
                trailer = sb.ToString();
            }

            string text = Render($"技能 {skill.Name}", skill.Body ?? "", args,
                $"ReadSkill(name=\"{skill.Name}\")", "body", trailer);
            return AgentToolResult.Success(text);
        }

        private AgentToolResult ReadFile(SkillInfo skill, string file, ToolArgs args)
        {
            var scope = new WorkspaceScope(skill.Directory, denied: []);
            if (!scope.TryResolve(file, out string full, out string error))
                return AgentToolResult.Failure(error);

            string relative = Path.GetRelativePath(skill.Directory, full).Replace('\\', '/');
            if (!relative.StartsWith("references/", StringComparison.OrdinalIgnoreCase)
                && !relative.StartsWith("scripts/", StringComparison.OrdinalIgnoreCase))
                return AgentToolResult.Failure("只允许读取技能内 references/ 或 scripts/ 下的文件");

            if (!File.Exists(full))
                return AgentToolResult.Failure($"技能文件不存在：{relative}");

            var info = new FileInfo(full);
            if (info.Length > MaxBytes)
                return AgentToolResult.Failure($"文件过大（{info.Length} 字节，上限 {MaxBytes}）：{relative}");

            try
            {
                string text = File.ReadAllText(full, Encoding.UTF8);
                string hint = $"ReadSkill(name=\"{skill.Name}\", file=\"{relative}\")";
                return AgentToolResult.Success(
                    Render($"{skill.Name}/{relative}", text, args, hint, "file", ""));
            }
            catch (Exception ex)
            {
                return AgentToolResult.Failure($"读取失败：{ex.Message}");
            }
        }

        /// <summary>统一渲染：短文全文；超长先骨架；显式 offset/limit 按段续读（任何截断都给下一段 offset）。</summary>
        private string Render(string label, string body, ToolArgs args, string hint, string kind, string trailer)
        {
            string text = (body ?? "").Replace("\r\n", "\n");
            string[] lines = SplitLines(text);
            long rawBytes = Encoding.UTF8.GetByteCount(text);
            int offset = Math.Max(1, args.Int("offset", 1));
            bool paged = offset > 1 || args.Has("limit");

            var sb = new StringBuilder();
            sb.Append("# ").Append(label).AppendLine().AppendLine();

            // 行数也要看：2000 行以下才会被下游 ToolText.Clip 原样放行，否则尾部会被静默砍掉
            if (!paged && lines.Length <= ToolText.ModelLines && text.Length + trailer.Length <= MaxChars - 512)
            {
                sb.Append(text).Append(trailer);
                return sb.ToString();
            }

            if (!paged)
            {
                sb.Append($"（共 {lines.Length} 行 / {rawBytes} 字节，超出单次返回上限，先给骨架；"
                          + $"用 {hint}, offset=<行号> 续读）").AppendLine();
                AppendSkeleton(sb, lines);
                sb.Append(trailer);
                return ClipAndCount(sb.ToString(), kind + "-skeleton", rawBytes);
            }

            int limit = Math.Clamp(args.Int("limit", DefaultLimit), 1, 2000);
            int start = Math.Min(offset - 1, lines.Length);
            string segment = Segment(lines, offset, limit, MaxChars - 512, out int end);
            // 范围与续读放在头部：万一结果被下游上限截掉尾部，模型仍知道读了哪几行、还有没有
            sb.AppendLine(start >= lines.Length
                ? $"（已到末尾：共 {lines.Length} 行）"
                : $"（第 {start + 1}-{end} 行，共 {lines.Length} 行"
                  + (end < lines.Length ? $"；继续读请设 offset={end + 1}）" : "；已到末尾）"));
            sb.Append(segment);
            return ClipAndCount(sb.ToString(), kind + "-segment", rawBytes);
        }

        /// <summary>骨架：头部 + 小标题行 + 尾部，全部带行号，便于用 offset 续读。</summary>
        private static void AppendSkeleton(StringBuilder sb, string[] lines)
        {
            int total = lines.Length;
            int head = Math.Min(SkeletonHeadLines, total);
            for (int i = 0; i < head; i++)
                sb.Append(i + 1).Append(": ").AppendLine(CutLine(lines[i]));
            if (total > head) sb.AppendLine($"…（中间 {total - head} 行略）…");

            int stop = Math.Max(head, total - Math.Min(SkeletonTailLines, total));
            int headings = 0;
            for (int i = head; i < stop; i++)
            {
                if (!lines[i].TrimStart().StartsWith('#')) continue;
                sb.Append(i + 1).Append(": ").AppendLine(CutLine(lines[i]));
                if (++headings >= SkeletonMaxHeadings) break;
            }

            int tail = Math.Min(SkeletonTailLines, total);
            if (tail > 0 && total - tail > head)
            {
                sb.AppendLine("…");
                for (int i = total - tail; i < total; i++)
                    sb.Append(i + 1).Append(": ").AppendLine(CutLine(lines[i]));
            }
        }

        /// <summary>按 offset/limit 返回带行号的片段；超字符预算按行边界切，并把实际末行号回给调用方。</summary>
        private static string Segment(string[] lines, int offset, int limit, int maxChars, out int end)
        {
            int start = Math.Min(offset - 1, lines.Length);
            end = Math.Min(lines.Length, start + limit);

            var sb = new StringBuilder();
            for (int i = start; i < end; i++)
                sb.Append(i + 1).Append(": ").AppendLine(lines[i]);
            string text = sb.ToString();
            if (text.Length <= maxChars) return text;

            int cut = text.LastIndexOf('\n', maxChars);
            if (cut <= 0)
            {
                end = Math.Min(end, start + 1);
                return text[..Math.Min(maxChars, text.Length)];
            }

            string shown = text[..(cut + 1)];
            end = start + shown.Count(c => c == '\n');
            return shown;
        }

        private string ClipAndCount(string text, string kind, long rawBytes)
        {
            if (text.Length > MaxChars) text = ToolText.HeadTail(text, MaxChars);
            long outBytes = Encoding.UTF8.GetByteCount(text);
            if (outBytes < rawBytes)
                TokenSavingStats.Applied(_workspace, "ReadSkill", kind, rawBytes, outBytes);
            return text;
        }

        private static string[] SplitLines(string text)
        {
            if (string.IsNullOrEmpty(text)) return [];
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            if (lines.Length > 0 && lines[^1].Length == 0) lines = lines[..^1];
            return lines;
        }

        private static string CutLine(string line)
            => line.Length <= 200 ? line : line[..200] + "…";

        private static IReadOnlyList<string> ListFiles(SkillInfo skill)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(skill.Directory)) return list;
            foreach (string sub in new[] { "references", "scripts" })
            {
                string dir = Path.Combine(skill.Directory ?? "", sub);
                if (!Directory.Exists(dir)) continue;
                foreach (string path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                                                  .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                {
                    if (list.Count >= MaxFiles) return list;
                    list.Add(Path.GetRelativePath(skill.Directory, path).Replace('\\', '/'));
                }
            }
            return list;
        }

        private SkillInfo Find(string name)
            => _skills.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
    }
}
