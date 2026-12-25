using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenLoop.Service.Bus;

namespace OpenLoop.Service.Source
{
    public sealed class GitFile
    {
        public string Status { get; set; }
        public string Path { get; set; }
    }

    public sealed class GitRepoStatus
    {
        public string Id { get; set; }
        public string Path { get; set; }
        public string Branch { get; set; }
        public List<GitFile> Files { get; set; } = [];
        public string DiffStat { get; set; } = "";

        /// <summary>文件清单的哈希；提交时必须原样带回来，防止把别人同时改的东西一起提交。</summary>
        public string Token { get; set; }
        public string Error { get; set; }

        /// <summary>origin 地址；没有远端时为空。</summary>
        public string Remote { get; set; } = "";

        /// <summary>推不出去（没有 origin，或 origin 是官方仓库、非作者没有写权限）：按钮要灰掉并说明原因。</summary>
        public bool PushBlocked { get; set; }

        /// <summary>推不出去时的说明（为什么、怎么办）。</summary>
        public string PushNote { get; set; } = "";
    }

    public sealed class GitStatusResult
    {
        public string At { get; set; } = DateTimeOffset.Now.ToString("O");
        public List<GitRepoStatus> Repos { get; set; } = [];
        public string Hint { get; set; } = "";
    }

    public sealed class GitCommitRequest
    {
        public List<string> Repos { get; set; } = [];
        public string Message { get; set; }
        public bool Push { get; set; }

        /// <summary>仓库 id → 预览时拿到的 token。</summary>
        public Dictionary<string, string> Tokens { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Force { get; set; }
    }

    public sealed class GitRepoResult
    {
        public string Id { get; set; }
        public bool Ok { get; set; }
        public string Commit { get; set; }
        public bool Pushed { get; set; }

        /// <summary>逐个远端（origin + 镜像）的推送结果，界面按它展示各组件双推状态。</summary>
        public List<GitPushOutcome> Pushes { get; set; } = [];
        public string Error { get; set; }
    }

    public sealed class GitPushOutcome
    {
        public string Target { get; set; }
        public bool Mirror { get; set; }
        public bool Ok { get; set; }
        public string Error { get; set; }
    }

    public sealed class GitCommitResult
    {
        public List<GitRepoResult> Repos { get; set; } = [];
    }

    /// <summary>补推送请求：只推已提交但未推送成功的仓库，不提交新改动。</summary>
    public sealed class GitPushRequest
    {
        public List<string> Repos { get; set; } = [];
    }

    public sealed class GitUnpushedRepo
    {
        public string Id { get; set; }
        public int Ahead { get; set; }

        /// <summary>0 表示没数出来（rev-list 失败按已推送处理，原因进 Error）。</summary>
        public string Error { get; set; }

        /// <summary>推不出去（没有 origin 等）：补推送按钮要灰掉并说明原因。</summary>
        public bool PushBlocked { get; set; }

        public string PushNote { get; set; } = "";
    }

    public sealed class GitUnpushedResult
    {
        public List<GitUnpushedRepo> Repos { get; set; } = [];
    }

    /// <summary>
    /// 人工触发的提交/推送：只认白名单里的仓库，只提交预览里列出的文件（token 校验），
    /// 不 force、不 rebase、不自动 push。
    /// </summary>
    public static class GitService
    {
        /// <summary>白名单：OpenLoop 源码根 + 清单里的组件仓库；不在表里的一律不认。</summary>
        public static IReadOnlyList<(string Id, string Root)> Repos()
        {
            var all = new List<(string Id, string Root)> { ("openloop", SourceSync.SourceRoot) };
            all.AddRange(ComponentCatalog.Iterable().Select(s => (s.Id, SourceSync.ComponentRoot(s.Dir))));
            return all.Where(r => !string.IsNullOrWhiteSpace(r.Root)
                                  && Directory.Exists(Path.Combine(r.Root, ".git"))).ToList();
        }

