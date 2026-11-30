using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;
using Xunit;

namespace OpenLoop.Core.Tests
{
    /// <summary>
    /// 工具挂钩：只改参数/只换输出文本，拒与抛异常都当放行；受理标记与附件不被挂钩改动。
    /// </summary>
    public class ToolHookTests
    {
        private sealed class StubHook : IToolHook
        {
            public Func<ToolHookCall, ToolHookVerdict> Before { get; init; } = _ => null;
            public Func<ToolHookCall, AgentToolResult, string> After { get; init; } = (_, _) => null;
            public List<ToolHookCall> Befores { get; } = [];
            public List<ToolHookCall> Afters { get; } = [];

            public Task<ToolHookVerdict> BeforeAsync(ToolHookCall call, CancellationToken ct)
            {
                Befores.Add(call);
                return Task.FromResult(Before(call));
            }

            public Task<string> AfterAsync(ToolHookCall call, AgentToolResult result, CancellationToken ct)
            {
                Afters.Add(call);
                return Task.FromResult(After(call, result));
            }
        }

        [Fact]
        public async Task Before_can_replace_args_and_tool_receives_them()
        {
            var seen = new List<string>();
            var tool = new FakeTool
            {
                Handler = args => { seen.Add(args.Str("x")); return AgentToolResult.Success("ok"); }
            };
            var hook = new StubHook
            {
                Before = _ => new ToolHookVerdict
                {
                    Args = new Dictionary<string, object> { ["x"] = "换过的" }
                }
            };
            var reasoner = new ScriptedReasoner(Loops.Call("echo", "{\"x\":\"原始\"}"), "完成");

            await Loops.Build(tool, reasoner, hooks: [hook]).RunAsync([], "跑");

            Assert.Equal(["换过的"], seen);
            Assert.Single(hook.Befores);
        }

        [Fact]
        public async Task Before_can_deny_and_tool_never_runs()
        {
            var tool = new FakeTool();
            var hook = new StubHook { Before = _ => new ToolHookVerdict { DenyReason = "不许" } };
            var reasoner = new ScriptedReasoner(Loops.Call("echo"), "完成");

            await Loops.Build(tool, reasoner, hooks: [hook]).RunAsync([], "跑");

            Assert.Equal(0, tool.Calls);
            Assert.Contains("不许", reasoner.Calls[^1].Last().Content);
        }

        [Fact]
        public async Task After_can_replace_result_text_and_tool_reports_ok()
        {
            var tool = new FakeTool { Handler = _ => AgentToolResult.Success("很长很长的原始输出") };
            var hook = new StubHook { After = (_, _) => "短摘要" };
            var reasoner = new ScriptedReasoner(Loops.Call("echo"), "完成");

            var result = await Loops.Build(tool, reasoner, hooks: [hook]).RunAsync([], "跑");

            Assert.Contains("短摘要", reasoner.Calls[^1].Last().Content);
            Assert.DoesNotContain("很长很长的原始输出", reasoner.Calls[^1].Last().Content);
            Assert.Equal("完成", result.FinalAnswer);
        }

        [Fact]
        public async Task Throwing_hooks_do_not_break_the_call()
        {
            var tool = new FakeTool { Handler = _ => AgentToolResult.Success("ok") };
            var hook = new StubHook
            {
                Before = _ => throw new InvalidOperationException("挂钩炸了"),
                After = (_, _) => throw new InvalidOperationException("挂钩炸了")
            };
            var reasoner = new ScriptedReasoner(Loops.Call("echo"), "完成");

            await Loops.Build(tool, reasoner, hooks: [hook]).RunAsync([], "跑");

            Assert.Equal(1, tool.Calls);
            Assert.Contains("\"ok\":true", reasoner.Calls[^1].Last().Content);
        }

        [Fact]
        public async Task After_does_not_override_failure()
        {
            var tool = new FakeTool { Handler = _ => AgentToolResult.Failure("真失败") };
            var hook = new StubHook { After = (_, _) => "假成功" };
            var reasoner = new ScriptedReasoner(Loops.Call("echo"), "完成");

            await Loops.Build(tool, reasoner, hooks: [hook]).RunAsync([], "跑");

            Assert.Contains("真失败", reasoner.Calls[^1].Last().Content);
            Assert.DoesNotContain("假成功", reasoner.Calls[^1].Last().Content);
        }

        [Fact]
        public async Task Parallel_read_only_batch_also_runs_hooks()
        {
            var tool = new FakeTool { IsReadOnly = true, Handler = _ => AgentToolResult.Success("原始") };
            var hook = new StubHook { After = (_, _) => "折叠" };
            var reasoner = new ScriptedReasoner(
                Loops.Call("echo", "{\"x\":\"1\"}"),
                Loops.Call("echo", "{\"x\":\"2\"}"),
                "完成");

            await Loops.Build(tool, reasoner, hooks: [hook]).RunAsync([], "跑");

            Assert.Equal(2, hook.Afters.Count);
            Assert.Contains("折叠", reasoner.Calls[^1].Last().Content);
        }
    }
}
