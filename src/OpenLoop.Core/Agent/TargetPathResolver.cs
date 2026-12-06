using System.IO;

namespace OpenLoop.Core.Agent
{
    /// <summary>一次路径解析的结果：命中项是文件还是文件夹、是否在工作区外。</summary>
    public sealed record TargetPathHit(string FullPath, bool IsFolder, bool OutsideWorkspace);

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
