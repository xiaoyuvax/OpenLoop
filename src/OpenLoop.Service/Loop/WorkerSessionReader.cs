using System.Text;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Web;
using OpenLoop.Service.Worker;
using AgentIdentity = OpenLoop.Core.Agent.AgentIdentity;

namespace OpenLoop.Service.Loop
{
    /// <summary>
    /// Worker 会话的只读数据源：A 进程内存里的会话优先——运行中的轮次、排队、审批都是实时状态，
    /// 磁盘上只有按分钟节流的中途快照；A 不在线时退回 chats 索引与对话文件。
    /// </summary>
    public interface IWorkerSessionSource
    {
        /// <summary>summary 形状的会话清单（状态与步数，不带轮次正文）。</summary>
        IReadOnlyList<WorkerSessionSnapshot> List();

        /// <summary>一个会话的完整快照；A 不认识它（冷启动后没打开过）时返回 null。</summary>
        WorkerSessionSnapshot Get(string id);

        /// <summary>
        /// 按轮窗口的 ReadSession 渲染（F-419423b0）：由数据源在 A 侧直接渲染成文本，
        /// 避免把整份快照（全部轮次正文 + Timeline）传回来再裁剪。不认识这个会话时返回 null。
        /// </summary>
        string ReadTurns(string id, int offset, int step, int count, int steps, string query);
    }

    /// <summary>
    /// 走 <see cref="WorkerApiClient"/>（与壳访问 A 同一组端点）。A 没在跑时直接不查：
    /// 单次 HTTP 超时 30 秒，ReadSession 不该为「A 不在」把整轮卡住。
    /// </summary>
    public sealed class WorkerApiSessionSource : IWorkerSessionSource
    {
        private readonly Func<WorkerApiClient> _factory;
        private WorkerApiClient _client;

        public WorkerApiSessionSource(Func<WorkerApiClient> factory = null) => _factory = factory;

        private WorkerApiClient Client => _client ??= _factory?.Invoke() ?? new WorkerApiClient();

        public static bool Alive
            => RuntimeInfo.TryLoad(AppPaths.RuntimeFile(BusRoles.A)) is { IsAlive: true };

        public IReadOnlyList<WorkerSessionSnapshot> List()
        {
            if (!Alive) return [];
            try
            {
                return Await(Client.ListAsync(summary: true), []);
            }
            catch (Exception ex)
            {
                AppLog.Warn("读 A 的会话列表失败（改用磁盘索引）：" + ex.Message);
                return [];
            }
        }

