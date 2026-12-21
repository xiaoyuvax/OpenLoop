using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.OpenCode;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Tools;
using Xunit;

namespace OpenLoop.Core.Tests
{
    public class AgentStateMachineTests
    {
        [Fact]
        public async Task Yield_Is_Resolved_By_ConfirmContinue()
        {
            int asked = 0;
            var step = new DelegateStep("ask", (state, _) =>
            {
                if (state.PendingApproval == null && state.ApprovalGranted == null)
                {
                    state.PendingApproval = "继续？";
                    return AgentStepResult.Yield();
                }

                if (state.ApprovalGranted == true)
                {
                    state.Result.FinalAnswer = "done";
                    return AgentStepResult.Complete();
                }

                return AgentStepResult.Pass;
            });

            var machine = new AgentStateMachine([step]);
            var state = new AgentState([], "hi") { MaxSteps = 3 };
            var context = new AgentRunContext
            {
                ConfirmContinue = _ => { asked++; return true; }
            };

            var result = await machine.RunAsync(state, context);

            Assert.Equal(1, asked);
            Assert.Equal("done", result.FinalAnswer);
        }

        [Fact]
        public async Task AgentLoop_Can_Be_Driven_Step_By_Step()
        {
            var reasoner = new ScriptedReasoner("最终答案");
            var loop = Loops.Build(new FakeTool(), reasoner);
            var state = loop.CreateState([], "hi");
            var context = loop.CreateContext();
            var machine = loop.CreateMachine();

            var first = await machine.StepAsync(state, context);
            machine.Apply(state, context, first);

            Assert.True(first.Applied);
            Assert.Equal(AgentStepStatus.Continuing, first.Status);
            Assert.Equal(1, state.Step);
            Assert.Equal("assistant", state.Messages[^1].Role);

            var second = await machine.StepAsync(state, context);
            machine.Apply(state, context, second);

            Assert.Equal(AgentStepStatus.Completed, second.Status);
            Assert.Equal("最终答案", state.Result.FinalAnswer);
        }

        [Fact]
        public async Task SoftStop_After_Tool_Does_Not_Start_Another_Turn()
        {
            var tool = new FakeTool();
            var reasoner = new ScriptedReasoner(
                Loops.Call("echo"), Loops.Call("echo"), "不会到这里");
            var loop = Loops.Build(tool, reasoner);

            var result = await loop.RunAsync([], "做点事", shouldStop: () => tool.Calls >= 1);

            Assert.True(result.StoppedByUser);
            Assert.Equal(1, tool.Calls);
            Assert.Null(result.FinalAnswer);
        }

        [Fact]
        public async Task ExplorationGuard_Yields_And_Continues_When_Approved()
        {
            var tool = new FakeTool { IsReadOnly = true };
            var reasoner = new ScriptedReasoner(
                Loops.Call("echo", "{\"x\":\"1\"}"),
                Loops.Call("echo", "{\"x\":\"2\"}"),
                Loops.Call("echo", "{\"x\":\"3\"}"),
                Loops.Call("echo", "{\"x\":\"4\"}"),
                "结束");

            int approvals = 0;
            var loop = new AgentLoop(
                new ToolRegistry([tool]), reasoner,
                new AgentPolicy { MaxExplorationSteps = 2 },
                confirmContinue: _ => { approvals++; return true; });

            var result = await loop.RunAsync([], "做点事");

            Assert.Equal(1, approvals);
            Assert.Equal(1, result.Guards.ExplorationContinues);
            Assert.Equal(0, result.Guards.ExplorationStops);
            Assert.Equal("结束", result.FinalAnswer);
            Assert.Equal(4, tool.Calls);
        }

        /// <summary>格式纠正重试耗尽后停机时，把模型原文一起留下，否则无从判断是模型乱写还是解析器缺口。</summary>
        [Fact]
        public async Task Malformed_Stop_Keeps_Model_Raw_Output()
        {
            const string broken =
                "<|DSML| invoke name=\"Shell\"><|DSML| parameter name=\"args\" string=\"false\">{\"argv\": [\"git\"";
            var reasoner = new ScriptedReasoner(broken, broken, broken, broken);
            var loop = Loops.Build(new FakeTool(), reasoner);

            var result = await loop.RunAsync([], "做点事");

            Assert.True(result.StoppedByGuard);
            Assert.Equal(3, result.Guards.MalformedRetries);
            Assert.Contains("无法解析的工具调用", result.FinalAnswer);
            Assert.Contains("{\"argv\": [\"git\"", result.FinalAnswer);
        }

