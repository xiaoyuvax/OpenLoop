using System.IO;

namespace OpenLoop.Core.Agent
{
    /// <summary>一次路径解析的结果：命中项是文件还是文件夹、是否在工作区外。</summary>
    public sealed record TargetPathHit(string FullPath, bool IsFolder, bool OutsideWorkspace);

    /// <summary>输入阶段的路径候选（相对工作区；文件夹不带尾部分隔符，由调用方决定怎么显示）。</summary>
    public sealed record TargetPathCandidate(string Relative, bool IsFolder);

    /// <summary>
    /// TCF 目标的路径解析（纯函数，壳与单测共用）：
    /// 用户写 <c>plan.md</c> / <c>docs/plan.md</c> / <c>/docs/plan.md</c> / <c>./docs/plan.md</c>
    /// 都按工作区解析；先试精确路径，再在工作区里按「相对路径后缀 / 文件名」模糊匹配。
    /// 找不到时给出最接近的至多 <see cref="MaxSuggestions"/> 条，供调用方拼进提示。
    /// 工作区外的路径只能靠精确写法命中——扫描不越出工作区。
    /// </summary>
    public static class TargetPathResolver
    {
        public const int MaxSuggestions = 3;

        /// <summary>扫描时跳过的目录：与用户目标无关，且可能极大。</summary>
        private static readonly string[] Skipped = { ".git", ".vs", "node_modules", "bin", "obj", ".openloop" };

        private const int ScanLimit = 40000;

        /// <summary>分数不高于它才算「确实指向这一项」、可以自动打开；更弱的命中只进候选。</summary>
        private const int AutoOpenMaxScore = 4;

        /// <param name="workspace">会话工作区（相对路径的基准，也是扫描边界）。</param>
        /// <param name="input">用户/agent 给的路径写法，不要求精确。</param>
        /// <param name="suggestions">未命中时的候选（相对工作区的路径，文件夹带尾部反斜杠）。</param>
        public static TargetPathHit Resolve(string workspace, string input, out IReadOnlyList<string> suggestions)
        {
            suggestions = Array.Empty<string>();
            string root = NormalizeRoot(workspace);
            if (root == null) return null;

            string raw = Clean(input);
            if (raw.Length == 0)
                return Directory.Exists(root) ? new TargetPathHit(root, true, false) : null;

            // 1) 精确路径：绝对路径，或按工作区根解析（/docs、./docs、docs 同义）
            foreach (string candidate in Direct(root, raw))
            {
                bool folder = Directory.Exists(candidate);
                if (folder || File.Exists(candidate))
                    return new TargetPathHit(candidate, folder, !Inside(root, candidate));
            }

            // 2) 模糊：只在工作区内扫，按相对路径后缀 / 文件名匹配
            // 但绝对路径 / .. 这类指向工作区外的写法不做模糊：否则会静默打开同名的另一项
            bool outsideIntent = OutsideIntent(root, raw);
            string segment = LastSegment(raw);
            var entries = Scan(root);
            var ranked = new List<(int Score, Entry Entry)>();
            foreach (var entry in entries)
            {
                int score = Score(entry, raw, segment);
                if (score >= 0) ranked.Add((score, entry));
            }
            if (ranked.Count > 0)
            {
                ranked.Sort((a, b) =>
                {
                    int byScore = a.Score.CompareTo(b.Score);
                    if (byScore != 0) return byScore;
                    int byLength = a.Entry.Relative.Length.CompareTo(b.Entry.Relative.Length);
                    return byLength != 0 ? byLength : string.Compare(a.Entry.Relative, b.Entry.Relative, StringComparison.OrdinalIgnoreCase);
                });
                suggestions = ranked.Take(MaxSuggestions).Select(r => Display(r.Entry)).ToList();
                // 拼写相近 / 只是子串命中不算「存在」：用户要求不存在的路径只给候选，别静默打开相近的另一项
                if (outsideIntent || ranked[0].Score > AutoOpenMaxScore) return null;
            }
            else
            {
                // 一个都不沾边也给出最接近的几条：按编辑距离取前 N，至少让用户知道附近有什么
                suggestions = entries
                    .Select(e => (Distance: NameDistance(e, segment), Entry: e))
                    .OrderBy(x => x.Distance)
                    .ThenBy(x => x.Entry.Relative.Length)
                    .ThenBy(x => x.Entry.Relative, StringComparer.OrdinalIgnoreCase)
                    .Take(MaxSuggestions)
                    .Select(x => Display(x.Entry))
                    .ToList();
                return null;
            }

            var best = ranked[0].Entry;
            return new TargetPathHit(best.FullPath, best.IsFolder, false);
        }

