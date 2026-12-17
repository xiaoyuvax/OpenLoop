using System.Text;
using System.Text.Json;
using OpenLoop.Service.Runtime;

namespace OpenLoop.Service.Shell
{
    /// <summary>
    /// Bot 的身份登记（&lt;workspace&gt;/.openloop/bot.json）。
    /// 注意**不含 sessionId**：Bot 每次启动都开新会话（§5.1），这里只留「上次那次」的快捷入口。
    /// </summary>
    public sealed class BotIdentity
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        public string Name { get; set; } = "";
        public string CreatedAt { get; set; } = "";
        public string LastSessionId { get; set; } = "";

        /// <summary>启动次数：自愈重启也 +1，用来判「反复重启说明配置本身有问题」。</summary>
        public int LaunchCount { get; set; }

        public static string PathFor(string workspace)
            => Path.Combine(Path.GetFullPath(workspace.Trim()), ".openloop", "bot.json");

        public static BotIdentity Load(string workspace)
        {
            try
            {
                string path = PathFor(workspace);
                if (!File.Exists(path)) return null;
                return JsonSerializer.Deserialize<BotIdentity>(File.ReadAllText(path), Json);
            }
            catch
            {
                return null;
            }
        }

        public void Save(string workspace)
        {
            string path = PathFor(workspace);
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? "");
            string temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }
    }

    /// <summary>
    /// <c>-BotMode --init bot</c>：把「这个目录能不能当 Bot 跑」一次性体检完并落盘。
    /// **不建会话、不改 harness、不动 findings**——幂等、可随时跑、也可跳过
    /// （跳过时首次启动会自己做一遍，只是失败信息进日志/托盘气泡而不是控制台）。
    /// </summary>
    public static class BotInit
    {
        public const string InstallRootFile = ".openloop/install-root.txt";

        /// <summary>
        /// `--init bot` 的开关解析：宾语解析在 <see cref="WorkspaceInit.ParseVerb"/>，
        /// 这里只判「是不是 bot 初始化」。旧的 `--bot-init` 不再识别（以 `--init bot` 为唯一写法）。
        /// </summary>
        public static bool IsRequested(string[] args)
            => string.Equals(WorkspaceInit.ParseVerb(args, out _), "bot", StringComparison.OrdinalIgnoreCase);

        public static bool IsPortable(string[] args)
            => args != null && args.Any(a =>
                string.Equals(a, "--portable", StringComparison.OrdinalIgnoreCase));

        /// <summary>跑一次体检 + 落盘，返回退出码（0 = 可以当 Bot 跑）。</summary>
        public static int Run(string workspace, bool portable, TextWriter output = null)
        {
            output ??= Console.Out;
            if (string.IsNullOrWhiteSpace(workspace))
            {
                output.WriteLine("✗ 没有工作区：用 --workspace <路径> 指定，或在目标目录里启动");
                return 2;
            }

            workspace = Path.GetFullPath(workspace.Trim());
            output.WriteLine($"体检 Bot 工作区：{workspace}");

            // 1) 可写
            if (!Writable(workspace, out string why))
            {
                output.WriteLine("✗ 工作区不可写：" + why);
                return 2;
            }
            output.WriteLine("✓ 工作区可写");

            // 2) 租约：已被别的 Bot 有效持有时拒绝（同工作区第二个 Bot）
            var held = WorkspaceLease.Read(workspace);
            if (held != null && WorkspaceLease.IsValid(held)
                && string.Equals(held.Kind, WorkspaceLease.Bot, StringComparison.OrdinalIgnoreCase)
                && held.Pid != Environment.ProcessId)
            {
                output.WriteLine($"✗ 该工作区已有 Bot 在跑：{held.Name}（pid {held.Pid}，心跳 {held.Heartbeat}）");
                output.WriteLine("  先把那个 Bot 退掉，或等它的心跳过期（5 分钟）。");
                return 3;
            }
            if (held != null && WorkspaceLease.IsValid(held)
                && !string.Equals(held.Machine, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
                output.WriteLine($"· 提示：接管了 {held.Machine} 留下的租约（跨机器搬迁）");
            output.WriteLine("✓ 租约可用");

            // 3) 安装根：便携包形态不写 install-root.txt（同目录 exe 优先级更高）
            bool portableNow = portable || File.Exists(Path.Combine(workspace, BotLauncher.ShellExeFor(
                OperatingSystem.IsWindows())));
            if (portableNow && portable)
            {
                string copied = CopyPortable(workspace, out string copyError);
                if (copied == null)
                {
                    output.WriteLine("✗ 便携包拷贝失败：" + copyError);
                    return 4;
                }
                output.WriteLine("✓ 便携包已就位：" + copied);
            }
            else if (!portableNow)
            {
                string install = Source.SourceSync.InstallRoot;
                WriteInstallRoot(workspace, install);
                output.WriteLine("✓ 安装根已记录：" + install + "（OPENLOOP_HOME 可覆盖）");
            }
            else
            {
                output.WriteLine("· 已是便携包形态（同目录有壳），不写 install-root.txt");
            }

            // 4) 启动脚本（已存在不覆盖）
            string script = BotLauncher.WriteIfMissing(workspace, OperatingSystem.IsWindows());
            output.WriteLine(script == null
                ? $"· 启动脚本已存在，未覆盖：{BotLauncher.FileNameFor(OperatingSystem.IsWindows())}"
                : "✓ 启动脚本已生成：" + script);

            // 5) 身份登记（不含会话；每次启动都会开新会话）
            var identity = BotIdentity.Load(workspace) ?? new BotIdentity
            {
                CreatedAt = DateTimeOffset.Now.ToString("O")
            };
            if (string.IsNullOrWhiteSpace(identity.Name))
                identity.Name = Path.GetFileName(workspace.TrimEnd(Path.DirectorySeparatorChar));
            identity.Save(workspace);
            output.WriteLine($"✓ Bot 身份：{identity.Name}");

            // 6) 配置巡检：技能 / AGENTS.md / 模型可用性
            ReportConfig(workspace, output);

            output.WriteLine("体检完成：双击 " + BotLauncher.FileNameFor(OperatingSystem.IsWindows()) + " 即可启动。");
            return 0;
        }

        private static void ReportConfig(string workspace, TextWriter output)
        {
            try
            {
                var payload = Loop.LocalActivation.Read(workspace);
                int skills = payload?.Skills?.Count ?? 0;
                output.WriteLine($"· 技能：{skills} 个可用" +
                    (payload?.Problems?.Count > 0 ? "（" + string.Join("；", payload.Problems) + "）" : ""));

                string agents = Path.Combine(workspace, "AGENTS.md");
                output.WriteLine(File.Exists(agents) ? "· AGENTS.md：有" : "· AGENTS.md：没有（用 /agentsmd 写）");

                var settings = Config.AppSettings.Load();
                string model = settings?.Model ?? "";
                bool key = !string.IsNullOrWhiteSpace(Config.AppSettings.ResolveKey(settings));
                output.WriteLine(string.IsNullOrWhiteSpace(model)
                    ? "✗ 没有默认模型：先在设置里选一个"
                    : key
                        ? $"· 模型：{model}（密钥已配置）"
                        : $"✗ 模型：{model} 但没配密钥：启动后请在设置里填一次 API 密钥");
            }
            catch (Exception ex)
            {
                output.WriteLine("· 配置巡检失败：" + ex.Message);
            }
        }

        private static void WriteInstallRoot(string workspace, string installRoot)
        {
            if (string.IsNullOrWhiteSpace(installRoot)) return;
            string path = Path.Combine(workspace, InstallRootFile.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? "");
            File.WriteAllText(path, installRoot, new UTF8Encoding(false));
        }

        /// <summary>便携包：把当前运行的壳与 backends/ 拷进工作区。已存在且未 force 则跳过。</summary>
        private static string CopyPortable(string workspace, out string error)
        {
            error = null;
            try
            {
                string exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe))
                {
                    error = "拿不到当前可执行文件路径";
                    return null;
                }
                string source = Path.GetDirectoryName(exe)!;
                // 已经在工作区里跑：不用拷
                if (string.Equals(Path.GetFullPath(source), workspace, StringComparison.OrdinalIgnoreCase))
                    return exe;

                string name = Path.GetFileName(exe);
                string target = Path.Combine(workspace, name);
                if (File.Exists(target))
                    return target;   // 已有同名壳：视为已就位

                File.Copy(exe, target, overwrite: false);

                // backends/：A 从这里起；有就整份拷过去
                string backends = Path.Combine(source, "backends");
                if (Directory.Exists(backends))
                    CopyTree(backends, Path.Combine(workspace, "backends"));
                return target;
            }
            catch (IOException ex) when (ex is not DirectoryNotFoundException)
            {
                error = ex.Message + "（先关掉用这份二进制的 Bot，再重试）";
                return null;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        private static void CopyTree(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (string dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, dir)));
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
                File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)), overwrite: true);
        }

        private static bool Writable(string workspace, out string why)
        {
            why = null;
            try
            {
                if (!Directory.Exists(workspace)) Directory.CreateDirectory(workspace);
                string probe = Path.Combine(workspace, ".openloop");
                Directory.CreateDirectory(probe);
                string file = Path.Combine(probe, ".write-probe");
                File.WriteAllText(file, "ok");
                File.Delete(file);
                return true;
            }
            catch (Exception ex)
            {
                why = ex.Message;
                return false;
            }
        }
    }
}
