using ChatFlow;
using OpenLoop.App.Remote;
using OpenLoop.Core.Messages;
using OpenLoop.Service.Config;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// 壳侧快照合并（Loop/Worker 共用 RemoteSessionView.ApplySnapshot）：
    /// 新插入/修剪过的轮次必须能继续被映射，不能按「插入前的 local 下标」取轮
    /// （越界 → ArgumentOutOfRangeException，界面上是「投递失败：Index was out of range」）。
    /// </summary>
    public class RemoteSnapshotApplyTests
    {
        [Fact]
        public void Fresh_view_maps_every_inserted_turn()
        {
            var host = new FakeHost();
            var view = new TestView(host);
            var snapshot = new FakeSnapshot(
                new FakeTurn("问一", "答一"),
                new FakeTurn("问二", "答二"));

            Assert.True(view.ApplySnapshot(snapshot));

            Assert.Equal(2, host.Book.Turns.Count);
            Assert.Equal("问一", host.Book.Turns[0].UserText);
            Assert.Equal("答一", host.Book.Turns[0].AssistantText);
            Assert.Equal("问二", host.Book.Turns[1].UserText);
            Assert.Equal("答二", host.Book.Turns[1].AssistantText);
        }

        [Fact]
        public void Pruned_and_new_turns_still_get_mapped()
        {
            var host = new FakeHost();
            // 壳里本地轮一定有 Assistant（AssistantText 的 setter 只在 Assistant 非空时写入）
            host.Book.AddTurn(new ChatTurn
            {
                User = new ChatMessage("user", "多出来的"),
                Assistant = new ChatMessage("assistant", "")
            });
            host.Book.AddTurn(new ChatTurn
            {
                User = new ChatMessage("user", "问一"),
                Assistant = new ChatMessage("assistant", "答一")
            });
            var view = new TestView(host);

            view.ApplySnapshot(new FakeSnapshot(new FakeTurn("问一", "答一"), new FakeTurn("问二", "答二")));

            Assert.Equal(2, host.Book.Turns.Count);
            Assert.Equal("问一", host.Book.Turns[0].UserText);
            Assert.Equal("答一", host.Book.Turns[0].AssistantText);
            Assert.Equal("问二", host.Book.Turns[1].UserText);
            Assert.Equal("答二", host.Book.Turns[1].AssistantText);
        }

        [Fact]
        public void Stale_turn_in_matched_does_not_push_insert_to_head()
        {
            // F-582c99a0：上一帧对齐过的轮这一帧远端没了（本地多出 → stale，被 RemoveTurns 从 Book 删除），
            // 但 matched 数组里还留着它的引用。插入缺轮时若对 stale 引用算 IndexOf（=-1）+1 会把位置打到 0，
            // 新轮插到会话头部 → 每拍被打断、靠下一拍重接，新轮次迟滞/乱序。
            var host = new FakeHost();
            host.Book.AddTurn(new ChatTurn
            {
                User = new ChatMessage("user", "旧问一"), RemoteIndex = 0,
                Assistant = new ChatMessage("assistant", "旧答一")
            });
            host.Book.AddTurn(new ChatTurn
            {
                User = new ChatMessage("user", "旧问二"), RemoteIndex = 1,
                Assistant = new ChatMessage("assistant", "旧答二")
            });
            var view = new TestView(host);

            // 远端把旧问二撤了、旧问一保留，并新加问三：旧问二 → stale 被剪，问三插入
            view.ApplySnapshot(new FakeSnapshot(
                new FakeTurn("旧问一", "答一"),
                new FakeTurn("问三", "答三")));

            // 轮序必须是「旧问一、问三」——问三插在旧问一之后；插到头部（旧问一前）就是回归
            Assert.Equal(2, host.Book.Turns.Count);
            Assert.Equal("旧问一", host.Book.Turns[0].UserText);
            Assert.Equal("问三", host.Book.Turns[1].UserText);
            Assert.Equal("答三", host.Book.Turns[1].AssistantText);
        }

        [Fact]
        public void Stale_turn_between_keeps_middle_insert_position()
        {
            // 中间缺轮 + 尾部 stale 的混合：旧问二变 stale 被剪，新问二插在「旧问一」与「旧问三」之间，
            // 位置计算跳过 stale 引用，不能回 0。
            var host = new FakeHost();
            host.Book.AddTurn(new ChatTurn
            {
                User = new ChatMessage("user", "旧问一"), RemoteIndex = 0,
                Assistant = new ChatMessage("assistant", "答一")
            });
            host.Book.AddTurn(new ChatTurn
            {
                User = new ChatMessage("user", "旧问二"), RemoteIndex = 1,
                Assistant = new ChatMessage("assistant", "旧答二")
            });
            host.Book.AddTurn(new ChatTurn
            {
                User = new ChatMessage("user", "旧问三"), RemoteIndex = 2,
                Assistant = new ChatMessage("assistant", "答三")
            });
            var view = new TestView(host);

            // 远端把旧问二撤了（→ stale），在旧问一/旧问三之间补了新问二
            view.ApplySnapshot(new FakeSnapshot(
                new FakeTurn("旧问一", "答一"),
                new FakeTurn("新问二", "答二"),
                new FakeTurn("旧问三", "答三")));

            Assert.Equal(3, host.Book.Turns.Count);
            Assert.Equal("旧问一", host.Book.Turns[0].UserText);
            Assert.Equal("新问二", host.Book.Turns[1].UserText);
            Assert.Equal("旧问三", host.Book.Turns[2].UserText);
        }

        [Fact]
        public void Idle_snapshot_with_same_revision_still_fills_empty_chatflow_only_when_bypass_revision()
        {
            var host = new FakeHost();
            var view = new TestView(host);
            var snapshot = new FakeSnapshot(new FakeTurn("问一", "答一")) { Revision = 7 };

            Assert.True(view.ApplySnapshot(snapshot));
            Assert.Single(host.Book.Turns);

            // 壳里的视图被清空（模拟空闲页 chatflow 还空着的现场），同一 revision 再来一帧：
            // 去重会把它挡在门外（这一帧一个轮都不补）
            host.Book.Clear();
            Assert.False(view.ApplySnapshot(snapshot));
            Assert.Empty(host.Book.Turns);

            // SyncFromI 的空闲分支绕过 revision 去重：同一版本也能把轮次补回 chatflow
            Assert.True(view.ApplySnapshot(snapshot.WithBypassRevision()));
            Assert.Single(host.Book.Turns);
            Assert.Equal("问一", host.Book.Turns[0].UserText);
        }

        [Fact]
        public void Progress_reports_model_steps_not_tool_steps()
        {
            var host = new FakeHost();
            var view = new TestView(host);

            view.ApplySnapshot(new FakeSnapshot(
                new FakeTurn("问", "答") { Steps = 120, ModelSteps = 12 }) { Revision = 1 });

            Assert.Equal(12, host.LastProgressSteps);
        }

        [Fact]
        public void Echoed_user_turn_is_claimed_not_duplicated()
        {
            // 回车即本地落一条（SessionView/LoopView 的 EchoUserTurn）：回包里的同一轮按正文认领，
            // 既不重复成两条，也不能因为本地轮先占了位而丢掉远端正文。
            var host = new FakeHost();
            host.Book.AddTurn(new ChatTurn
            {
                User = new ChatMessage("user", "问一"),
                Assistant = new ChatMessage("assistant", ""),
                Streaming = true
            });
            var view = new TestView(host);

            view.ApplySnapshot(new FakeSnapshot(new FakeTurn("问一", "答一")) { Revision = 1 });

            Assert.Single(host.Book.Turns);
            Assert.Equal("答一", host.Book.Turns[0].AssistantText);
        }

        [Fact]
        public void Hidden_host_turn_shifts_remaining_raw_indexes()
        {
            // 远端原始轮次里有 User 为空的宿主轮（后台回调结果）：它不进本地镜像，
            // 但占服务端原始下标；撤回时 keep 要用这个下标，否则会多删前面的用户轮。
            var host = new FakeHost();
            var view = new TestView(host);

            view.ApplySnapshot(new FakeSnapshot(
                new FakeTurn("问一", "答一"),
                new FakeTurn("", "后台回调的结果"),
                new FakeTurn("问二", "答二")) { Revision = 1 });

            Assert.Equal(2, host.Book.Turns.Count);
            Assert.Equal(0, RemoteRawTurnIndex.Get(host.Book.Turns[0]));
            Assert.Equal(2, RemoteRawTurnIndex.Get(host.Book.Turns[1]));
            Assert.Equal(2, RemoteTurnAligner.KeepCountFor(host.Book.Turns, 1));
            Assert.Equal(0, RemoteTurnAligner.KeepCountFor(host.Book.Turns, 0));
        }

        private sealed class TestView : RemoteSessionView
        {
            public TestView(IRemoteViewHost host) : base(host, () => null) { }

            protected override string SessionId => "test";

            protected override Task<IRemoteSnapshot> GetAsync(CancellationToken ct)
                => throw new NotSupportedException();

            protected override Task<(bool Changed, IRemoteSnapshot Snapshot)> GetIfChangedAsync(
                long since, CancellationToken ct) => throw new NotSupportedException();

            protected override Task AnswerPromptAsync(IRemotePrompt prompt, int decision, CancellationToken ct)
                => throw new NotSupportedException();
        }

        private sealed class FakeHost : IRemoteViewHost
        {
            public ChatTurnBook Book { get; } = new();
            public bool ThinkingExpandedByDefault => false;
            public long LastRevision { get; set; }

            public void RefreshChatArea(bool structureChanged) { }
            public void UpdateStreamingTurn(string assistantText, bool force) { }
            public void UpdateContext(int? tokens) { }
            public void UpdateActiveModel(string model, string effort, int contextLimit) { }
            public void AskApproval(IRemotePrompt prompt, Action<int> answer) { }
            public void AttachTranscript(ChatTurn turn, IReadOnlyList<LlmMessage> transcript) { }
            public void RememberCheckpoint(ChatTurn turn, string checkpoint) { }
            public void OnThrottled(string model, int perMinute, int waitedMs) { }
            public void OnThrottleState(bool waiting, int perMinute, int remaining, int skipSeconds) { }
            public int LastProgressSteps { get; private set; }
            public void OnStepProgress(int steps, int seconds) => LastProgressSteps = steps;
            public void OnSecurityNotice(string text) { }
        }

        private sealed class FakeTurn : IRemoteTurn
        {
            public FakeTurn(string user, string assistant)
            {
                User = user;
                Assistant = assistant;
            }

            public string User { get; }
            public string Assistant { get; }
            public string Reasoning => "";
            public string ToolLines => "";
            public IReadOnlyList<string> ToolDetails => null;
            public string Timeline => "";
            public int Steps { get; init; }
            public int ModelSteps { get; init; }
            public long Ms => 0;
            public bool Streaming => false;
            public bool Notice => false;
            public string NoticeKind => "";
            public bool Superseded => false;
            public bool SuppressUi => false;
            public string Status => "";
            public string Checkpoint => "";
            public List<LlmMessage> Transcript => null;
            public List<(int Step, int StepSpan, string Thinking, string Answer)> PhasePairs => null;
            public IReadOnlyList<(string Text, string Kind, int? Step)> Notes => null;
            public IReadOnlyList<OpenLoop.Service.Storage.ChatImageRowEntry> ImageRows => null;
        }

        private sealed class FakeSnapshot : IRemoteSnapshot, IBypassRevisionSnapshot
        {
            public FakeSnapshot(params IRemoteTurn[] turns) => Turns = turns;

            public int Revision { get; set; }
            public bool BypassRevision { get; set; }

            public FakeSnapshot WithBypassRevision() => new(Turns.ToArray())
            {
                Revision = Revision,
                BypassRevision = true,
                HistoryReleased = HistoryReleased,
                ReleasedTurns = ReleasedTurns
            };
            public string State => "done";
            public string ActiveModel => "";
            public string ActiveEffort => "";
            public int ActiveContextLimit => 0;
            public int RoundSeconds => 0;
            public string Outcome => "ok";
            public decimal? Cost => null;
            public int? ContextTokens => null;
            public string TraceDirectory => "";
            public IReadOnlyList<IRemoteTurn> Turns { get; }
            public IReadOnlyList<string> Pending => [];
            public IReadOnlyList<bool> PendingAuto => [];
            public IReadOnlyList<string> PendingNotice => [];
            public IReadOnlyList<bool> PendingImmediate => [];
            public IReadOnlyList<string> PendingTag => [];
            public IReadOnlyList<IRemotePrompt> Prompts => [];
            public int ThrottleSeq => 0;
            public string ThrottleModel => "";
            public int ThrottlePerMinute => 0;
            public int ThrottleWaitedMs => 0;
            public bool ThrottleWaiting => false;
            public int ThrottleRemaining => 0;
            public int ThrottleSkipSeconds => 0;
            public int SecurityNoticeSeq => 0;
            public string SecurityNotice => "";
            public bool HistoryReleased { get; set; }
            public int ReleasedTurns { get; set; }
        }
    }
}
