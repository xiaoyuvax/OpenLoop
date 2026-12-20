using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Service.Storage;

namespace OpenLoop.Service.Sessions
{
    /// <summary>
    /// Worker / Loop 共用的轮次。两个角色的差异（分段拷贝的 Phase 类型、宿主前缀）留在派生类里。
    /// </summary>
    public class SessionTurn
    {
        public string User { get; set; } = "";
        public string Assistant { get; set; } = "";
        public string Reasoning { get; set; } = "";
        public string ToolLines { get; set; } = "";

        /// <summary>
        /// 与 <see cref="ToolLines"/> 逐条对应的完整调用文本（参数不省略）：点开工具行 gutter 图标看原文用。
        /// 只留最近 40 条（与界面 ChatTurn.MaxToolDetails 同口径）：它要随每拍快照传给界面，
        /// 几百步的轮次全量带会把轮询撑爆；界面按末尾对齐匹配，找不到就退回显示行。
        /// </summary>
        public List<string> ToolDetails { get; set; } = [];

        /// <summary>追加一条完整调用文本（与 ToolLines 同步调用；超出上限丢最旧的）。</summary>
        public void AddToolDetail(string detail)
        {
            ToolDetails ??= [];
            ToolDetails.Add(detail ?? "");
            if (ToolDetails.Count > MaxToolDetails)
                ToolDetails.RemoveRange(0, ToolDetails.Count - MaxToolDetails);
        }

        /// <summary>明细保留条数上限：与界面侧 ChatTurn.MaxToolDetails 保持一致。</summary>
        public const int MaxToolDetails = 40;

        /// <summary>思维片段与工具调用按发生顺序穿插后的文本；旧记录为空，界面回退到两段式。</summary>
        public string Timeline { get; set; } = "";

        /// <summary>采集中的顺序块，只在本进程内用，投影出去的是 <see cref="Timeline"/>。</summary>
        internal RunTimeline TimelineRun { get; set; }

        /// <summary>本轮已执行完的工具调用数（列表/账本/评测的「步数」口径）。</summary>
        public int Steps { get; set; }

        /// <summary>本轮已开始的模型请求数（界面「一步」的口径）：折叠头的「第 N 步」按它编号，
        /// 「工作中…」胶囊与「让他收尾」阈值也按它算——两处必须同一个数，否则并行调用时对不上。</summary>
        public int ModelSteps { get; set; }

        public long Ms { get; set; }
        public bool Streaming { get; set; }
        public bool Failed { get; set; }

        /// <summary>本轮各工具调用次数（评测统计用，§6.6）；运行时累计，随 Persist 落盘。</summary>
        public Dictionary<string, int> ToolCounts { get; set; } = new(StringComparer.Ordinal);

        /// <summary>这一轮实际调用的模型与强度（开轮时从会话抄下来）：中途改模型只影响下一轮，
        /// 详情页靠它显示正在跑的那一轮真正在用的参数。</summary>
        public string Model { get; set; } = "";
        public string Effort { get; set; } = "";

        /// <summary>这一轮开始时的上下文窗口（与 Model 同源）。</summary>
        public int ContextLimit { get; set; }

        /// <summary>即时状态（例如「等待审批：shell …」）：运行中显示在对话尾部，结束时清空。</summary>
        public string Status { get; set; } = "";

        /// <summary>这一轮开始前的 git 快照 id，界面「撤回对话」用它恢复文件。</summary>
        public string Checkpoint { get; set; }

        /// <summary>本轮收尾结果（ok/budget/stopped/error）；评测资格判定用（§6.1「正常收尾」）。</summary>
        public string Outcome { get; set; } = "";

        /// <summary>本轮成本（评测统计用）。</summary>
        public decimal? Cost { get; set; }

        /// <summary>真实任务评测（§6.3）：本轮合格且有终点快照 → gutter 显示马形图标；
        /// 按轮次实时算出，不进聊天历史。点击由宿主按 TurnIndex 打开浮窗。</summary>
        public bool EvalEligible { get; set; }

        /// <summary>本轮在会话轮次里的下标（0 起；-1 = 未知）。宿主按它定位 case 的 sourceTurn。</summary>
        public int EvalTurnIndex { get; set; } = -1;

        /// <summary>本轮是否弹过审批/确认（§6.1「无交互」）；Ask 置位、开轮清零。</summary>
        public bool Prompted { get; set; }

        /// <summary>模型结束原因（content_filter 等），界面据此解释空回复。</summary>
        public string FinishReason { get; set; }

        /// <summary>agent 自动插入的协作提示：界面折叠成一行标题、淡黄底，与用户敲的区分。</summary>
        public bool Notice { get; set; }

        /// <summary>自动提示的来源：collab（协作）/ mention（私信）/ puppet（Puppet 动作），界面据此标折叠头。</summary>
        public string NoticeKind { get; set; } = string.Empty;

        /// <summary>被排队里的「立即」消息顶替（不是用户停止）：正文为空时不补占位说明，下一轮就是那条新消息。</summary>
        public bool Superseded { get; set; }

        /// <summary>回调轮（后台命令结果喂给模型的那一轮）：用户行不显示在界面上——回调全文已回挂到
        /// 发起轮的 Notes（见 Deliver 的空闲回挂），界面不再另画一条独立的「【后台回调】…」用户行；
        /// 模型对回调的回应（正文/工具步骤）照常显示。</summary>
        public bool SuppressUi { get; set; }

        /// <summary>这一轮运行期间插进来的宿主消息（后台回调 / 同伴播报）：界面按宿主提示折成一行，
        /// 不占轮次、也不进模型上下文（模型侧已经按 transcript 的 user 消息收到）。</summary>
        public List<ChatNoteEntry> Notes { get; set; } = [];

        /// <summary>正文区的图片行（picture_row 工具写入）：随快照传给界面、随对话落盘。</summary>
        public List<ChatImageRowEntry> ImageRows { get; set; } = [];

        /// <summary>这一轮结束时的完整消息（含工具调用/结果），用于下一轮的上下文。</summary>
        public List<LlmMessage> Transcript { get; set; }
    }

    /// <summary>一轮里的一段：（本段思维与工具过程，本段正文）。</summary>
    public class SessionPhase
    {
        /// <summary>本段起始的步号（一次模型请求一步）；0 = 不分步。</summary>
        public int Step { get; set; }
        /// <summary>本段跨了几步（步边界落在半句中间时并到下一段，会大于 1）。</summary>
        public int StepSpan { get; set; }
        public string Thinking { get; set; }
        public string Answer { get; set; }
    }
}
