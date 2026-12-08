namespace OpenLoop.Service.Sessions
{
    /// <summary>
    /// 会话类型的取值（<c>mode</c> 字段）。Bot 与 Worker 走同一套宿主与运行管线，
    /// 差别只在「会话建在哪里、给哪些工具、提示词多一段附录」（docs/DESIGN-BOT-MODE.md §3）。
    /// </summary>
    public static class SessionModes
    {
        public const string Worker = "worker";

        /// <summary>Bot 会话：每次启动新建、落盘到工作区、无协作/无会话互读。</summary>
        public const string Bot = "bot";

        public static bool IsBot(string mode)
            => string.Equals(mode, Bot, StringComparison.OrdinalIgnoreCase);
    }
}
