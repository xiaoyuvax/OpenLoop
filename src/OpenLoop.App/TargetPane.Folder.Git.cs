using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Text;

namespace OpenLoop.App
{
    /// <summary>TCF 文件夹树节点的 git 状态。</summary>
    internal enum FolderGitState
    {
        None,
        Tracked,
        Ignored,
        Untracked,
        Modified,
        Added,
        Deleted,
        Renamed,
        Conflict
    }

    /// <summary>
    /// 目标文件夹的 git 状态快照：启动两次 git（ls-files + status），结果按路径索引供树节点 O(1) 查询。
    /// 不是 git 仓库、git 不在 PATH、目录不存在时一律返回 None，树退化为普通文件夹/文件图标。
    /// </summary>
    internal sealed class FolderGitStatus
    {
        private readonly Dictionary<string, FolderGitState> _states = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _trackedDirs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dirtyDirs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ignoredDirs = new(StringComparer.OrdinalIgnoreCase);
        private string _repoRoot = "";

        public static FolderGitStatus Empty { get; } = new();

        /// <summary>git 状态加载节流：watcher 每 400ms 就可能触发一次树重建，每次都跑 4 个 git 进程太贵；
        /// 同一根目录在窗口期内复用上一次快照（用户手动刷新走 force=true）。</summary>
        private static readonly TimeSpan GitThrottleMs = TimeSpan.FromSeconds(3);
        private static readonly object GitLock = new();
        private static string _cacheRoot = "";
        private static DateTime _cacheAtUtc = DateTime.MinValue;
        private static FolderGitStatus _cache;

        public static FolderGitStatus Load(string root, bool force = false)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return new FolderGitStatus();
            lock (GitLock)
            {
                if (!force && string.Equals(_cacheRoot, root, StringComparison.OrdinalIgnoreCase)
                    && DateTime.UtcNow - _cacheAtUtc < GitThrottleMs
                    && _cache != null)
                    return _cache;
            }
            var result = Build(root);
            lock (GitLock)
            {
                _cacheRoot = root;
                _cacheAtUtc = DateTime.UtcNow;
                _cache = result;
            }
            return result;
        }

        private static FolderGitStatus Build(string root)
        {
            var result = new FolderGitStatus();
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return result;
            if (!string.Equals(Git(root, ["rev-parse", "--is-inside-work-tree"]).Trim(),
                    "true", StringComparison.OrdinalIgnoreCase))
                return result;
            result._repoRoot = Git(root, ["rev-parse", "--show-toplevel"]).Trim();
            if (result._repoRoot.Length == 0) return result;
            result.LoadCore(root);
            return result;
        }

        public FolderGitState State(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return FolderGitState.None;
            string key = Key(fullPath);
            if (_states.TryGetValue(key, out var state)) return state;
            if (!Directory.Exists(fullPath)) return FolderGitState.None;
            if (_repoRoot.Length == 0) return FolderGitState.None;
            if (string.Equals(key, Key(_repoRoot), StringComparison.OrdinalIgnoreCase))
                return FolderGitState.Tracked;

            // git 会把整个被忽略目录折成一条 `!! dir/`，不列子项：向上找祖先的状态。
            string rel = fullPath.Replace('\\', '/').TrimEnd('/');
            string root = _repoRoot.Replace('\\', '/').TrimEnd('/');
            if (rel.StartsWith(root, StringComparison.OrdinalIgnoreCase) && rel.Length > root.Length)
                rel = rel[(root.Length + 1)..];
            for (int i = rel.LastIndexOf('/'); i > 0; i = rel.LastIndexOf('/', i - 1))
            {
                string ancestor = Key(Full(rel[..i]));
                if (_states.TryGetValue(ancestor, out var parent) && parent == FolderGitState.Ignored)
                    return FolderGitState.Ignored;
                if (_dirtyDirs.Contains(ancestor)) return FolderGitState.Modified;
                if (_trackedDirs.Contains(ancestor)) return FolderGitState.Tracked;
                if (_ignoredDirs.Contains(ancestor)) return FolderGitState.Ignored;
            }
            return FolderGitState.Untracked;
        }