        public static GitStatusResult Status()
        {
            var result = new GitStatusResult();
            foreach (var (id, root) in Repos())
            {
                var repo = ReadRepo(id, root);
                result.Repos.Add(repo);
            }
            result.Hint = result.Repos.Any(r => r.Files.Count > 0)
                ? "选定仓库与文件后提交；token 来自这份清单，清单变了会被拒绝"
                : "工作树干净";
            return result;
        }

        /// <summary>
        /// 有没有「本地已提交、远端还没收到」的仓库（推送失败后工作树干净，Status 看不到，只能比提交历史）。
        /// rev-list @{u}..HEAD 数的是「上游没有的提交」：上游存在且落后时 &gt; 0；没有上游（没推过/没有 origin）按 0 处理，
        /// 推不出去的原因单独给（界面灰按钮要说明）。
        /// </summary>
        public static GitUnpushedResult Unpushed()
        {
            var result = new GitUnpushedResult();
            foreach (var (id, root) in Repos())
            {
                var repo = new GitUnpushedRepo { Id = id };
                var upstream = Git(root, ["rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}"]);
                if (upstream.Ok && upstream.Output.Trim().Length > 0)
                {
                    var ahead = Git(root, ["rev-list", "--count", "@{u}..HEAD"]);
                    repo.Ahead = ahead.Ok && int.TryParse(ahead.Output.Trim(), out int count) ? count : 0;
                    if (!ahead.Ok) repo.Error = FirstLine(ahead.Error);
                }
                else
                {
                    repo.Error = "读不到上游分支（没推过或没有 origin）";
                }

                string origin = Git(root, ["remote", "get-url", "origin"]).Output.Trim();
                if (origin.Length == 0)
                {
                    repo.PushBlocked = true;
                    repo.PushNote = IterationText.T(
                        "没有配置远端：只能本地提交；要推送请先在远程建仓库并把 origin 指过去",
                        "No remote configured: commits stay local; to push, create a remote repository and point origin at it");
                }
                result.Repos.Add(repo);
            }
            return result;
        }

