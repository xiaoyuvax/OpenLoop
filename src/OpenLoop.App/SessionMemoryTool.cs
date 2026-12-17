using System.Text;
using ChatFlow;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;

namespace OpenLoop.App
{
    /// <summary>
    /// Loop 专用：直接读壳内存里打开的会话（标题、轮次、工具调用）。
    /// chats 文件按工作区整表落盘、常几十 MB，ReadFile 有 2MB 上限，也没法按轮定位。
    /// </summary>
    internal sealed class SessionMemoryTool : ITool
    {
        private readonly Func<string, int, int, int, int, string, string> _read;

        public SessionMemoryTool(Func<string, int, int, int, int, string, string> read) => _read = read;

        public string Name => "ReadSession";
        public string Description =>
            "查阅本工作区的会话（/complain 定位问题、协作、@ 引用后按需读）：" +
            "不给 session 时列出打开的会话与各自当前状态（运行中 / 已正常结束 / 异常结束及错误信息）；" +
            "给了就按轮返回用户输入、工具步骤与回复。Worker 会话（跑在 A，例如 /complain 的来源会话）也能查：" +
            "壳里没打开时先读 A 内存里的实时轮次，A 不在线再回读对话文件。" +
            "本会话自己的轮次也能读（session 给本会话 id、标题，或直接写 \"self\"）：上下文被压缩丢掉（历史里出现「较早的对话已省略」）时用它读回原任务、已做的改动与未完成事项，不要用 git 历史猜任务。" +
            "输出超过单次上限时会被收编到 .openloop/tmp/cache/ 并在返回里给路径：需要全文就用 ReadFile 按该路径 offset 续读（与 WebFetch 同一套机制），不要用 shell 解析 chats/*.json。";
        public string ParamsSchema =>
            "session: string 可选（会话标题、id 或 id 前缀，写 self 读本会话，省略=列出打开的会话）; " +
            "offset: number 可选（从第几轮开始，1 起；省略=最近的 count 轮；有 query 时按命中条目计）; " +
            "step: number 可选（每轮从第几步工具行开始，1 起，默认 1）; " +
            "count: number 可选（最多轮数，默认 6，上限 50）; " +
            "steps: number 可选（每轮最多几条工具步骤，默认 10，-1=全部）; " +
            "query: string 可选（全文检索用户/工具/回复，告知命中轮数与处数；以 re: 开头按 .NET 正则匹配，默认 literal 子串）";
        public bool IsReadOnly => true;

        public Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct)
        {
            try
            {
                string text = _read(args.Str("session"), args.Int("offset", 0), args.Int("step", 1),
                    args.Int("count", 0), args.Int("steps", SessionQuery.DefaultSteps), args.Str("query"));
                // 不在这里截断：宿主会把大输出收编到 .openloop/tmp/cache/ 并回填提示，
                // 需要全文时按回填的缓存路径用 ReadFile offset 续读（与 WebFetch 同一套机制）。
                return Task.FromResult(AgentToolResult.Success(text ?? ""));
            }
            catch (Exception ex)
            {
                return Task.FromResult(AgentToolResult.Failure("读取内存会话失败：" + ex.Message));
            }
        }

        /// <summary>会话清单：标题与 id 都要给，Loop 下次才找得到（标题可能带「Loop工作区」前缀）。</summary>
        internal static string Listing(IReadOnlyList<Session> sessions)
        {
            if (sessions == null || sessions.Count == 0) return "（没有打开的会话）";
            var sb = new StringBuilder("打开的会话（session 可填标题或 id 前缀）：");
            foreach (var session in sessions)
            {
                sb.AppendLine();
                sb.Append("- ").Append(session.Title).Append(" · ").Append(session.Id)
                    .Append(" · ").Append(LoopCollabHost.StateText(session.State)).Append(" · ")
                    .Append(session.Book.Turns.Count > 0 ? session.Book.Turns.Count : session.ReleasedTurns)
                    .Append(" 轮 · ").Append(session.Workspace);
                // 异常结束的会话在清单里就要能看到原因，不必再逐条读轮次
                var last = session.Book.Turns.LastOrDefault();
                if (session.State == SessionState.Interrupted
                    && OpenLoop.Core.Messages.ServerNotice.IsNotice(last?.AssistantText))
                    sb.Append(" · 错误：").Append(Cut(last.AssistantText, 160));
            }
            return sb.ToString();
        }

