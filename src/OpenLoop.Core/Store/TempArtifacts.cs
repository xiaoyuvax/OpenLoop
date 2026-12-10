namespace OpenLoop.Core.Store
{
    /// <summary>一个临时产物类目 = 工作区 .openloop\tmp 下的一个子目录。</summary>
    public sealed class TempArtifactCategory
    {
        public string Name { get; init; }
        public long Bytes { get; init; }
        public int Files { get; init; }
    }

    /// <summary>清理前的盘点；只读，不建目录、不改文件。</summary>
    public sealed class TempArtifactPlan
    {
        public string Root { get; init; }
        public IReadOnlyList<TempArtifactCategory> Categories { get; init; } = [];
        public long TotalBytes { get; init; }
        public int TotalFiles { get; init; }
    }

    /// <summary>清理结果：删了几个类目、实际回收多少字节，以及删不掉的原因。</summary>
    public sealed class TempArtifactResult
    {
        public int RemovedCategories { get; init; }
        public long FreedBytes { get; init; }
        public IReadOnlyList<string> Failed { get; init; } = [];
    }

    /// <summary>
    /// 工作区临时产物（&lt;工作区&gt;.openloop\tmp）的盘点与清理，按顶层子目录分类目。
    /// 只处理这一个目录里的内容：路径一律解析后确认仍在 tmp 下，跳过分区符号链接（junction），
    /// 免得把工作区外的东西当成临时产物删掉。
    /// </summary>
    public static class TempArtifacts
    {
        public static string RootPath(string workspace)
            => Path.Combine(workspace ?? "", ".openloop", "tmp");

        /// <summary>盘点各类目占用；只读，不建目录、不改文件。</summary>
        public static TempArtifactPlan Plan(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace))
                throw new ArgumentException("工作区不能为空", nameof(workspace));

            string root = RootPath(workspace);
            if (!Directory.Exists(root))
                return new TempArtifactPlan { Root = root };

            var rows = new List<TempArtifactCategory>();
            long total = 0;
            int files = 0;
            foreach (var dir in new DirectoryInfo(root).EnumerateDirectories())
            {
                // 符号链接（junction）后面可能是工作区外的目录，不算本工作区的临时产物
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var (bytes, count) = Measure(dir);
                rows.Add(new TempArtifactCategory { Name = dir.Name, Bytes = bytes, Files = count });
                total += bytes;
                files += count;
            }

            return new TempArtifactPlan
            {
                Root = root,
                Categories = rows.OrderByDescending(row => row.Bytes).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                TotalBytes = total,
                TotalFiles = files
            };
        }

        /// <summary>
        /// 真删选中的类目（整目录递归）。删不掉（文件被占用）的记进 Failed，其余照删。
        /// 回收字节按清理前后的盘点差算，比累加文件长度更贴近真实。
        /// </summary>
        public static TempArtifactResult Apply(string workspace, IEnumerable<string> categories)
        {
            var before = Plan(workspace);
            var wanted = new HashSet<string>(
                (categories ?? []).Where(name => !string.IsNullOrEmpty(name)), StringComparer.OrdinalIgnoreCase);
            if (wanted.Count == 0)
                return new TempArtifactResult();

            var failed = new List<string>();
            int removed = 0;
            foreach (var category in before.Categories)
            {
                if (!wanted.Contains(category.Name)) continue;
                string path = Path.GetFullPath(Path.Combine(before.Root, category.Name));
                if (!Under(before.Root, path))
                {
                    failed.Add(category.Name + "：不在临时目录内");
                    continue;
                }
                try
                {
                    Directory.Delete(path, recursive: true);
                    removed++;
                }
                catch (Exception ex)
                {
                    failed.Add(category.Name + "：" + ex.Message);
                }
            }

            var after = Plan(workspace);
            return new TempArtifactResult
            {
                RemovedCategories = removed,
                FreedBytes = Math.Max(0, before.TotalBytes - after.TotalBytes),
                Failed = failed
            };
        }

        private static (long Bytes, int Files) Measure(DirectoryInfo dir)
        {
            long bytes = 0;
            int files = 0;
            var pending = new Stack<DirectoryInfo>();
            pending.Push(dir);
            while (pending.Count > 0)
            {
                var current = pending.Pop();
                try
                {
                    foreach (var file in current.EnumerateFiles())
                    {
                        try { bytes += file.Length; files++; }
                        catch (IOException) { }
                        catch (UnauthorizedAccessException) { }
                    }
                    foreach (var sub in current.EnumerateDirectories())
                    {
                        if (sub.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                        pending.Push(sub);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return (bytes, files);
        }

        private static bool Under(string root, string path)
        {
            string full = Path.GetFullPath(root)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return path.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
    }
}