        /// <summary>并行只读批次不走 ExecuteWithArgRepairAsync：OnToolStart 仍须每个调用各报一次。</summary>
        [Fact]
        public async Task Parallel_ReadOnly_Batch_Reports_Every_Tool_Start()
        {
            var alpha = new FakeTool { Name = "alpha", IsReadOnly = true };
            var beta = new FakeTool { Name = "beta", IsReadOnly = true };
            var reasoner = new ScriptedReasoner(
                Loops.Call("alpha") + "\n" + Loops.Call("beta"), "结束");
            var starts = new List<string>();
            var loop = new AgentLoop(
                new ToolRegistry([alpha, beta]), reasoner,
                onToolStart: (name, _) => starts.Add(name));

            var result = await loop.RunAsync([], "看看");

            Assert.Equal("结束", result.FinalAnswer);
            Assert.Equal(1, alpha.Calls);
            Assert.Equal(1, beta.Calls);
            Assert.Equal(2, starts.Count);
            Assert.Contains("alpha", starts);
            Assert.Contains("beta", starts);
        }

        [Fact]
        public async Task Host_message_arriving_mid_run_joins_the_current_turn()
        {
            // 后台回调在运行中到达时必须插进当前轮，不能等这一轮收尾后另起一轮：
            // 实测 48 秒的测试回调排了 12 分钟，之后又白跑一整轮（用户反馈）。
            var inbox = new Queue<OpenLoop.Core.Messages.LlmMessage>();
            // 工具执行时把回调塞进来：下一次模型请求就该看到它
            var tool = new FakeTool
            {
                Handler = _ =>
                {
                    inbox.Enqueue(new OpenLoop.Core.Messages.LlmMessage("user", "【后台回调】dotnet test\n已结束：exit=0"));
                    return AgentToolResult.Success("ok");
                }
            };
            var reasoner = new ScriptedReasoner(Loops.Call("echo"), "完成");
            var loop = Loops.Build(tool, reasoner);

            var result = await loop.RunAsync([], "做点事",
                inbox: () => inbox.Count == 0 ? null : new[] { inbox.Dequeue() });

            Assert.Equal(2, reasoner.Calls.Count);
            // 回调出现在第二次请求里，且仍是同一轮（没有另起一轮）
            Assert.Contains(reasoner.Calls[1], m => m.Content.Contains("【后台回调】"));
            Assert.Equal("完成", result.FinalAnswer);
        }

        [Fact]
        public async Task Host_message_is_dropped_when_the_model_already_finished()
        {
            // 模型在这一步就收尾时本轮已经结束：插不进本轮的消息由宿主放回队列，
            // 状态机这边不能把「没人取」当成错误，也不能再拉起一次推理。
            var tool = new FakeTool();
            var reasoner = new ScriptedReasoner("完成");
            var loop = Loops.Build(tool, reasoner);

            int taken = 0;
            var result = await loop.RunAsync([], "做点事", inbox: () =>
            {
                taken++;
                return null;
            });

            Assert.Equal("完成", result.FinalAnswer);
            Assert.Equal(1, reasoner.Calls.Count);
            Assert.True(taken >= 1);
        }

        [Fact]
        public async Task Background_ack_does_not_count_as_a_successful_tool()
        {
            // 后台命令的 tool-result 只是受理确认：不能置 AnyToolSucceeded，
            // 否则模型拿到 ACK 就宣称「发布完成」，ClaimGuard 也拦不住。
            var tool = new FakeTool
            {
                Handler = _ => AgentToolResult.Accepted("已交给宿主在后台执行（dotnet publish）", "dotnet publish")
            };
            var reasoner = new ScriptedReasoner(Loops.Call("echo"), "已生成产物，发布完成");
            var loop = Loops.Build(tool, reasoner);

            var result = await loop.RunAsync([], "发布");

            // 被拦下重写：模型不能把「已受理」说成「已生成」
            Assert.True(result.Guards.ClaimNudges >= 1);
            Assert.True(reasoner.Calls.Count > 2, $"应当追加纠正轮，实际 {reasoner.Calls.Count} 次请求");
        }

