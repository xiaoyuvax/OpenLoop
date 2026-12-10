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
            public void OnStepProgress(int steps, int seconds) { }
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
            public int Steps => 0;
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
        }

        private sealed class FakeSnapshot : IRemoteSnapshot
        {
            public FakeSnapshot(params IRemoteTurn[] turns) => Turns = turns;

            public int Revision => 0;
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
        }
    }
}
