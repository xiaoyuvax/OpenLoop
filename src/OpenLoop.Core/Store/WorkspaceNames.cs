using System;

namespace OpenLoop.Core.Store
{
    /// <summary>
    /// 工作区的可读名：默认取文件夹名；重名时逐级上溯父目录直到唯一（old/veniceman）。
    /// <c>host</c> 与 /report 的类型前缀是保留名，真实工作区叫这些名字时也上溯，
    /// 这样 /report 的第一个词不会在「工作区名」和「类型」之间摇摆。
    /// </summary>
    public static class WorkspaceNames
    {
        public const string Host = "host";

        private static readonly string[] Reserved =
            [Host, "harness", "prompt", "skill", "rule", "limit", "guard", "code", "source"];

        /// <summary>某个工作区在给定集合里的可读名；集合里没有它时按单个工作区取名。</summary>
        public static string NameOf(string path, IEnumerable<string> workspaces)
        {
            string full = Normalize(path);
            if (full.Length == 0) return "";
            var all = (workspaces ?? []).Select(Normalize).Where(p => p.Length > 0).ToList();
            if (!all.Contains(full, StringComparer.OrdinalIgnoreCase)) all.Add(full);
            return Map(all).TryGetValue(full, out string name) ? name : Leaf(full);
        }

        /// <summary>给一组工作区算唯一名；键是规范化后的完整路径。</summary>
        public static IReadOnlyDictionary<string, string> Map(IEnumerable<string> workspaces)
        {
            var paths = (workspaces ?? [])
                .Select(Normalize)
                .Where(p => p.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var depth = paths.ToDictionary(
                p => p, p => IsReserved(Leaf(p)) ? 1 : 0, StringComparer.OrdinalIgnoreCase);

            for (int guard = 0; guard < 64; guard++)
            {
                var names = paths.ToDictionary(
                    p => p, p => NameAt(p, depth[p]), StringComparer.OrdinalIgnoreCase);
                var duplicates = names
                    .GroupBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Count() > 1)
                    .ToList();
                if (duplicates.Count == 0) return names;

                bool changed = false;
                foreach (var group in duplicates)
                {
                    foreach (var pair in group)
                    {
                        if (depth[pair.Key] < Segments(pair.Key).Length - 1)
                        {
                            depth[pair.Key]++;
                            changed = true;
                        }
                    }
                }
                if (!changed) return names;
            }

            return paths.ToDictionary(
                p => p, p => NameAt(p, depth[p]), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>把 /report 的第一个词解析成工作区路径；<c>host</c> 指 OpenLoop 自身的工作区。</summary>
        public static string Resolve(string name, IEnumerable<string> workspaces, string hostRoot)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            string token = name.Trim().Replace('\\', '/');
            if (string.Equals(token, Host, StringComparison.OrdinalIgnoreCase))
                return string.IsNullOrWhiteSpace(hostRoot) ? null : Normalize(hostRoot);
            foreach (var pair in Map(workspaces))
                if (string.Equals(pair.Value, token, StringComparison.OrdinalIgnoreCase))
                    return pair.Key;
            return null;
        }

        private static string Normalize(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                return Path.GetFullPath(path.Trim())
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return "";
            }
        }

        private static string Leaf(string path)
        {
            string name = Path.GetFileName(path);
            return name.Length == 0 ? path : name;
        }

        private static string[] Segments(string path)
            => path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);

        private static string NameAt(string path, int depth)
        {
            var segments = Segments(path);
            if (segments.Length == 0) return path;
            int take = Math.Min(Math.Max(depth, 0) + 1, segments.Length);
            return string.Join('/', segments.Skip(segments.Length - take));
        }

        private static bool IsReserved(string name)
            => Reserved.Contains(name, StringComparer.OrdinalIgnoreCase);
    }
}