        [Fact]
        public async Task Background_callback_clears_the_pending_marker()
        {
            // 回调回来（Inbox 里的消息带 BackgroundLabel）之后，挂起项销账，模型可以正常汇报完成
            var inbox = new Queue<OpenLoop.Core.Messages.LlmMessage>();
            var tool = new FakeTool
            {
                Handler = _ =>
                {
                    inbox.Enqueue(new OpenLoop.Core.Messages.LlmMessage("user", "【后台回调】dotnet publish\n已结束：exit=0")
                    {
                        BackgroundLabel = "dotnet publish"
                    });
                    return AgentToolResult.Accepted("已交给宿主在后台执行（dotnet publish）", "dotnet publish");
                }
            };
            var reasoner = new ScriptedReasoner(Loops.Call("echo"), "发布完成");
            var loop = Loops.Build(tool, reasoner);

            var result = await loop.RunAsync([], "发布",
                inbox: () => inbox.Count == 0 ? null : new[] { inbox.Dequeue() });

            // 挂起项已销账：这次「发布完成」不再被 ClaimGuard 拦
            Assert.Equal(0, result.Guards.ClaimNudges);
            Assert.Equal("发布完成", result.FinalAnswer);
        }

        [Fact]
        public async Task StepHint_FiresOncePerInterval_AndNeverWhenOff()
        {
            var context = new AgentRunContext { Policy = new AgentPolicy { StepHintEvery = 40 } };
            var step = new StepHintStep();

            var state = new AgentState([], "hi") { Step = 40 };
            await step.RunAsync(state, context, CancellationToken.None);
            Assert.Equal(80, state.StepHintAt);          // 到点提醒一次，下一次推到 40 步之后

            await step.RunAsync(state, context, CancellationToken.None);
            Assert.Equal(80, state.StepHintAt);          // 同一个步数不重复提醒

            var off = new AgentRunContext { Policy = new AgentPolicy { StepHintEvery = 0 } };
            var disabled = new AgentState([], "hi") { Step = 40 };
            await new StepHintStep().RunAsync(disabled, off, CancellationToken.None);
            Assert.Equal(0, disabled.StepHintAt);        // 0 = 关闭
        }

        [Fact]
        public async Task StepHint_FiresByElapsedTime_WhenStepsDoNotMove()
        {
            var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var clock = new Func<DateTime>(() => now);
            var context = new AgentRunContext
            {
                Policy = new AgentPolicy { StepHintElapsedMinutes = 10, StepHintEvery = 0 },
                UtcNow = clock
            };
            var step = new StepHintStep();
            var state = new AgentState([], "hi") { Step = 1 };

            // 未到 10 分钟：不提醒
            var early = await step.RunAsync(state, context, CancellationToken.None);
            Assert.False(early.Applied);

            // 到 10 分钟：提醒一次，并把下一次提醒推到 20 分钟
            now = now.AddMinutes(10);
            var due = await step.RunAsync(state, context, CancellationToken.None);
            Assert.True(due.Applied);
            Assert.Equal(now.AddMinutes(10), state.StepHintElapsedAt);

            // 同一时刻不重复提醒
            var again = await step.RunAsync(state, context, CancellationToken.None);
            Assert.False(again.Applied);
        }

        [Fact]
        public async Task StepsSinceProgress_ResetsOnSuccessfulWrite_OtherwiseGrows()
        {
            var write = new FakeTool { Name = "write", IsReadOnly = false };  // 写操作
            var read = new FakeTool { Name = "read", IsReadOnly = true };     // 只读
            var reasoner = new ScriptedReasoner(
                Loops.Call("write", "{\"x\":\"a\"}"),
                Loops.Call("read", "{\"x\":\"b\"}"),
                Loops.Call("read", "{\"x\":\"c\"}"),
                Loops.Call("write", "{\"x\":\"d\"}"),
                Loops.Call("read", "{\"x\":\"e\"}"),
                "结束");
            var loop = new AgentLoop(new ToolRegistry([write, read]), reasoner,
                new AgentPolicy { ExplorationGuard = false, StepHintEvery = 0, MaxSteps = 0 });

            var state = loop.CreateState([], "做点事");
            var context = loop.CreateContext();
            await loop.CreateMachine().RunAsync(state, context);

            // 写成功→清零；只读→+1；只读→+1；写成功→清零；只读→+1 → 最终 1
            Assert.Equal(1, state.StepsSinceProgress);
        }

