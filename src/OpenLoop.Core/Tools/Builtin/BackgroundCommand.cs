using System.Diagnostics;
using System.Text;
using OpenLoop.Core.Safety;

namespace OpenLoop.Core.Tools.Builtin
{
    /// <summary>
    /// 交给宿主后台执行的命令：进程跑在宿主进程里（不随一轮对话结束被清理），
    /// 输出落 .openloop/tmp/background；宿主等它结束或超时，再把结果作为宿主消息送回会话。
    /// </summary>
    public sealed class BackgroundCommand
    {
        public const int DefaultTimeoutSeconds = 600;
        public const int MaxTimeoutSeconds = 3600;
        private const int TailChars = 3000;

        private Process _process;
        private Task _pump;

        public string Label { get; private init; }
        public string StdOutPath { get; private init; }
        public string StdErrPath { get; private init; }
        public int TimeoutSeconds { get; private init; }
        /// <summary>开始时刻（Unix 毫秒）：界面算「已经跑了多久」用，跨进程也有效。</summary>
        public long StartedAtMs { get; private init; }

        /// <summary>发起这一条后台命令的轮次下标（<see cref="Session.Turns"/> 的下标，发起时记下）。
        /// 回调到达时会话可能已经空闲（那轮早就收尾）：回挂到这一轮显示，而不是另起一条堆在会话底部。
        /// 由宿主的 TrackBackground 在登记时写入（Start 不知道当前轮次）。</summary>
        public int OriginTurnIndex { get; set; } = -1;

        /// <summary>记录发起轮下标（供宿主的 TrackBackground 登记时调用）。</summary>
        public void AttachOrigin(int turnIndex) => OriginTurnIndex = Math.Max(0, turnIndex);

        public int Pid { get; private init; }

        /// <summary>等超时了但进程仍在跑：界面标记出来，清单里留到它真正退出。</summary>
        public bool TimedOut { get; private set; }

        /// <summary>被界面「强制结束」杀掉的：宿主据此跳过 TrackBackground 的重复回调。</summary>
        public bool Killed { get; private set; }

        public static BackgroundCommand Start(IReadOnlyList<string> argv, string workingDirectory,
            string logDirectory, int timeoutSeconds, bool inheritEnvironment = false, string tempRoot = null,
            int originTurnIndex = -1)
        {
            var psi = ProcessRunner.CreateStartInfo(argv, workingDirectory, inheritEnvironment, out string error, tempRoot);
            if (psi == null) throw new InvalidOperationException(error);

            Directory.CreateDirectory(logDirectory);
            string id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..4];
            string stdout = Path.Combine(logDirectory, id + ".out");
            string stderr = Path.Combine(logDirectory, id + ".err");

            var process = new Process { StartInfo = psi };
            process.Start();
            int pid = 0;
            try { pid = process.Id; } catch { }
            var command = new BackgroundCommand
            {
                Label = LabelOf(argv),
                StdOutPath = stdout,
                StdErrPath = stderr,
                TimeoutSeconds = Math.Clamp(timeoutSeconds, 5, MaxTimeoutSeconds),
                StartedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                Pid = pid,
                OriginTurnIndex = originTurnIndex,
                _process = process
            };
            command._pump = command.PumpAsync();
            return command;
        }

