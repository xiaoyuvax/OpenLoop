using OpenLoop.Core.Agent;
using OpenLoop.Core.Safety;

namespace OpenLoop.Core.Tools.Builtin
{
    /// <summary>
    /// 在工作目录内以 argv 方式执行命令（不经 shell）。
    /// 危险命令直接拒绝；风险命令必须经审批回调；子进程只拿到环境白名单。
    /// </summary>
    public sealed class ShellTool : ITool
    {
        private readonly WorkspaceScope _scope;
        private readonly ApprovalHandler _approve;
        private readonly bool _inheritEnvironment;
        private readonly Action<BackgroundCommand> _background;
        private readonly bool _collectOutput;

        /// <summary>开启工具输出压缩时输出的保留量：收编要拿到完整输出，不然只能存档已截断的头尾。</summary>
        private const int CollectRetainChars = 200_000;

        public ShellTool(WorkspaceScope scope, ApprovalHandler approve = null,
            bool inheritEnvironment = false, Action<BackgroundCommand> background = null,
            bool collectOutput = false)
        {
            _scope = scope;
            _approve = approve;
            _inheritEnvironment = inheritEnvironment;
            _background = background;
            _collectOutput = collectOutput;
        }

        public string Name => "Shell";
        public string Description => "在工作目录内以 argv 方式执行命令（不经 shell）。危险命令被拒绝，风险命令需要用户批准；子进程不继承密钥。"
            + "长命令（构建、发布、测试）用 background=true：交给宿主在后台执行，完成或超时后以宿主消息回到本会话；"
            + "运行时的原生 shell 移到后台的进程随本轮结束被清理，不会回来。"
            + "面对大量文件或大数据时，优先写一段脚本在本地聚合处理、只把结果打印回来（别把每个大文件都读进上下文）；"
            + "大文件定向阅读用 ReadFile 的 offset/limit 与 pattern 参数"
            + (_collectOutput ? "，大输出会由工具输出压缩收编到缓存、按需用 ReadFile 取回。" : "。");
        public string ParamsSchema => "argv: string[]（必需；argv[0] 是可执行文件，例如 [\"dotnet\",\"build\"]）; cwd: string 可选，默认工作目录; "
            + "timeoutSeconds: number 可选，默认 60，最大 600（background=true 时是等待上限，默认 600，最大 3600）; "
            + "background: bool 可选，true=宿主后台执行并回调本会话（只有这个模式会回调）";
        public bool IsReadOnly => false;

        public async Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            var argv = args.StrList("argv");
            if (argv.Count == 0)
                return AgentToolResult.Failure(
                    "缺少参数 argv（字符串数组）。旧式 command 字符串已停用：请改为 [\"可执行文件\", \"参数\", ...]，不要依赖 shell。" +
                    "原生 shell 的 command 参数不是本工具的参数（那个工具在本会话永远被拒）。");

            var verdict = CommandPolicy.Classify(argv);
            if (verdict.Risk == CommandRisk.Denied)
                return AgentToolResult.Failure($"拒绝执行（{verdict.Reason}）：{string.Join(" ", argv)}");

            if (!_scope.TryResolve(args.Str("cwd"), out string workingDir, out string error, Name))
                return AgentToolResult.Failure(error);

            if (!Directory.Exists(workingDir))
                return AgentToolResult.Failure($"工作目录不存在：{args.Str("cwd")}");

            // cwd 受限不等于参数受限：findstr /s x C:\other\* 之类能读工作目录外的文件。
            // 越界的绝对路径参数一律按风险处理（无审批通道就不执行）。
            string outside = FirstOutsideArgument(argv);
            if (verdict.Risk == CommandRisk.Risky || outside != null)
            {
                string reason = verdict.Risk == CommandRisk.Risky
                    ? verdict.Reason
                    : $"参数引用工作目录之外：{outside}";
                string line = string.Join(" ", argv);
                if (_approve == null)
                    return AgentToolResult.Failure($"需要用户批准才能执行（{reason}）：{line}");
                var decision = _approve(new ApprovalRequest(ApprovalKind.SensitiveAction, Name, line, reason));
                if (decision == ApprovalDecision.Deny)
                    return AgentToolResult.Failure($"用户拒绝执行：{line}");
            }

            if (args.Bool("background", false) && _background == null)
                return AgentToolResult.Failure(
                    "本会话没有后台回调通道，background=true 不可用；请去掉 background 前台执行，或把命令拆小。");

            if (args.Bool("background", false))
            {
                int wait = Math.Clamp(args.Int("timeoutSeconds", BackgroundCommand.DefaultTimeoutSeconds),
                    5, BackgroundCommand.MaxTimeoutSeconds);
                BackgroundCommand command;
                try
                {
                    command = BackgroundCommand.Start(argv, workingDir,
                        Path.Combine(_scope.Root, ".openloop", "tmp", "background"), wait, _inheritEnvironment,
                        tempRoot: Path.Combine(_scope.Root, ".openloop", "tmp", "temp"));
                }
                catch (Exception ex)
                {
                    return AgentToolResult.Failure("后台启动失败：" + ex.Message);
                }

                _background(command);
                // 日志路径必须给出来：宿主通知一旦没送到（会话被删、进程重启），模型还能自己读输出，
                // 不必靠猜路径重跑一遍（实测重跑过一次 40 秒的测试）。
                // 用 Accepted 而不是 Success：受理不等于完成，不能让 ClaimGuard 把这句 ACK 当成「已执行」。
                return AgentToolResult.Accepted(
                    $"已交给宿主在后台执行（{command.Label}）。这是受理确认，不是执行结果："
                    + $"完成或超时（{wait} 秒）后会以宿主消息回到本会话（本轮还在跑就直接插进本轮，本轮已收尾则另起一轮）。"
                    + $"输出写到 {command.StdOutPath}，stderr 写到 {command.StdErrPath}。"
                    + "在结果回来之前，不要宣称命令已经成功。",
                    command.Label);
            }

            int timeoutSeconds = Math.Clamp(args.Int("timeoutSeconds", 60), 1, 600);
            return await ProcessRunner.RunAsync(argv, workingDir, timeoutSeconds, ct, _inheritEnvironment,
                _collectOutput ? CollectRetainChars : 6000,
                tempRoot: Path.Combine(_scope.Root, ".openloop", "tmp", "temp"));
        }

        /// <summary>参数里第一个越界的绝对路径；没有就返回 null。</summary>
        private string FirstOutsideArgument(IReadOnlyList<string> argv)
        {
            if (_scope.Unrestricted) return null;
            foreach (string arg in argv.Skip(1))
            {
                foreach (string candidate in PathCandidates(arg))
                {
                    if (IsRooted(candidate) && !_scope.Contains(candidate)) return candidate;
                }
            }
            return null;
        }

        /// <summary>一个参数里可能藏路径的写法：自身，以及 <c>--out=C:\x</c> 的等号右侧。</summary>
        private static IEnumerable<string> PathCandidates(string arg)
        {
            yield return arg;
            int eq = arg.IndexOf('=');
            if (eq > 0 && eq < arg.Length - 1) yield return arg[(eq + 1)..];
        }

        private static bool IsRooted(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length < 2) return false;
            if (value.StartsWith(@"\\", StringComparison.Ordinal)) return true;
            if (char.IsLetter(value[0]) && value[1] == ':' && value.Length > 2
                && (value[2] == '\\' || value[2] == '/')) return true;
            return !OperatingSystem.IsWindows() && value[0] == '/';
        }
    }
}
