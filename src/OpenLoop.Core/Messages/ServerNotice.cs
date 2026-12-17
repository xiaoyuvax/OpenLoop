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

        /// <summary>
        /// 停止轮次给人看的正文（Worker / Loop 两侧共用这一份口径）。
        /// 护栏柔性收尾的说明带着原因与已执行步骤，是用户判断「要不要继续、要不要换模型」的唯一依据，
        /// 不能像「（已停止）」那样被换成一句状态——2026-12-09 实测：上游网关连续 8 次连接失败的说明
        /// 被收尾逻辑换成「（已停止）」，用户只看到「无用户干预、无报错地停了」。
        /// 纯状态提示（「（已停止）」这类）仍然保留已经流出来的正文，两者都没有才补一句祝「（已停止）」。
        /// </summary>
        public static string StoppedAnswer(string finalAnswer, string streamed = null, bool superseded = false)
        {
            string kept = streamed ?? "";
            if (!string.IsNullOrEmpty(finalAnswer) && finalAnswer.TrimStart().StartsWith(GuardStopped, StringComparison.Ordinal))
                return finalAnswer;
            if (string.IsNullOrWhiteSpace(finalAnswer) || IsNotice(finalAnswer))
                return string.IsNullOrWhiteSpace(kept) ? (superseded ? "" : Stopped) : kept;
            return finalAnswer;
        }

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

        /// <summary>
        /// 免费额度耗尽：重试只会一直撞同一堵墙，交给宿主走 ConnMan 换节点自愈。
        /// 含每日/窗口额度耗尽（实测 AMD 中转 429 回 "Daily usage limit exceeded: at most 5 pts per day"，
        /// 与 provider.free-limit 同一性质：等窗口重置才有额度，退避重试只是空转）。
        /// </summary>
        private static readonly string[] FreeLimitSignals =
        [
            "provider.free-limit", "free-limit", "free_limit", "free limit",
            "free usage limit", "免费额度", "daily usage limit", "usage limit exceeded"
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

        /// <summary>
        /// 连续失败护栏：同一会话同一模型连着失败，或同一段很长的重置窗口内反复撞墙，都该给用户一个明确结论，
        /// 而不是静默重试/让用户连点「继续」。计数与判定集中在这里，Worker 与 Loop 两侧共用同一口径。
        /// </summary>
        public static class FailureGate
        {
            /// <summary>连续失败到这个次数就建议换模型。</summary>
            public const int SuggestSwitchAfter = 3;
            /// <summary>同一长重置窗口内手动「继续」到这个次数就拦下，提示等待/换模型。</summary>
            public const int StopContinueAfter = 3;
            /// <summary>超过这个时长视为「长重置窗口」（等不起，换模型或等窗口过）。</summary>
            public static readonly TimeSpan LongWindow = TimeSpan.FromHours(1);

            private sealed class Record
            {
                public string Model = "";
                public int Consecutive;
                public string Window = "";
                public int WindowAttempts;
            }

            private static readonly Dictionary<string, Record> Records = new(StringComparer.OrdinalIgnoreCase);
            private static readonly object Sync = new();

            /// <summary>失败轮收尾调用：返回 true 表示本轮达到「建议换模型」阈值（只报一次）。</summary>
            public static bool RecordFailure(string session, string model, string failureText)
            {
                if (string.IsNullOrWhiteSpace(session)) return false;
                lock (Sync)
                {
                    if (!Records.TryGetValue(session, out var record))
                        Records[session] = record = new Record();
                    if (!string.Equals(record.Model, model ?? "", StringComparison.Ordinal))
                    {
                        record.Model = model ?? "";
                        record.Consecutive = 0;
                        record.Window = "";
                        record.WindowAttempts = 0;
                    }
                    record.Consecutive++;
                    if (TryParseRetryHint(failureText, out var wait) && wait >= LongWindow)
                    {
                        string window = wait.TotalHours.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                        if (!string.Equals(record.Window, window, StringComparison.Ordinal))
                        {
                            record.Window = window;
                            record.WindowAttempts = 0;
                        }
                        record.WindowAttempts++;
                    }
                    return record.Consecutive == SuggestSwitchAfter;
                }
            }

            /// <summary>成功轮调用：连续失败清零（重置窗口计数也一起清，成功说明窗口已过或换了模型）。</summary>
            public static void RecordSuccess(string session)
            {
                if (string.IsNullOrWhiteSpace(session)) return;
                lock (Sync) Records.Remove(session);
            }

            /// <summary>失败文案是否声明了一个「等不起」的长重置窗口（≥1 小时）。</summary>
            public static bool HasLongWindow(string failureText)
                => TryParseRetryHint(failureText, out var wait) && wait >= LongWindow;

            /// <summary>
            /// 壳侧「继续」护栏：按对话历史从最近往前数，末尾连续的额度失败若都带长重置窗口且达到阈值，
            /// 就拦下这一条「继续」。壳与 A/I 是不同进程，共用不了静态计数，只能按已落盘的轮次文本判。
            /// assistantTexts 必须按时间从新到旧排列。
            /// 免费额度耗尽（provider.free-limit）是例外：它的自愈就是不停地发「继续」重新打一次模型，
            /// 宿主与用户发的「继续」都是恢复动作，不能拦（拦下等于掐断 ConnMan 换节点后的恢复）。
            /// </summary>
            public static bool ShouldBlockContinueFromHistory(IEnumerable<string> assistantTexts)
            {
                int count = 0;
                foreach (string text in assistantTexts)
                {
                    if (!IsQuotaFailure(text) || !HasLongWindow(text)) break;
                    // 免费额度耗尽（provider.free-limit）不拦：它的自愈链路就是「换节点 → 再发一条‘继续’」，
                    // 宿主自动发的与用户手点的都是恢复动作，拦下等于把自愈掐断（用户反馈 2026-12-06）。
                    if (IsFreeLimit(text)) return false;
                    if (++count >= StopContinueAfter) return true;
                }
                return false;
            }

            /// <summary>被拦下时给用户看的明确提示（F-dd9737c1）。</summary>
            public const string ContinueBlockedText =
                "额度窗口未重置：上游建议很久以后才能重试，继续发送只会撞同一堵墙。建议等窗口重置，或用底部模型下拉换一个模型再试。";
        }
    }
}
