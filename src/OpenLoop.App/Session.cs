using System.Linq;
using ChatFlow;

namespace OpenLoop.App
{
    internal enum SessionState
    {
        Idle,
        Running,
        /// <summary>空闲但还在等回调（后台命令 / 协作监测）：与「正常停止」区分，列表按它筛选。</summary>
        Waiting,
        Done,
        Interrupted
    }

    /// <summary>
    /// 一个并行会话：拥有自己的对话、工作目录和 Loop 状态。
    /// 关闭标签页只是移除页面，会话继续存活（任务不会被停止）；页面关掉后视图与轮次会从内存里放下
    /// （<see cref="MainForm"/> 的 ReleaseSessionView），重开时按对话文件重建。
    /// </summary>
    internal sealed class Session
    {
        /// <summary>新会话 id 自带板身份前缀（A-）：与留言板身份同一套命名（见 AgentIdentity.IdFor）。</summary>
        public string Id { get; init; } = "A-" + Guid.NewGuid().ToString("N")[..8];
        public ChatTurnBook Book { get; } = new();
        public SessionState State { get; set; } = SessionState.Idle;

        /// <summary>最近一轮非正常中止（接口报错/额度耗尽等，不含用户停止）：平铺视图据此画警示色外框。</summary>
        public bool Failed { get; set; }

        /// <summary>还在等回调的后台命令数（Shell background=true）：空闲时标签页与列表显示「等待回调」。</summary>
        public int Waiting { get; set; }

        /// <summary>发起方还在等几个协作会话的回调（监测中仍在跑的协作会话数）：标签页显示「· 协作 N」。</summary>
        public int CollabWaiting { get; set; }

        /// <summary>运行中已经多久没有思维链/工具输出（秒）与是否超过账本阈值：标签页换 zzZ、平铺视图淡橙高亮。</summary>
        public int SilentSeconds { get; set; }
        public bool Sleeping { get; set; }

        /// <summary>展示状态：运行中照旧；空闲但有回调在等时是「等待回调」，与正常停止区分（列表可按它筛选）。</summary>
        public SessionState DisplayState => State == SessionState.Running || (Waiting == 0 && CollabWaiting == 0)
            ? State
            : SessionState.Waiting;

        /// <summary>后台命令明细（与 Waiting 同源）：标签页后缀、列表徽标与侧栏「后台」页都读它。</summary>
        public List<OpenLoop.Core.Tools.Builtin.BackgroundTaskView> Background { get; set; } = [];

        /// <summary>后台明细的签名（标签/PID/超时态）：只在变化时刷新控件，不逐条重建。</summary>
        public string BackgroundSig { get; set; } = "";

        /// <summary>待答问卷数：标签页标题用 ● 标出（与后台任务后缀共存）。</summary>
        public int SurveyPending { get; set; }

        /// <summary>冷加载历史（灰图标 = 本次启动前活跃的会话）：打开时轮次一律默认折叠，降低历史渲染量。
        /// 会话重新活跃（发消息/收到外部输入）后置回 false，新内容恢复默认展开策略。</summary>
        public bool ColdHistory { get; set; }

        public DateTime StartedAt { get; init; } = DateTime.Now;

        /// <summary>最后一次活动时间：会话列表按它倒序；开始时间只用于显示。</summary>
        public DateTime LastActiveAt { get; set; } = DateTime.Now;
        public int Steps { get; set; }
        public string Workspace { get; set; } = "";
        public AntdUI.TabPage Page { get; set; }
        public SessionView View { get; set; }

        /// <summary>视图释放时记下的轮数：Book 已清空，会话清单（ReadSession）仍要显示规模。</summary>
        public int ReleasedTurns { get; set; }

        /// <summary>
        /// 全文搜索命中的子行（只在内存，不落盘）：会话列表按它挂树形子行；
        /// 由 <see cref="SessionSearchIndex"/> 在后台算好后填进来，搜索词变空时清掉。
        /// </summary>
        public List<object> SearchRows { get; set; }

        /// <summary>会话列表的「活动时间」列：会话按最后活动倒序，列里也显示它，并带日期（只给时:分会被当成时钟）。</summary>
        public string Started => LastActiveAt.ToString("MM-dd HH:mm");

        public string StepsText => Steps == 0 ? "—" : Steps.ToString();

        /// <summary>会话列表里的复选列（批量删除用）。</summary>
        public bool Selected { get; set; }

        /// <summary>用户重命名或模型总结出来的内容简述；空值只显示工作目录名。</summary>
        public string CustomTitle { get; set; }

        /// <summary>标题是用户手动改的：自动总结（会话启动时那次）不再覆盖。</summary>
        public bool ManualTitle { get; set; }

        /// <summary>[Loop] 页的行：标题按 Loop 规格带前缀。</summary>
        public bool IsLoop { get; init; }

        /// <summary>Bot 会话（OpenBot）：界面用机器人图标区分，普通壳里只读。</summary>
        public bool IsBot => string.Equals(Mode, global::OpenLoop.Service.Sessions.SessionModes.Bot, StringComparison.OrdinalIgnoreCase);

        /// <summary>会话类型（worker | bot）：从快照读回来，决定图标与只读。</summary>
        public string Mode { get; set; } = global::OpenLoop.Service.Sessions.SessionModes.Worker;

        /// <summary>旁路会话（/btw 跑完落成的一份历史）：标题带「旁路 ·」前缀，会话列表用旁路图标；只在用户点开时才成标签页。</summary>
        public bool IsSideWork { get; init; }

        /// <summary>派生用途（SessionLineage.Purpose：fork / btw / collab / complain / transfer / new / target-edit）：图标据此区分分叉与旁路。</summary>
        public string Purpose { get; set; } = "";