        internal static string Describe(Session session, int offset, int step, int count, int steps, string query)
        {
            var turns = TurnsOf(session);
            if (turns.Count > 0)
                return SessionQuery.Render(session.Title, LoopCollabHost.StateText(session.State),
                    TurnsOf(turns), offset, step, count, steps, query);
            // 壳内存没有轮次：先问 A 要实时轮次（跑在 A 的会话，壳里没打开过视图时 Book 是空的），
            // 只有 A 不在线或不认识它才回落对话文件（F-67b64387）。
            string live = LiveTurns(session, offset, step, count, steps, query);
            if (!string.IsNullOrWhiteSpace(live)) return live;
            return SessionQuery.Render(session.Title, LoopCollabHost.StateText(session.State),
                TurnsOf(TurnsOf(session)), offset, step, count, steps, query);
        }

        /// <summary>A 侧按轮窗口渲染（A 不在线 / 不认识这个会话返回 null）；只读，每次现取客户端。
        /// 走同步等（端口调用最多等 10 秒），只在工具后台线程上用：Puppet 那条 UI 线程路径不查 A，
        /// 免得界面卡住（那时落到对话文件，轮次照样读得到）。</summary>
        private static string LiveTurns(Session session, int offset, int step, int count, int steps, string query)
        {
            if (System.Threading.Thread.CurrentThread.GetApartmentState() == System.Threading.ApartmentState.STA)
                return null;
            try
            {
                if (!OpenLoop.Service.Loop.WorkerApiSessionSource.Alive || string.IsNullOrWhiteSpace(session?.Id))
                    return null;
                int take = count > 0 ? count : OpenLoop.Core.Store.FeatureCatalog.SessionReadTurnsOf(session.Workspace);
                return new OpenLoop.Service.Loop.WorkerApiSessionSource()
                    .ReadTurns(session.Id, offset, step, take, steps, query);
            }
            catch (Exception ex)
            {
                AppLog.Warn("读 A 的会话轮次失败（回落对话文件）：" + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 关闭过标签页的会话轮次已从内存里放下：按对话文件重读一份（只给查阅工具用）。
        /// 壳内存里没有轮次时一律回落对话文件：会话行可能是从 A 同步来的、本壳从没打开过视图，
        /// 不能拿 ReleasedTurns==0 当成「本来就没轮次」，否则恒报「还没有轮次」（F-67b64387）。
        /// 只管落盘这一层：A 内存的实时轮次由调用方先查（LoopView.ReadSessions 的 WorkerRead
        /// 走 /api/sessions/{id}/turns，A 在线时不会走到这里）。只读，不建目录不写盘。
        /// </summary>
        private static IReadOnlyList<ChatTurn> TurnsOf(Session session)
        {
            if (session.Book.Turns.Count > 0) return session.Book.Turns;
            var stored = ChatStore.Load(session.Workspace, session.Id);
            return stored.Count > 0 ? stored : session.Book.Turns;
        }

        /// <summary>壳里的一轮投影成查阅工具的通用形状（与 Worker/Loop 宿主同一套渲染）。</summary>
        internal static IReadOnlyList<SessionTurnText> TurnsOf(IEnumerable<ChatTurn> turns)
            => (turns ?? []).Select(t => new SessionTurnText
            {
                User = t.UserText, Tools = t.ToolCallLines, Assistant = t.AssistantText
            }).ToList();

        private static string Cut(string text, int max)
            => string.IsNullOrEmpty(text) || text.Length <= max ? text ?? "" : text[..max] + "…";
    }
}