        /// <summary>
        /// 输入阶段的路径候选（给输入框的自动补全用）：按「目录部分 + 名字前缀」在工作区里找。
        /// 只写一个名字（<c>DESIGN</c>）时也往下找（只扫到 <see cref="CandidateDepth"/> 层）——
        /// 用户常常不写目录，只记得文件名；只列当前一层会让「敲第一个字符就无候选」。
        /// 目录部分写成存在的目录时，只在该目录下找。绝对路径 / .. 这类明确指向工作区外的写法不给候选
        /// （那要走 <see cref="Resolve"/> 的精确 + 审批）。
        /// </summary>
        /// <param name="workspace">会话工作区（相对路径基准，也是扫描边界）。</param>
        /// <param name="input">正在输入的路径片段（可含目录部分，如 <c>docs\pl</c>）。</param>
        /// <param name="max">最多返回几条。</param>
        public static IReadOnlyList<TargetPathCandidate> Candidates(string workspace, string input, int max = 8)
        {
            var result = new List<TargetPathCandidate>();
            string root = NormalizeRoot(workspace);
            if (root == null || !Directory.Exists(root)) return result;

            string raw = Clean(input);
            int cut = raw.LastIndexOf('\\');
            string dirPart = cut < 0 ? "" : raw[..cut];
            string prefix = cut < 0 ? raw : raw[(cut + 1)..];
            // 有盘符 / 有点点 = 用户在往工作区外写：不给候选，别把选择器变成越界入口
            if (raw.Contains(':') || OutsideIntent(root, dirPart.Length == 0 ? "." : dirPart)) return result;

            string dir;
            try { dir = dirPart.Length == 0 ? root : Path.GetFullPath(Path.Combine(root, dirPart)); }
            catch { return result; }
            if (!Inside(root, dir) || !Directory.Exists(dir)) return result;

            // 按层向外找（BFS）：先当前层，再往下最多 CandidateDepth 层。
            // 用户常常不写目录、只记得文件名（/tcf DESIGN → docs\DESIGN-TCF.md），
            // 只看当前一层就会出现「敲第一个字符起就一条候选都没有」。
            // BFS 而不是 DFS：扫描预算先花在浅层，不会被某个大目录（src 等）吃光。
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var level = new List<string> { dir };
            int visited = 0;
            for (int depth = 0; depth <= CandidateDepth && level.Count > 0 && visited < CandidateScanLimit; depth++)
            {
                var next = new List<string>();
                foreach (string current in level)
                {
                    List<string> subs;
                    List<string> files;
                    try
                    {
                        subs = Directory.EnumerateDirectories(current).ToList();
                        files = Directory.EnumerateFiles(current).ToList();
                    }
                    catch (Exception)
                    {
                        continue;   // 无权限 / 枚举中途被删：有多少给多少，别让补全抛到界面上
                    }
                    visited += subs.Count + files.Count;

                    foreach (string sub in subs)
                    {
                        string name = Path.GetFileName(sub);
                        if (Skipped.Any(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase))) continue;
                        if (Matches(name, prefix))
                        {
                            string rel = Path.GetRelativePath(root, sub);
                            if (seen.Add(rel)) result.Add(new TargetPathCandidate(rel, true));
                        }
                        // 不管目录名是否命中都要往下找：不写目录时（/tcf DESIGN）要找的正是别的目录里的文件。
                        // 只写了「docs\」（前缀为空）时只看这一层，别再往下铺满
                        if (depth < CandidateDepth && prefix.Length > 0) next.Add(sub);
                    }
                    foreach (string file in files)
                    {
                        if (!Matches(Path.GetFileName(file), prefix)) continue;
                        string rel = Path.GetRelativePath(root, file);
                        if (seen.Add(rel)) result.Add(new TargetPathCandidate(rel, false));
                    }
                }
                level = next;
            }

