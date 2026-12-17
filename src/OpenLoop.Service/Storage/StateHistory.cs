using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;

namespace OpenLoop.Service.Storage
{
    public enum StateScope
    {
        Global,
        Workspace
    }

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

        private static readonly string[] WorkspaceWhitelist =
        [
            "settings.json",
            "permissions.json",
            "ledger.jsonl",
            "loop/findings.jsonl",
            "loop/triage.jsonl",
            "loop/harness.json",
            "defs/",
            "prompts/",
            "skills/",
            "loop/dispatch/",
            "eval/cases/",
            "eval/candidates/",
            "eval/reports/"
        ];

        private static readonly object Gate = new();
        private static readonly object PendingGate = new();
        private static readonly TimeSpan DebounceQuiet = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan DebounceMax = TimeSpan.FromMinutes(5);

        private sealed class PendingSnapshot
        {
            public StateScope Scope;
            public string Workspace;
            public string Reason;
            public DateTime FirstAt;
            public DateTime DueAt;
            public Timer Timer;
        }

        private static readonly Dictionary<string, PendingSnapshot> Pending = new(StringComparer.OrdinalIgnoreCase);

        public static void Install()
        {
            OpenLoop.Core.Store.StateWriteNotify.Handler = (workspace, reason) =>
                Notify(StateScope.Workspace, workspace, reason);
        }

        /// <summary>
        /// 立刻提交一次全局快照（壳启动后、优雅退出前各一次）。返回是否产生了新提交。
        /// shortcut: 白名单文件被删除时存档保留最后版本（不做删除提交），需要精确镜像历史时再补 git ls-files 差集。
        /// </summary>
        public static bool SnapshotNow(string reason)
            => Snapshot(StateScope.Global, null, reason);

