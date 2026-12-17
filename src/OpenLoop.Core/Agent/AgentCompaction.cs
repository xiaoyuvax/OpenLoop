namespace OpenLoop.Core.Agent
{
    /// <summary>
    /// 一次上下文压缩的结果：摘要正文与压缩前后估算 token。
    /// 宿主把它作为一条宿主消息展示（摘要全文在折叠区里），不进模型上下文。
    /// </summary>
    public sealed class AgentCompaction
    {
        public string Summary { get; set; } = "";
        public int Before { get; set; }
        public int After { get; set; }

        /// <summary>
        /// 压缩发生时这一轮已经开始的模型请求数（步号）：宿主据此把摘要宿主消息插在对应那一步之后，
        /// 而不是一律压到整轮答复末尾。0 = 不知道（开轮前压缩/旧路径），界面放末尾。
        /// </summary>
        public int Step { get; set; }

        /// <summary>
        /// 没有摘要、中段被确定性丢弃（上游压缩没压完）。宿主据此在折叠行里说明「较早对话已丢弃」，
        /// 模型侧由 <see cref="AgentContext.HistoryOmittedHint"/> 明确要求用 ReadSession 读回本会话历史。
        /// </summary>
        public bool Omitted { get; set; }
    }
}