            // 浅层在前（先定范围再挑文件），文件夹在浅层内排前面，再按名字长度/字典序
            result.Sort((a, b) =>
            {
                int byDepth = Depth(a.Relative).CompareTo(Depth(b.Relative));
                if (byDepth != 0) return byDepth;
                int byKind = b.IsFolder.CompareTo(a.IsFolder);
                if (byKind != 0) return byKind;
                int byLength = a.Relative.Length.CompareTo(b.Relative.Length);
                return byLength != 0 ? byLength : string.Compare(a.Relative, b.Relative, StringComparison.OrdinalIgnoreCase);
            });
            return result.Count <= max ? result : result.Take(max).ToList();
        }

        /// <summary>没写目录时往下找几层：够覆盖 docs/ 这类常见布局，又不会为每个字符组合扫全树。</summary>
        private const int CandidateDepth = 2;

        /// <summary>枚举到这么多个文件就停手（大仓库里每敲一个字都要算一次）。</summary>
        private const int CandidateScanLimit = 4000;

        /// <summary>名字前缀命中（不区分大小写）；前缀为空表示列全部。</summary>
        private static bool Matches(string name, string prefix)
            => prefix.Length == 0 || name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 「可能想开的文件」推荐（<c>/tcf</c> 刚敲完空格时用）：不扫全树，只看工作区根与
        /// <c>docs</c>（再下一层）里的文档/预览类文件，按「根在前、短名在前」排。
        /// 目录树太大时全列没有意义——用户这时还没想好开哪个，给几个常见的就够。
        /// </summary>
        public static IReadOnlyList<TargetPathCandidate> Recommended(string workspace, int max = 12)
        {
            var result = new List<TargetPathCandidate>();
            string root = NormalizeRoot(workspace);
            if (root == null || !Directory.Exists(root)) return result;

            static bool Worth(string path, int depth) => depth == 0
                || Path.GetExtension(path).ToLowerInvariant() is ".md" or ".txt" or ".svg" or ".html" or ".json";

            void Collect(string dir, int depth)
            {
                try
                {
                    foreach (string file in Directory.EnumerateFiles(dir))
                    {
                        if (!Worth(file, depth)) continue;
                        result.Add(new TargetPathCandidate(Path.GetRelativePath(root, file), false));
                    }
                    if (depth >= 1) return;
                    foreach (string sub in Directory.EnumerateDirectories(dir))
                    {
                        if (Skipped.Any(s => string.Equals(s, Path.GetFileName(sub), StringComparison.OrdinalIgnoreCase)))
                            continue;
                        Collect(sub, depth + 1);
                    }
                }
                catch (Exception)
                {
                    // 无权限 / 中途被删：有多少给多少
                }
            }

            Collect(root, 0);

            result.Sort((a, b) =>
            {
                int byDepth = Depth(a.Relative).CompareTo(Depth(b.Relative));
                if (byDepth != 0) return byDepth;
                int byLength = a.Relative.Length.CompareTo(b.Relative.Length);
                return byLength != 0 ? byLength : string.Compare(a.Relative, b.Relative, StringComparison.OrdinalIgnoreCase);
            });
            return result.Count <= max ? result : result.Take(max).ToList();
        }

        private static int Depth(string relative) => relative.Count(c => c == '\\');

