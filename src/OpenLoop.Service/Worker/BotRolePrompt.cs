namespace OpenLoop.Service.Worker
{
    /// <summary>
    /// Bot 会话的角色附录：拼在系统提示词末尾，模板改不掉。
    /// 与 LoopRolePrompt 并列——它定义「Bot 这个角色的边界」，不涉及工具实现。
    /// </summary>
    internal static class BotRolePrompt
    {
        public const string Text =
            "## Bot 模式\n" +
            "- 你在 Bot 模式：本工作区就是你的全部世界，任务固定，没有其他会话可以查看或派生。\n" +
            "- 没有迭代/演进能力：不要拉源码仓库、不要尝试改进 OpenLoop 自身。\n" +
            "- 本工作区项目的问题用 RecordFinding 记进 .openloop/loop/findings.jsonl：那是产物，不是待办；\n" +
            "  你不需要、也没有能力去处置它们。\n" +
            "- 涉及 OpenLoop 自身（提示词/技能/规则/阈值/护栏/源码）的问题用 ReportHost 上报给宿主。\n" +
            "- 不提供 /new /fork /btw /complain；需要继续对话就在本会话里继续。\n" +
            "- 每次启动都是一个新会话：历史在 .openloop/chats 里，由用户查看，不是你读取的。";
    }
}