        private void LoadCore(string root)
        {
            foreach (string path in SplitZ(Git(root, ["ls-files", "-z", "--cached"])))
            {
                _states[Key(Full(path))] = FolderGitState.Tracked;
                AddAncestors(path, _trackedDirs);
            }

            bool skipNext = false;
            foreach (string entry in SplitZ(Git(root,
                         ["status", "--porcelain=v1", "-z", "--ignored=matching", "--untracked-files=all"])))
            {
                if (skipNext) { skipNext = false; continue; }
                if (entry.Length < 3) continue;
                string xy = entry[..2];
                char x = xy[0], y = xy[1];
                string path = entry[2..].TrimStart(' ');
                if (path.Length == 0) continue;
                bool dir = path.EndsWith('/');
                string normalized = path.TrimEnd('/');
                string key = Key(Full(normalized));

                var state = Classify(xy);
                _states[key] = state;
                if (state == FolderGitState.Ignored) AddAncestors(normalized, _ignoredDirs);
                else if (state != FolderGitState.Tracked) AddAncestors(normalized, _dirtyDirs);
                _trackedDirs.Remove(key);
                if (dir && state == FolderGitState.Untracked) _trackedDirs.Remove(key);
                // R/C 的 porcelain 记录后面紧跟一条旧路径，跳过它，否则会被当成孤立文件。
                skipNext = x == 'R' || x == 'C' || y == 'R' || y == 'C';
            }

            // 状态明确写出的目录优先于祖先推导；被忽略目录下的已跟踪文件不算脏。
            foreach (string dir in _ignoredDirs)
                _dirtyDirs.Remove(dir);
        }

        private static FolderGitState Classify(string xy)
        {
            char x = xy[0], y = xy[1];
            if (x == '!' || y == '!') return FolderGitState.Ignored;
            if (x == '?' && y == '?') return FolderGitState.Untracked;
            if (x == 'U' || y == 'U' || x == 'A' && y == 'A' || x == 'D' && y == 'D') return FolderGitState.Conflict;
            if (x == 'A' || y == 'A') return FolderGitState.Added;
            if (x == 'R' || y == 'R') return FolderGitState.Renamed;
            if (x == 'D' || y == 'D') return FolderGitState.Deleted;
            if (x != ' ' || y != ' ') return FolderGitState.Modified;
            return FolderGitState.Tracked;
        }

        private void AddAncestors(string path, HashSet<string> set)
        {
            for (int i = path.IndexOf('/'); i > 0; i = path.IndexOf('/', i + 1))
                set.Add(Key(Full(path[..i])));
        }

        private string Full(string repoRelative)
            => Path.GetFullPath(Path.Combine(_repoRoot, repoRelative));

        private static IEnumerable<string> SplitZ(string output)
        {
            if (string.IsNullOrEmpty(output)) yield break;
            foreach (string item in output.Split('\0'))
            {
                string path = item.TrimEnd('\r', '\n').Replace('\\', '/');
                if (path.Length > 0) yield return path;
            }
        }

        private static string Key(string path)
            => Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');

