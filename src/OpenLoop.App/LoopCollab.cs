using System.Text;
using OpenLoop.Service.Worker;

namespace OpenLoop.App
{
    /// <summary>
    /// Loop 会话的文本投影（只读）：ReadSession 的清单与逐轮渲染、@ 引用的状态词共用这一份。
    /// 协作的启动/监测已全部在 I（<see cref="OpenLoop.Service.Loop.LoopSessionHost"/>）里，
    /// 壳不再有自己的协作宿主与本地轮次循环（docs/AUDIT-PARITY.md 遗留 2 已退役）。
    /// </summary>
    internal static class LoopCollabHost
    {
        /// <summary>状态词：与 Worker 侧 CollabStatus.StateText 同一套说法。</summary>
        internal static string StateText(SessionState state) => state switch
        {
            SessionState.Running => Localization.T("运行中"),
            SessionState.Waiting => Localization.T("等待回调"),
            SessionState.Done => Localization.T("已正常结束"),
            SessionState.Interrupted => Localization.T("已停止/异常结束"),
            _ => Localization.T("空闲（尚未开跑）")
        };

        /// <summary>会话标题（不含工作区前缀）：ReadSession 按标题找 Loop 会话时用。</summary>
        internal static string PlainTitle(LoopView view)
        {
            try { return view.Title ?? ""; } catch { return ""; }
        }

        internal static string Listing(IReadOnlyList<LoopView> views)
        {
            if (views == null || views.Count == 0) return "（本工作区没有其他 Loop 会话）";
            var sb = new StringBuilder("本工作区的 Loop 会话（session 可填 id 或前缀）：");
            foreach (var view in views)
                sb.AppendLine().Append(Line(view));
            return sb.ToString();
        }

        internal static string Describe(LoopView view, int offset, int step, int count, int steps, string query)
            => OpenLoop.Core.Tools.SessionQuery.Render(PlainTitle(view), StateText(view.DisplayState),
                SessionMemoryTool.TurnsOf(view.TurnSnapshot()), offset, step, count, steps, query);

        private static string Line(LoopView view)
        {
            if (view == null) return "- （会话已关闭）";

            var turns = view.TurnSnapshot();
            var last = turns.LastOrDefault();
            string text = $"- {view.SessionId} {StateText(view.DisplayState)} · {turns.Count} 轮";
            if (last != null && last.ToolStepCount > 0) text += $" · {last.ToolStepCount} 步";

            if (view.Running)
            {
                if (!string.IsNullOrWhiteSpace(last?.ToolCallLines))
                    text += " · 正在：" + Clip(LastLine(last.ToolCallLines), 160);
            }
            else if (last != null)
            {
                // 失败轮的正文就是接口报错，别只报一句「异常结束」
                bool failed = OpenLoop.Core.Messages.ServerNotice.IsNotice(last.AssistantText);
                text += failed
                    ? " · 错误：" + Clip(last.AssistantText, 240)
                    : " · 结尾：" + Clip(string.IsNullOrWhiteSpace(last.AssistantText) ? last.ToolCallLines : last.AssistantText, 200);
            }
            return text;
        }

        private static string LastLine(string text)
        {
            var lines = (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return lines.Length == 0 ? "" : lines[^1].Trim();
        }

        private static string Clip(string text, int max)
            => string.IsNullOrEmpty(text) || text.Length <= max ? text ?? "" : text[..max] + "…";
    }
}
