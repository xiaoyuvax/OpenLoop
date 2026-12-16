using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Tools;

namespace OpenLoop.Core.Tests
{
    internal sealed class ScriptedReasoner : IReasoner
    {
        private readonly Queue<string> _script;

        public ScriptedReasoner(params string[] script) => _script = new Queue<string>(script);

        public List<List<LlmMessage>> Calls { get; } = [];

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls.Add(messages.Select(m => new LlmMessage(m.Role, m.Content)).ToList());
            string next = _script.Count > 0 ? _script.Dequeue() : "完成";
            return Task.FromResult(new CompletionResult { Content = next });
        }
    }

    /// <summary>调用被宿主侧收住后只剩空正文（原生工具被拒 / 连接被打断）。</summary>
    internal sealed class InterruptedEmptyReasoner : IReasoner
    {
        public int Calls { get; private set; }

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new CompletionResult { Content = "", Interrupted = true });
        }
    }

    /// <summary>首次调用的原生工具被拒、只剩空正文，之后正常收尾。</summary>
    internal sealed class InterruptedOnceReasoner : IReasoner
    {
        public int Calls { get; private set; }

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(Calls == 1
                ? new CompletionResult { Content = "", Interrupted = true }
                : new CompletionResult { Content = "接着做完了" });
        }
    }

    /// <summary>返回一段原生工具历史（ExtraMessages），用于验证追加顺序。</summary>
    internal sealed class ExtraMessagesReasoner : IReasoner
    {
        public int Calls { get; private set; }

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new CompletionResult
            {
                Content = "完成",
                NativeToolSucceeded = true,
                ExtraMessages =
                [
                    new LlmMessage("assistant", "tool-call: {\"tool\":\"native:read\",\"args\":{\"path\":\"a.cs\"}}"),
                    new LlmMessage("user", "tool-result: {\"ok\":true,\"data\":\"FILE\"}")
                ]
            });
        }
    }

    /// <summary>按脚本返回带标志的补全结果（原生工具成功 / 被宿主收住等），用于验证护栏的计数与复位。</summary>
    internal sealed class ResultScriptReasoner : IReasoner
    {
        private readonly Queue<CompletionResult> _script;

        public ResultScriptReasoner(params CompletionResult[] script) => _script = new Queue<CompletionResult>(script);

        public int Calls { get; private set; }

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(_script.Count > 0 ? _script.Dequeue() : new CompletionResult { Content = "完成" });
        }
    }

    /// <summary>只回推理文本、正文为空的推理模型（OpenRouter 推理模型的常见形态）。</summary>
    internal sealed class ReasoningOnlyReasoner : IReasoner
    {
        private readonly Queue<string> _reasoning;

        public ReasoningOnlyReasoner(params string[] reasoning) => _reasoning = new Queue<string>(reasoning);

        public int Calls { get; private set; }

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls++;
            string next = _reasoning.Count > 0 ? _reasoning.Dequeue() : "";
            return Task.FromResult(new CompletionResult { Content = "", Reasoning = next });
        }
    }

    /// <summary>首次补全抛「上下文超限」，之后正常返回（验证按报错压缩后重试）。</summary>
    internal sealed class OverflowOnceReasoner : IReasoner
    {
        public List<List<LlmMessage>> Calls { get; } = [];

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls.Add(messages.Select(m => new LlmMessage(m.Role, m.Content)).ToList());
            if (Calls.Count == 1)
                throw new InvalidOperationException(
                    "模型接口返回 400：This model's maximum context length is 1000 tokens");
            return Task.FromResult(new CompletionResult { Content = "完成" });
        }
    }

    /// <summary>首次补全抛「长时间无输出」（OpenCode 撞上限后自行压缩上下文时就是这样），之后正常返回。</summary>
    internal sealed class StallOnceReasoner : IReasoner
    {
        private readonly string _summary;

        public StallOnceReasoner(string summary = "") => _summary = summary;

        public List<List<LlmMessage>> Calls { get; } = [];

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls.Add(messages.Select(m => new LlmMessage(m.Role, m.Content)).ToList());
            if (Calls.Count == 1)
                throw new OpenLoop.Core.OpenCode.OpenCodeStalledException("ses_t", 600, _summary);
            return Task.FromResult(new CompletionResult { Content = "完成" });
        }
    }

    /// <summary>首次补全带「上游已压好的摘要」，之后正常返回（正常跑完也要把摘要回灌历史）。</summary>
    internal sealed class CompactingOnceReasoner : IReasoner
    {
        private readonly string _summary;

        public CompactingOnceReasoner(string summary) => _summary = summary;

        public List<List<LlmMessage>> Calls { get; } = [];

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls.Add(messages.Select(m => new LlmMessage(m.Role, m.Content)).ToList());
            return Task.FromResult(new CompletionResult
            {
                Content = "完成",
                Compaction = Calls.Count == 1 ? _summary : null
            });
        }
    }

    /// <summary>首次补全报「输出退化」，之后正常返回（验证丢掉一次复读、重发而不是作废整轮）。</summary>
    internal sealed class DegenerateOnceReasoner : IReasoner
    {
        public List<List<LlmMessage>> Calls { get; } = [];

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls.Add(messages.Select(m => new LlmMessage(m.Role, m.Content)).ToList());
            if (Calls.Count == 1) throw new DegenerateOutputException(OpenAiCompatibleReasoner.DegenerateMessage);
            return Task.FromResult(new CompletionResult { Content = "完成" });
        }
    }

    /// <summary>每次都报「输出退化」：验证重试用尽时仍会先清掉宿主界面上的退化输出。</summary>
    internal sealed class DegenerateAlwaysReasoner : IReasoner
    {
        public int Calls { get; private set; }

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls++;
            throw new DegenerateOutputException(OpenAiCompatibleReasoner.DegenerateMessage);
        }
    }

    /// <summary>账单式通道：TokensIn 报累计输入（远大于真实上下文），用于验证界面占比不采信道账单。</summary>
    internal sealed class BillingReasoner(int tokensIn) : IReasoner
    {
        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
            => Task.FromResult(new CompletionResult { Content = "完成", TokensIn = tokensIn });
    }

    /// <summary>压缩摘要固定返回给定文本，其它调用返回最终答复；用于验证压缩不会无限重试。</summary>
    internal sealed class SummarizeReasoner(string summary) : IReasoner
    {
        public int Summaries { get; private set; }

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            bool summarizing = messages.Count == 1
                               && (messages[0].Content ?? "").StartsWith(AgentContext.SummaryInstruction,
                                   StringComparison.Ordinal);
            if (summarizing) Summaries++;
            return Task.FromResult(new CompletionResult { Content = summarizing ? summary : "已完成" });
        }
    }

    internal sealed class FakeTool : ITool
    {        public Func<ToolArgs, AgentToolResult> Handler { get; init; } = _ => AgentToolResult.Success("ok");

        public string Name { get; init; } = "echo";
        public string Description => "回显";
        public string ParamsSchema => "x: string";
        public bool IsReadOnly { get; init; }
        public int Calls { get; private set; }

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(Handler(args));
        }
    }


    /// <summary>脚本式通道，每次调用都报固定输出 token：用于验证任务级输出预算。</summary>
    internal sealed class TokenReportingReasoner(string[] script, int tokensOut) : IReasoner
    {
        private int _next;
        public int Calls { get; private set; }

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls++;
            string next = _next < script.Length ? script[_next++] : "完成";
            return Task.FromResult(new CompletionResult { Content = next, TokensOut = tokensOut });
        }
    }
    internal static class Loops
    {
        public static AgentLoop Build(ITool tool, IReasoner reasoner, AgentPolicy policy = null,
            Action<AgentStepRecord> onStep = null, IReadOnlyList<IToolHook> hooks = null)
        {
            return new AgentLoop(new ToolRegistry([tool]), reasoner, policy ?? new AgentPolicy(), onStep,
                hooks: hooks);
        }

        public static string Call(string tool, string argsJson = "{}")
            => $"tool-call: {{\"tool\":\"{tool}\",\"args\":{argsJson}}}";

        public static string PollCall(string tool, string argsJson, string id, int max)
            => $"tool-call: {{\"tool\":\"{tool}\",\"args\":{argsJson},\"poll\":{{\"id\":\"{id}\",\"max\":{max}}}}}";
    }
}
