namespace OpenLoop.Core.Agent
{
    /// <summary>一张随工具结果返回的图片（内存 base64，不落盘）。</summary>
    public sealed class ToolAttachment
    {
        public string MimeType { get; init; } = "image/png";
        public string Base64 { get; init; }

        /// <summary>数据 URL（线上消息的 image_url 用）。</summary>
        public string DataUrl => "data:" + MimeType + ";base64," + Base64;
    }

    public sealed class AgentToolResult
    {
        public bool Ok { get; init; }
        public string Data { get; init; }
        public string Error { get; init; }

        /// <summary>
        /// 只受理、未完成（例如后台命令已启动但还在跑）：<see cref="Ok"/> 仍为 true（调用本身成功了），
        /// 但不能算作「这个操作已经完成」——它不置 <c>AnyToolSucceeded</c>，也不算收尾依据。
        /// </summary>
        public bool Pending { get; init; }

        /// <summary>挂起项的名字（后台命令的 label）：回调回来时据此销账。</summary>
        public string PendingLabel { get; init; }

        /// <summary>随结果返回的图片（走模型附件通道，不进正文；未接附件通道的模型拿占位文本）。</summary>
        public IReadOnlyList<ToolAttachment> Attachments { get; init; }

        public static AgentToolResult Success(string data) => new() { Ok = true, Data = data };

        public static AgentToolResult Success(string data, IReadOnlyList<ToolAttachment> attachments)
            => new() { Ok = true, Data = data, Attachments = attachments };

        /// <summary>已受理、未完成：结果稍后由宿主消息送回（见 <see cref="Pending"/>）。</summary>
        public static AgentToolResult Accepted(string data, string label)
            => new() { Ok = true, Data = data, Pending = true, PendingLabel = label };

        public static AgentToolResult Failure(string error) => new() { Ok = false, Error = error };
    }
}
