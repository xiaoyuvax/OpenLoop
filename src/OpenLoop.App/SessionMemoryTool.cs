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
            "输出超过单次上限时会被收编到 .openloop/tmp/cache/ 并在返回里给路径：需要全文就用 ReadFile 按该路径 offset 续读（与 WebFetch 同一套机制），不要用 shell 解析 chats/*.json。";
        public string ParamsSchema =>
            "session: string 可选（会话标题、id 或 id 前缀，省略=列出打开的会话）; " +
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
            => SessionQuery.Render(session.Title, LoopCollabHost.StateText(session.State),
                TurnsOf(TurnsOf(session)), offset, step, count, steps, query);

        /// <summary>关闭过标签页的会话轮次已从内存里放下：按对话文件重读一份（只给查阅工具用）。</summary>
        private static IReadOnlyList<ChatTurn> TurnsOf(Session session)
            => session.Book.Turns.Count > 0 || session.ReleasedTurns == 0
                ? session.Book.Turns
                : ChatStore.Load(session.Workspace, session.Id);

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
