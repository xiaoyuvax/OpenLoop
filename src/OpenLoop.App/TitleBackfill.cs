namespace OpenLoop.App
{
    /// <summary>
    /// 打开旧会话时补一次标题的去重闸：每个会话本进程只补一次，
    /// 反复开同一个会话不该反复打一次模型（生成失败也不重试，留给用户点「总结标题」）。
    /// </summary>
    internal static class TitleBackfill
    {
        private static readonly HashSet<string> Done = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>第一次调用返回 true（该补一次），之后同一个会话都返回 false。</summary>
        internal static bool Mark(string workspace, string sessionId)
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(sessionId)) return false;
            lock (Done) return Done.Add(workspace.Trim() + "|" + sessionId);
        }
    }
}
