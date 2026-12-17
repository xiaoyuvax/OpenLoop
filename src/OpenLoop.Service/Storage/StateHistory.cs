using System.Diagnostics;
using System.Text;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;

namespace OpenLoop.Service.Storage
{
    /// <summary>
    /// 状态存档（docs/DESIGN-STATE-HISTORY.md P1）：%APPDATA%\OpenLoop 的状态文件进一份独立本地 git 历史。
    /// gitdir 在 %LOCALAPPDATA%\OpenLoop\state-git\global.git，worktree 就是 %APPDATA%\OpenLoop：
    /// 与源码仓库不同 gitdir、不同对象库，源码仓库的 git status 不受影响。
    /// 只收白名单（settings / loops / skills / AGENTS.md / chats 索引与血缘 / 换版请求）；
    /// 密钥、日志、trace、会话正文、临时文件一律不进。git 缺失或失败只记日志，不影响业务写入。
    /// </summary>
    public static class StateHistory
    {
        /// <summary>测试可重定向的 worktree（默认 %APPDATA%\OpenLoop）。</summary>
        public static string RootOverride { get; set; }

        /// <summary>测试可重定向的 gitdir 根（默认 %LOCALAPPDATA%\OpenLoop\state-git）。</summary>
        public static string GitDirRootOverride { get; set; }

        private static string Root => RootOverride ?? AppPaths.DataRoot;
        private static string GitDirRoot => GitDirRootOverride ?? AppPaths.StateGitDir;

        /// <summary>当前生效的全局 worktree（测试可经 RootOverride 重定向）。</summary>
        public static string WorktreeRoot => Root;

        private static readonly string[] Whitelist =
        [
            "settings.json",
            "loops.json",
            "skills.json",
            "AGENTS.md",
            "chats/index.json",
            "chats/lineage.json",
            "runtime/update-*.json"
        ];

        private static readonly object Gate = new();

        /// <summary>
        /// 立刻提交一次全局快照（壳启动后、优雅退出前各一次）。返回是否产生了新提交。
        /// shortcut: 白名单文件被删除时存档保留最后版本（不做删除提交），需要精确镜像历史时再补 git ls-files 差集。
        /// </summary>
        public static bool SnapshotNow(string reason)
        {
            lock (Gate)
            {
                try
                {
                    string root = Root;
                    if (!Directory.Exists(root)) return false;
                    var files = Existing(root);
                    if (files.Count == 0) return false;
                    if (!EnsureRepo(root)) return false;

                    if (!Git(root, out string addOutput, ["add", "-A", "-f", "--ignore-errors", "--", .. files]))
                    {
                        AppLog.Warn("状态存档 add 失败：" + Clip(addOutput));
                        return false;
                    }
                    // 没有变化时 commit 退出码 1（nothing to commit）：不算失败
                    if (!Git(root, out string commitOutput,
                            ["commit", "--no-verify", "-m", $"state: {reason} {DateTime.Now:yyyy-MM-dd HH:mm:ss}"]))
                    {
                        if (!commitOutput.Contains("nothing to commit", StringComparison.OrdinalIgnoreCase))
                            AppLog.Warn("状态存档提交失败：" + Clip(commitOutput));
                        return false;
                    }
                    return true;
                }
                catch (Exception ex)
                {
                    AppLog.Warn("状态存档失败：" + ex.Message);
                    return false;
                }
            }
        }

        private static List<string> Existing(string root)
        {
            var files = new List<string>();
            foreach (string entry in Whitelist)
            {
                if (!entry.Contains('*'))
                {
                    if (File.Exists(Path.Combine(root, entry))) files.Add(entry);
                    continue;
                }
                string dir = Path.GetDirectoryName(entry) ?? "";
                string full = Path.Combine(root, dir);
                if (!Directory.Exists(full)) continue;
                foreach (string file in Directory.GetFiles(full, Path.GetFileName(entry)))
                    files.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
            }
            return files;
        }

        private static bool EnsureRepo(string root)
        {
            string pointer = Path.Combine(root, ".git");
            if (Directory.Exists(pointer))
            {
                AppLog.Warn("状态存档：worktree 里已有 .git 目录，跳过（不是独立存档仓库）");
                return false;
            }
            if (File.Exists(pointer)) return true;

            string gitdir = Path.Combine(GitDirRoot, "global.git");
            Directory.CreateDirectory(GitDirRoot);
            if (!Git(root, out string output, ["init", "--separate-git-dir=" + gitdir, root]))
            {
                AppLog.Warn("状态存档初始化失败：" + Clip(output));
                return false;
            }
            Git(root, out _, ["config", "core.autocrlf", "false"]);
            Git(root, out _, ["config", "user.name", "OpenLoop"]);
            Git(root, out _, ["config", "user.email", "openloop@local"]);
            Git(root, out _, ["config", "commit.gpgsign", "false"]);
            Directory.CreateDirectory(Path.Combine(gitdir, "info"));
            File.WriteAllText(Path.Combine(gitdir, "info", "exclude"), "*\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(root, ".gitattributes"), "* -text\n", new UTF8Encoding(false));
            return true;
        }

        private static bool Git(string root, out string output, params string[] args)
        {
            bool ok = Run(root, out string stdout, out string stderr, args);
            output = stdout + stderr;
            return ok;
        }

        /// <summary>
        /// 只读恢复查询（docs/DESIGN-SETTINGS.md §4.3）：从状态存档里取 <paramref name="relativePath"/>
        /// 最近一个能通过 <paramref name="validator"/> 的已提交版本，最多回溯最近 20 个提交。
        /// 不写工作树、不 checkout；git 缺失/失败/仓库不存在都返回 false。
        /// </summary>
        public static bool TryReadLatestValid(string worktreeRoot, string relativePath,
            Func<string, bool> validator, out string content, out string revision)
        {
            content = null;
            revision = null;
            if (string.IsNullOrWhiteSpace(worktreeRoot) || string.IsNullOrWhiteSpace(relativePath)) return false;
            string pointer = Path.Combine(worktreeRoot, ".git");
            if (!File.Exists(pointer) && !Directory.Exists(pointer)) return false;
            relativePath = relativePath.Replace('\\', '/');

            lock (Gate)
            {
                try
                {
                    if (!Git(worktreeRoot, out string log, ["log", "--format=%H", "-n", "20", "--", relativePath]))
                        return false;
                    foreach (string line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        if (!Run(worktreeRoot, out string text, out _, ["show", $"{line}:{relativePath}"])) continue;
                        if (validator != null && !validator(text)) continue;
                        content = text;
                        revision = line;
                        return true;
                    }
                    return false;
                }
                catch (Exception ex)
                {
                    AppLog.Warn("状态存档读取失败：" + ex.Message);
                    return false;
                }
            }
        }

        private static bool Run(string root, out string stdout, out string stderr, params string[] args)
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (string arg in args) psi.ArgumentList.Add(arg);
            foreach (string name in new[]
                     {
                         "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_CONFIG",
                         "GIT_CONFIG_GLOBAL", "GIT_CONFIG_SYSTEM"
                     })
                psi.Environment.Remove(name);
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";

            using var process = Process.Start(psi);
            if (process == null)
            {
                stdout = "";
                stderr = "git 启动失败";
                return false;
            }
            stdout = process.StandardOutput.ReadToEnd();
            stderr = process.StandardError.ReadToEnd();
            process.WaitForExit(20000);
            return process.ExitCode == 0;
        }

        private static string Clip(string text)
            => string.IsNullOrWhiteSpace(text) ? "(无输出)" : text.Trim().Length <= 300 ? text.Trim() : text.Trim()[..300] + "…";
    }
}