        [Fact]
        public async Task StepCheckpoint_FiresEachTierOnce_AndOffWhenZero()
        {
            var context = new AgentRunContext
            {
                Policy = new AgentPolicy { StepCheckpointWarn = 2, StepCheckpointSoft = 3 }
            };
            var step = new StepCheckpointStep();
            var state = new AgentState([], "hi") { Step = 2 };

            await step.RunAsync(state, context, CancellationToken.None);
            Assert.True(state.CheckpointWarned);
            Assert.Equal(1, state.Result.Guards.CheckpointWarns);

            await step.RunAsync(state, context, CancellationToken.None);
            Assert.Equal(1, state.Result.Guards.CheckpointWarns);   // 同一档只提醒一次

            state.Step = 3;
            await step.RunAsync(state, context, CancellationToken.None);
            Assert.Equal(1, state.Result.Guards.CheckpointSofts);

            var off = new AgentRunContext
            {
                Policy = new AgentPolicy { StepCheckpointWarn = 0, StepCheckpointSoft = 0 }
            };
            var skipped = new AgentState([], "hi") { Step = 50 };
            var result = await new StepCheckpointStep().RunAsync(skipped, off, CancellationToken.None);
            Assert.False(result.Applied);                           // 0 = 关闭
        }

        [Fact]
        public async Task StaleProbe_Nudges_ThenStops_WhenResultsRepeat()
        {
            // 恒返回 "ok"：参数各不相同、拿到的结果却一样（换 offset 重读同一份文件就是这种形态）
            var tool = new FakeTool();
            var reasoner = new ScriptedReasoner(
                Loops.Call("echo", "{\"x\":\"a\"}"),
                Loops.Call("echo", "{\"x\":\"b\"}"),
                Loops.Call("echo", "{\"x\":\"c\"}"),
                Loops.Call("echo", "{\"x\":\"d\"}"),
                Loops.Call("echo", "{\"x\":\"e\"}"),
                "结束");
            var loop = new AgentLoop(new ToolRegistry([tool]), reasoner,
                new AgentPolicy { StaleProbe = true, MaxStaleBatches = 2, StepHintEvery = 0 });

            var result = await loop.RunAsync([], "做点事");

            Assert.True(result.Guards.StaleNudges >= 1);
            Assert.Equal(1, result.Guards.StaleStops);
            Assert.True(result.StoppedByGuard);
        }

        [Fact]
        public async Task StepNote_IsAppendedToToolResult_AndOffWhenDisabled()
        {
            var tool = new FakeTool { IsReadOnly = true };
            var reasoner = new ScriptedReasoner(Loops.Call("echo", "{\"x\":\"a\"}"), "好了");
            var loop = new AgentLoop(new ToolRegistry([tool]), reasoner,
                new AgentPolicy { StepHintEvery = 0, StepCheckpointWarn = 0, StepCheckpointSoft = 0, StepCheckpointHard = 0 });

            await loop.RunAsync([], "做点事");

            var feedback = Assert.Single(reasoner.Calls[1], m => m.Content.Contains("tool-result:"));
            Assert.Contains("（系统提示）已用 1 步 · 已跑 0 分钟。", feedback.Content);

            var offReasoner = new ScriptedReasoner(Loops.Call("echo", "{\"x\":\"a\"}"), "好了");
            var offLoop = new AgentLoop(new ToolRegistry([tool]), offReasoner,
                new AgentPolicy { StepNote = false, StepHintEvery = 0, StepCheckpointWarn = 0, StepCheckpointSoft = 0, StepCheckpointHard = 0 });

            await offLoop.RunAsync([], "做点事");

            var offFeedback = Assert.Single(offReasoner.Calls[1], m => m.Content.Contains("tool-result:"));
            Assert.DoesNotContain("已用 1 步", offFeedback.Content);
        }