        public static bool Snapshot(StateScope scope, string workspace, string reason)
        {
            lock (Gate)
            {
                string root = scope == StateScope.Workspace ? WorkspaceRoot(workspace) : Root;
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return false;
                var files = Existing(root, scope == StateScope.Workspace ? WorkspaceWhitelist : Whitelist);
                if (files.Count == 0) return false;

                bool locked = false;
                System.Threading.Mutex mutex = null;
                try
                {
                    string mutexName = "OpenLoop.state.git." + (scope == StateScope.Workspace ? HashName(root) : "global");
                    mutex = new System.Threading.Mutex(false, mutexName);
                    try
                    {
                        locked = mutex.WaitOne(TimeSpan.FromSeconds(5));
                    }
                    catch (AbandonedMutexException)
                    {
                        locked = true;
                    }
                    if (!locked)
                    {
                        AppLog.Warn($"状态存档：跨进程锁超时（{root}），放弃本次提交");
                        return false;
                    }
                    if (!EnsureRepo(root, scope, workspace)) return false;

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
                finally
                {
                    if (locked)
                    {
                        try { mutex?.ReleaseMutex(); } catch { }
                    }
                    try { mutex?.Dispose(); } catch { }
                }
            }
        }

        private static string HashName(string root)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(root.Replace('\\', '/').ToLowerInvariant()));
            return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
        }

        private static string WorkspaceRoot(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return null;
            try { return Path.Combine(Path.GetFullPath(workspace.Trim()), ".openloop"); }
            catch { return null; }
        }

        /// <summary>落盘后调用：入队 + 30 秒静默（最长 5 分钟强制一次），后台提交，不占请求/UI 线程。</summary>
        public static void Notify(StateScope scope, string workspace, string reason)
        {
            try
            {
                if (scope == StateScope.Workspace && string.IsNullOrWhiteSpace(workspace)) return;
                string key = scope == StateScope.Workspace ? "w:" + WorkspaceRoot(workspace) : "g";
                lock (PendingGate)
                {
                    var now = DateTime.UtcNow;
                    if (!Pending.TryGetValue(key, out var p))
                    {
                        p = new PendingSnapshot { Scope = scope, Workspace = workspace, FirstAt = now };
                        Pending[key] = p;
                        p.Timer = new Timer(_ => Fire(key), null, Timeout.Infinite, Timeout.Infinite);
                    }
                    p.Reason = reason;
                    p.DueAt = now + DebounceQuiet;
                    DateTime due = p.DueAt;
                    if (due > p.FirstAt + DebounceMax) due = p.FirstAt + DebounceMax;
                    int ms = (int)Math.Max(1, Math.Min(int.MaxValue, (due - now).TotalMilliseconds));
                    p.Timer.Change(ms, Timeout.Infinite);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("状态存档登记失败：" + ex.Message);
            }
        }

        private static void Fire(string key)
        {
            PendingSnapshot p;
            lock (PendingGate)
            {
                if (!Pending.TryGetValue(key, out p)) return;
                var now = DateTime.UtcNow;
                DateTime due = p.DueAt;
                if (due > p.FirstAt + DebounceMax) due = p.FirstAt + DebounceMax;
                if (now < due)
                {
                    int ms = (int)Math.Max(1, Math.Min(int.MaxValue, (due - now).TotalMilliseconds));
                    p.Timer.Change(ms, Timeout.Infinite);
                    return;
                }
                Pending.Remove(key);
                try { p.Timer.Dispose(); } catch { }
            }
            Snapshot(p.Scope, p.Workspace, p.Reason ?? "notify");
        }

        private static List<string> Existing(string root, string[] whitelist)
        {
            var files = new List<string>();
            foreach (string entry in whitelist)
            {
                if (entry.EndsWith('/'))
                {
                    string dir = Path.Combine(root, entry.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar));
                    if (!Directory.Exists(dir)) continue;
                    foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                        files.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
                    continue;
                }
                if (!entry.Contains('*'))
                {
                    if (File.Exists(Path.Combine(root, entry))) files.Add(entry);
                    continue;
                }
                string wildDir = Path.GetDirectoryName(entry) ?? "";
                string full = Path.Combine(root, wildDir);
                if (!Directory.Exists(full)) continue;
                foreach (string file in Directory.GetFiles(full, Path.GetFileName(entry)))
                    files.Add(Path.GetRelativePath(root, file).Replace('\\', '/'));
            }
            return files;
        }

        private static bool EnsureRepo(string root, StateScope scope, string workspace)
        {
            string pointer = Path.Combine(root, ".git");
            if (Directory.Exists(pointer))
            {
                AppLog.Warn("状态存档：worktree 里已有 .git 目录，跳过（不是独立存档仓库）");
                return false;
            }
            if (File.Exists(pointer)) return true;

            string gitdir;
            if (scope == StateScope.Workspace)
            {
                string id = ReadOrCreateStateId(workspace);
                if (string.IsNullOrEmpty(id)) return false;
                string workspaces = Path.Combine(GitDirRoot, "workspaces");
                Directory.CreateDirectory(workspaces);
                gitdir = Path.Combine(workspaces, id + ".git");
                RecordWorkspace(id, workspace);
            }
            else
            {
                gitdir = Path.Combine(GitDirRoot, "global.git");
                Directory.CreateDirectory(GitDirRoot);
            }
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

        private static string ReadOrCreateStateId(string workspace)
        {
            try
            {
                string root = WorkspaceRoot(workspace);
                if (root == null) return null;
                string path = Path.Combine(root, "state-id");
                if (File.Exists(path))
                {
                    string existing = File.ReadAllText(path).Trim();
                    if (Guid.TryParse(existing, out Guid parsed)) return parsed.ToString("N");
                }
                string id = Guid.NewGuid().ToString("N");
                Directory.CreateDirectory(root);
                string temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
                File.WriteAllText(temp, id, new UTF8Encoding(false));
                File.Move(temp, path, true);
                return id;
            }
            catch (Exception ex)
            {
                AppLog.Warn("状态存档 state-id 读写失败：" + ex.Message);
                return null;
            }
        }

        /// <summary>workspaces.json：guid → 工作区绝对路径，只用于排查孤儿库，不参与路由。</summary>
        private static void RecordWorkspace(string id, string workspace)
        {
            try
            {
                string path = Path.Combine(GitDirRoot, "workspaces.json");
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(path))
                {
                    try
                    {
                        var existing = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
                            File.ReadAllText(path, Encoding.UTF8));
                        if (existing != null)
                            foreach (var pair in existing) map[pair.Key] = pair.Value;
                    }
                    catch
                    {
                    }
                }
                map[id] = Path.GetFullPath(workspace.Trim());
                string temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
                File.WriteAllText(temp, System.Text.Json.JsonSerializer.Serialize(map), new UTF8Encoding(false));
                File.Move(temp, path, true);
            }
            catch (Exception ex)
            {
                AppLog.Warn("状态存档 workspaces.json 写入失败：" + ex.Message);
            }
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
