using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Shell;

namespace OpenLoop.Service.Source
{
    /// <summary>
    /// 迭代轮次：壳（不是 Loop）执行「编译 → 发布到 versions/ → 登记 stage → 可选重启」。
    /// Loop 只能提交源码改动，换版动作留在壳里，忙时由 worker 的 409 挡住。
    /// </summary>
    public static class Iteration
    {
        public sealed record Step(string Name, bool Ok, string Detail)
        {
            public override string ToString() => $"{(Ok ? "OK" : "FAIL")} {Name} {Detail}";
        }

        internal const string Solution = "OpenLoop.slnx";

        /// <summary>框架依赖（默认）：目标机要装 .NET，三个 exe 共享系统那一份框架。</summary>
        public const string FrameworkMode = "framework";

        /// <summary>自带框架：每个 exe 各带一份运行时，目标机不用装 .NET。</summary>
        public const string SelfContainedMode = "selfcontained";

        /// <summary>
        /// AOT 形态：壳自带框架，A/I 发布成本机原生可执行文件（NativeAOT，不开运行时）。
        /// 开关落在公共配置 Directory.Build.props 的 OpenLoopAot 上，发布参数传 -p:OpenLoopAot=true。
        /// </summary>
        public const string AotMode = "aot";

        /// <summary>发布形态归一：空值就是框架依赖（与 PublishArgs 的默认一致）。</summary>
        public static string NormalizeMode(string publishMode)
            => string.IsNullOrWhiteSpace(publishMode) ? FrameworkMode : publishMode.Trim().ToLowerInvariant();

        /// <summary>当前机器的可移植 RID（win-x64 / linux-x64 / osx-arm64 …），自带框架发布要用它。</summary>
        public static string RuntimeIdentifier
        {
            get
            {
                string rid = System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier;
                if (!string.IsNullOrWhiteSpace(rid)) return rid;
                return OperatingSystem.IsWindows() ? "win-x64" : OperatingSystem.IsMacOS() ? "osx-x64" : "linux-x64";
            }
        }

        /// <summary>
        /// 发布参数集：都是单文件，差别在「要不要自带框架」与「A/I 是否 AOT」。
        /// 单文件必须显式给 RID（否则 SDK 报 NETSDK1191）；自带框架才带压缩
        /// ——框架依赖 + 压缩会被 SDK 拒绝（NETSDK1176）。
        /// 壳把 A/I 当建序引用（ReferenceOutputAssembly=false），单文件 + RID 会让它们
        /// 被算成自包含，框架依赖发布就撞 NETSDK1151；这个校验对建序引用没有意义，关掉。
        /// AOT 只对 A/I 生效（壳是 WinForms，不能 AOT）：AOT 形态下壳按自带框架发。
        /// </summary>
        internal static string[] PublishArgs(
            string publishMode, string output, IReadOnlyDictionary<string, string> properties = null,
            string role = null)
        {
            bool isAotRole = string.Equals(role, BusRoles.A, StringComparison.OrdinalIgnoreCase)
                || string.Equals(role, BusRoles.I, StringComparison.OrdinalIgnoreCase);
            bool aot = isAotRole && string.Equals(publishMode, AotMode, StringComparison.OrdinalIgnoreCase);
            bool bundled = aot || string.Equals(publishMode, SelfContainedMode, StringComparison.OrdinalIgnoreCase)
                || string.Equals(publishMode, AotMode, StringComparison.OrdinalIgnoreCase);

            var args = new List<string>
            {
                "-c", "Release", "-o", output, "--nologo", "-v", "q",
                "-r", RuntimeIdentifier,
                "-p:PublishReadyToRun=false",
                "-p:ValidateExecutableReferencesMatchSelfContained=false"
            };

            args.AddRange(PropertyArgs(properties));

            if (aot)
            {
                // AOT 自带运行时，且不能关裁剪；单文件是产物形态本身，不用再传 PublishSingleFile
                args.AddRange(["--self-contained", "true", "-p:OpenLoopAot=true"]);
            }
            else
            {
                args.AddRange(["-p:PublishSingleFile=true", "-p:PublishTrimmed=false",
                    "-p:DebugType=embedded", "-p:DebugSymbols=false"]);
                if (bundled)
                {
                    args.AddRange(["--self-contained", "true",
                        "-p:IncludeNativeLibrariesForSelfExtract=true",
                        "-p:EnableCompressionInSingleFile=true"]);
                }
                else
                {
                    args.AddRange(["--self-contained", "false"]);
                }
            }

            return [.. args];
        }

