using OpenLoop.Core.Messages;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;

namespace OpenLoop.App.Remote
{
    /// <summary>Worker 快照/轮次 → 共享视图接口的适配（零拷贝：接口只投影已有字段）。</summary>
    public sealed class WorkerRemoteTurn : IRemoteTurn
    {
        private readonly WorkerTurn _t;
        public WorkerRemoteTurn(WorkerTurn t) => _t = t;
        public string User => _t.User;
        public string Assistant => _t.Assistant;
        public string Reasoning => _t.Reasoning;
        public string ToolLines => _t.ToolLines;
        public IReadOnlyList<string> ToolDetails => _t.ToolDetails;
        public string Timeline => _t.Timeline;
        public int Steps => _t.Steps;
        public int ModelSteps => _t.ModelSteps;
        public long Ms => _t.Ms;
        public bool Streaming => _t.Streaming;
        public bool Notice => _t.Notice;
        public string NoticeKind => _t.NoticeKind;
        public bool Superseded => _t.Superseded;
        public bool SuppressUi => _t.SuppressUi;
        public string Status => _t.Status;
        public string Checkpoint => _t.Checkpoint;
        public List<LlmMessage> Transcript => _t.Transcript;
        public List<(int Step, int StepSpan, string Thinking, string Answer)> PhasePairs =>
            _t.Phases?.Select(p => (p.Step, p.StepSpan, p.Thinking, p.Answer)).ToList();
        public IReadOnlyList<(string Text, string Kind, int? Step)> Notes =>
            _t.Notes?.Select(n => (n.Text, n.Kind, n.Step)).ToList() ?? [];
        public IReadOnlyList<ChatImageRowEntry> ImageRows => _t.ImageRows;
        public bool EvalEligible => _t.EvalEligible;
        public int EvalTurnIndex => _t.EvalTurnIndex;
    }

    public sealed class WorkerRemoteSnapshot : IRemoteSnapshot, IBypassRevisionSnapshot
    {
        private readonly WorkerSessionSnapshot _s;
        public WorkerRemoteSnapshot(WorkerSessionSnapshot s, bool bypassRevision = false)
        {
            _s = s;
            BypassRevision = bypassRevision;
        }

        public bool BypassRevision { get; }

        /// <summary>原快照（AwaitRunAsync 的返回值要能转回具体类型给调用方用）。</summary>
        public WorkerSessionSnapshot Underlying => _s;
        public int Revision => _s.Revision;
        public string State => _s.State;
        // 非运行帧一律当「没有在跑的那一轮」：与 /stop 赛跑的旧帧仍带 running 的 ActiveModel，
        // 留着会压住用户新选的模型（停止后改模型不生效）。
        private bool Running => string.Equals(_s.State, WorkerSessionHost.Running, StringComparison.OrdinalIgnoreCase);
        public string ActiveModel => Running ? _s.ActiveModel ?? "" : "";
        public string ActiveEffort => Running ? _s.ActiveEffort ?? "" : "";
        public int ActiveContextLimit => _s.ActiveContextLimit;
        public int RoundSeconds => _s.RoundSeconds;
        public string Outcome => _s.Outcome;
        public decimal? Cost => _s.Cost;
        public int? ContextTokens => _s.ContextTokens;
        public string TraceDirectory => _s.TraceDirectory;
        public IReadOnlyList<IRemoteTurn> Turns => (_s.Turns ?? []).Select(t => new WorkerRemoteTurn(t)).ToList();
        public IReadOnlyList<string> Pending => _s.Pending;
        public IReadOnlyList<bool> PendingAuto => _s.PendingAuto;
        public IReadOnlyList<string> PendingNotice => _s.PendingNotice;
        public IReadOnlyList<bool> PendingImmediate => _s.PendingImmediate;
        public IReadOnlyList<string> PendingTag => _s.PendingTag;
        public IReadOnlyList<IRemotePrompt> Prompts => (_s.Prompts ?? []).Select(p => new WorkerRemotePrompt(p)).ToList();
        public int ThrottleSeq => _s.ThrottleSeq;
        public string ThrottleModel => _s.ThrottleModel;
        public int ThrottlePerMinute => _s.ThrottlePerMinute;
        public int ThrottleWaitedMs => _s.ThrottleWaitedMs;
        public bool ThrottleWaiting => _s.ThrottleWaiting;
        public int ThrottleRemaining => _s.ThrottleRemaining;
        public int ThrottleSkipSeconds => _s.ThrottleSkipSeconds;
        public int SecurityNoticeSeq => _s.SecurityNoticeSeq;
        public string SecurityNotice => _s.SecurityNotice;
        public bool HistoryReleased => _s.HistoryReleased;
        public int ReleasedTurns => _s.HistoryReleased ? _s.ReleasedTurns : 0;
    }

    public sealed class WorkerRemotePrompt : IRemotePrompt
    {
        private readonly WorkerPromptView _p;
        public WorkerRemotePrompt(WorkerPromptView p) => _p = p;
        public string Id => _p.Id;
        public string Kind => _p.Kind;
        public string Category => _p.Category;
        public string Text => _p.Text;
        public string Tool => _p.Tool;
        public string Detail => _p.Detail;
        public string Reason => _p.Reason;
    }