        /// <summary>补推送：只推已提交但未推送成功的仓库，不提交新改动；逐远端报结果。</summary>
        public static GitCommitResult PushOnly(GitPushRequest request)
        {
            var result = new GitCommitResult();
            var selected = (request?.Repos ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (selected.Count == 0)
                selected = Repos().Select(r => r.Id).ToList();
            if (selected.Count == 0)
            {
                result.Repos.Add(new GitRepoResult { Ok = false, Error = "没有可推送的仓库" });
                return result;
            }

            foreach (string id in selected)
            {
                var repo = Repos().FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
                if (repo.Root == null)
                {
                    result.Repos.Add(new GitRepoResult { Id = id, Ok = false, Error = "不在白名单里" });
                    continue;
                }
                result.Repos.Add(PushOne(id, repo.Root));
            }
            return result;
        }

        /// <summary>推一个仓库的已有提交（不 add、不 commit）；浅仓库先补全历史。</summary>
        private static GitRepoResult PushOne(string id, string root)
        {
            var outcome = new GitRepoResult { Id = id };

            // 浅克隆推给不接受浅历史的远端（Gitee）会被拒：先把历史补全
            var shallow = Git(root, ["rev-parse", "--is-shallow-repository"]);
            if (shallow.Ok && shallow.Output.Trim() == "true")
                Git(root, ["fetch", "--unshallow", "origin"], TimeSpan.FromMinutes(5));

            // 先 origin（GitHub），再按清单顺序推镜像（Gitee）；一个失败不挡下一个，最后一起报。
            string origin = Git(root, ["remote", "get-url", "origin"]).Output.Trim();
            var targets = SourceSync.PushTargets(id, origin);
            if (targets.Count == 0)
            {
                outcome.Ok = false;
                outcome.Error = "没有可推送的远端";
                return outcome;
            }

            var failures = new List<string>();
            foreach (string target in targets)
            {
                var push = Git(root, ["push", target, "HEAD"], TimeSpan.FromMinutes(2));
                outcome.Pushes.Add(new GitPushOutcome
                {
                    Target = target,
                    Mirror = outcome.Pushes.Count > 0,
                    Ok = push.Ok,
                    Error = push.Ok ? null : FirstLine(push.Error)
                });
                if (!push.Ok) failures.Add($"{target}：{FirstLine(push.Error)}");
            }
            outcome.Ok = failures.Count == 0;
            if (!outcome.Ok)
                outcome.Error = "推送失败（" + string.Join("；", failures) + "）" + ForkHint(id, root);
            else
                RefreshTracking(id, root, origin);
            return outcome;
        }

        /// <summary>
        /// 推送成功但目标用的是 URL（补推送/迭代提交都直推 URL），本地 refs/remotes/origin/* 跟踪引用不会更新，
        /// 之后 @{u}..HEAD 仍按旧的上游计数，界面就一直显示「有 N 个提交未推送」。
        /// 这里补一次静默 fetch，把跟踪引用刷到远端真实位置，计数才能归零。
        /// </summary>
        private static void RefreshTracking(string id, string root, string origin)
        {
            if (string.IsNullOrWhiteSpace(origin)) return;
            Git(root, ["fetch", "origin"], TimeSpan.FromMinutes(2));
        }

        public static GitCommitResult Commit(GitCommitRequest request, bool lastRunFailed)
        {
            var result = new GitCommitResult();
            var selected = (request?.Repos ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (selected.Count == 0)
            {
                result.Repos.Add(new GitRepoResult { Ok = false, Error = "没有选仓库" });
                return result;
            }
            if (lastRunFailed && request.Force != true)
            {
                result.Repos.Add(new GitRepoResult { Ok = false, Error = "最近一轮迭代失败：先修好或显式 force" });
                return result;
            }

            foreach (string id in selected)
            {
                var repo = Repos().FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));
                if (repo.Root == null)
                {
                    result.Repos.Add(new GitRepoResult { Id = id, Ok = false, Error = "不在白名单里" });
                    continue;
                }
                result.Repos.Add(CommitOne(id, repo.Root, request));
            }
            return result;
        }

