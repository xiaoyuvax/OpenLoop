namespace OpenLoop.Core.Messages
{
    /// <summary>
    /// 服务端/网络状态文案。轮次正文里写它是给用户看的，不是模型说过的话，
    /// 拼下一轮上下文时必须剔掉，否则「free-limit」「连接超时」会被当成 AI 回复喂回去。
    /// </summary>
    public static class ServerNotice
    {
        public const string FailedPrefix = "执行失败：";
        public const string Stopped = "（已停止）";

        /// <summary>没有正文的轮次在界面上留下的说明（壳补的，不是模型说的话）。</summary>
        public const string BlankTurn = "（本轮没有产出正文";

        /// <summary>落盘时这一轮还在跑、进程随后崩掉：读回来标出「没跑完」，别当成完整回答。</summary>
        public const string Interrupted = "（进程中断，这一轮没有跑完";

        /// <summary>护栏柔性收尾的答复前缀：用户看得见进度，但不是模型说的话，不回灌上下文。</summary>
        public const string GuardStopped = "（本轮提前收尾）";

        public static bool IsNotice(string text)
            => !string.IsNullOrEmpty(text)
               && (text.StartsWith(FailedPrefix, StringComparison.Ordinal)
                   || text.StartsWith(Stopped, StringComparison.Ordinal)
                   || text.StartsWith(BlankTurn, StringComparison.Ordinal)
                   || text.StartsWith(Interrupted, StringComparison.Ordinal)
                   || text.StartsWith(GuardStopped, StringComparison.Ordinal));

        /// <summary>额度/限流类失败的常见信号：各家没有统一错误码，只能靠错误文本启发式。</summary>
        private static readonly string[] QuotaSignals =
        [
            "provider.free-limit", "429", "402", "rate limit", "too many requests",
            "quota", "usage limit", "insufficient", "credits", "payment required",
            "额度", "余额"
        ];

        /// <summary>这一轮失败是否属于额度/限流（429、402、余额不足、免费额度等）。</summary>
        public static bool IsQuotaFailure(string text)
            => !string.IsNullOrEmpty(text)
               && text.StartsWith(FailedPrefix, StringComparison.Ordinal)
               && LooksQuota(text);

        /// <summary>只看错误文案本身是否属于额度/限流（不带「执行失败：」前缀也能判）。</summary>
        public static bool LooksQuota(string text)
            => !string.IsNullOrEmpty(text)
               && QuotaSignals.Any(signal => text.Contains(signal, StringComparison.OrdinalIgnoreCase));

        /// <summary>免费额度耗尽：重试只会一直撞同一堵墙，交给宿主走 ConnMan 换节点自愈。</summary>
        private static readonly string[] FreeLimitSignals =
        [
            "provider.free-limit", "free-limit", "free_limit", "free limit",
            "free usage limit", "免费额度"
        ];

        /// <summary>瞬时限流信号：模型并发打满/上游排队，等一会儿再来就行（429、at capacity、overloaded）。</summary>
        private static readonly string[] RateLimitSignals =
        [
            "rate limit", "rate_limit", "too many requests", "at capacity", "overloaded"
        ];

        /// <summary>HTTP 429 作为独立数字出现才算限流（避免把「上下文 42900 tokens」之类当成限流）。</summary>
        private static readonly System.Text.RegularExpressions.Regex RateLimitCode =
            new(@"(?<!\d)429(?!\d)", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>免费额度耗尽（不是瞬时限流）：这一类重试没用。</summary>
        public static bool IsFreeLimit(string text)
            => !string.IsNullOrEmpty(text)
               && FreeLimitSignals.Any(signal => text.Contains(signal, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// 瞬时限流（429 / 并发打满 / 上游排队）：按指数退避重试到好，不该判这一轮失败。
        /// 免费额度耗尽不算在内——它要交给 ConnMan 换节点。
        /// </summary>
        public static bool LooksRateLimited(string text)
            => !string.IsNullOrEmpty(text)
               && !IsFreeLimit(text)
               && (RateLimitCode.IsMatch(text)
                   || RateLimitSignals.Any(signal => text.Contains(signal, StringComparison.OrdinalIgnoreCase)));

        /// <summary>
        /// 模型拒绝图片输入（400 does not support image input / vision-capable 等）：剥掉附件重发即可，
        /// 不是鉴权/额度问题。各家网关文案不一，只能按信号判断。
        /// </summary>
        private static readonly string[] ImageUnsupportedSignals =
        [
            "does not support image", "image input", "image content", "vision-capable",
            "vision capable", "不支持图片", "不支持图像", "图片输入", "图像输入"
        ];

        public static bool LooksImageUnsupported(string text)
            => !string.IsNullOrEmpty(text)
               && ImageUnsupportedSignals.Any(signal => text.Contains(signal, StringComparison.OrdinalIgnoreCase));

        /// <summary>失败文案末尾的等待提示：「（上游建议 21.7 小时后重试）」。格式只在这一处定义。</summary>
        private static readonly System.Text.RegularExpressions.Regex RetryHintPattern = new(
            @"（上游建议\s*(\d+(?:\.\d+)?)\s*(秒|分钟|小时|天)后重试）",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>把上游给的等待时长写成人能读的一段：不足 1 分钟按秒，其余按分/时/天，保留一位小数。</summary>
        public static string RetryHint(TimeSpan wait)
        {
            if (wait <= TimeSpan.Zero) return "";
            string number;
            string unit;
            if (wait.TotalDays >= 1)
            {
                number = wait.TotalDays.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                unit = "天";
            }
            else if (wait.TotalHours >= 1)
            {
                number = wait.TotalHours.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                unit = "小时";
            }
            else if (wait.TotalMinutes >= 1)
            {
                number = wait.TotalMinutes.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                unit = "分钟";
            }
            else
            {
                number = Math.Ceiling(wait.TotalSeconds)
                    .ToString("0", System.Globalization.CultureInfo.InvariantCulture);
                unit = "秒";
            }

            return $"（上游建议 {number} {unit}后重试）";
        }

        /// <summary>
        /// 从失败文案里取上游建议的等待时长（<see cref="RetryHint"/> 写的格式）。
        /// 宿主据此判「该等」还是「该停」：免费额度按天重置时等不起，直接停。
        /// </summary>
        public static bool TryParseRetryHint(string text, out TimeSpan wait)
        {
            wait = TimeSpan.Zero;
            if (string.IsNullOrEmpty(text)) return false;
            var match = RetryHintPattern.Match(text);
            if (!match.Success) return false;
            if (!double.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double value))
                return false;
            wait = match.Groups[2].Value switch
            {
                "秒" => TimeSpan.FromSeconds(value),
                "分钟" => TimeSpan.FromMinutes(value),
                "小时" => TimeSpan.FromHours(value),
                _ => TimeSpan.FromDays(value)
            };
            return wait > TimeSpan.Zero;
        }
    }
}