        [Fact]
        public async Task HardCheckpoint_RefusesReadOnlyCalls()
        {
            var tool = new FakeTool { IsReadOnly = true };
            var reasoner = new ScriptedReasoner(
                Loops.Call("echo", "{\"x\":\"a\"}"),
                Loops.Call("echo", "{\"x\":\"b\"}"),
                "结束");
            var loop = new AgentLoop(new ToolRegistry([tool]), reasoner,
                new AgentPolicy
                {
                    StepCheckpointWarn = 0,
                    StepCheckpointSoft = 0,
                    StepCheckpointHard = 2,
                    StepHintEvery = 0,
                    ExplorationGuard = false
                });

            var result = await loop.RunAsync([], "做点事");

            Assert.Equal(1, tool.Calls);                     // 第 2 步起的只读调用被拒收
            Assert.True(result.Guards.CheckpointHardStops >= 1);
            Assert.Equal("结束", result.FinalAnswer);
        }

        private sealed class DelegateStep : IAgentStep
        {
            private readonly Func<AgentState, AgentRunContext, AgentStepResult> _run;

            public DelegateStep(string name, Func<AgentState, AgentRunContext, AgentStepResult> run)
            {
                Name = name;
                _run = run;
            }

            public string Name { get; }

            public Task<AgentStepResult> RunAsync(
                AgentState state, AgentRunContext context, CancellationToken ct)
                => Task.FromResult(_run(state, context));
        }
        /// <summary>
        /// 「长时间无输出」但 prompt 远低于窗口：不当成上下文超限去丢中段（额度排队也长这样），按原始异常交回。
        /// </summary>
        [Fact]
        public async Task StalledTurn_Below_Threshold_Keeps_History()
        {
            var messages = Enumerable.Range(0, 4)
                .Select(_ => new LlmMessage("user", new string('話', 1_000)))
                .ToList();
            var reasoner = new StallOnceReasoner();
            var state = new AgentState(messages, "");
            var context = new AgentRunContext
            {
                Reasoner = reasoner,
                ContextLimit = 1_000_000,
                Policy = new AgentPolicy()
            };

            await Assert.ThrowsAsync<OpenLoop.Core.OpenCode.OpenCodeStalledException>(
                () => new InferenceStep().RunAsync(state, context, CancellationToken.None));

            Assert.Equal(1, reasoner.Calls.Count);          // 没有为摘要再打一次模型
            Assert.Null(state.Result?.Compaction);
        }

        /// <summary>prompt 已到压缩阈值时，「长时间无输出」才按规模处理：丢中段并留记录。</summary>
        [Fact]
        public async Task StalledTurn_At_Threshold_Drops_Middle()
        {
            var messages = Enumerable.Range(0, 12)
                .Select(_ => new LlmMessage("user", new string('話', 2_000)))
                .ToList();
            var reasoner = new StallOnceReasoner();
            var state = new AgentState(messages, "") { LastPromptTokens = 900_000 };
            var context = new AgentRunContext
            {
                Reasoner = reasoner,
                ContextLimit = 1_000_000,
                Policy = new AgentPolicy()
            };

            var result = await new InferenceStep().RunAsync(state, context, CancellationToken.None);

            Assert.True(result.Applied);
            Assert.Contains(result.Effects, effect => effect is ReplaceMessagesEffect);
            Assert.True(state.Result.Compaction?.Omitted);
            Assert.Equal(1, reasoner.Calls.Count);
        }

        [Theory]
        [InlineData(793, 100_000, false)]      // 实测：OpenCode 报 793，本地估算约 10 万
        [InlineData(1000, 0, true)]            // 空历史无从比对
        [InlineData(244_775, 200_000, true)]
        [InlineData(900_000, 100_000, false)]  // 报得比估算大一个数量级也不可信
        public void Reported_prompt_tokens_must_match_local_estimate(int reported, int estimated, bool ok)
            => Assert.Equal(ok, InferenceStep.PlausiblePromptTokens(reported, estimated));

        /// <summary>上游报出明显不可信的输入 token（793 对约 10 万估算）时丢弃，别污染后续压缩判定与记录。</summary>
        [Fact]
        public async Task Implausible_reported_tokens_are_not_stored_as_prompt_tokens()
        {
            var messages = Enumerable.Range(0, 10)
                .Select(_ => new LlmMessage("user", new string('話', 2_000)))  // 估算约 2 万 token
                .ToList();
            var state = new AgentState(messages, "");
            var context = new AgentRunContext
            {
                Reasoner = new TinyTokensReasoner(793),
                ContextLimit = 1_000_000,
                Policy = new AgentPolicy()
            };

            await new InferenceStep().RunAsync(state, context, CancellationToken.None);

            Assert.Null(state.LastPromptTokens);
        }