        /// <summary>工作区外的路径是否落在工作区内（含工作区根本身）。</summary>
        public static bool Inside(string workspace, string path)
        {
            string root = NormalizeRoot(workspace);
            if (root == null) return false;
            string full;
            try { full = Path.GetFullPath(path ?? ""); }
            catch { return false; }
            return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeRoot(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return null;
            try
            {
                string root = Path.GetFullPath(workspace).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return root.Length == 0 ? null : root;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>去掉引号、统一分隔符、剥掉 ./ 与工作区根的 /（不是盘符根）。</summary>
        private static string Clean(string input)
        {
            string value = (input ?? "").Trim().Trim('"', '\'').Trim();
            value = value.Replace('/', '\\');
            while (value.StartsWith(".\\", StringComparison.Ordinal)) value = value[2..];
            while (value.StartsWith('\\')) value = value[1..];
            return value.Trim();
        }

        private static IEnumerable<string> Direct(string root, string raw)
        {
            if (Path.IsPathRooted(raw))
            {
                string full = null;
                try { full = Path.GetFullPath(raw); } catch { }
                if (full != null) yield return full;
                yield break;
            }
            string combined = null;
            try { combined = Path.GetFullPath(Path.Combine(root, raw)); } catch { }
            if (combined != null) yield return combined;
        }

        /// <summary>输入本身是否指向工作区外（绝对路径、.. 等）；解析不了按工作区内处理。</summary>
        private static bool OutsideIntent(string root, string raw)
        {
            try
            {
                string full = Path.GetFullPath(Path.IsPathRooted(raw) ? raw : Path.Combine(root, raw));
                return !Inside(root, full);
            }
            catch
            {
                return false;
            }
        }

        private static string LastSegment(string raw)
        {
            int cut = raw.LastIndexOf('\\');
            return cut < 0 ? raw : raw[(cut + 1)..];
        }

        private static int NameDistance(Entry entry, string segment)
            => Distance(Path.GetFileName(entry.Relative).ToLowerInvariant(), segment.ToLowerInvariant());

        /// <summary>-1 = 不相关；越小越像。</summary>
        private static int Score(Entry entry, string raw, string segment)
        {
            if (string.Equals(entry.Relative, raw, StringComparison.OrdinalIgnoreCase)) return 0;
            if (entry.Relative.EndsWith("\\" + raw, StringComparison.OrdinalIgnoreCase)) return 1;
            string name = Path.GetFileName(entry.Relative);
            if (string.Equals(name, segment, StringComparison.OrdinalIgnoreCase)) return 2;
            if (name.StartsWith(segment, StringComparison.OrdinalIgnoreCase)) return 4;
            if (name.Contains(segment, StringComparison.OrdinalIgnoreCase)) return 5;
            // 打字错误（plan.mdx / pln.md）：只对足够长的名字做编辑距离，短名误配太多
            if (segment.Length < 4) return -1;
            int distance = Distance(name.ToLowerInvariant(), segment.ToLowerInvariant());
            return distance <= Math.Max(2, segment.Length / 4) ? 10 + distance : -1;
        }

        private static string Display(Entry entry) => entry.IsFolder ? entry.Relative + "\\" : entry.Relative;

        private readonly record struct Entry(string FullPath, string Relative, bool IsFolder);

        private static List<Entry> Scan(string root)
        {
            var found = new List<Entry>();
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0 && found.Count < ScanLimit)
            {
                string dir = pending.Pop();
                try
                {
                    foreach (string sub in Directory.EnumerateDirectories(dir))
                    {
                        string name = Path.GetFileName(sub);
                        if (Skipped.Any(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase))) continue;
                        found.Add(new Entry(sub, Path.GetRelativePath(root, sub), true));
                        if (found.Count >= ScanLimit) break;
                        pending.Push(sub);
                    }
                    foreach (string file in Directory.EnumerateFiles(dir))
                    {
                        found.Add(new Entry(file, Path.GetRelativePath(root, file), false));
                        if (found.Count >= ScanLimit) break;
                    }
                }
                catch (Exception)
                {
                    // 无权限 / 已被删掉的目录：跳过，别让一次扫描整体失败
                }
            }
            return found;
        }

        private static int Distance(string a, string b)
        {
            if (a == b) return 0;
            if (a.Length == 0) return b.Length;
            if (b.Length == 0) return a.Length;
            var previous = new int[b.Length + 1];
            var current = new int[b.Length + 1];
            for (int j = 0; j <= b.Length; j++) previous[j] = j;
            for (int i = 1; i <= a.Length; i++)
            {
                current[0] = i;
                for (int j = 1; j <= b.Length; j++)
                {
                    int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                    current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
                }
                (previous, current) = (current, previous);
            }
            return previous[b.Length];
        }
    }
}