        /// <summary>等进程结束或超时，返回要作为宿主消息送回会话的文本。</summary>
        public async Task<string> WaitAsync()
        {
            long started = Environment.TickCount64;
            int? exit = null;
            bool timedOut = false;
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(TimeoutSeconds));
                await _process.WaitForExitAsync(timeout.Token);
                exit = _process.ExitCode;
            }
            catch (OperationCanceledException)
            {
                timedOut = true;
                TimedOut = true;
            }
            catch
            {
                // 进程句柄拿不到退出码（已回收）：按结束处理，输出照读
            }

            if (!timedOut)
            {
                try { await _pump.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
            }

            int seconds = (int)Math.Max(0, (Environment.TickCount64 - started) / 1000);
            string text = Describe(Label, exit, timedOut, seconds, ReadTail(StdOutPath), ReadTail(StdErrPath),
                Pid, StdOutPath, TimeoutSeconds);
            // 超时后进程还在跑：别 Dispose（会掐断输出泵，日志停在这一刻），交给泵在进程退出后回收
            if (!timedOut)
            {
                try { _process.Dispose(); } catch { }
            }
            return text;
        }

        /// <summary>超时后继续盯进程真正退出：宿主据此把清单项撤掉（结果不会再自动回报）。</summary>
        public async Task WaitForExitAsync()
        {
            try { await _process.WaitForExitAsync(); } catch { }
        }

        /// <summary>强制结束（界面「强制结束」菜单）：杀掉整个进程树并标记 Killed，
        /// 宿主据此跳过 TrackBackground 的自动回调（由 KillBackground 自己回报宿主消息）。</summary>
        public void Kill()
        {
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            }
            catch
            {
                // 进程已经退出或句柄失效：按已结束处理
            }
            Killed = true;
        }

        /// <summary>界面投影：标签、开始时刻、PID、超时标记、日志路径（跨进程只传这一份）。</summary>
        public BackgroundTaskView View() => new()
        {
            Label = Label,
            StartedAtMs = StartedAtMs,
            Pid = Pid,
            TimedOut = TimedOut,
            TimeoutSeconds = TimeoutSeconds,
            ElapsedMs = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - StartedAtMs),
            LogPath = StdOutPath
        };

        /// <summary>宿主消息正文：成败、耗时、输出尾部；超时明确说明命令还在跑、不会再自动回来。</summary>
        internal static string Describe(string label, int? exit, bool timedOut, int seconds,
            string stdout, string stderr, int pid, string logPath, int timeoutSeconds)
        {
            var sb = new StringBuilder();
            sb.Append("【后台回调】").Append(label).AppendLine();
            if (timedOut)
                sb.Append($"超时：等待 {timeoutSeconds} 秒仍未结束，命令继续在后台运行");
            else
                sb.Append(exit is { } code
                    ? $"已结束：exit={code}，用时 {seconds} 秒"
                    : $"已结束（退出码未知），用时 {seconds} 秒");
            if (pid > 0) sb.Append($"（PID {pid}）");
            sb.AppendLine("。");
            if (timedOut) sb.AppendLine($"日志：{logPath}（结果不会再自动回到本会话）");

            if (!string.IsNullOrWhiteSpace(stdout)) sb.AppendLine("--- stdout 尾部 ---").AppendLine(stdout.TrimEnd());
            if (!string.IsNullOrWhiteSpace(stderr)) sb.AppendLine("--- stderr 尾部 ---").AppendLine(stderr.TrimEnd());
            if (string.IsNullOrWhiteSpace(stdout) && string.IsNullOrWhiteSpace(stderr)) sb.AppendLine("（没有输出）");
            return sb.ToString().TrimEnd();
        }

        private static string LabelOf(IReadOnlyList<string> argv)
        {
            string label = string.Join(" ", argv);
            return label.Length <= 300 ? label : label[..300] + "…";
        }

        private async Task PumpAsync()
        {
            try
            {
                await using var output = new FileStream(StdOutPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                await using var error = new FileStream(StdErrPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                await Task.WhenAll(
                    _process.StandardOutput.BaseStream.CopyToAsync(output),
                    _process.StandardError.BaseStream.CopyToAsync(error));
            }
            catch
            {
                // 输出写不下去不影响进程本身：收尾时按已写出的部分回报
            }
        }

        private static string ReadTail(string path)
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                long start = Math.Max(0, file.Length - TailChars);
                file.Seek(start, SeekOrigin.Begin);
                var buffer = new byte[file.Length - start];
                int read = 0;
                while (read < buffer.Length)
                {
                    int n = file.Read(buffer, read, buffer.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                return read == 0 ? "" : TextCodec.Decode(buffer.AsSpan(0, read).ToArray()).Text;
            }
            catch
            {
                return "";
            }
        }
    }

    /// <summary>后台命令的界面投影（快照里带这一份，不把进程对象送出去）。</summary>
    public sealed class BackgroundTaskView
    {
        public string Label { get; set; }
        public long StartedAtMs { get; set; }
        public int Pid { get; set; }
        public bool TimedOut { get; set; }
        public int TimeoutSeconds { get; set; }
        public long ElapsedMs { get; set; }
        public string LogPath { get; set; }

        /// <summary>内部工具（如协作监测）：没有进程/日志路径，界面只显示进度，不给「强制结束」。</summary>
        public bool Internal { get; set; }
    }
}
