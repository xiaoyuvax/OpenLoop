using OpenLoop.Core.Agent;

namespace OpenLoop.Core.Tools.Builtin
{
    /// <summary>
    /// 交给宿主在后台执行的外部 agent 任务（OpenCodeTask / DshTask）：不是进程，没有日志路径；
    /// 宿主盯到结束或超时，把结果作为宿主消息送回会话，侧栏「后台」页按内部任务显示。
    /// </summary>
    public sealed class BackgroundAgentTask
    {
        public string Label { get; init; } = "";
        public int TimeoutSeconds { get; init; }
        public long StartedAtMs { get; private init; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        /// <summary>发起这一条任务的轮次下标（由宿主登记时写入，回调据此回挂到发起轮）。</summary>
        public int OriginTurnIndex { get; set; } = -1;

        public void AttachOrigin(int turnIndex) => OriginTurnIndex = Math.Max(0, turnIndex);

        public BackgroundTaskView View() => new()
        {
            Label = Label,
            StartedAtMs = StartedAtMs,
            TimeoutSeconds = TimeoutSeconds,
            ElapsedMs = Math.Max(0, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - StartedAtMs),
            Internal = true
        };
    }

    /// <summary>
    /// 宿主侧的后台执行入口：登记任务、立刻返回「已受理」，<paramref name="work"/> 在后台跑完由宿主消息送回。
    /// 返回的结果是给模型的受理确认。
    /// </summary>
    public delegate AgentToolResult BackgroundAgentScheduler(
        BackgroundAgentTask task, Func<CancellationToken, Task<string>> work);
}
