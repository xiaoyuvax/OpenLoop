using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Reasoning;
using OpenLoop.Core.Safety;
using OpenLoop.Service.Config;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Web;
using OpenLoop.Service.Worker;
using Puppet.Core;
using Xunit;

namespace OpenLoop.Service.Tests
{
    [Collection("chat-index")]
    public class WorkerSessionHostTests : IDisposable
    {
        /// <summary>每个测试用独立目录，别把会话写进真实的 %APPDATA%\OpenLoop\chats。</summary>
        private readonly string _chats = Path.Combine(Path.GetTempPath(), "openloop-chat-" + Guid.NewGuid().ToString("N"));

        // 每个测试独立工作区：开轮会往看板登记「Worker 会话 · 工作区」，共享工作区会让
        // 下一个测试的 AnnouncePeers 把残留登记当成同工作区 peer，多插一条协作提示。
        private readonly string _workspace = Path.Combine(Path.GetTempPath(), "openloop-ws-" + Guid.NewGuid().ToString("N"));
        private readonly string _previousRoot;

        public WorkerSessionHostTests()
        {
            _previousRoot = ChatHistory.Root;
            ChatHistory.Root = _chats;
        }

        public void Dispose()
        {
            ChatHistory.Root = _previousRoot;
            AgentBook.Reset();
            try { Directory.Delete(_chats, true); } catch { }
        }

        private static WorkerSessionHost NewHost(
            Func<WorkerRunRequest, CancellationToken, Task<WorkerRunResult>> runner)
            => new(runner);

        /// <summary>鎺掗槦椤归噷鐢ㄦ埛鏁茬殑閭ｉ儴鍒嗭紙鎺掗櫎鍗忎綔鎻愮ず绛?Auto 鏉＄洰锛夈€?/summary>
        private static IReadOnlyList<string> UserPending(WorkerSessionHost host, string id)
        {
            var snapshot = host.Get(id);
            return snapshot.Pending
                .Zip(snapshot.PendingAuto, (text, auto) => (text, auto))
                .Where(p => !p.auto)
                .Select(p => p.text).ToList();
        }

        private WorkerSessionSnapshot NewSession(WorkerSessionHost host)
            => host.Create(_workspace, "openrouter/free", "", () => new AppSettings());

        /// <summary>
        /// 限流真在等时，快照要带 ThrottleWaiting（界面据此把「工作中…」换成「限流中…」），
        /// 并且换帧要靠 Revision —— 正文一字未变，不推 Revision 客户端会按 304 丢掉这一帧。
        /// </summary>
        [Fact]
        public async Task Throttle_wait_is_visible_in_snapshot_and_bumps_revision()
        {
            string model = "throttle-" + Guid.NewGuid().ToString("N");
            const int perMinute = 30;
            for (int i = 0; i < perMinute; i++) CallRate.Record(model);

            var host = new WorkerSessionHost((_, _) => new TaskCompletionSource<WorkerRunResult>().Task);
            var session = host.Create(_workspace, model, "", () => new AppSettings(), "thr00001");
            int before = host.Get(session.Id).Revision;
            Assert.False(host.Get(session.Id).ThrottleWaiting);
            try
            {
                using var cts = new CancellationTokenSource();
                var waiting = CallRate.ThrottleAsync(model, perMinute, cts.Token);

                await WaitAsync(() => host.Get(session.Id).ThrottleWaiting);
                var during = host.Get(session.Id);
                Assert.Equal(perMinute, during.ThrottlePerMinute);
                Assert.Equal(0, during.ThrottleRemaining);
                Assert.True(during.Revision > before, "限流开始要推 Revision，否则 304 会吞掉这一帧");

                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
                await WaitAsync(() => !host.Get(session.Id).ThrottleWaiting);
            }
            finally
            {
                CallRate.Reset(model);
            }
        }