        public WorkerSessionSnapshot Get(string id)
        {
            if (!Alive || string.IsNullOrWhiteSpace(id)) return null;
            try
            {
                return Await(Client.GetAsync(id), null);
            }
            catch (Exception ex)
            {
                AppLog.Warn("读 A 的会话快照失败：" + id + " · " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// A 侧按轮窗口渲染（F-419423b0）：只传这几轮的文本，不再传整份快照。
        /// 失败返回 null，调用方退回整份快照 + 本地裁剪（老版本 A 没有这个端点）。
        /// </summary>
        public string ReadTurns(string id, int offset, int step, int count, int steps, string query)
        {
            if (!Alive || string.IsNullOrWhiteSpace(id)) return null;
            try
            {
                return Await(Client.ReadTurnsAsync(id, offset, step, count, steps, query), null);
            }
            catch (Exception ex)
            {
                AppLog.Warn("读 A 的会话轮次窗口失败（退回整份快照）：" + id + " · " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 工具执行是同步的，A 侧偶尔会有慢请求（例如 /compact 在等一次模型摘要）：
        /// 最多等 10 秒就退回磁盘，别让 ReadSession 把整轮卡 30 秒。
        /// </summary>
        private static T Await<T>(Task<T> task, T fallback)
        {
            try
            {
                if (!task.Wait(TimeSpan.FromSeconds(10)))
                {
                    AppLog.Warn("读 A 的会话超时（10 秒），改用磁盘索引");
                    return fallback;
                }
                return task.Result;
            }
            catch (AggregateException ex) when (ex.InnerException != null)
            {
                // 拆掉 AggregateException：调用方按普通异常记日志，别把「请求失败」写成「读超时」
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }
    }

    /// <summary>
    /// Loop 的 ReadSession 在 Worker 侧的投影：Loop 会话跑在 I，/complain 的来源会话跑在 A，
    /// 只看本进程的会话表永远找不到它（F-73bb7db9）。
    /// </summary>
    public sealed class WorkerSessionReader
    {
        private readonly IWorkerSessionSource _live;

        public WorkerSessionReader(IWorkerSessionSource live) => _live = live;

        /// <summary>A 内存里的会话 + chats 索引里 A 还不认识的那些（冷启动后没打开过的），按 id 去重。</summary>
        public IReadOnlyList<WorkerSessionSnapshot> Rows()
        {
            var rows = _live?.List()?.Where(r => r != null && !string.IsNullOrWhiteSpace(r.Id)).ToList() ?? [];
            var seen = new HashSet<string>(rows.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var entry in ChatHistory.Index())
                {
                    if (string.IsNullOrEmpty(entry?.Id) || !seen.Add(entry.Id)) continue;
                    // Loop 会话不是 Worker 会话（ReadSession 自己查 loops/会话表），别从索引里补进来
                    if (AgentIdentity.IsLoopSessionId(entry.Id)) continue;
                    if (string.IsNullOrWhiteSpace(entry.Workspace) || !ChatHistory.WorkspaceExists(entry.Workspace)) continue;
                    if (!ChatHistory.Exists(entry.Workspace, entry.Id)) continue;
                    rows.Add(new WorkerSessionSnapshot
                    {
                        Id = entry.Id,
                        Workspace = entry.Workspace,
                        Title = entry.Title,
                        State = WorkerSessionHost.Idle,
                        Steps = entry.Steps,
                        Live = false
                    });
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("读会话索引失败（Worker 会话清单不完整）：" + ex.Message);
            }
            return rows;
        }

        /// <summary>清单行：读范围内的给状态与步数，别的工作区只给标题（与 LoopScope 的读边界同口径）。</summary>
        public static string Listing(IReadOnlyList<WorkerSessionSnapshot> rows, Func<string, bool> canRead)
        {
            if (rows == null || rows.Count == 0) return "";
            var sb = new StringBuilder("Worker 会话（跑在 A；session 可填标题、id 或 id 前缀）：");
            foreach (var s in rows)
            {
                sb.AppendLine();
                sb.Append("- ").Append(string.IsNullOrWhiteSpace(s.Title) ? s.Id : s.Title)
                  .Append(" · ").Append(s.Id);
                if (canRead == null || canRead(s.Workspace))
                    sb.Append(" · ").Append(CollabStatus.StateText(s.State))
                      .Append(" · ").Append(s.Steps).Append(" 步");
                else
                    sb.Append(" · 不在读范围（").Append(s.Workspace).Append("）");
            }
            return sb.ToString();
        }

        /// <summary>按标题 / id / id 前缀找并渲染；没有这个会话返回 null（调用方拼 Loop 自己的清单）。</summary>
        public string Read(string title, Func<string, bool> canRead,
            int offset, int step, int count, int steps, string query)
        {
            if (string.IsNullOrWhiteSpace(title)) return null;

            var rows = Rows();
            // 查的写法与行上的 id 都归一到裸短 id 再比：调用方（LoopSessionHost）已经把 A-xxxx 剥成 59f5f8d5，
            // 而 A 的会话 id 本身带 A- 前缀，直接比字符串永远不命中（宿主把「源会话 id：A-59f5f8d5」交给模型，
            // 模型照抄却报「没有找到会话」）。
            string key = AgentIdentity.Bare(title);
            if (key.Length == 0) return null;   // 只写了板前缀（"A-"）：空 key 会被 StartsWith 命中第一个会话
            static string Bare(string id) => AgentIdentity.Bare(id ?? "");
            var match = rows.FirstOrDefault(s => string.Equals(Bare(s.Id), key, StringComparison.OrdinalIgnoreCase))
                        ?? rows.FirstOrDefault(s =>
                            Bare(s.Id).StartsWith(key, StringComparison.OrdinalIgnoreCase))
                        ?? rows.FirstOrDefault(s => string.Equals(s.Title, title, StringComparison.OrdinalIgnoreCase))
                        ?? rows.FirstOrDefault(s => !string.IsNullOrEmpty(s.Title)
                            && s.Title.Contains(title, StringComparison.OrdinalIgnoreCase));
            if (match == null) return null;
            if (canRead != null && !canRead(match.Workspace))
                return $"会话「{match.Title ?? match.Id}」的工作区不在读范围，只给标题：{match.Workspace}";

            // A 侧按轮窗口优先（F-419423b0）：只传这几轮的文本回来，不用整份快照；
            // 老版本 A 没有这个端点、或它不认识这个会话时，退回整份快照 + 本地裁剪。
            int take = count > 0 ? count : FeatureCatalog.SessionReadTurnsOf(match.Workspace);
            string window = _live?.ReadTurns(match.Id, offset, step, take, steps, query);
            if (!string.IsNullOrWhiteSpace(window)) return window;

            // A 内存里的实时状态优先；A 不认识它（冷启动 / 已重启）时回读对话文件
            var live = _live?.Get(match.Id);
            var turns = live != null
                ? Project(live.Turns)
                : Project(ChatHistory.Read(match.Workspace, match.Id));
            return SessionQuery.Render(match.Title ?? match.Id,
                CollabStatus.StateText(live?.State ?? match.State), turns, offset, step, take, steps, query);
        }
        private static IReadOnlyList<SessionTurnText> Project(IEnumerable<WorkerTurn> turns)
            => (turns ?? []).Select(t => new SessionTurnText
            {
                User = t.User, Tools = t.ToolLines, Assistant = t.Assistant
            }).ToList();

        private static IReadOnlyList<SessionTurnText> Project(IEnumerable<ChatEntry> entries)
            => (entries ?? []).Select(e => new SessionTurnText
            {
                User = e.User, Tools = e.ToolLines, Assistant = e.Assistant
            }).ToList();
    }
}