        /// <summary>实测输入 token 明显偏小（793 对约 2.4 万估算）时，压缩记录与阈值都用本地估算兜底。</summary>
        [Fact]
        public async Task CompressionRecordBefore_uses_larger_of_measured_and_estimate()
        {
            var messages = Enumerable.Range(0, 12)
                .Select(_ => new LlmMessage("user", new string('話', 2_000)))
                .ToList();
            var state = new AgentState(messages, "") { LastPromptTokens = 793 };
            var context = new AgentRunContext
            {
                Reasoner = new StallOnceReasoner(),
                ContextLimit = 20_000,
                Policy = new AgentPolicy()
            };

            await new InferenceStep().RunAsync(state, context, CancellationToken.None);

            Assert.NotNull(state.Result.Compaction);
            Assert.True(state.Result.Compaction.Before > 10_000);
            Assert.True(state.Result.Compaction.Before > state.Result.Compaction.After);
        }

        /// <summary>上游自己压过上下文时，把这次 prompt 记成该模型的实际上限（实测 × LearnedRatio），本轮立刻收紧。</summary>
        [Fact]
        public async Task Upstream_compaction_learns_smaller_context_limit()
        {
            string model = "test/upstream-compact-" + Guid.NewGuid().ToString("N");
            var messages = Enumerable.Range(0, 20)
                .Select(_ => new LlmMessage("user", new string('話', 2_000)))
                .ToList();
            var state = new AgentState(messages, "");
            var context = new AgentRunContext
            {
                Reasoner = new CompactingModelReasoner(model, "上游摘要"),
                ContextLimit = 1_000_000,
                Policy = new AgentPolicy()
            };

            await new InferenceStep().RunAsync(state, context, CancellationToken.None);

            Assert.True(context.ContextLimit < 1_000_000);
            int expected = (int)Math.Round(AgentContext.EstimateTokens(messages)
                * OpenLoop.Core.OpenCode.OpenCodeStallBudget.LearnedRatio);
            Assert.Equal(expected, context.ContextLimit);
            Assert.True(OpenLoop.Core.OpenCode.OpenCodeStallBudget.Limit(model) > 0);
        }

        /// <summary>压缩后几乎没降（压后 ≥ 压前 × 0.8）时闸门 Pass，不重入本步、不再打模型。</summary>
        [Fact]
        public async Task CompressionStep_Does_Not_Reenter_When_Reduction_Is_Tiny()
        {
            // 压前估算约 9.6k token（本地估算）：8 条长散文（不匹配 TypeCompressor，阶段 2 不动它）
            var messages = Enumerable.Range(0, 8)
                .Select(_ => new LlmMessage("user", new string('話', 1_200)))
                .ToList();
            // 假 reasoner 返回一段几乎一样大的「摘要」：压后 ≈ 压前，必须 Pass 而不是重入再打一次模型
            var reasoner = new CountingBigSummaryReasoner(new string('話', 9_000));
            var step = new CompressionStep();
            var state = new AgentState(messages, "") { LastPromptTokens = 100_000 }; // 实测值超阈值，进入压缩
            var context = new AgentRunContext
            {
                Reasoner = reasoner,
                ContextLimit = 100_000, // CompressAt 0.8 → 阈值 80k；before=100k 超阈值
                Policy = new AgentPolicy()
            };

            var result = await step.RunAsync(state, context, CancellationToken.None);

            // Pass：Applied=false、无效果、没有替换消息，模型只被调了一次（CompressAsync 内），不会每轮重入
            Assert.False(result.Applied);
            Assert.Empty(result.Effects);
            Assert.Equal(1, reasoner.Calls);
            Assert.Equal(0, state.Result.Guards.Compressions);
        }

