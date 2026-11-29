namespace OpenLoop.Core.Reasoning
{
    /// <summary>
    /// 按模型记的调用频率。两件事共用同一份记录：
    /// 1）限流：配置了「次/分」时在发请求前等到窗口里腾出位置；
    /// 2）429 之后的复盘：回头数窗口里实际打了几次，算出一个建议值给用户确认。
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

        /// <summary>建议值的保守系数：被限流的那个频率打八折，留出突发余量。</summary>
        private const double SafetyFactor = 0.8;

        private static readonly Dictionary<string, List<DateTime>> Calls = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DateTime> ThrottledAt = new(StringComparer.OrdinalIgnoreCase);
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

        /// <summary>记一次「被接口以限流拒绝」（429 / too many requests）。</summary>
        public static void NoteThrottled(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            lock (Gate) ThrottledAt[model.Trim()] = DateTime.UtcNow;
        }

        /// <summary>窗口内已经发出的调用次数（含刚被拒的那次）。</summary>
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

        /// <summary>
        /// 429 之后回头分析：取被拒时刻往前一分钟内实际发出的次数，减掉被拒的那次，打八折。
        /// 没有记录（进程刚起 / 被拒前一次都没发）返回 0，表示分析不出建议。
        /// </summary>
        public static int Suggest(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return 0;
            lock (Gate)
            {
                if (!ThrottledAt.TryGetValue(model.Trim(), out var at)) return 0;
                if (!Calls.TryGetValue(model.Trim(), out var calls) || calls.Count == 0) return 0;

                int inWindow = calls.Count(t => at - t <= Window && t <= at);
                int usable = inWindow - 1;   // 被拒的那一次不算「能用的频率」
                if (usable <= 0) return 0;
                int suggested = (int)Math.Floor(usable * SafetyFactor);
                return Math.Max(1, suggested);
            }
        }

        /// <summary>
        /// 发请求前的节流：窗口里已经打满 <paramref name="perMinute"/> 次就等到最早那次滑出窗口。
        /// <paramref name="perMinute"/> &lt;= 0 表示不限制，直接返回。
        /// 返回这次真的等了多少（没等为 <see cref="TimeSpan.Zero"/>）：调用方据此通报宿主「限流生效了」。
        /// </summary>
        public static async Task<TimeSpan> ThrottleAsync(string model, int perMinute, CancellationToken ct = default)
        {
            if (perMinute <= 0 || string.IsNullOrWhiteSpace(model)) return TimeSpan.Zero;

            var total = TimeSpan.Zero;
            for (int round = 0; round < MaxWaits; round++)
            {
                TimeSpan wait;
                lock (Gate)
                {
                    var calls = CallsFor(model);
                    Prune(calls);
                    if (calls.Count < perMinute) break;
                    wait = calls[0] + Window - DateTime.UtcNow;
                }
                if (wait <= TimeSpan.Zero) continue;
                if (wait > MaxWait) wait = MaxWait;
                await Task.Delay(wait, ct).ConfigureAwait(false);
                total += wait;
            }
            return total;
        }

        /// <summary>清掉一个模型的记录（测试与「用户改了频率设置」时用）。</summary>
        public static void Reset(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            lock (Gate)
            {
                Calls.Remove(model.Trim());
                ThrottledAt.Remove(model.Trim());
            }
        }

        /// <summary>错误文案里带的建议值：限流失败时由推理通道追加，宿主据此问用户要不要回写。</summary>
        public const string SuggestionMarker = "建议把该模型的调用频率限制设为";

        /// <summary>拼给用户看的建议片段（跟着错误文案一起走）。</summary>
        public static string SuggestionText(int perMinute)
            => perMinute > 0 ? $"{SuggestionMarker} {perMinute} 次/分" : "";

        /// <summary>从错误文案里读回建议值；读不到返回 0。</summary>
        public static int ReadSuggestion(string errorText)
        {
            if (string.IsNullOrWhiteSpace(errorText)) return 0;
            int at = errorText.IndexOf(SuggestionMarker, StringComparison.Ordinal);
            if (at < 0) return 0;
            int i = at + SuggestionMarker.Length;
            while (i < errorText.Length && !char.IsDigit(errorText[i])) i++;
            int start = i;
            while (i < errorText.Length && char.IsDigit(errorText[i])) i++;
            return i > start && int.TryParse(errorText[start..i], out int value) && value > 0 ? value : 0;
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
