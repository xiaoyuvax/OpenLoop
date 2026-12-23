using AntdUI;

namespace OpenLoop.App
{
    /// <summary>弹通知并同时记进 <see cref="NotificationLog"/>：闪过去之后还能从「通知记录」回看。</summary>
    internal static class AppNotify
    {
        public static void Show(Form owner, string title, string text, bool error,
            Func<bool> open = null, TType type = TType.Info, string source = null)
            => Toast(owner, title, text, error, type, TAlignFrom.TR, null, error ? 12 : 10, open, source);

        public static void success(Form owner, string title, string text, TAlignFrom align, Font font, int? time)
            => Toast(owner, title, text, false, TType.Success, align, font, time, null, null);

        public static void info(Form owner, string title, string text, TAlignFrom align, Font font, int? time)
            => Toast(owner, title, text, false, TType.Info, align, font, time, null, null);

        public static void warn(Form owner, string title, string text, TAlignFrom align, Font font, int? time)
            => Toast(owner, title, text, true, TType.Warn, align, font, time, null, null);

        public static void error(Form owner, string title, string text, TAlignFrom align, Font font, int? time)
            => Toast(owner, title, text, true, TType.Error, align, font, time, null, null);

        internal static string RollbackFailureText(IReadOnlyList<OpenLoop.Service.Source.Iteration.Step> steps)
        {
            string detail = OpenLoop.Service.Source.IterationRunner.RollbackFailureDetail(steps);
            if (detail.Length == 0) return Localization.T("状态: 退回失败");
            // 只有真正的 409 busy 才提示「等这一轮跑完」：5xx / 连接失败照实显示 detail（F-5a627be8）
            if (detail.Contains("busy", StringComparison.OrdinalIgnoreCase)
                && detail.Contains("409", StringComparison.Ordinal))
                return Localization.T("worker 忙就等这一轮跑完再试。");
            return detail;
        }

        /// <summary>
        /// 本地限流拦下了一次请求：告诉用户限流正在生效、拦了多久、在哪儿能关掉。
        /// 不做成「是/否」弹框（限流可能每分钟都发生），但保留在通知记录里可回看。
        /// </summary>
        public static void Throttled(Form owner, string source, string model, int perMinute, int waitedMs)
        {
            string text = string.Format(Localization.T("限流生效：该模型每分钟最多 {0} 次，本次为此等待了 {1} 秒。不需要限流可在设置 → 模型属性里把「调用频率」改成 0。"),
                perMinute, Math.Max(0.1, Math.Round(waitedMs / 1000.0, 1)));
            Toast(owner, Localization.T("限流生效"), text, true, TType.Warn, TAlignFrom.TR, null, 12, null, source);
        }

        /// <summary>
        /// 安全审查有中低等级结论：只告知、不弹「是/否」，用户到记忆账本「安全审查」栏处置。
        /// 与限流通知同一套（记录保留，不带「打开会话」跳转）。
        /// </summary>
        public static void Security(Form owner, string source, string text)
        {
            string body = string.IsNullOrWhiteSpace(text)
                ? Localization.T("SecurityReviewNoticeBody")
                : text;
            Toast(owner, Localization.T("SecurityReviewNotice"), body, true, TType.Warn, TAlignFrom.TR, null, 14, null, source);
        }

        private static void Toast(Form owner, string title, string text, bool error, TType type,
            TAlignFrom align, Font font, int? time, Func<bool> open, string source)
        {
            NotificationLog.Add(title, text, error, source, open);
            if (owner == null || owner.IsDisposed) return;

            var config = new Notification.Config(owner,
                string.IsNullOrEmpty(source) ? title : source + " · " + title,
                text, type, align, font, time ?? 6);
            var links = new List<Notification.IConfigControl>();
            if (open != null)
                links.Add(new Notification.ConfigLink(Localization.T("打开会话"), () =>
                {
                    open();
                    return false;
                }));
            links.Add(new Notification.ConfigLink(Localization.T("查看记录"), () =>
            {
                NotificationsForm.ShowLog(owner);
                return false;
            }));
            if (links.Count > 0) config.Links = links.ToArray();
            Notification.open(config);
        }
    }
}