        /// <summary>护栏注入的「（系统提示）…」要记下到达步号：宿主按步把提示插进思维链，而不是堆到轮末。</summary>
        [Fact]
        public void System_hint_effect_records_arrival_step()
        {
            var state = new AgentState([], "hi") { Step = 7 };
            var context = new AgentRunContext { Policy = new AgentPolicy() };

            new AppendMessageEffect("user", "（系统提示）本轮已跑 10 分钟。").Apply(state, context);
            new AppendMessageEffect("user", "普通用户消息").Apply(state, context);

            var hint = Assert.Single(state.Result.SystemHints);
            Assert.Equal(7, hint.Step);
            Assert.Contains("已跑 10 分钟", hint.Text);
        }

        [Fact]
        public async Task Free_mode_enforces_byte_cap_and_chunks_summary_calls()
        {
            int limit = 24 * 1024;
            var messages = new List<LlmMessage> { new("system", "sys") };
            for (int i = 0; i < 12; i++)
            {
                messages.Add(new("user", $"第{i}轮：" + new string('甲', 2000)));
                messages.Add(new("assistant", $"回复{i}：" + new string('乙', 400)));
            }
            var state = new AgentState(messages, "继续当前任务");
            Assert.True(OpenCodeReasoner.PromptByteCount(state.Messages) > limit);
            var reasoner = new FreeSummaryReasoner("摘要：文件 src/a.cs，关键数字 42。检索线索：src/a.cs 42");
            var context = new AgentRunContext
            {
                Reasoner = reasoner,
                Policy = new AgentPolicy(),
                ContextLimit = 1_000_000,
                PromptByteLimit = limit
            };

            var result = await new CompressionStep().RunAsync(state, context, CancellationToken.None);

            Assert.True(result.Applied);
            new AgentStateMachine([new CompressionStep()]).Apply(state, context, result);
            Assert.True(OpenCodeReasoner.PromptByteCount(state.Messages) <= limit);
            Assert.Contains(state.Messages, m => (m.Content ?? "").StartsWith(AgentContext.SummaryPrefix));
            Assert.Contains("src/a.cs", AgentContext.SummaryOf(state.Messages));
            Assert.Contains(state.Messages, m => (m.Content ?? "").Contains("ReadSession(session=\"self\"")
                                                && (m.Content ?? "").Contains("query="));
            Assert.NotEmpty(reasoner.Calls);
            Assert.All(reasoner.Calls, prompt =>
                Assert.True(OpenCodeReasoner.PromptByteCount([new LlmMessage("user", prompt)]) <= limit));
            Assert.Equal(1, state.Result.Guards.Compressions);
            Assert.NotNull(state.Result.Compaction);
        }

        [Fact]
        public async Task Free_mode_falls_back_to_omission_when_summary_fails()
        {
            int limit = 16 * 1024;
            var messages = new List<LlmMessage> { new("system", "sys") };
            for (int i = 0; i < 8; i++) messages.Add(new("user", "第" + i + "轮 " + new string('甲', 1200)));
            messages.Add(new("assistant", "已收到"));
            var state = new AgentState(messages, "继续");
            var context = new AgentRunContext
            {
                Reasoner = new ThrowingFreeSummaryReasoner(),
                Policy = new AgentPolicy(),
                ContextLimit = 1_000_000,
                PromptByteLimit = limit
            };

            var result = await new CompressionStep().RunAsync(state, context, CancellationToken.None);

            Assert.True(result.Applied);
            new AgentStateMachine([new CompressionStep()]).Apply(state, context, result);
            Assert.True(OpenCodeReasoner.PromptByteCount(state.Messages) <= limit);
            Assert.Contains(state.Messages, m => (m.Content ?? "").StartsWith(OpenCodeFree.OmittedPrefix));
            Assert.Contains(state.Messages, m => (m.Content ?? "").Contains("ReadSession"));
            Assert.True(state.Result.Compaction?.Omitted == true);
        }

