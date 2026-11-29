namespace OpenLoop.App
{
    using System;
    using System.IO;
    using System.Linq;
    using System.Windows.Forms;

    /// <summary>
    /// UI 线程心跳留痕：每 5 秒同步写一行时间戳到 logs/ui-heartbeat-&lt;日期&gt;.log。
    /// 壳「未响应」（AppHang，UI 线程卡死）不会留下任何异常记录——启动时对比心跳就能圈出卡死区间。
    /// 心跳必须挂在 UI 线程计时器上：UI 卡死它就停，后台线程写的心跳没有这个性质。
    /// 文件体量控制：每天滚动一份，只留最近 7 天（hang 排查的价值只在最近几次会话）。
    /// </summary>
    internal static class UiHeartbeat
    {
        private const int IntervalSeconds = 5;
        private const int KeepDays = 7;
        /// <summary>超过这个间隔没心跳就视为上次会话异常结束（留出几倍的抖动余量）。</summary>
        private static readonly TimeSpan HangThreshold = TimeSpan.FromSeconds(IntervalSeconds * 6);

        private static readonly object Sync = new();
        private static Timer _timer;
        private static string _date = "";

        private static string Dir => Path.Combine(OpenLoop.Service.Runtime.AppPaths.DataRoot, "logs");
        private static string CurrentPath => Path.Combine(Dir, $"ui-heartbeat-{DateTime.Now:yyyyMMdd}.log");

        /// <summary>主窗体建好后启动；顺带把上一次会话末尾的卡死区间写进 exit.log，并清掉过期文件。</summary>
        internal static void Start()
        {
            ReportPreviousGap();
            PruneOld();
            _timer = new Timer { Interval = IntervalSeconds * 1000 };
            _timer.Tick += (_, _) => Beat();
            _timer.Start();
        }

        /// <summary>正常退出也补一行心跳，别把「关得干脆」误判成卡死。</summary>
        internal static void Stop()
        {
            _timer?.Dispose();
            _timer = null;
            Beat();
        }

        private static void Beat()
            => UiTiming.Measure("UI 心跳写盘", () =>
            {
                try
                {
                    lock (Sync)
                    {
                        Directory.CreateDirectory(Dir);
                        File.AppendAllText(CurrentPath,
                            $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} [pid {Environment.ProcessId}]{Environment.NewLine}");
                    }
                }
                catch
                {
                    // 心跳失败不影响运行
                }
            });

        /// <summary>
        /// 逐条对比上次会话的心跳：任何一处断档超过阈值都算一段界面卡死，把区间写进 exit.log。
        /// 只看最后一行会漏掉会话中段恢复过来的卡死；正常退出会补一行心跳，末次断档由下面的兜底覆盖。
        /// </summary>
        private static void ReportPreviousGap()
        {
            try
            {
                var today = CurrentPath;
                if (!File.Exists(today)) return;
                DateTimeOffset? prev = null, last = null;
                foreach (string line in File.ReadLines(today))
                {
                    if (line.Length < 23 || !DateTimeOffset.TryParse(
                            line.AsSpan(0, 23).TrimEnd(), out var at)) continue;
                    last = at;
                    if (prev is { } p && at - p >= HangThreshold)
                        ExitTrace.Write($"上次会话 UI 心跳在 {p:HH:mm:ss} → {at:HH:mm:ss} 之间断了 {(at - p).TotalMinutes:0} 分钟：期间发生过界面卡死（未响应）");
                    prev = at;
                }
                // 最后一条距今超过阈值：上次会话末尾卡住后没能正常收尾（正常退出会补一行心跳，不会落到这里）
                if (last is { } l && DateTimeOffset.Now - l >= HangThreshold)
                    ExitTrace.Write($"上次会话 UI 心跳停在 {l:HH:mm:ss}（距本次启动 {(DateTimeOffset.Now - l).TotalMinutes:0} 分钟）：期间发生过界面卡死（未响应）");
            }
            catch
            {
                // 留痕失败不影响启动
            }
        }

        /// <summary>只留最近 KeepDays 天的心跳文件：留痕的价值只在最近几次会话，别让 logs 无限长。</summary>
        private static void PruneOld()
        {
            try
            {
                var cutoff = DateTime.Today.AddDays(-(KeepDays - 1));
                string todayName = Path.GetFileNameWithoutExtension(CurrentPath);
                foreach (string file in Directory.EnumerateFiles(Dir, "ui-heartbeat-*.log"))
                {
                    // 文件名即日期：「ui-heartbeat-」13 个字符，日期从第 13 位起（此前取 Substring(12,8)
                    // 连字符进去永远解析失败，每次启动把所有日期文件连当天的都删了，卡死留痕全被抹掉）
                    string name = Path.GetFileNameWithoutExtension(file);
                    if (name == todayName) continue;
                    if (!DateTime.TryParseExact(
                            name.Length >= 21 ? name.Substring(13, 8) : "", "yyyyMMdd",
                            null, System.Globalization.DateTimeStyles.None, out var day)
                        || day < cutoff)
                        File.Delete(file);
                }
            }
            catch
            {
                // 清理失败不影响运行
            }
        }
    }
}