        public static async Task<Step> BuildAsync(
            CancellationToken ct = default, IReadOnlyDictionary<string, string> properties = null)
        {
            string root = SourceSync.SourceRoot;
            if (!File.Exists(Path.Combine(root, Solution)))
                return new("build", false, "找不到 " + Path.Combine(root, Solution));

            var (ok, output) = await ExecAsync("dotnet",
                ["build", Solution, "-c", "Release", "--nologo", "-v", "q", .. PropertyArgs(properties)], root, ct);
            if (ok) return new("build", true, Tail(output, 3));

            // 构建失败先判断「期间有文件被并发会话改写」：对 git 改动文件取两次哈希，
            // 期间还在变说明是别人的半成品被编进来了——等稳定后重编一次再判失败，
            // 别把别人的中间态当成代码错误（F-9ec590ae 的 CS0029/CS1501 假失败）。
            var first = SnapshotDirtyHashes(root);
            if (first.Count > 0)
            {
                for (int wait = 0; wait < 3; wait++)
                {
                    await Task.Delay(3000, ct);
                    var now = SnapshotDirtyHashes(root);
                    if (now.Count == 0 || now.SetEquals(first))
                    {
                        // 哈希已稳定（或文件被还原）：等几秒再重编一次
                        await Task.Delay(2000, ct);
                        var retry = await ExecAsync("dotnet",
                            ["build", Solution, "-c", "Release", "--nologo", "-v", "q", .. PropertyArgs(properties)], root, ct);
                        return new("build", retry.Ok,
                            "工作树曾在外部变动，等待稳定后重编：" + Tail(retry.Output, retry.Ok ? 3 : 12));
                    }
                    first = now;
                }
            }
            return new("build", false, Tail(output, 12));
        }

        /// <summary>对 git 未提交改动（含未跟踪文件，排除 bin/obj）取内容哈希，用于判断工作树是否还在被外部改写。</summary>
        private static HashSet<string> SnapshotDirtyHashes(string root)
        {
            var hashes = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                string status = RunGitCapture(root, "status", "--porcelain", "-uno");
                var files = new List<string>();
                foreach (string line in status.Split('\n'))
                {
                    if (line.Trim().Length < 4) continue;
                    string path = line[3..].Trim().Trim('"').Replace('/', '\\');
                    if (path.Contains("\\bin\\", StringComparison.OrdinalIgnoreCase)
                        || path.Contains("\\obj\\", StringComparison.OrdinalIgnoreCase)) continue;
                    files.Add(Path.Combine(root, path));
                }
                // 未跟踪文件 status 要 -uall 才逐个列出；上面 -uno 只看已跟踪改动，够判「已跟踪文件被改写」
                foreach (string file in files)
                {
                    if (!File.Exists(file)) { hashes.Add(file + "|deleted"); continue; }
                    hashes.Add(Sha256(file));
                }
            }
            catch { }
            return hashes;
        }