        internal static GitRepoResult CommitOne(string id, string root, GitCommitRequest request)
        {
            var repo = ReadRepo(id, root);
            string expected = null;
            request.Tokens?.TryGetValue(id, out expected);
            if (repo.Files.Count == 0)
                return new GitRepoResult { Id = id, Ok = false, Error = "没有改动" };
            if (!string.Equals(repo.Token, expected, StringComparison.Ordinal))
                return new GitRepoResult { Id = id, Ok = false, Error = "文件清单已变化：重新预览再提交" };

            string message = string.IsNullOrWhiteSpace(request.Message) ? DefaultMessage() : request.Message.Trim();
            // 只提交刚才预览到的那批路径：这段时间别人新写的文件不能顺手带进这个提交。
            // 已暂存的删除（状态 D ）在索引和工作树里都不存在，pathspec 匹配不到任何文件，
            // 会让整个 add 报 "pathspec ... did not match any files"——这类路径已在索引里，无需再 add。
            var addPaths = repo.Files
                .Where(f => f.Status.Length > 0 && f.Status[0] != 'D'
                            || File.Exists(Path.Combine(root, f.Path)))
                .Select(f => f.Path)
                .ToList();
            if (addPaths.Count > 0)
            {
                var add = Git(root, ["add", "-A", "--pathspec-from-file=-", "--pathspec-file-nul"],
                    null, string.Join('\0', addPaths) + "\0");
                if (!add.Ok) return new GitRepoResult { Id = id, Ok = false, Error = "add 失败：" + add.Error };
            }

            var commit = Git(root, ["commit", "-m", message]);
            if (!commit.Ok) return new GitRepoResult { Id = id, Ok = false, Error = "commit 失败：" + commit.Error };

            var head = Git(root, ["rev-parse", "--short", "HEAD"]);
            var outcome = new GitRepoResult { Id = id, Ok = true, Commit = head.Output.Trim() };
            if (!request.Push) return outcome;

            // 浅克隆推给不接受浅历史的远端（Gitee）会被拒：先把历史补全
            var shallow = Git(root, ["rev-parse", "--is-shallow-repository"]);
            if (shallow.Ok && shallow.Output.Trim() == "true")
                Git(root, ["fetch", "--unshallow", "origin"], TimeSpan.FromMinutes(5));

            // 先 origin（GitHub），再按清单顺序推镜像（Gitee）；一个失败不挡下一个，最后一起报。
            string origin = Git(root, ["remote", "get-url", "origin"]).Output.Trim();
            var targets = SourceSync.PushTargets(id, origin);
            if (targets.Count == 0)
            {
                outcome.Pushed = false;
                outcome.Error = "本地已提交，但没有可推送的远端";
                return outcome;
            }

            var failures = new List<string>();
            foreach (string target in targets)
            {
                var push = Git(root, ["push", target, "HEAD"], TimeSpan.FromMinutes(2));
                outcome.Pushes.Add(new GitPushOutcome
                {
                    Target = target,
                    Mirror = outcome.Pushes.Count > 0,
                    Ok = push.Ok,
                    Error = push.Ok ? null : FirstLine(push.Error)
                });
                if (!push.Ok) failures.Add($"{target}：{FirstLine(push.Error)}");
            }
            outcome.Pushed = failures.Count == 0;
            if (!outcome.Pushed)
                outcome.Error = "本地已提交，推送失败（" + string.Join("；", failures) + "）" + ForkHint(id, root);
            else
                RefreshTracking(id, root, origin);
            return outcome;
        }

