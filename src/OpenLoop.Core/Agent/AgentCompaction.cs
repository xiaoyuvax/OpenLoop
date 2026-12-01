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
    }
}
