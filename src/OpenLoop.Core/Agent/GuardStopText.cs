namespace OpenLoop.Core.Agent
{
    /// <summary>
    /// 护栏的「柔性收尾」文案。护栏命中时不再把整轮判失败（用户只会看到一片空白），
    /// 而是把已经做完的进度与下一步建议交回宿主当最终答复：用户看得见发生了什么，也接得下去。
    /// </summary>
    internal static class GuardStopText
    {
        /// <summary>输出退化/思维链发散：重试仍不行时的收尾文案（带已执行步骤）。</summary>
        public static string Degenerate(string reason, AgentState state)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(OpenLoop.Core.Messages.ServerNotice.GuardStopped);
            sb.Append("模型这次在思考阶段跑偏，已就地收住（").Append(Short(reason)).Append("）。");
            sb.Append("\n\n").Append(Progress(state));
            return sb.ToString();
        }

        /// <summary>退化后要求模型收敛的那条提示（保留「输出退化」措辞，测试与用户都按它认）。</summary>
        public static string DegenerateRetry()
            => "（系统提示）你上一条输出退化（复读同一段标记，或思维链一路发散却没产出正文），已丢弃。"
               + "请继续当前任务：先用一两句话说明你接下来要做什么，再给出下一步（工具调用或结论）；不要复述刚才的内容，也不要跳过说明直接连发工具调用。";

        /// <summary>上游网关持续回流式错误（重发已用尽）时的收尾文案：带上已执行步骤，用户接得下去。</summary>
        public static string Upstream(string reason, AgentState state)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(OpenLoop.Core.Messages.ServerNotice.GuardStopped);
            sb.Append("上游网关连续返回流式错误，重发后仍未恢复（").Append(Short(reason)).Append("）。");
            sb.Append("这通常是中转服务的瞬时故障，不是任务本身的问题；换个模型或稍后说「继续」即可接着做。");
            sb.Append("\n\n").Append(Progress(state));
            return sb.ToString();
        }

        /// <summary>
        /// 最终正文为空时的兜底：宁可给一句可操作的提示，也不要留一条空白回复。
        /// 已经跑过工具时补上已执行步骤——空正文常发生在几十步之后，只说「没有返回正文」等于把进度全丢了。
        /// </summary>
        public static string Answer(string content, string finishReason, AgentState state = null)
        {
            if (!string.IsNullOrWhiteSpace(content)) return content.Trim();
            bool blocked = finishReason != null
                && (finishReason.Contains("content_filter", System.StringComparison.OrdinalIgnoreCase)
                    || finishReason.Contains("refusal", System.StringComparison.OrdinalIgnoreCase)
                    || finishReason.Contains("blocked", System.StringComparison.OrdinalIgnoreCase));
            string text = blocked
                ? "模型这次被安全策略拦下了（没有返回正文）。换个说法再试，或换一个模型。"
                : "模型这次没有返回正文。直接说「继续」会接着做；也可以换一个模型，或把任务拆小一点。";
            if (state?.Result?.Steps is { Count: > 0 }) text += "\n\n" + Progress(state);
            return text;
        }

        /// <summary>
        /// 原生工具被拒/空转探针打断、模型又没写正文时的收尾：说清发生了什么。
        /// 只回一句「（已停止）」，用户分不清是自己点了停止还是模型撞了原生工具
        /// （2026-12-16 实测：会话连续两轮只看到「（已停止）」，误以为会话「静默停止」）。
        /// </summary>
        public static string Interrupted(AgentState state)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(OpenLoop.Core.Messages.ServerNotice.GuardStopped);
            sb.Append("模型这一步只调用了宿主不执行（或已被中止）的原生工具，没有写出正文，已就地收住。");
            sb.Append("这不是任务失败：说清下一步要做什么就能接着做；模型下一步应改用文本协议，一行 tool-call: {\"tool\":\"<名称>\",\"args\":{...}}。");
            // 原生工具不进步骤表：步骤表为空时说「还没有执行任何工具」是错的（用户据此以为会话啥也没干）
            sb.Append("\n\n").Append(state?.Result?.Steps is { Count: > 0 }
                ? Progress(state)
                : "步骤表里没有文本协议步骤（原生工具的调用不计入步骤表）；说「继续」就接着做。");
            return sb.ToString();
        }

        /// <summary>
        /// 模型连续多步只发原生工具（自己执行 read/grep）、既不写正文也不走文本协议时的收尾：
        /// 说清它做了什么，以及宿主工具只走文本协议。
        /// </summary>
        public static string NativeOnly(AgentState state)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append(OpenLoop.Core.Messages.ServerNotice.GuardStopped);
            sb.Append("模型连续多步只用了原生工具，没有写出正文，已就地收住。");
            sb.Append("原生工具只覆盖读/搜索；宿主自己的工具（写文件、跑命令等）只走文本协议，"
                    + "一行 tool-call: {\"tool\":\"<名称>\",\"args\":{...}}。");
            // 原生步骤不进步骤表：没有文本协议步骤时不能说「还没有执行任何工具」
            sb.Append("\n\n").Append(state?.Result?.Steps is { Count: > 0 }
                ? Progress(state)
                : "原生工具的读取/搜索没有计入步骤表；说「继续」就接着做。");
            return sb.ToString();
        }

        /// <summary>已执行进度：用户判断「值不值得继续」靠它，不能只丢一句「已停止」。</summary>
        public static string Progress(AgentState state)
        {
            var steps = state.Result?.Steps;
            if (steps == null || steps.Count == 0)
                return "还没有执行任何工具。说「继续」会重新开一轮；也可以把任务拆小一点再试。";

            var sb = new System.Text.StringBuilder();
            sb.Append("已执行 ").Append(steps.Count).Append(" 步，最近几步：");
            int from = System.Math.Max(0, steps.Count - 5);
            for (int i = from; i < steps.Count; i++)
            {
                var step = steps[i];
                sb.Append('\n').Append(step.Index).Append(". ").Append(step.Tool)
                  .Append('(').Append(step.ArgsSummary).Append(") → ").Append(step.Ok ? "成功" : "失败");
            }
            sb.Append("\n说「继续」就接着做；要换做法就把要求说得更具体一点。");
            return sb.ToString();
        }

        private static string Short(string reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return "模型输出退化";
            string text = reason.Trim();
            return text.Length <= 120 ? text : text[..120] + "…";
        }
    }
}