        /// <summary>
        /// 推到官方地址失败时附带 fork 的操作说明：非作者没有官方仓库的写权限，
        /// 只能推自己的 fork，再让 Loop 把 components.json 里该组件的 url 换成 fork 地址。
        /// </summary>
        private static string ForkHint(string id, string root)
        {
            try
            {
                string origin = Git(root, ["remote", "get-url", "origin"]).Output.Trim();
                string official = string.Equals(id, "openloop", StringComparison.OrdinalIgnoreCase)
                    ? SourceSync.OpenLoopUrl
                    : ComponentCatalog.DefaultUrl(id);
                if (official.Length == 0 || origin.Length == 0 || !ComponentCatalog.SameUrl(origin, official))
                    return "";
                return "。官方仓库只接受作者推送：先在你的账号下 fork，把 origin 指到 fork 再推送，" +
                       "然后把 fork 地址交给 Loop 写进 components.json";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>推送目标在界面上的短名：去掉协议与 .git 后缀，保留 host/路径。</summary>
        public static string TargetLabel(string url)
        {
            string text = (url ?? "").Trim();
            int scheme = text.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0) text = text[(scheme + 3)..];
            if (text.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) text = text[..^4];
            return text.TrimEnd('/');
        }

        internal static GitRepoStatus ReadRepo(string id, string root)
        {
            var repo = new GitRepoStatus { Id = id, Path = root };
            var status = Git(root, ["status", "--porcelain", "-z"]);
            if (!status.Ok)
            {
                repo.Error = status.Error;
                return repo;
            }

            repo.Files = ParsePorcelain(status.Output);
            repo.Token = TokenOf(repo.Files);
            var branch = Git(root, ["rev-parse", "--abbrev-ref", "HEAD"]);
            if (branch.Ok) repo.Branch = branch.Output.Trim();

            // 只有本地副本：只看本地配置，不打网络（status 会被界面反复轮询）。
            // origin 指向官方仓库时作者能推、非作者不能，那要靠 push 时实测（ForkHint）与迭代计划的 dry-run。
            repo.Remote = Git(root, ["remote", "get-url", "origin"]).Output.Trim();
            if (repo.Remote.Length == 0)
            {
                repo.PushBlocked = true;
                repo.PushNote = IterationText.T(
                    "没有配置远端：只能本地提交；要推送请先在远程建仓库并把 origin 指过去",
                    "No remote configured: commits stay local; to push, create a remote repository and point origin at it");
            }
            var stat = Git(root, ["diff", "--stat"]);
            if (stat.Ok)
            {
                var lines = stat.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                repo.DiffStat = lines.Length == 0 ? "" : lines[^1].Trim();
            }
            return repo;
        }

        /// <summary>git status --porcelain -z：`XY path\0`，重命名再多一个旧路径。</summary>
        internal static List<GitFile> ParsePorcelain(string output)
        {
            var files = new List<GitFile>();
            if (string.IsNullOrEmpty(output)) return files;

            var items = output.Split('\0');
            for (int i = 0; i < items.Length; i++)
            {
                string item = items[i].TrimEnd('\r', '\n');
                if (item.Length < 4) continue;
                string status = item[..2];
                files.Add(new GitFile { Status = status, Path = item[3..] });
                if (status.IndexOf('R') >= 0 || status.IndexOf('C') >= 0) i++;
            }
            return files;
        }

        internal static string TokenOf(IEnumerable<GitFile> files)
        {
            var text = new StringBuilder();
            foreach (var file in (files ?? []).OrderBy(f => f.Path, StringComparer.Ordinal))
                text.Append(file.Status).Append(' ').Append(file.Path).Append('\n');
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
        }

        /// <summary>git 输出的首行（报错原文里换行太多，窗口里放不下）。</summary>
        private static string FirstLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            int newline = text.IndexOf('\n');
            return (newline < 0 ? text : text[..newline]).Trim();
        }

        /// <summary>默认提交信息由版本基准生成：一眼能看出这次提交对应哪一组版本。</summary>
        private static string DefaultMessage()
        {
            try
            {
                var state = VersionState.Read();
                if (state != null && state.Count > 0)
                    return "iteration: " + string.Join(", ", state.OrderBy(s => s.Key, StringComparer.Ordinal)
                        .Select(s => s.Key + " " + s.Value.Version));
            }
            catch
            {
            }
            return "iteration: manual commit";
        }

        private sealed record GitOutput(bool Ok, string Output, string Error);

        private static GitOutput Git(string root, string[] args, TimeSpan? timeout = null, string stdin = null)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = stdin != null,
                // git 的路径输出是 UTF-8：不显式指定就按控制台代码页（中文系统 936）解码，
                // 非 ASCII 文件名变成乱码，再拿乱码路径去 add 就报 "pathspec ... did not match any files"。
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in args) info.ArgumentList.Add(arg);
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            info.Environment["GCM_INTERACTIVE"] = "never";
            if (stdin != null) info.StandardInputEncoding = new UTF8Encoding(false);

            try
            {
                using var process = Process.Start(info);
                if (process == null) return new GitOutput(false, "", "git 启动失败");

                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (stdin != null)
                {
                    process.StandardInput.Write(stdin);
                    process.StandardInput.Close();
                }
                if (!process.WaitForExit((int)(timeout ?? TimeSpan.FromSeconds(60)).TotalMilliseconds))
                {
                    try { process.Kill(true); } catch { }
                    return new GitOutput(false, "", "git 超时");
                }
                process.WaitForExit();
                string output = stdout.GetAwaiter().GetResult();
                string error = stderr.GetAwaiter().GetResult();
                return new GitOutput(process.ExitCode == 0, output, error.Trim());
            }
            catch (Exception ex)
            {
                return new GitOutput(false, "", ex.Message);
            }
        }
    }
}