        private static string RunGitCapture(string root, params string[] args)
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
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            using var process = Process.Start(psi);
            if (process == null) return "";
            string stdout = process.StandardOutput.ReadToEnd();
            process.WaitForExit(15000);
            return stdout;
        }

        /// <summary>发布一个角色到 <c>versions/&lt;role&gt;/&lt;version&gt;-&lt;sha8&gt;/</c>，返回目录。</summary>
        public static async Task<Step> PublishAsync(
            string role, string version, string publishMode = null, CancellationToken ct = default,
            IReadOnlyDictionary<string, string> properties = null)
        {
            string root = SourceSync.SourceRoot;
            string temp = Path.Combine(Path.GetTempPath(), $"openloop-{role}-{Guid.NewGuid():N}");
            try
            {
                var (ok, output) = await ExecAsync("dotnet",
                    ["publish", Path.Combine("src", "OpenLoop." + role.ToUpperInvariant()),
                        .. PublishArgs(publishMode, temp, properties, role)], root, ct);
                if (!ok) return new("publish " + role, false, Tail(output, 12));

                string exe = VersionStore.ExePath(temp, role);
                if (!File.Exists(exe)) return new("publish " + role, false, "没有产物 " + exe);

                // 目录名用整份产物的哈希，不用 exe：apphost 在同一个角色/版本下是固定的，
                // 只改库代码时 exe 哈希不变，会把新产物覆盖到正在运行的那个目录里（文件被锁）
                string dir = Path.Combine(AppPaths.VersionsDir, role,
                    VersionDirName(version, VersionManifest.ComputeFilesSha256(temp)));
                Directory.CreateDirectory(dir);
                foreach (string file in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories))
                {
                    string target = Path.Combine(dir, Path.GetRelativePath(temp, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(file, target, true);
                }

                // 清单由这份产物自己写：协议号与整目录哈希都来自新二进制，stage 侧才能核对
                string deployed = VersionStore.ExePath(dir, role);
                var (manifestOk, manifestOut) =
                    await ExecAsync(deployed, ["--write-manifest", dir, "--manifest-version", version], null, ct);
                if (!manifestOk)
                    return new("publish " + role, false, "写清单失败：" + Tail(manifestOut, 6));

                return new("publish " + role, true, dir);
            }
            catch (Exception ex)
            {
                return new("publish " + role, false, ex.Message);
            }
            finally
            {
                try { if (Directory.Exists(temp)) Directory.Delete(temp, true); } catch { }
            }
        }

        /// <summary>
        /// 把「这份产物由哪份源码编出来」记进版本目录：refs/openloop/version/&lt;角色&gt;/&lt;版本&gt; 指向构建时工作树的
        /// **游离提交**（父 = 当时的 HEAD），目录里留一份 source-ref.txt。不动分支、索引和工作区。
        /// </summary>
        public static void PinSource(string dir, string role, string version, string tree)
        {
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(tree)) return;
            try
            {
                string root = SourceSync.SourceRoot;
                string refName = $"refs/openloop/version/{role}/{version}";
                var (target, isCommit) = OpenLoop.Core.Safety.Snapshots.CommitTree(root, tree, $"iteration {role} {version}");
                OpenLoop.Core.Safety.Snapshots.Pin(root, refName, target);
                File.WriteAllText(Path.Combine(dir, "source-ref.txt"),
                    $"ref {refName}\n{(isCommit ? "commit" : "tree")} {target}\ntree {tree}\n", new UTF8Encoding(false));
            }
            catch
            {
                // 追不到源不该让整轮迭代失败
            }
        }

        /// <summary>把已发布的目录登记到运行中的 worker；只登记，不重启。</summary>
        public static Task<Step> StageAsync(string role, string dir, string version, string publishMode = null,
            CancellationToken ct = default)
        {
            string exe = VersionStore.ExePath(dir, role);
            string body = JsonSerializer.Serialize(new
            {
                version = string.IsNullOrWhiteSpace(version) ? Path.GetFileName(dir.TrimEnd('\\', '/')) : version,
                dir,
                sha256 = File.Exists(exe) ? Sha256(exe) : "",
                publishMode = NormalizeMode(publishMode),
                protocol = BusProtocol.Version
            }, BusProtocol.Json);
            return PostAsync("stage " + role, role, "/bus/stage", body, ct);
        }

        /// <summary>请 worker 重启到已登记版本；忙时 409，等这一轮跑完再来。force=true 绕过忙闲检查（换版流程自己保证时机）。</summary>
        public static Task<Step> RestartAsync(string role, CancellationToken ct = default, bool force = false)
            => PostAsync("restart " + role, role, "/bus/restart",
                JsonSerializer.Serialize(new { reason = "iteration", force }, BusProtocol.Json), ct);

        /// <summary>目录名：版本号 + 可执行文件 sha8；版本号不可用时退回 adhoc。</summary>
        internal static string VersionDirName(string version, string sha)
        {
            string clean = new((version ?? "").Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_').ToArray());
            if (clean.Length == 0) clean = "adhoc";
            string tail = (sha ?? "").Length >= 8 ? sha[..8] : (sha ?? "").PadRight(8, '0');
            return clean + "-" + tail;
        }

        /// <summary>注入项（如降级的包版本）逐个变成 -p:key=value；build 与 publish 必须用同一份。</summary>
        internal static string[] PropertyArgs(IReadOnlyDictionary<string, string> properties)
            => [.. (properties ?? new Dictionary<string, string>())
                .Where(p => !string.IsNullOrWhiteSpace(p.Key))
                .Select(p => "-p:" + p.Key + "=" + p.Value)];

        /// <summary>只留最后几行非空输出，避免把整段构建日志贴进聊天。</summary>
        internal static string Tail(string text, int lines)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            var tail = text.Split('\n')
                .Select(l => l.TrimEnd('\r').Trim())
                .Where(l => l.Length > 0)
                .TakeLast(Math.Max(1, lines))
                .ToList();
            string joined = string.Join(" | ", tail);
            return joined.Length > 600 ? "…" + joined[^600..] : joined;
        }

        private static async Task<Step> PostAsync(
            string name, string role, string path, string body, CancellationToken ct)
        {
            var runtime = RuntimeInfo.TryLoad(AppPaths.RuntimeFile(role));
            if (runtime == null || !runtime.IsAlive) return new(name, false, "worker 未运行");

            string key = BusKey();
            if (key.Length == 0) return new(name, false, "缺少 bus.key");

            try
            {
                using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
                    { Timeout = TimeSpan.FromSeconds(20) };
                http.DefaultRequestHeaders.Add(BusProtocol.KeyHeader, key);
                using var content = new StringContent(body, Encoding.UTF8, "application/json");
                using var response = await http.PostAsync($"http://{runtime.Bus}{path}", content, ct);
                string text = await response.Content.ReadAsStringAsync(ct);
                return new(name, response.IsSuccessStatusCode,
                    response.IsSuccessStatusCode ? ((int)response.StatusCode).ToString() : $"{(int)response.StatusCode} {Tail(text, 2)}");
            }
            catch (Exception ex)
            {
                return new(name, false, ex.Message);
            }
        }

        private static string BusKey()
        {
            try
            {
                return File.Exists(AppPaths.BusKeyPath)
                    ? File.ReadAllText(AppPaths.BusKeyPath, Encoding.UTF8).Trim()
                    : "";
            }
            catch
            {
                return "";
            }
        }

        private static string Sha256(string path)
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }

        internal static async Task<(bool Ok, string Output)> ExecAsync(
            string file, string[] args, string workdir, CancellationToken ct)
        {
            var start = new ProcessStartInfo(file)
            {
                WorkingDirectory = workdir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in args) start.ArgumentList.Add(arg);
            // NativeAOT 的 ILC 用 $(OS) 判目标平台；调用方环境缺这个变量会把本机发布误判成跨 OS 并直接失败
            if (OperatingSystem.IsWindows() &&
                (!start.Environment.TryGetValue("OS", out string osName) || string.IsNullOrEmpty(osName)))
                start.Environment["OS"] = "Windows_NT";

            try
            {
                using var process = Process.Start(start);
                if (process == null) return (false, "无法启动 " + file);

                var stdout = process.StandardOutput.ReadToEndAsync(ct);
                var stderr = process.StandardError.ReadToEndAsync(ct);
                await process.WaitForExitAsync(ct);
                return (process.ExitCode == 0, ((await stdout) + "\n" + (await stderr)).Trim());
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }
    }
}
