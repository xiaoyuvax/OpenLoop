using OpenLoop.Core.Agent;

namespace OpenLoop.Core.Messages
{
    /// <summary>最小消息类型：角色 + 纯文本。工具调用与结果以文本形式承载；
    /// 附件走 <see cref="Attachments"/>（线上翻译成附件 content part，不进正文、不计截断）。</summary>
    public sealed class LlmMessage
    {
        public LlmMessage()
        {
        }

        public LlmMessage(string role, string content)
        {
            Role = role;
            Content = content;
        }

        public string Role { get; set; } = string.Empty;

        public string Content { get; set; } = string.Empty;

        /// <summary>本条消息附带的附件（当前只用于 tool-result 行；清空即丢弃附件）。</summary>
        public List<ToolAttachment> Attachments { get; set; }

        /// <summary>
        /// 非空 = 这条消息是某个后台命令的结果（值是命令 label）：宿主据此销掉「已受理未完成」的挂起项。
        /// 只在进程内传递，不上线（线上它就是一条普通 user 消息）。
        /// </summary>
        public string BackgroundLabel { get; set; }
    }
}
