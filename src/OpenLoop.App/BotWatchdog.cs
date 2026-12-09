using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Worker;

namespace OpenLoop.App
{
    /// <summary>
    /// Bot 看门狗（docs/DESIGN-BOT-MODE.md §5.2）：Bot 是无人值守的，出问题时没人按停止键，
    /// **重启是最后一道自愈**——把这一轮判死、重开干净的会话。
    ///
    /// 与 A 侧的静默自愈分工：A 的 <c>SweepSilence</c> 是**轮内**自愈（断连接、插「继续」、软打断收尾），
    /// 不换会话；这里是**进程级**兜底——轮内那套没能把它救回来时才重启本壳。
    ///
    /// 判据（账本可演进）：
    /// - 停滞：running 且既无真实输出也无状态通报超过 <c>guard.bot_stall</c>（默认 30 分钟）
    /// - 发呆/空转：连续 <c>guard.bot_idle_rounds</c> 轮（默认 3）步数为 0 且正文为空
    /// - 连续失败：连续 <c>guard.bot_restart_max</c> 次重启后停止自愈，交给托盘标红（反复重启说明配置有问题）
    /// </summary>
    internal sealed class BotWatchdog : IDisposable
    {
        private const int StallSecondsDefault = 1800;
        private const int IdleRoundsDefault = 3;
        private const int RestartMaxDefault = 3;

        private readonly string _workspace;
        private readonly string _sessionId;
        private readonly Action _restart;
        private readonly Action<string> _notify;
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30_000 };
        private int _restarts;
        private int _idleRounds;
        private DateTime _lastSeenRunningAt = DateTime.MinValue;
        private bool _tripped;

        /// <param name="restart">重启动作（由 BotShell 提供的进程重启/重开会话）。</param>
        /// <param name="notify">给用户看的提示（托盘气泡 / 会话宿主提示）。</param>
        public BotWatchdog(string workspace, string sessionId, Action restart, Action<string> notify)
        {
            _workspace = workspace ?? "";
            _sessionId = sessionId ?? "";
            _restart = restart;
            _notify = notify;
            _timer.Tick += (_, _) => Check();
        }

        public void Start() => _timer.Start();

        public void Dispose()
        {
            _timer.Stop();
            _timer.Dispose();
        }

        /// <summary>用户动了会话（发消息/停止）时清零连续计数，与静默自愈同一口径。</summary>
        public void UserActed()
        {
            _idleRounds = 0;
            _lastSeenRunningAt = DateTime.MinValue;
        }

        /// <summary>
        /// 由宿主在收到快照时调用：running/idle、最近一轮是否有产出、是否失败。
        /// 判据只看这里给的三样，不再自己轮询业务接口。
        /// </summary>
        public void Observe(string state, int lastSteps, bool lastAnswered, bool failed)
        {
            if (_tripped) return;

            bool running = string.Equals(state, "running", StringComparison.OrdinalIgnoreCase);
            if (running)
            {
                if (_lastSeenRunningAt == DateTime.MinValue) _lastSeenRunningAt = DateTime.UtcNow;
                // 有产出就重置停滞计时（工具在跑、思维链/正文在动都算）
                if (lastSteps > 0 || lastAnswered) _lastSeenRunningAt = DateTime.UtcNow;
                return;
            }

            // 不在跑：判「发呆/空转」与「连续失败」
            _lastSeenRunningAt = DateTime.MinValue;
            if (failed)
            {
                _idleRounds++;
            }
            else if (lastSteps == 0 && !lastAnswered)
            {
                _idleRounds++;
            }
            else
            {
                _idleRounds = 0;
            }

            if (_idleRounds >= Guard<int>("guard.bot_idle_rounds", IdleRoundsDefault))
            {
                Trip("连续 " + _idleRounds + " 轮没有产出（发呆/空转）");
            }
        }

        private void Check()
        {
            if (_tripped) return;
            int stall = Guard<int>("guard.bot_stall", StallSecondsDefault);
            if (stall <= 0) return;
            if (_lastSeenRunningAt == DateTime.MinValue) return;
            if ((DateTime.UtcNow - _lastSeenRunningAt).TotalSeconds < stall) return;
            Trip($"超过 {stall / 60} 分钟没有任何输出（长时间无响应）");
        }

        /// <summary>判定需要重启：提示用户后重启本壳（重启即开新会话，§5.1）。</summary>
        private void Trip(string reason)
        {
            int max = Guard<int>("guard.bot_restart_max", RestartMaxDefault);
            if (_restarts >= max)
            {
                if (_tripped) return;
                _tripped = true;
                AppLog.Error($"Bot 已连续自愈 {_restarts} 次仍失败，停止自启：{reason}");
                _notify?.Invoke($"Bot 反复出问题（{reason}），已连续重启 {_restarts} 次，停止自愈；请检查配置。");
                return;
            }

            _restarts++;
            _idleRounds = 0;
            _lastSeenRunningAt = DateTime.MinValue;
            AppLog.Warn($"Bot 自愈第 {_restarts}/{max} 次：{reason}");
            _notify?.Invoke($"Bot {reason}，正在重启（第 {_restarts}/{max} 次）。");
            try { _restart?.Invoke(); }
            catch (Exception ex) { AppLog.Error("Bot 重启失败", ex); }
        }

        /// <summary>读账本里的 guard 值；读不到用默认（Bot 可能没有 I，所以只能本地读）。</summary>
        private T Guard<T>(string id, T fallback)
        {
            try
            {
                var ledger = OpenLoop.Core.Store.Ledger.Open(_workspace);
                var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                int value = OpenLoop.Core.Store.FeatureCatalog.ValueOf(ledger.Current, features, id, -1);
                if (value < 0) return fallback;
                return (T)Convert.ChangeType(value, typeof(T));
            }
            catch
            {
                return fallback;
            }
        }
    }
}