        private static string Git(string root, string[] args)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in args) info.ArgumentList.Add(arg);
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            info.Environment["GCM_INTERACTIVE"] = "never";
            try
            {
                using var process = Process.Start(info);
                if (process == null) return "";
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(3000))
                {
                    try { process.Kill(true); } catch { }
                    return "";
                }
                process.WaitForExit();
                stderr.GetAwaiter().GetResult();
                return process.ExitCode == 0 ? stdout.GetAwaiter().GetResult() : "";
            }
            catch
            {
                return "";
            }
        }
    }

    /// <summary>文件夹树 ImageList 的下标：0 普通文件夹 / 1 普通文件 / 2.. 各种状态。</summary>
    internal static class GitImage
    {
        public const int PlainFolder = 0;
        public const int PlainFile = 1;
        public const int FolderTracked = 2;
        public const int FolderUntracked = 3;
        public const int FolderIgnored = 4;
        public const int FolderDirty = 5;
        public const int FileTracked = 6;
        public const int FileUntracked = 7;
        public const int FileIgnored = 8;
        public const int FileModified = 9;
        public const int FileAdded = 10;
        public const int FileDeleted = 11;
        public const int FileRenamed = 12;
        public const int FileConflict = 13;

        public static int Index(FolderGitState state, bool folder) => folder
            ? state switch
            {
                FolderGitState.Tracked => FolderTracked,
                FolderGitState.Untracked => FolderUntracked,
                FolderGitState.Ignored => FolderIgnored,
                FolderGitState.Modified or FolderGitState.Added or FolderGitState.Deleted
                    or FolderGitState.Renamed or FolderGitState.Conflict => FolderDirty,
                _ => PlainFolder
            }
            : state switch
            {
                FolderGitState.Tracked => FileTracked,
                FolderGitState.Untracked => FileUntracked,
                FolderGitState.Ignored => FileIgnored,
                FolderGitState.Modified => FileModified,
                FolderGitState.Added => FileAdded,
                FolderGitState.Deleted => FileDeleted,
                FolderGitState.Renamed => FileRenamed,
                FolderGitState.Conflict => FileConflict,
                _ => PlainFile
            };

        /// <summary>按当前主题与 DPI 生成图标：文件夹/文件底色 + 右下角状态角标，不依赖外部资源。</summary>
        public static ImageList Create(int size)
        {
            var list = new ImageList { ImageSize = new Size(size, size), ColorDepth = ColorDepth.Depth32Bit };
            list.Images.Add(Draw(size, true, UiStyle.Muted, "", UiStyle.Muted));       // 0 文件夹
            list.Images.Add(Draw(size, false, UiStyle.Muted, "", UiStyle.Muted));     // 1 文件
            list.Images.Add(Draw(size, true, UiStyle.Wait, "✓", UiStyle.Success));      // 2 已跟踪文件夹
            list.Images.Add(Draw(size, true, UiStyle.Wait, "?", UiStyle.Wait));        // 3 未跟踪文件夹
            list.Images.Add(Draw(size, true, UiStyle.Muted, "×", UiStyle.Muted));      // 4 忽略文件夹
            list.Images.Add(Draw(size, true, UiStyle.Wait, "*", UiStyle.Error));       // 5 有改动文件夹
            list.Images.Add(Draw(size, false, UiStyle.Text, "✓", UiStyle.Success));    // 6 已跟踪文件
            list.Images.Add(Draw(size, false, UiStyle.Text, "?", UiStyle.Wait));       // 7 未跟踪文件
            list.Images.Add(Draw(size, false, UiStyle.Muted, "×", UiStyle.Muted));     // 8 忽略文件
            list.Images.Add(Draw(size, false, UiStyle.Text, "M", UiStyle.Wait));       // 9 已修改
            list.Images.Add(Draw(size, false, UiStyle.Text, "+", UiStyle.Success));    // 10 新增
            list.Images.Add(Draw(size, false, UiStyle.Text, "×", UiStyle.Error));      // 11 已删除
            list.Images.Add(Draw(size, false, UiStyle.Text, "→", UiStyle.Accent));     // 12 重命名
            list.Images.Add(Draw(size, false, UiStyle.Text, "!", UiStyle.Error));      // 13 冲突
            return list;
        }

        private static Bitmap Draw(int size, bool folder, Color baseColor, string badge, Color badgeColor)
        {
            var bmp = new Bitmap(size, size);
            using var g = Graphics.FromImage(bmp);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var brush = new SolidBrush(baseColor);
            int pad = Math.Max(1, size / 8);
            if (folder)
            {
                g.FillRectangle(brush, new Rectangle(pad, size / 3, size - pad * 2, size - size / 3 - pad));
                g.FillRectangle(brush, new Rectangle(pad, size / 4, size / 2, size / 3));
            }
            else
            {
                g.FillRectangle(brush, new Rectangle(pad, pad, size - pad * 2, size - pad * 2));
                using var cut = new SolidBrush(Color.FromArgb(90, UiStyle.Surface));
                g.FillRectangle(cut, new Rectangle(pad, pad, size / 2, size / 2));
            }
            if (badge.Length == 0) return bmp;

            int d = size / 2;
            using var bg = new SolidBrush(UiStyle.Surface);
            g.FillEllipse(bg, new Rectangle(size - d - 1, size - d - 1, d, d));
            using var border = new Pen(badgeColor, Math.Max(1f, size / 16f));
            g.DrawEllipse(border, new Rectangle(size - d - 1, size - d - 1, d, d));
            using var font = new Font("Microsoft YaHei UI", Math.Max(6f, size * 0.42f), FontStyle.Bold, GraphicsUnit.Pixel);
            using var fg = new SolidBrush(badgeColor);
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(badge, font, fg, new Rectangle(size - d - 1, size - d - 1, d, d), sf);
            return bmp;
        }
    }
}