        private static async Task WaitAsync(Func<bool> condition, int timeoutMs = 3000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition()) return;
                await Task.Delay(20);
            }
            Assert.True(condition(), "等待超时");
        }

        [Fact]
        public async Task New_peer_in_the_same_workspace_notice_joins_the_current_turn()
        {
            string peer = "A-peer" + Guid.NewGuid().ToString("N")[..8];
            AgentBook.Heartbeat(peer, "Worker 会话 · " + _chats, "改 ChatFlow", SessionBoard.RunningWaitSeconds, "openloop");
            WorkerRunRequest seen = null;
            var gate = new TaskCompletionSource<WorkerRunResult>();
            try
            {
                var host = NewHost((request, ct) => { seen = request; return gate.Task; });
                var session = host.Create(_chats, "openrouter/free", "", () => new AppSettings());

                host.Send(session.Id, "task", "先做我的");
                await WaitAsync(() => seen != null);

                // 用户反馈：32 步的轮次跑完才看到「新会话已启动」。播报必须落在本轮 Inbox
                // （下一个 step 边界交给模型），不能排在队尾等整轮收尾。
                Assert.DoesNotContain(host.Get(session.Id).Pending, t => t.Contains(peer));
                var notice = Assert.Single(seen.Inbox(), m => m.Content.Contains(peer));
                Assert.Contains("action=\"book\"", notice.Content);

                gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
                await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
            }
            finally
            {
                AgentBook.Release(peer);
                gate.TrySetResult(new WorkerRunResult { Outcome = "ok" });
            }
        }

        [Fact]
        public async Task Snapshot_reports_the_running_turns_model_not_the_selected_one()
        {
            var gate = new TaskCompletionSource<WorkerRunResult>();
            try
            {
                var host = NewHost((request, ct) => gate.Task);
                var session = host.Create(_chats, "model-a", "low", () => new AppSettings());
                host.Send(session.Id, "task", "先做我的");
                await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Running);

                // 中途换模型只影响下一轮：快照仍按正在跑的那一轮显示（详情页据此）
                Assert.True(host.SetModel(session.Id, "model-b", "high"));
                var running = host.Get(session.Id);
                Assert.Equal("model-b", running.Model);
                Assert.Equal("high", running.Effort);
                Assert.Equal("model-a", running.ActiveModel);
                Assert.Equal("low", running.ActiveEffort);

                gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
                await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
                Assert.Equal("", host.Get(session.Id).ActiveModel);
            }
            finally
            {
                gate.TrySetResult(new WorkerRunResult { Outcome = "ok" });
            }
        }

        [Fact]
        public void Peer_that_already_finished_is_not_announced()
        {
            string peer = "A-peer" + Guid.NewGuid().ToString("N")[..8];
            var gate = new TaskCompletionSource<WorkerRunResult>();
            try
            {
                // 已停手的会话：登记还在板上（30 分钟保留期），但不在跑一轮
                AgentBook.Heartbeat(peer, "Loop 会话 · " + _chats, "配置模型", 0, "openloop");

                var host = NewHost((request, ct) => gate.Task);
                var session = host.Create(_chats, "openrouter/free", "", () => new AppSettings());

                host.Send(session.Id, "task", "先做我的");

                Assert.DoesNotContain(host.Get(session.Id).Pending, t => t.Contains(peer));

                gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
                AgentBook.Release(peer);
            }
            finally
            {
                AgentBook.Release(peer);
                gate.TrySetResult(new WorkerRunResult { Outcome = "ok" });
            }
        }

        [Fact]
        public void List_includes_saved_sessions_after_restart()
        {
            ChatHistory.Write(_chats, "webonly",
                [new ChatEntry { User = "hi", Assistant = "yo", Model = "m1", Effort = "low", Steps = 4 }]);
            ChatHistory.Touch(_chats, "webonly", "标题");

            var host = NewHost((request, ct) => Task.FromResult(new WorkerRunResult()));
            var row = Assert.Single(host.List());

            Assert.Equal("webonly", row.Id);
            Assert.Equal(WorkerSessionHost.Idle, row.State);
            Assert.Equal(_chats, row.Workspace);
            // 旧索引条目没有步数：回填后列表（摘要投影）也要带上
            Assert.Equal(4, ChatHistory.BackfillSteps()["webonly"]);
            Assert.Equal(4, Assert.Single(host.List(summary: true)).Steps);
        }

        [Fact]
        public void Create_restores_last_model_when_caller_does_not_pass_one()
        {
            ChatHistory.Write(_chats, "s1",
                [new ChatEntry { User = "a", Model = "openrouter/free", Effort = "low" }]);
            ChatHistory.Touch(_chats, "s1");
            Assert.Equal("openrouter/free", Assert.Single(ChatHistory.Read(_chats, "s1")).Model);

            var host = NewHost((request, ct) => Task.FromResult(new WorkerRunResult()));
            var session = host.Create(_chats, "", "", () => new AppSettings(), "s1");

            Assert.Equal("openrouter/free", session.Model);
            Assert.Equal("low", session.Effort);
        }

        [Fact]
        public async Task Send_runs_and_stores_the_turn()
        {
            var host = NewHost((request, ct) => Task.FromResult(new WorkerRunResult
            {
                Outcome = "ok",
                FinalAnswer = "done",
                Steps = 2
            }));
            var session = NewSession(host);

            Assert.True(host.Send(session.Id, "task", "hi"));
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);

            var snapshot = host.Get(session.Id);
            Assert.Single(snapshot.Turns);
            Assert.Equal("hi", snapshot.Turns[0].User);
            Assert.Equal("done", snapshot.Turns[0].Assistant);
            Assert.Equal(2, snapshot.Turns[0].Steps);
            Assert.False(snapshot.Turns[0].Streaming);
        }

        [Fact]
        public async Task Second_message_queues_then_runs_after_the_first()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            var host = NewHost(async (request, ct) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    await gate.Task.WaitAsync(ct);
                return new WorkerRunResult { Outcome = "ok", FinalAnswer = request.Text };
            });
            var session = NewSession(host);

            host.Send(session.Id, "task", "first");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Running);

            host.Send(session.Id, "task", "second");
            Assert.Single(UserPending(host, session.Id));

            gate.SetResult();
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done && calls >= 2);

            var snapshot = host.Get(session.Id);
            Assert.Equal(2, snapshot.Turns.Count);
            Assert.Empty(UserPending(host, snapshot.Id));
            Assert.Equal("second", snapshot.Turns[1].Assistant);
        }

        [Fact]
        public async Task Error_turn_holds_the_queue_until_new_input()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var calls = new List<string>();
            var host = NewHost(async (request, ct) =>
            {
                lock (calls) calls.Add(request.Text);
                if (calls.Count == 1)
                {
                    await gate.Task.WaitAsync(ct);
                    return new WorkerRunResult { Outcome = "error", ErrorMessage = "boom", FinalAnswer = "boom" };
                }
                return new WorkerRunResult { Outcome = "ok", FinalAnswer = request.Text };
            });
            var session = NewSession(host);

            host.Send(session.Id, "task", "first");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Running);
            host.Send(session.Id, "task", "queued");

            gate.SetResult();
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Interrupted);
            // 失败轮不续发队列：队列留着，也没有自己开下一轮
            Assert.Single(UserPending(host, session.Id));
            await Task.Delay(100);
            Assert.Equal(new[] { "first" }, calls.ToArray());

            // 新输入激活会话：它自己开一轮，队列等它收尾后再按规则发
            host.Send(session.Id, "task", "retry");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done && calls.Count >= 3);

            var snapshot = host.Get(session.Id);
            Assert.Equal(new[] { "first", "retry", "queued" }, calls.ToArray());
            Assert.Empty(UserPending(host, snapshot.Id));
        }

        [Fact]
        public async Task Immediate_message_queues_after_earlier_input_and_interrupts_the_round()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            var host = NewHost(async (request, ct) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    await gate.Task.WaitAsync(ct);
                return new WorkerRunResult { Outcome = "ok", FinalAnswer = request.Text };
            });
            var session = NewSession(host);

            host.Send(session.Id, "task", "first");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Running);

            host.Send(session.Id, "task", "later");
            host.Send(session.Id, "task", "now", immediate: true);
            // 立即消息保持输入顺序：排在已有排队项之后（不是无条件插队首），但仍由 Immediate 标记打断当前轮
            Assert.Equal(new[] { "later", "now" }, host.Get(session.Id).Pending);

            gate.SetResult();
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done && calls >= 3);

            var snapshot = host.Get(session.Id);
            Assert.Equal(3, snapshot.Turns.Count);
            Assert.Equal("later", snapshot.Turns[1].Assistant);
            Assert.Equal("now", snapshot.Turns[2].Assistant);
        }

        [Fact]
        public async Task Fork_copies_completed_turns_into_a_new_session()
        {
            var host = NewHost((request, ct) =>
                Task.FromResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "答：" + request.Text }));
            var session = NewSession(host);
            host.Send(session.Id, "task", "第一轮");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done
                && host.Get(session.Id).Turns.Count == 1);

            string forked = host.Fork(session.Id, -1);
            Assert.NotNull(forked);
            Assert.NotEqual(session.Id, forked);

            var created = host.Create(_workspace, "", "", () => new AppSettings(), forked, autoTitle: false);
            var turn = Assert.Single(created.Turns);
            Assert.Equal("第一轮", turn.User);
            Assert.Equal("答：第一轮", turn.Assistant);
            Assert.Equal(SessionLineage.Fork, SessionLineage.Get(forked)?.Purpose);
            Assert.Equal(session.Id, SessionLineage.Get(forked)?.SourceId);
        }

        [Fact]
        public async Task Peer_notice_does_not_truncate_the_running_turn()
        {
            // F-e5cec5a7：同伴播报只是顺带告知，不能标 Immediate ——
            // 否则 ShouldStop 为真，会话一开轮就被自己刚塞进去的提示截断。
            // 播报由 Start 里的 AnnouncePeers 塞进队列，所以同伴必须在开轮前就登记在板上。
            string peer = "A-peer" + Guid.NewGuid().ToString("N")[..8];
            WorkerRunRequest seen = null;
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                // 与 NewSession 同一工作区（SessionBoard 按 Purpose 后缀比对工作区）
                AgentBook.Heartbeat(peer, "Worker 会话 · " + _workspace, "改 ChatFlow",
                    SessionBoard.RunningWaitSeconds, "openloop");

                var host = NewHost((request, ct) => { seen = request; return gate.Task; });
                var session = NewSession(host);

                host.Send(session.Id, "task", "first");
                await WaitAsync(() => seen != null);

                // 核心不变量：同伴播报（Auto + 非 Immediate）不能让当前轮收尾。
                // 修前这里为 true —— ShouldStopRun 只要见到 Immediate 项就截断本轮，
                // 而 AnnouncePeers 当时正是标 Immediate 插到队首的（F-e5cec5a7）。
                Assert.False(seen.ShouldStop());

                gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
                await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
            }
            finally
            {
                AgentBook.Release(peer);
                gate.TrySetResult(new WorkerRunResult { Outcome = "ok" });
            }
        }

        [Fact]
        public async Task Removing_the_last_immediate_pending_item_retracts_the_soft_stop()
        {
            WorkerRunRequest seen = null;
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = NewHost((request, ct) => { seen = request; return gate.Task; });
            var session = NewSession(host);

            host.Send(session.Id, "task", "first");
            await WaitAsync(() => seen != null);

            host.Send(session.Id, "task", "now", immediate: true);
            Assert.True(seen.ShouldStop());
            // 谁打断的：宿主必须说得出（trace 的 stopSource 靠它，否则事后只剩 outcome=stopped）
            Assert.Equal("queue-immediate", seen.StopSource());

            Assert.True(host.RemovePending(session.Id, 0));
            Assert.False(seen.ShouldStop());
            Assert.Null(seen.StopSource());

            host.Interrupt(session.Id);
            Assert.True(seen.ShouldStop());
            Assert.Equal("interrupt", seen.StopSource());
            host.Interrupt(session.Id, on: false);
            Assert.False(seen.ShouldStop());

            host.EnqueueAuto(session.Id, "peer", "collab");
            Assert.True(seen.ShouldStop());
            Assert.Equal("notice-immediate", seen.StopSource());
            Assert.True(host.RemovePending(session.Id, 0));
            Assert.False(seen.ShouldStop());

            gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
        }

        [Fact]
        public async Task Background_callback_arriving_mid_run_joins_the_current_turn()
        {
            // 用户反馈：48 秒的 dotnet test 回调在运行中的会话里排了 12 分钟，之后又白开一整轮。
            // 运行中到达的宿主消息必须插进当前轮（Inbox），不进排队队列、也不另起一轮。
            WorkerRunRequest seen = null;
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = NewHost((request, ct) => { seen = request; return gate.Task; });
            var session = NewSession(host);

            host.Send(session.Id, "task", "first");
            await WaitAsync(() => seen != null);

            // 已经跑了两步（每次模型请求前都会报 ContextTokens）：回调该锚在这两步之后
            seen.ContextTokens(100);
            seen.ContextTokens(120);

            Assert.True(host.Deliver(session.Id, "【后台回调】dotnet test\n已结束：exit=0"));
            var snapshot = host.Get(session.Id);
            Assert.Empty(snapshot.Pending);
            Assert.Equal(WorkerSessionHost.Running, snapshot.State);

            // 下一个 step 边界就能取到它（本轮的 Inbox），下一次模型请求带的就是这条
            var inbox = seen.Inbox();
            Assert.Single(inbox, m => m.Content.Contains("【后台回调】"));

            // 回调落在本轮轮次的宿主提示行里（界面折成一行、淡黄底），不冒充工具调用行；
            // Step = 到达时已开始的模型请求数：界面据此把它插在那一步之后，而不是全堆到整轮末尾
            var note = Assert.Single(host.Get(session.Id).Turns[^1].Notes);
            Assert.Equal("background", note.Kind);
            Assert.Equal(2, note.Step);
            Assert.DoesNotContain("【后台回调】", host.Get(session.Id).Turns[^1].ToolLines ?? "");

            gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
            // 已送达的回调不再回到队列
            Assert.Empty(host.Get(session.Id).Pending);
        }

        [Fact]
        public async Task Background_callback_is_requeued_when_the_turn_ends_before_sending_it()
        {
            // 回调刚好在模型收尾这一步到达：本轮已结束，插不进去，但绝不能静默丢掉。
            WorkerRunRequest seen = null;
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = NewHost((request, ct) => { seen = request; return gate.Task; });
            var session = NewSession(host);

            host.Send(session.Id, "task", "first");
            await WaitAsync(() => seen != null);

            // 回调在这一步到达，宿主把它交给本轮；模型紧接着就收尾，没换来下一次请求
            Assert.True(host.Deliver(session.Id, "【后台回调】dotnet test\n已结束：exit=0"));
            Assert.Single(seen.Inbox(), m => m.Content.Contains("【后台回调】"));
            gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            // 本轮已结束：回调放回队列后按宿主提示立刻发下一轮（结果新鲜，不必等用户再说话）
            await WaitAsync(() =>
            {
                var turns = host.Get(session.Id).Turns;
                return turns.Count >= 2 && turns[^1].User.Contains("【后台回调】");
            });
            Assert.True(host.Get(session.Id).Turns[^1].Notice);
        }

        [Fact]
        public async Task Background_callback_starts_a_turn_when_the_session_is_idle()
        {
            int calls = 0;
            WorkerRunRequest seen = null;
            var host = NewHost((request, ct) =>
            {
                seen = request;
                Interlocked.Increment(ref calls);
                return Task.FromResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            });
            var session = NewSession(host);

            Assert.True(host.Deliver(session.Id, "【后台回调】dotnet build\n已结束：exit=0"));
            await WaitAsync(() => calls >= 1 && host.Get(session.Id).State == WorkerSessionHost.Done);

            Assert.Equal("【后台回调】dotnet build\n已结束：exit=0", seen.Text);
            Assert.True(host.Get(session.Id).Turns.Last().Notice);
        }

        [Fact]
        public async Task Snapshot_marks_queued_host_notice_with_its_kind()
        {
            WorkerRunRequest seen = null;
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = NewHost((request, ct) => { seen = request; return gate.Task; });
            var session = NewSession(host);

            host.Send(session.Id, "task", "first");
            await WaitAsync(() => seen != null);

            // 自愈「继续」这类宿主消息走 noticeKind 排队（Auto=false）：界面靠 PendingNotice 才认得出、删得掉
            host.Send(session.Id, "task", "继续", noticeKind: "host");

            var snapshot = host.Get(session.Id);
            Assert.Equal(new[] { "继续" }, snapshot.Pending);
            Assert.False(Assert.Single(snapshot.PendingAuto));
            Assert.Equal(new[] { "host" }, snapshot.PendingNotice);

            gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
        }

        [Fact]
        public async Task Stop_cancels_the_run_and_keeps_the_queue()
        {
            int calls = 0;
            var host = NewHost(async (request, ct) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    await Task.Delay(Timeout.Infinite, ct);
                return new WorkerRunResult { Outcome = "ok", FinalAnswer = "resumed" };
            });
            var session = NewSession(host);

            host.Send(session.Id, "task", "first");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Running);

            host.Send(session.Id, "task", "second");
            host.Stop(session.Id);

            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Interrupted);
            Assert.Single(UserPending(host, session.Id));
            Assert.True(host.Get(session.Id).Paused);

            host.Resume(session.Id);
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done && calls >= 2);

            var snapshot = host.Get(session.Id);
            Assert.Empty(UserPending(host, snapshot.Id));
            Assert.Equal("resumed", snapshot.Turns[1].Assistant);
        }

        [Fact]
        public async Task New_input_after_stop_resumes_the_queue()
        {
            int calls = 0;
            var host = NewHost(async (request, ct) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    await Task.Delay(Timeout.Infinite, ct);
                return new WorkerRunResult { Outcome = "ok", FinalAnswer = request.Text };
            });
            var session = NewSession(host);

            host.Send(session.Id, "task", "first");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Running);
            host.Send(session.Id, "task", "queued");
            host.Stop(session.Id);
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Interrupted);
            Assert.True(host.Get(session.Id).Paused);

            // 用户又说了一句（不是点「立即」）：暂停到此为止，这一轮正常收尾就把队列发出去
            host.Send(session.Id, "task", "again");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done && calls >= 3);

            var snapshot = host.Get(session.Id);
            Assert.Empty(UserPending(host, snapshot.Id));
            Assert.False(snapshot.Paused);
            Assert.Equal("queued", snapshot.Turns[^1].Assistant);
        }

        [Fact]
        public async Task Approval_prompt_round_trips_through_the_snapshot()
        {
            var decisions = new List<ApprovalDecision>();
            var host = NewHost((request, ct) =>
            {
                var decision = request.Approve(new ApprovalRequest(
                    ApprovalKind.SensitiveAction, "Shell", "rm -rf build", "删除目录"));
                lock (decisions) decisions.Add(decision);
                return Task.FromResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            });
            var session = NewSession(host);

            host.Send(session.Id, "task", "hi");
            await WaitAsync(() => host.Get(session.Id).Prompts.Count == 1);

            var prompt = host.Get(session.Id).Prompts[0];
            Assert.Equal("approval", prompt.Kind);
            Assert.Equal("sensitive", prompt.Category);
            Assert.Contains("rm -rf build", prompt.Detail);
            Assert.True(host.ResolvePrompt(session.Id, prompt.Id, 2));

            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
            lock (decisions) Assert.Equal(ApprovalDecision.AllowAlways, Assert.Single(decisions));
        }

        [Fact]
        public async Task AutoApprove_skips_the_prompt()
        {
            var decisions = new List<ApprovalDecision>();
            var host = NewHost((request, ct) =>
            {
                lock (decisions) decisions.Add(request.Approve(new ApprovalRequest(
                    ApprovalKind.OutsideWorkspace, "ReadFile", "C:/other/a.txt", "")));
                return Task.FromResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            });
            var settings = new AppSettings { AutoApprove = true };
            var session = host.Create(_workspace, "m", "", () => settings);

            host.Send(session.Id, "task", "hi");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);

            lock (decisions) Assert.Equal(ApprovalDecision.AllowOnce, Assert.Single(decisions));
        }

        [Fact]
        public async Task Turns_are_persisted_and_can_be_reopened_by_id()
        {
            string dir = Path.Combine(Path.GetTempPath(), "openloop-chat-" + Guid.NewGuid().ToString("N"));
            string previous = ChatHistory.Root;
            ChatHistory.Root = dir;
            try
            {
                var host = NewHost((request, ct) => Task.FromResult(new WorkerRunResult
                {
                    Outcome = "ok",
                    FinalAnswer = "persisted",
                    Steps = 1,
                    Transcript = [new LlmMessage("user", "hi"), new LlmMessage("assistant", "persisted")]
                }));

                var session = host.Create(_workspace, "m", "", () => new AppSettings(), "sess01");
                host.Send(session.Id, "task", "hi");
                // 收尾 Persist 在后台任务里排队（开轮即落盘的同一条链路），State=Done 时它可能还没写完盘：
                // 等文件里出现「persisted」再重开，别赌调度顺序。
                await WaitAsync(() => ChatHistory.Read(_workspace, "sess01")
                    .Any(e => e.Assistant == "persisted"));

                var reopened = NewHost((request, ct) => Task.FromResult(new WorkerRunResult { Outcome = "ok" }))
                    .Create(_workspace, "m", "", () => new AppSettings(), "sess01");
                Assert.Single(reopened.Turns);
                Assert.Equal("persisted", reopened.Turns[0].Assistant);
            }
            finally
            {
                ChatHistory.Root = previous;
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        [Fact]
        public async Task Turn_checkpoint_and_system_hint_notes_survive_reopen()
        {
            // F-5540e2be：撤回快照 sha 随对话落盘，重开（进程重启）后旧轮仍能撤回；
            // F-68ad7d3b：护栏注入的「（系统提示）」消息要落成一条宿主提示行（Notes），界面才看得见。
            var host = NewHost((request, ct) =>
            {
                request.Started?.Invoke(new WorkerRunContext { Checkpoint = "abc123" });
                return Task.FromResult(new WorkerRunResult
                {
                    Outcome = "ok",
                    FinalAnswer = "done",
                    Steps = 1,
                    Transcript =
                    [
                        new LlmMessage("user", "hi"),
                        new LlmMessage("user", "（系统提示）已用 30 步。先用一句话写下「现在能回答什么、还缺什么」；缺的不是必需信息就直接收尾。"),
                        new LlmMessage("assistant", "done")
                    ],
                    SystemHints =
                    [
                        new AgentSystemHint
                        {
                            Step = 30,
                            Text = "（系统提示）已用 30 步。先用一句话写下「现在能回答什么、还缺什么」；缺的不是必需信息就直接收尾。"
                        }
                    ]
                });
            });
            var session = host.Create(_workspace, "m", "", () => new AppSettings(), "ckpt01");
            host.Send(session.Id, "task", "hi");
            await WaitAsync(() => ChatHistory.Read(_workspace, "ckpt01") is [var saved] && saved.Assistant == "done");
            var entry = Assert.Single(ChatHistory.Read(_workspace, "ckpt01"));
            Assert.Equal("abc123", entry.Checkpoint);
            var note = Assert.Single(entry.Notes, n => n.Kind == "host" && n.Text.StartsWith("（系统提示）"));
            Assert.Equal(30, note.Step);

            var reopened = NewHost((_, _) => Task.FromResult(new WorkerRunResult { Outcome = "ok" }))
                .Create(_workspace, "m", "", () => new AppSettings(), "ckpt01");
            var turn = Assert.Single(reopened.Turns);
            Assert.Equal("abc123", turn.Checkpoint);
            var reopenedNote = Assert.Single(turn.Notes, n => n.Kind == "host" && n.Text.StartsWith("（系统提示）"));
            Assert.Equal(30, reopenedNote.Step);
        }

        [Fact]
        public async Task A_running_turn_is_on_disk_before_it_finishes()
        {
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = NewHost((_, _) => gate.Task);
            var session = host.Create(_workspace, "m", "", () => new AppSettings(), "sess-run");

            host.Send(session.Id, "task", "半路崩掉也不能丢");
            // 开轮即落盘：还没跑完，盘上就该有这一轮的用户请求（壳崩了 A 只活 1 秒）
            await WaitAsync(() => ChatHistory.Read(_workspace, "sess-run").Any(e => e.User == "半路崩掉也不能丢"));
            Assert.True(ChatHistory.Read(_workspace, "sess-run").Single().Streaming);

            gate.SetResult(new WorkerRunResult { Outcome = "ok" });
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
        }

        [Fact]
        public async Task Truncating_every_turn_removes_the_saved_session()
        {
            var host = NewHost((request, ct) => Task.FromResult(new WorkerRunResult
            {
                Outcome = "ok",
                FinalAnswer = "done"
            }));
            var session = host.Create(_workspace, "m", "", () => new AppSettings(), "sess03");
            host.Send(session.Id, "task", "hi");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
            // Done 在锁内置位，收尾落盘在锁外：等索引里真的出现这条会话，别赌调度顺序
            await WaitAsync(() => ChatHistory.Index().Any(e => e.Id == "sess03"));
            Assert.Single(ChatHistory.Index());

            Assert.True(host.Truncate(session.Id, 0));

            await WaitAsync(() => ChatHistory.Index().Count == 0);
            Assert.Empty(ChatHistory.Index());
            Assert.False(File.Exists(ChatHistory.PathFor(_workspace, "sess03")));
        }

        [Fact]
        public async Task Persisting_a_turn_indexes_the_session_so_the_shell_can_list_it()
        {
            var host = NewHost((request, ct) => Task.FromResult(new WorkerRunResult
            {
                Outcome = "ok",
                FinalAnswer = "done"
            }));
            var session = host.Create(_workspace, "m", "", () => new AppSettings(), "sess02");

            Assert.Empty(ChatHistory.Index());   // 没跑过就没有索引项
            host.Send(session.Id, "task", "hi");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
            // Done 先于收尾落盘置位：等索引里真的出现这条会话再断言
            await WaitAsync(() => ChatHistory.Index().Any(e => e.Id == "sess02"));

            var entry = Assert.Single(ChatHistory.Index());
            Assert.Equal("sess02", entry.Id);
            Assert.Equal(Path.GetFullPath(_workspace), entry.Workspace);
        }

        [Fact]
        public async Task List_summary_keeps_state_but_drops_turn_content()
        {
            var host = NewHost((request, ct) => Task.FromResult(new WorkerRunResult
            {
                Outcome = "ok",
                FinalAnswer = "answer"
            }));
            var session = NewSession(host);
            host.Send(session.Id, "task", "hi");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);

            var brief = Assert.Single(host.List(summary: true));
            Assert.Equal(WorkerSessionHost.Done, brief.State);
            Assert.Equal(session.Workspace, brief.Workspace);
            Assert.Empty(brief.Turns);

            Assert.Single(Assert.Single(host.List()).Turns);
        }

        [Fact]
        public void History_does_not_reuse_the_system_prompt_from_the_transcript()
        {
            var turns = new List<WorkerTurn>
            {
                new()
                {
                    User = "one",
                    Assistant = "answer-1",
                    Transcript =
                    [
                        new LlmMessage("system", "S"),
                        new LlmMessage("user", "one"),
                        new LlmMessage("assistant", "answer-1")
                    ]
                },
                new()
                {
                    User = "two",
                    Assistant = "answer-2",
                    Transcript =
                    [
                        new LlmMessage("system", "S"),
                        new LlmMessage("user", "one"),
                        new LlmMessage("assistant", "answer-1"),
                        new LlmMessage("user", "two"),
                        new LlmMessage("assistant", "answer-2")
                    ]
                }
            };

            var history = WorkerSessionHost.BuildHistory(turns);

            Assert.DoesNotContain(history, m => m.Role == "system");
            Assert.Equal(["one", "answer-1", "two", "answer-2"], history.Select(m => m.Content));
        }

        [Fact]
        public void History_keeps_the_user_text_of_a_failed_turn_but_not_the_error()
        {
            var turns = new List<WorkerTurn>
            {
                new() { User = "改成 Markdown", Assistant = "执行失败：模型接口返回 429 Too Many Requests" },
                new() { User = "继续", Assistant = ServerNotice.FailedPrefix + "provider.free-limit", Failed = true }
            };

            var history = WorkerSessionHost.BuildHistory(turns);

            Assert.Equal(["改成 Markdown", "继续"], history.Select(m => m.Content));
            Assert.All(history, m => Assert.Equal("user", m.Role));
        }

        [Fact]
        public void Write_keeps_the_transcript_a_writer_did_not_have()
        {
            var entry = new ChatEntry
            {
                User = "hi",
                Assistant = "回答",
                Messages = [new ChatMessageEntry { Role = "user", Content = "hi" }]
            };
            ChatHistory.Write(_workspace, "merge1", [entry]);

            // 壳手里的轮次没有 transcript，整表覆盖不能把它抹掉
            ChatHistory.Write(_workspace, "merge1", [new ChatEntry { User = "hi", Assistant = "回答" }]);
            var stored = Assert.Single(ChatHistory.Read(_workspace, "merge1"));
            Assert.Equal("hi", Assert.Single(stored.Messages).Content);

            // 换了轮次（user 对不上）就不该继承别人的 transcript
            ChatHistory.Write(_workspace, "merge1", [new ChatEntry { User = "别的", Assistant = "回答" }]);
            Assert.Null(Assert.Single(ChatHistory.Read(_workspace, "merge1")).Messages);
        }

        [Fact]
        public async Task History_carries_previous_turns()        {
            var histories = new List<List<LlmMessage>>();
            var host = NewHost((request, ct) =>
            {
                lock (histories) histories.Add(request.History.ToList());
                return Task.FromResult(new WorkerRunResult
                {
                    Outcome = "ok",
                    FinalAnswer = "answer-" + histories.Count
                });
            });
            var session = NewSession(host);

            host.Send(session.Id, "task", "one");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
            host.Send(session.Id, "task", "two");
            // Turns 在 Send 时就多一条用户轮，等它到 2 会在第二轮模型调用之前就返回（曾因此偶发只看到 1 次历史）
            await WaitAsync(() => { lock (histories) return histories.Count == 2; });
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);

            lock (histories)
            {
                Assert.Equal(2, histories.Count);
                Assert.Empty(histories[0]);
                Assert.Contains(histories[1], m => m.Role == "user" && m.Content == "one");
                Assert.Contains(histories[1], m => m.Role == "assistant" && m.Content == "answer-1");
            }
        }

        [Fact]
        public async Task Context_tokens_follow_the_stream_and_should_not_wait_for_the_run_to_finish()
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = NewHost(async (request, ct) =>
            {
                request.ContextTokens?.Invoke(1000);
                request.Delta?.Invoke("abcd");
                await gate.Task.WaitAsync(ct);
                return new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" };
            });
            var session = NewSession(host);

            host.Send(session.Id, "task", "hi");
            await WaitAsync(() => host.Get(session.Id).ContextTokens == 1001);
            Assert.Equal(WorkerSessionHost.Running, host.Get(session.Id).State);

            gate.SetResult();
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
            Assert.Equal(1001, host.Get(session.Id).ContextTokens);
        }

        [Fact]
        public async Task Waiting_progress_line_clears_once_the_turn_has_content()
        {
            // 用户反馈：思维链与工具闪现不见了，只剩「等待模型响应…」。
            // 进度行挂在 Status 上时正文区一直有东西，ChatFlow 的尾部闪现与工具行都轮不到。
            // 规则：本轮还什么都没有才挂；一有思维链/工具行就撤，之后模型进度不再盖回来。
            var reasoning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = NewHost(async (request, ct) =>
            {
                request.ModelProgress?.Invoke(
                    new OpenAiCompatibleReasoner.ReasonerProgress("等待模型响应…", 0, TimeSpan.Zero));
                await reasoning.Task.WaitAsync(ct);
                request.Reasoning?.Invoke("先看仓库结构");
                // 下一条进度（下一步的等待）：本轮已有思维链，不该再盖回状态行
                request.ModelProgress?.Invoke(
                    new OpenAiCompatibleReasoner.ReasonerProgress("等待模型响应…", 0, TimeSpan.Zero));
                await gate.Task.WaitAsync(ct);
                return new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" };
            });
            var session = NewSession(host);

            host.Send(session.Id, "task", "hi");
            await WaitAsync(() => host.Get(session.Id).Turns.Count == 1
                                 && host.Get(session.Id).Turns[0].Status == "等待模型响应…");

            reasoning.SetResult();
            await WaitAsync(() => host.Get(session.Id).Turns[0].Reasoning == "先看仓库结构");
            Assert.Equal("", host.Get(session.Id).Turns[0].Status);

            gate.SetResult();
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
        }

        [Fact]
        public async Task The_turn_is_persisted_before_it_finishes()
        {
            // 开轮即落盘（与 Loop 侧同一口径）：进程中途崩了也要在历史里留下这条需求
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = NewHost((request, ct) => gate.Task);
            var session = NewSession(host);

            host.Send(session.Id, "task", "把这轮需求留下来");
            await WaitAsync(() => File.Exists(ChatHistory.PathFor(session.Workspace, session.Id)));

            var entry = Assert.Single(ChatHistory.Read(session.Workspace, session.Id));
            Assert.Equal("把这轮需求留下来", entry.User);
            Assert.True(entry.Streaming);   // 收尾前这一轮还是「在跑」，读回来据此补说明

            gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
        }

        [Fact]
        public async Task Mid_run_steps_are_checkpointed()
        {
            // 流式期间按账本间隔落盘：这里把间隔设成 0，验证每一步都会写出去
            var previous = ChatHistory.DefaultCheckpointInterval;
            ChatHistory.DefaultCheckpointInterval = TimeSpan.Zero;
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = NewHost(async (request, ct) =>
            {
                request.Delta?.Invoke("写到一半");
                request.Step?.Invoke(new OpenLoop.Core.Agent.AgentStepRecord
                {
                    Index = 1, Tool = "ReadFile", ArgsSummary = "path=a.cs", Ok = true, DurationMs = 5
                });
                await gate.Task.WaitAsync(ct);
                return new WorkerRunResult { Outcome = "ok", FinalAnswer = "done", Steps = 1 };
            });
            try
            {
                var session = NewSession(host);
                host.Send(session.Id, "task", "hi");

                // 还没收尾，磁盘上就已经有这一步的工具行与正文
                await WaitAsync(() =>
                {
                    var stored = ChatHistory.Read(session.Workspace, session.Id);
                    return stored.Count == 1 && stored[0].Steps >= 1;
                });
                var entry = Assert.Single(ChatHistory.Read(session.Workspace, session.Id));
                Assert.Contains("ReadFile", entry.ToolLines);
                Assert.Equal("写到一半", entry.Assistant);
                Assert.True(entry.Streaming);
                Assert.Equal(WorkerSessionHost.Running, host.Get(session.Id).State);

                gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done", Steps = 1 });
                await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
                // Done 在锁内先置位，最终落盘在锁外：等盘上这一轮不再是「运行中」快照
                await WaitAsync(() => ChatHistory.Read(session.Workspace, session.Id) is [var last] && !last.Streaming);
            }
            finally
            {
                ChatHistory.DefaultCheckpointInterval = previous;
            }
        }

        /// <summary>
        /// 护栏柔性收尾的说明必须留在轮次正文里（不为空、也没被换成「（已停止）」）：
        /// 2026-12-09 实测上游网关连续 8 次连接失败后，会话看起来像「无用户干预、无报错地停了」，
        /// 用户只能凭这条说明判断要不要「继续」或换模型。
        /// </summary>
        [Fact]
        public async Task Guard_stop_turn_keeps_the_explanation_in_the_answer()
        {
            string answer = ServerNotice.GuardStopped + "上游网关连续返回流式错误，重发后仍未恢复（网关连续 8 次连接失败…）。";
            var host = NewHost((request, ct) => Task.FromResult(new WorkerRunResult
            {
                Outcome = "stopped",
                StoppedByGuard = true,
                FinalAnswer = answer
            }));
            var session = NewSession(host);

            host.Send(session.Id, "task", "查一下账本");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Interrupted);

            var turn = Assert.Single(host.Get(session.Id).Turns);
            Assert.Equal(answer, turn.Assistant);
            Assert.False(turn.Failed);
        }

        /// <summary>被「立即」顶替的轮次仍然留空：下一轮紧接着就是那条新消息，空白是刻意的。</summary>
        [Fact]
        public async Task Superseded_turn_stays_blank_without_an_explanation()
        {
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = NewHost((request, ct) => gate.Task.WaitAsync(ct));
            var session = NewSession(host);

            host.Send(session.Id, "task", "first");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Running);
            host.Send(session.Id, "task", "now", immediate: true);

            gate.SetResult(new WorkerRunResult { Outcome = "stopped" });
            // 被顶替那一轮收尾后紧接着跑「now」（runner 已放行，马上也收尾）：等两轮都落定再断言
            await WaitAsync(() => host.Get(session.Id).Turns.Count >= 2
                                  && host.Get(session.Id).State != WorkerSessionHost.Running);

            var turn = host.Get(session.Id).Turns[0];
            Assert.True(turn.Superseded);
            Assert.Equal("", turn.Assistant);
        }

        [Fact]
        public void A_crashed_blank_turn_reads_back_with_an_actionable_notice()
        {
            // 中途快照留下的「还在跑 + 正文为空」，重开会话时要能看出这一轮断在哪，而不是一条静默空白
            ChatHistory.Write(_workspace, "crash1",
                [new ChatEntry { User = "做一半", Assistant = "", Steps = 12, Streaming = true }]);
            ChatHistory.Touch(_workspace, "crash1");

            var host = NewHost((request, ct) => Task.FromResult(new WorkerRunResult { Outcome = "ok" }));
            var session = host.Create(_workspace, "m", "", () => new AppSettings(), "crash1");

            var turn = Assert.Single(session.Turns);
            Assert.StartsWith(ServerNotice.Interrupted, turn.Assistant);
            Assert.Contains("12", turn.Assistant);
            Assert.False(turn.Streaming);
        }

        [Fact]
        public void A_crashed_turn_with_partial_text_keeps_the_text_under_the_notice()
        {
            // 崩溃前已经产出了一部分正文：读回来要保留内容，但顶上标明「没跑完」，
            // 这句以 ServerNotice.Interrupted 开头，拼上下文时会被剔掉（不当成模型说过的话）
            ChatHistory.Write(_workspace, "crash2",
                [new ChatEntry { User = "做一半", Assistant = "已改到一半", Steps = 7, Streaming = true }]);
            ChatHistory.Touch(_workspace, "crash2");

            var host = NewHost((request, ct) => Task.FromResult(new WorkerRunResult { Outcome = "ok" }));
            var session = host.Create(_workspace, "m", "", () => new AppSettings(), "crash2");

            var turn = Assert.Single(session.Turns);
            Assert.StartsWith(ServerNotice.Interrupted, turn.Assistant);
            Assert.Contains("已改到一半", turn.Assistant);
            Assert.True(ServerNotice.IsNotice(turn.Assistant));
        }

        /// <summary>
        /// 回顾轮的结论只留正文这一份：宿主不再往 Notes 里挂「安全回顾 · …」折叠行
        /// （用户反馈：同一句话在界面上出现两次）。模型一个字没写时才由宿主补这一句。
        /// </summary>
        [Fact]
        public async Task Security_review_round_keeps_one_conclusion_and_no_folded_note()
        {
            string reviewText = null;
            var host = NewHost((request, ct) =>
            {
                if (SecurityReview.IsReviewPrompt(request.Text))
                {
                    reviewText = request.Text;
                    return Task.FromResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "" });
                }
                request.ToolSecurity?.Invoke("Shell", "argv=[\"git\",\"status\"]");
                return Task.FromResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            });
            var session = NewSession(host);

            host.Send(session.Id, "task", "hi");
            await WaitAsync(() => reviewText != null
                                  && host.Get(session.Id).Turns.Count >= 2
                                  && host.Get(session.Id).State == WorkerSessionHost.Done);

            var turn = host.Get(session.Id).Turns[^1];
            // 统计清单那一轮的用户行在界面隐藏（它只是给模型的输入）
            Assert.True(turn.SuppressUi);
            // 模型留空 → 宿主补一句，且只补在正文里
            Assert.Equal(SecurityReview.ConclusionLabel + "未发现可疑问题", turn.Assistant);
            Assert.DoesNotContain(turn.Notes, n => n.Kind == SecurityReview.NoticeKind);
        }

        /// <summary>模型自己写了结论就原样保留，宿主既不覆盖也不另挂折叠行。</summary>
        [Fact]
        public async Task Security_review_round_keeps_the_models_own_conclusion()
        {
            string reviewText = null;
            var host = NewHost((request, ct) =>
            {
                if (SecurityReview.IsReviewPrompt(request.Text))
                {
                    reviewText = request.Text;
                    return Task.FromResult(new WorkerRunResult
                    {
                        Outcome = "ok",
                        FinalAnswer = SecurityReview.ConclusionLabel + "未发现可疑问题"
                    });
                }
                request.ToolSecurity?.Invoke("Shell", "argv=[\"git\",\"status\"]");
                return Task.FromResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            });
            var session = NewSession(host);

            host.Send(session.Id, "task", "hi");
            await WaitAsync(() => reviewText != null
                                  && host.Get(session.Id).Turns.Count >= 2
                                  && host.Get(session.Id).State == WorkerSessionHost.Done);

            var turn = host.Get(session.Id).Turns[^1];
            Assert.Equal(SecurityReview.ConclusionLabel + "未发现可疑问题", turn.Assistant);
            Assert.DoesNotContain(turn.Notes, n => n.Kind == SecurityReview.NoticeKind);
        }

        [Fact]
        public async Task Send_carries_attachments_and_image_model()
        {
            WorkerRunRequest seen = null;
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = NewHost((request, ct) => { seen = request; return gate.Task; });
            var session = NewSession(host);

            host.Send(session.Id, "task", "画一张", false, "gemini-3-pro-image", ["C:/work/a.png"]);
            await WaitAsync(() => seen != null);

            Assert.Equal("gemini-3-pro-image", seen.ImageModel);
            Assert.Equal("C:/work/a.png", Assert.Single(seen.Attachments));
            Assert.Contains("附件", seen.Text);

            gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
        }
    }
}
