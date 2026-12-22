using OpenLoop.Core.Acp;
using OpenLoop.Core.OpenCode;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;

namespace OpenLoop.Service.Models
{
    /// <summary>
    /// 外部 agent 任务工具（OpenCodeTask / DshTask）的装配：两者都在后台运行，
    /// 由会话宿主盯到结束，结果以宿主消息送回。开关在设置 → 协作页分别控制。
    /// </summary>
    public static class ExternalAgentTasks
    {
        /// <summary>
        /// OpenCodeTask：开关打开且 OpenCode 服务就绪才给。
        /// </summary>
        public static IEnumerable<ITool> OpenCode(Config.AppSettings settings, string workspace,
            BackgroundAgentScheduler schedule, ApprovalHandler approve = null)
        {
            if (settings?.EnableOpenCodeTask != true || schedule == null) return [];
            if (OpenCodeHub.TryClient() == null) return [];
            return
            [
                new OpenCodeTaskTool(() => OpenCodeHub.TryClient(), workspace, schedule,
                    OpenCodeHub.Resolve, approve)
            ];
        }

        /// <summary>
        /// DshTask：开关打开且至少装了一个 ACP 条目才给（只看安装，不起进程）。
        /// </summary>
        public static IEnumerable<ITool> Dsh(Config.AppSettings settings, string workspace,
            BackgroundAgentScheduler schedule, ApprovalHandler approve = null)
        {
            if (settings?.EnableDshTask != true || schedule == null) return [];
            if (!DshAcpHub.Installed(settings)) return [];
            return
            [
                new DshTaskTool(
                    (task, model, decide, ct) => DshAcpHub.RunTask(settings, workspace, model, task, decide, ct),
                    workspace, schedule, approve)
            ];
        }
    }
}