    /// <summary>Loop 快照/轮次 → 共享视图接口的适配。</summary>
    public sealed class LoopRemoteTurn : IRemoteTurn
    {
        private readonly LoopTurn _t;
        public LoopRemoteTurn(LoopTurn t) => _t = t;
        public string User => _t.User;
        public string Assistant => _t.Assistant;
        public string Reasoning => _t.Reasoning;
        public string ToolLines => _t.ToolLines;
        public IReadOnlyList<string> ToolDetails => _t.ToolDetails;
        public string Timeline => _t.Timeline;
        public int Steps => _t.Steps;
        public int ModelSteps => _t.ModelSteps;
        public long Ms => _t.Ms;
        public bool Streaming => _t.Streaming;
        public bool Notice => _t.Notice;
        public string NoticeKind => _t.NoticeKind;
        public bool Superseded => _t.Superseded;
        public bool SuppressUi => _t.SuppressUi;
        public string Status => _t.Status;
        public string Checkpoint => _t.Checkpoint;
        public List<LlmMessage> Transcript => _t.Transcript;
        public List<(int Step, int StepSpan, string Thinking, string Answer)> PhasePairs =>
            _t.Phases?.Select(p => (p.Step, p.StepSpan, p.Thinking, p.Answer)).ToList();
        public IReadOnlyList<(string Text, string Kind, int? Step)> Notes =>
            _t.Notes?.Select(n => (n.Text, n.Kind, n.Step)).ToList() ?? [];
        public IReadOnlyList<ChatImageRowEntry> ImageRows => _t.ImageRows;
    }

    public sealed class LoopRemoteSnapshot : IRemoteSnapshot, IBypassRevisionSnapshot
    {
        private readonly LoopSessionSnapshot _s;
        public LoopRemoteSnapshot(LoopSessionSnapshot s, bool bypassRevision = false)
        {
            _s = s;
            BypassRevision = bypassRevision;
        }

        /// <summary>跳过 ApplySnapshot 的 revision 去重（调用方已确认这是要补的帧，例如空闲态补轮次）。</summary>
        public bool BypassRevision { get; }
        /// <summary>原快照（AwaitRunAsync 的返回值要能转回具体类型给调用方用）。</summary>
        public LoopSessionSnapshot Underlying => _s;
        public int Revision => _s.Revision;
        public string State => _s.State;
        public string ActiveModel => _s.ActiveModel ?? "";
        public string ActiveEffort => _s.ActiveEffort ?? "";
        public int ActiveContextLimit => _s.ActiveContextLimit;
        public int RoundSeconds => _s.RoundSeconds;
        public string Outcome => _s.Outcome;
        public decimal? Cost => _s.Cost;
        public int? ContextTokens => _s.ContextTokens;
        public string TraceDirectory => _s.TraceDirectory;
        public IReadOnlyList<IRemoteTurn> Turns => (_s.Turns ?? []).Select(t => new LoopRemoteTurn(t)).ToList();
        public IReadOnlyList<string> Pending => _s.Pending;
        public IReadOnlyList<bool> PendingAuto => _s.PendingAuto;
        public IReadOnlyList<string> PendingNotice => _s.PendingNotice;
        public IReadOnlyList<bool> PendingImmediate => _s.PendingImmediate;
        public IReadOnlyList<string> PendingTag => _s.PendingTag;
        public IReadOnlyList<IRemotePrompt> Prompts => (_s.Prompts ?? []).Select(p => new LoopRemotePrompt(p)).ToList();
        public int ThrottleSeq => _s.ThrottleSeq;
        public string ThrottleModel => _s.ThrottleModel;
        public int ThrottlePerMinute => _s.ThrottlePerMinute;
        public int ThrottleWaitedMs => _s.ThrottleWaitedMs;
        public bool ThrottleWaiting => _s.ThrottleWaiting;
        public int ThrottleRemaining => _s.ThrottleRemaining;
        public int ThrottleSkipSeconds => _s.ThrottleSkipSeconds;
        public int SecurityNoticeSeq => _s.SecurityNoticeSeq;
        public string SecurityNotice => _s.SecurityNotice;
        public bool HistoryReleased => _s.HistoryReleased;
        public int ReleasedTurns => _s.HistoryReleased ? _s.ReleasedTurns : 0;
    }

    public sealed class LoopRemotePrompt : IRemotePrompt
    {
        private readonly LoopPromptView _p;
        public LoopRemotePrompt(LoopPromptView p) => _p = p;
        public string Id => _p.Id;
        public string Kind => _p.Kind;
        public string Category => _p.Category;
        public string Text => _p.Text;
        public string Tool => _p.Tool;
        public string Detail => _p.Detail;
        public string Reason => _p.Reason;
    }

    /// <summary>接口补一个 Prompts 成员放这里：IRemoteSnapshot 本体在 RemoteSessionView.cs，这条扩展挂接口上。</summary>
    public static class RemoteSnapshotExtensions
    {
        public static IReadOnlyList<IRemotePrompt> Prompts(this IRemoteSnapshot snapshot)
            => snapshot switch
            {
                WorkerRemoteSnapshot w => w.Prompts,
                LoopRemoteSnapshot l => l.Prompts,
                _ => []
            };
    }
}