        [Fact]
        public async Task Free_mode_compacts_after_long_assistant_output_under_cap()
        {
            string longBody = "关键结论：src/b.cs 第 88 行需要修改。" + new string('詳', 4500);
            var messages = new List<LlmMessage>
            {
                new("system", "sys"),
                new("user", "分析一下"),
                new("assistant", longBody)
            };
            var state = new AgentState(messages, "继续");
            var reasoner = new FreeSummaryReasoner("摘要：src/b.cs 第 88 行；检索线索：src/b.cs 88");
            var context = new AgentRunContext
            {
                Reasoner = reasoner,
                Policy = new AgentPolicy(),
                ContextLimit = 1_000_000,
                PromptByteLimit = OpenCodeFree.PromptByteLimit
            };
            Assert.True(OpenCodeReasoner.PromptByteCount(state.Messages) < context.PromptByteLimit);

            var result = await new CompressionStep().RunAsync(state, context, CancellationToken.None);

            Assert.True(result.Applied);
            new AgentStateMachine([new CompressionStep()]).Apply(state, context, result);
            Assert.NotEmpty(reasoner.Calls);
            Assert.DoesNotContain(state.Messages, m => (m.Content ?? "").Contains(new string('詳', 100)));
            Assert.Contains(state.Messages, m => (m.Content ?? "").Contains("ReadSession(session=\"self\""));
            Assert.Equal("继续", state.Messages[^1].Content);
            Assert.Contains("src/b.cs", AgentContext.SummaryOf(state.Messages));
        }

        [Fact]
        public async Task Non_free_mode_does_not_trigger_free_compaction()
        {
            var messages = Enumerable.Range(0, 6)
                .Select(i => new LlmMessage(i % 2 == 0 ? "user" : "assistant", "长" + new string('字', 5000)))
                .ToList();
            var state = new AgentState(messages, "继续");
            var reasoner = new FreeSummaryReasoner("不应调用");
            var context = new AgentRunContext
            {
                Reasoner = reasoner, Policy = new AgentPolicy(), ContextLimit = 1_000_000
            };

            var result = await new CompressionStep().RunAsync(state, context, CancellationToken.None);

            Assert.False(result.Applied);
            Assert.Empty(reasoner.Calls);
        }

        [Fact]
        public void Free_tier_is_detected_only_for_free_opencode_models()
        {
            Func<CancellationToken, Task<(OpenCodeClient Client, OpenCodeModelRef Model)>> resolve =
                _ => throw new InvalidOperationException();
            Assert.True(new OpenCodeReasoner(resolve, "opencode/deepseek-v4.1-flash-free@opencode").FreeTier);
            Assert.False(new OpenCodeReasoner(resolve, "opencode/deepseek-v4.1-flash@opencode").FreeTier);
            Assert.False(new OpenCodeReasoner(resolve, "openrouter/deepseek-free").FreeTier);
        }

        [Fact]
        public void Agent_loop_enables_byte_limit_only_for_free_opencode_reasoner()
        {
            Func<CancellationToken, Task<(OpenCodeClient Client, OpenCodeModelRef Model)>> resolve =
                _ => throw new InvalidOperationException();
            var free = new OpenCodeReasoner(resolve, "opencode/deepseek-v4.1-flash-free@opencode");
            var paid = new OpenCodeReasoner(resolve, "opencode/deepseek-v4.1-flash@opencode");
            Assert.True(Loops.Build(new FakeTool(), free).CreateContext().PromptByteLimit > 0);
            Assert.Equal(0, Loops.Build(new FakeTool(), paid).CreateContext().PromptByteLimit);
        }
    }

    /// <summary>上报一个明显小于实际上下文的输入 token（模拟 OpenCode 的 session.tokens.input 报 793）。</summary>
    internal sealed class TinyTokensReasoner(int tokensIn) : IReasoner
    {
        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
            => Task.FromResult(new CompletionResult { Content = "完成", TokensIn = tokensIn });
    }

    internal sealed class CompactingModelReasoner(string model, string summary) : IReasoner, OpenLoop.Core.Reasoning.IModelIdentified
    {
        public string ModelId => model;

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
            => Task.FromResult(new CompletionResult { Content = "完成", Compaction = summary });
    }

    internal sealed class CountingBigSummaryReasoner(string summary) : IReasoner
    {
        public int Calls { get; private set; }

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new CompletionResult { Content = summary });
        }
    }

    internal sealed class FreeSummaryReasoner(string summary) : IReasoner
    {
        public List<string> Calls { get; } = [];

        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
        {
            Calls.Add(messages[0].Content ?? "");
            return Task.FromResult(new CompletionResult { Content = summary });
        }
    }

    internal sealed class ThrowingFreeSummaryReasoner : IReasoner
    {
        public Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct = default)
            => throw new InvalidOperationException("摘要通道炸了");
    }
}
