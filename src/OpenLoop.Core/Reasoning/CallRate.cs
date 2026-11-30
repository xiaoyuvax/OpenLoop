namespace OpenLoop.Core.Reasoning
{
    /// <summary>
    /// 按模型记的调用频率：配置了「次/分」时在发请求前等到窗口里腾出位置。
    /// 频率只由用户在设置里手动填写，这里不做建议与回写。
    /// 只做本地记录与算术，不调模型、不发请求。
    /// </summary>
    public static class CallRate
    {
        /// <summary>窗口长度：一分钟。</summary>
        private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

        /// <summary>单次等待的上限：等待本身不该把一轮卡太久，超了下一圈再看。</summary>
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(5);

        /// <summary>等待循环的保险丝：极端情况（系统时钟跳变）不至于死循环。</summary>
        private const int MaxWaits = 120;

        private static readonly Dictionary<string, List<DateTime>> Calls = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> SkipUntil = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, CancellationTokenSource> SkipSignals = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> Limits = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, int> Waiting = new(StringComparer.OrdinalIgnoreCase);
        private static readonly object Gate = new();

        /// <summary>记一次真实发出的调用（发送前调用）。</summary>
        public static void Record(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            lock (Gate)
            {
                var calls = CallsFor(model);
                Prune(calls);
                calls.Add(DateTime.UtcNow);
            }
        }

        /// <summary>窗口内已经发出的调用次数（含刚发的那次）。</summary>
        public static int Count(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return 0;
            lock (Gate)
            {
                var calls = CallsFor(model);
                Prune(calls);
                return calls.Count;
            }
        }

        /// <summary>窗口里还能再发几次（&lt;=0 表示不限流或已用完）。</summary>
        public static int Remaining(string model, int perMinute)
        {
            if (perMinute <= 0 || string.IsNullOrWhiteSpace(model)) return 0;
            return Math.Max(0, perMinute - Count(model));
        }

        /// <summary>该模型最近一次实际生效的次/分（reasoner 每次发请求前记下）；0 = 不限流或还没发过。</summary>
        public static int PerMinute(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return 0;
            lock (Gate) return Limits.TryGetValue(model.Trim(), out int n) ? n : 0;
        }

        /// <summary>该模型当前是否正卡在本地限流等待里（界面据此把「工作中…」换成「限流中…」）。</summary>
        public static bool IsWaiting(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return false;
            lock (Gate) return Waiting.TryGetValue(model.Trim(), out int n) && n > 0;
        }

        /// <summary>跳过本地限流一段时间：用户明确要求立即发出，代价是可能触发上游 429。</summary>
        public static void Skip(string model, TimeSpan duration)
        {
            if (string.IsNullOrWhiteSpace(model) || duration <= TimeSpan.Zero) return;
            string key = model.Trim();
            lock (Gate)
            {
                SkipUntil[key] = DateTime.UtcNow + duration;
                // 正在等配额的请求立刻放行：换一个新的信号源，再取消旧的
                if (SkipSignals.TryGetValue(key, out var old))
                {
                    SkipSignals[key] = new CancellationTokenSource();
                    old.Cancel();
                }
            }
        }

        /// <summary>跳过的剩余时间；没跳过返回 <see cref="TimeSpan.Zero"/>。</summary>
        public static TimeSpan SkipRemaining(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return TimeSpan.Zero;
            lock (Gate)
            {
                string key = model.Trim();
                if (!SkipUntil.TryGetValue(key, out var until)) return TimeSpan.Zero;
                var left = until - DateTime.UtcNow;
                if (left <= TimeSpan.Zero)
                {
                    SkipUntil.Remove(key);
                    return TimeSpan.Zero;
                }
                return left;
            }
        }

        private static CancellationToken SkipToken(string key)
        {
            lock (Gate)
            {
                if (!SkipSignals.TryGetValue(key, out var cts))
                {
                    cts = new CancellationTokenSource();
                    SkipSignals[key] = cts;
                }
                return cts.Token;
            }
        }

        /// <summary>
        /// 发请求前的节流：窗口里已经打满 <paramref name="perMinute"/> 次就等到最早那次滑出窗口。
        /// <paramref name="perMinute"/> &lt;= 0 表示不限制，直接返回。
        /// 返回这次真的等了多少（没等为 <see cref="TimeSpan.Zero"/>）：调用方据此通报宿主「限流生效了」。
        /// 放行时在这里把本次调用一并登记（与检查同一把锁），调用方无需再调 <see cref="Record"/>。
        /// 用户点了「跳过限流」时正在进行的等待立刻结束，直接放行。
        /// </summary>
        public static async Task<TimeSpan> ThrottleAsync(string model, int perMinute, CancellationToken ct = default)
        {
            if (perMinute <= 0 || string.IsNullOrWhiteSpace(model)) return TimeSpan.Zero;

            string key = model.Trim();
            lock (Gate) Limits[key] = perMinute;

            var total = TimeSpan.Zero;
            bool waiting = false;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, SkipToken(key));
            try
            {
                for (int round = 0; round < MaxWaits; round++)
                {
                    TimeSpan wait;
                    lock (Gate)
                    {
                        var calls = CallsFor(key);
                        Prune(calls);
                        if (SkipUntil.TryGetValue(key, out var until) && until > DateTime.UtcNow)
                        {
                            calls.Add(DateTime.UtcNow);   // 跳过限流也记一次真实调用
                            break;
                        }
                        if (calls.Count < perMinute)
                        {
                            // 检查与登记在同一把锁里：并发会话不会同时看到「还没满」而一起越过阈值
                            calls.Add(DateTime.UtcNow);
                            break;
                        }
                        wait = calls[0] + Window - DateTime.UtcNow;
                    }
                    if (wait <= TimeSpan.Zero) continue;
                    if (wait > MaxWait) wait = MaxWait;
                    if (!waiting)
                    {
                        waiting = true;
                        lock (Gate) Waiting[key] = (Waiting.TryGetValue(key, out int n) ? n : 0) + 1;
                    }
                    try
                    {
                        await Task.Delay(wait, linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        break;   // 用户点了「跳过限流」：立刻放行
                    }
                    total += wait;
                }
            }
            finally
            {
                if (waiting)
                    lock (Gate)
                    {
                        int n = (Waiting.TryGetValue(key, out int current) ? current : 1) - 1;
                        if (n > 0) Waiting[key] = n;
                        else Waiting.Remove(key);
                    }
            }
            return total;
        }

        /// <summary>清掉一个模型的记录（测试与「用户改了频率设置」时用）。</summary>
        public static void Reset(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            string key = model.Trim();
            lock (Gate)
            {
                Calls.Remove(key);
                SkipUntil.Remove(key);
                Limits.Remove(key);
            }
        }

        private static List<DateTime> CallsFor(string model)
        {
            string key = model.Trim();
            if (!Calls.TryGetValue(key, out var calls))
            {
                calls = [];
                Calls[key] = calls;
            }
            return calls;
        }

        private static void Prune(List<DateTime> calls)
        {
            var cutoff = DateTime.UtcNow - Window;
            int drop = 0;
            while (drop < calls.Count && calls[drop] < cutoff) drop++;
            if (drop > 0) calls.RemoveRange(0, drop);
        }
    }
}