        public bool IsFork => string.Equals(Purpose, global::OpenLoop.Service.Storage.SessionLineage.Fork,
            StringComparison.OrdinalIgnoreCase);

        public bool IsBtw => string.Equals(Purpose, global::OpenLoop.Service.Storage.SessionLineage.Btw,
            StringComparison.OrdinalIgnoreCase);

        /// <summary>[Puppet] 页的行：留言板上的会话，标题用不同颜色 + 图标标识。</summary>
        public bool IsPuppet { get; init; }

        public string Title
        {
            get
            {
                string title = ComposeTitle(Workspace, CustomTitle, IsLoop);
                if (IsSideWork) title = Localization.T("旁路") + (title.Length == 0 ? "" : " · " + title);
                return title.Length == 0 ? Localization.T("新会话") : title;
            }
        }

        /// <summary>
        /// 工作区在标题里的展示前缀（「OpenLoop」/ 文件夹名）：重命名框只编辑标题主体，
        /// 这半截由宿主自动补，不给用户改，也不让用户重复输入。
        /// </summary>
        internal static string TitlePrefix(string workspace, bool loop = false)
        {
            string folder = "";
            try
            {
                string trimmed = (workspace ?? "").TrimEnd('\\', '/');
                if (trimmed.Length > 0) folder = Path.GetFileName(trimmed);
            }
            catch
            {
                // 非法路径按无标题处理
            }
            // 工作区文件夹名的展示规格：openloop 显示为 OpenLoop（与 DetailRows.WorkspaceName 同一套）
            string shown = string.Equals(folder, "openloop", StringComparison.OrdinalIgnoreCase)
                ? "OpenLoop" : folder;
            return loop ? Localization.T("Loop工作区") + (shown.Length == 0 ? "" : " · " + shown) : shown;
        }

        /// <summary>
        /// 宿主自动拼在标题两端的部分（前缀=工作区展示名/「旁路」、后缀=标签页运行统计）不算用户可编辑的标题主体：
        /// 重命名框只给用户编辑主体，完整标题切出主体的位置统一从这里算，别在别处各写一套。
        /// 返回的是 <paramref name="full"/> 里主体的 [Start, End) 区间。
        /// </summary>
        internal static (int Start, int End) TitleBodyBounds(string full, string prefix, bool sideWork = false)
        {
            string text = full ?? "";
            int startShift = 0;
            if (sideWork)
            {
                string side = Localization.T("旁路");
                if (text.StartsWith(side, StringComparison.Ordinal))
                {
                    startShift = side.Length;
                    text = text[startShift..];
                }
            }
            int end = StartOfTitleTail(text);
            text = text[..end];
            if (prefix != null && prefix.Length > 0 && text.StartsWith(prefix, StringComparison.Ordinal))
            {
                string rest = text[prefix.Length..].TrimStart(' ', '·', '\u00b7');
                int start = text.Length - rest.Length;
                return (startShift + start, startShift + text.Length);
            }
            return (startShift, startShift + text.Length);
        }

        /// <summary>标签页标题里的自动后缀（运行统计，不是用户标题的一部分）：待答问卷 ● / 后台 N / 协作 N。</summary>
        internal static string TitleTail(int surveyPending, int waiting, int collabWaiting)
        {
            string tail = "";
            if (surveyPending > 0) tail += "  ●";
            if (waiting > 0) tail += string.Format(Localization.T("  · 后台 {0}"), waiting);
            if (collabWaiting > 0) tail += string.Format(Localization.T("  · 协作 {0}"), collabWaiting);
            return tail;
        }

        /// <summary>自动后缀在标题里的起点（找不到返回整段长度）。后缀都是本地化文案拼出来的，按当前语言现拼去认。</summary>
        private static int StartOfTitleTail(string text)
        {
            int cut = text.Length;
            int survey = text.LastIndexOf("  ●", StringComparison.Ordinal);
            if (survey >= 0) cut = Math.Min(cut, survey);
            foreach (string fmt in new[] { Localization.T("  · 后台 {0}"), Localization.T("  · 协作 {0}") })
            {
                string head = fmt.Split('{')[0];
                if (head.Length == 0) continue;
                int at = text.LastIndexOf(head, StringComparison.Ordinal);
                if (at < 0) continue;
                string digits = text[(at + head.Length)..].Split('}')[0];
                if (digits.Length > 0 && digits.All(c => c >= '0' && c <= '9')) cut = Math.Min(cut, at);
            }
            return cut;
        }

        /// <summary>标题规格：Worker = 工作区文件夹名 · 内容简述；Loop = Loop工作区 · 工作区文件夹名 · 内容简述。</summary>
        internal static string ComposeTitle(string workspace, string summary, bool loop = false)
        {
            string folder = "";
            try
            {
                string trimmed = (workspace ?? "").TrimEnd('\\', '/');
                if (trimmed.Length > 0) folder = Path.GetFileName(trimmed);
            }
            catch
            {
                // 非法路径按无标题处理
            }

            string body = string.Join(" · ", new[] { folder, summary?.Trim() }
                .Where(part => !string.IsNullOrEmpty(part)));
            // 工作区文件夹名的展示规格：openloop 显示为 OpenLoop（与 DetailRows.WorkspaceName 同一套）
            string shown = string.Equals(folder, "openloop", StringComparison.OrdinalIgnoreCase)
                ? "OpenLoop" : folder;
            body = string.Join(" · ", new[] { shown, summary?.Trim() }
                .Where(part => !string.IsNullOrEmpty(part)));
            return loop ? Localization.T("Loop工作区") + (body.Length == 0 ? "" : " · " + body) : body;
        }
    }
}
