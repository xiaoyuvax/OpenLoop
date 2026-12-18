using System.Text;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Storage;
using Session = OpenLoop.Service.Sessions.HostSession<OpenLoop.Service.Worker.WorkerTurn>;
using PendingSend = OpenLoop.Service.Sessions.PendingSend;
using Prompt = OpenLoop.Service.Sessions.HostPrompt;

namespace OpenLoop.Service.Worker
{
    /// <summary>
    /// 协作：发起方分解任务 → 起若干同工作区的平级会话 → 自己只做监测与协调。
    /// 会话表在主文件里；这里只放协作关系的登记、启动与轮询。
    /// 协作会话不是子 agent：没有父子调用栈，只有一条「谁派的活」的记账。
    /// </summary>
    public sealed partial class WorkerSessionHost : ICollabHost
    {
        /// <summary>协作会话 id → 发起方 id。</summary>
        private readonly Dictionary<string, string> _collabParent = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>发起方 id → 监测循环的取消源（同一发起方只留一个循环）。</summary>
        private readonly Dictionary<string, CancellationTokenSource> _collabLoops = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>发起方 id → 正在盯的协作关系：快照据此报告「还有几个协作会话在跑」。</summary>
        private readonly Dictionary<string, CollabWatch> _collabWatches = new(StringComparer.OrdinalIgnoreCase);

        private string ParentOf(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return null;
            lock (_lock) return _collabParent.TryGetValue(sessionId, out string parent) ? parent : null;
        }

        /// <summary>派生用途（fork / btw / collab …）：从头像与关系视图读，空 = 普通会话。</summary>
        private static string PurposeOf(string sessionId)
            => string.IsNullOrWhiteSpace(sessionId) ? "" : SessionLineage.Get(sessionId)?.Purpose ?? "";

        /// <summary>按任务清单起协作会话：同工作区、平级；reuse 时把发起方已完成的轮次拷过去复用前缀缓存。</summary>
        public string StartCollab(string initiatorId, IReadOnlyList<CollabTask> tasks)
        {
            if (string.IsNullOrWhiteSpace(initiatorId)) return "缺少发起方会话 id";
            if (tasks == null || tasks.Count == 0) return "没有任务";

            Session initiator;
            lock (_lock)
                if (!_sessions.TryGetValue(initiatorId, out initiator)) return "找不到发起方会话：" + initiatorId;

            var settings = initiator.Settings;
            bool reuse = settings?.Invoke()?.CollabReuseContext ?? true;
            string workspace = initiator.Workspace;

            var sb = new StringBuilder();
            sb.Append("已启动 ").Append(tasks.Count)
              .AppendLine(" 个协作会话（同工作区，平级；各自独立跑，不是你的子 agent）：");
            foreach (var task in tasks)
            {
                string id = AgentIdentity.IdFor("A", Guid.NewGuid().ToString("N")[..8]);
                // 协作会话一律沿用发起方的模型与强度（两侧同口径）：换模型走发起方自己的 SetModel
                CreateCollab(id, workspace, initiator.Model, initiator.Effort, settings, reuse ? initiatorId : null);
                lock (_lock) _collabParent[id] = initiatorId;
                SessionLineage.Link(new SessionLink
                {
                    Id = id,
                    Role = "worker",
                    Workspace = workspace,
                    SourceId = initiatorId,
                    SourceRole = "worker",
                    SourceWorkspace = workspace,
                    Purpose = SessionLineage.Collab
                });
                ChatHistory.Touch(workspace, id, string.IsNullOrWhiteSpace(task.Title) ? null : task.Title, 0);

                string prompt = CollabTools.Brief(AgentIdentity.IdFor("A", initiatorId))
                    + (string.IsNullOrWhiteSpace(task.Context)
                        ? task.Prompt
                        : "## 你被交代的上下文\n" + task.Context.Trim() + "\n\n## 你要做的\n" + task.Prompt);
                // 首条任务是宿主拼的（发起方的 agent 只是触发）：按协作提示落进会话，不冒充用户输入
                Send(id, "task", prompt, noticeKind: "collab");

                sb.Append("- ").Append(id).Append(' ').AppendLine(task.Title);
            }
            sb.Append("下一步：调用 CollabMonitor（省略 sessions 即盯这些会话），它们的进展会作为仿用户消息进入你的队列。");
            return sb.ToString();
        }

        /// <summary>登记监测：之后按设置的间隔把各会话状态作为仿用户消息插进发起方队列，全部收尾后自动停。</summary>
        public string MonitorCollab(string initiatorId, IReadOnlyList<string> sessionIds, bool resume = false)
        {
            if (string.IsNullOrWhiteSpace(initiatorId)) return "缺少发起方会话 id";

            Session initiator;
            lock (_lock)
                if (!_sessions.TryGetValue(initiatorId, out initiator)) return "找不到发起方会话：" + initiatorId;

            var ids = (sessionIds ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
            string recovered = "";
            if (ids.Count == 0)
            {
                lock (_lock)
                    ids = _collabParent
                        .Where(p => string.Equals(p.Value, initiatorId, StringComparison.OrdinalIgnoreCase))
                        .Select(p => p.Key).ToList();
                // 监测循环因会话全部异常终止而收工（或会话重建）后内存表是空的：
                // resume=true 时从落盘的协作衍生关系恢复上批会话 id，再按 id 查回会话接着盯。
                if (ids.Count == 0 && resume)
                    ids = SessionLineage.Derived(initiatorId)
                        .Where(l => string.Equals(l.Purpose, SessionLineage.Collab, StringComparison.OrdinalIgnoreCase))
                        .Select(l => l.Id)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                if (ids.Count > 0 && resume) recovered = "（含落盘恢复的会话）";
            }

            if (ids.Count == 0) return "没有可监测的协作会话：先用 CollabStart 启动，或用 sessions 指定 id；恢复旧协作传 resume=true";

            // resume 之后视图就该回来：A 重启后协作会话在内存里没有（懒建），
            // 只靠监测首轮 Tail 补的话要等一个轮询间隔，期间会话列表与「还有几个在跑」都是空的。
            foreach (string id in ids) EnsureSession(id);

            var watch = new CollabWatch { Initiator = initiatorId, Workspace = initiator.Workspace, Sessions = ids, Resumed = resume };
            // 恢复时保留上一批的签名，避免刚接手就把同一条「已结束」再报一遍；自动识别到进展仍会汇报。
            if (resume) watch.Signature = CollabSidecar.Load(initiator.Workspace, initiatorId)?.Signature ?? "";
            CollabSidecar.Save(watch);
            StartCollabLoop(watch);

            int seconds = PollSeconds(initiatorId);
            return $"已开始监测 {ids.Count} 个会话{recovered}（每 {seconds} 秒检查一次，有进展才汇报；全部结束后自动停）："
                   + string.Join("、", ids);
        }

        /// <summary>读一个会话的轮次与当前状态；不给 id 时列发起方工作区的会话。</summary>
        public string ReadSession(string initiatorId, string sessionId, int offset, int step, int count, int steps, string query)
        {
            Session initiator = null;
            lock (_lock) _sessions.TryGetValue(initiatorId ?? "", out initiator);
            // 评测会话（B 面）的工作区是沙箱：ReadSession 要能读回源会话（真实工作区）
            string workspace = initiator?.EvalWorkspace ?? initiator?.Workspace ?? AppSettings.Load()?.Workspace ?? "";

            var rows = List(summary: true)
                .Where(s => string.Equals(s.Workspace, workspace, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (string.IsNullOrWhiteSpace(sessionId)) return Listing(rows);

            // session="self"/"本会话"：上下文被压缩后模型未必记得自己的 id
            if (SessionQuery.IsSelf(sessionId)) sessionId = initiatorId;

            // 板身份与裸短 id 都归一再比：会话 id 现在自带 A- 前缀，调用方写 A-xxxx 或 xxxx 都要命中。
            static string Bare(string sid) => AgentIdentity.Bare(sid ?? "");
            string key = Bare(sessionId);
            if (key.Length == 0) return Listing(rows);   // 只写了板前缀（"A-"）：空 key 会被 StartsWith 命中第一个会话
            var match = rows.FirstOrDefault(s => string.Equals(Bare(s.Id), key, StringComparison.OrdinalIgnoreCase))
                        ?? rows.FirstOrDefault(s => Bare(s.Id).StartsWith(key, StringComparison.OrdinalIgnoreCase))
                        ?? rows.FirstOrDefault(s => string.Equals(s.Title, sessionId, StringComparison.OrdinalIgnoreCase))
                        ?? rows.FirstOrDefault(s => !string.IsNullOrEmpty(s.Title)
                            && s.Title.Contains(sessionId, StringComparison.OrdinalIgnoreCase));
            if (match == null) return $"没有找到会话：{sessionId}\n" + Listing(rows);

            // 内存里的会话直接用；冷启动后只剩 chats 文件的（含别的角色落盘的）按索引回读
            var live = Get(match.Id);
            var turns = live != null ? Project(live.Turns) : Project(ChatHistory.Read(match.Workspace, match.Id));
            count = count > 0 ? count : FeatureCatalog.SessionReadTurnsOf(workspace);
            return SessionQuery.Render(match.Title ?? match.Id, CollabStatus.StateText(match.State),
                turns, offset, step, count, steps, query);
        }

        private static IReadOnlyList<SessionTurnText> Project(IEnumerable<WorkerTurn> turns)
            => (turns ?? []).Select(t => new SessionTurnText
            {
                User = t.User, Tools = t.ToolLines, Assistant = t.Assistant
            }).ToList();

        /// <summary>
        /// ReadSession 的按轮窗口（F-419423b0）：A 侧直接把这几轮渲染成文本，
        /// 不再把整份快照（全部轮次正文 + Timeline）序列化传回 I 再在内存里裁剪。
        /// 会话不在内存里（A 冷启动后没打开过）时按 chats/index.json 回读对话文件；都找不到返回 null。
        /// </summary>
        public string ReadTurns(string id, int offset, int step, int count, int steps, string query)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;

            string workspace = null, state = null;
            List<SessionTurnText> turns = null;
            lock (_lock)
            {
                if (_sessions.TryGetValue(id, out var session))
                {
                    // 空闲释放过的会话：按对话文件把轮次重建回来再渲染（释放期间 Turns 是空的）
                    EnsureHistory(session);
                    workspace = session.Workspace;
                    state = session.State;
                    // 与 snapshot() 同一口径补空白正文，但只投影 ReadSession 要用的三列：
                    // Timeline / Phases / Transcript 这些大字段不进传输
                    turns = session.Turns.Select(t => new SessionTurnText
                    {
                        User = t.User,
                        Tools = t.ToolLines,
                        Assistant = t.Streaming || t.Superseded || t.Notice
                            ? t.Assistant
                            : ChatHistory.AssistantFor(t.Assistant, t.Steps)
                    }).ToList();
                }
            }

            string title = TitleOf(id);
            if (turns == null)
            {
                var entry = EntryOf(id);
                if (entry == null || string.IsNullOrWhiteSpace(entry.Workspace)) return null;
                if (!File.Exists(ChatHistory.PathFor(entry.Workspace, id))) return null;
                workspace = entry.Workspace;
                state = Idle;
                turns = ChatHistory.Read(workspace, id)
                    .Select(e => new SessionTurnText { User = e.User, Tools = e.ToolLines, Assistant = e.Assistant })
                    .ToList();
            }

            int take = count > 0 ? count : FeatureCatalog.SessionReadTurnsOf(workspace);
            return SessionQuery.Render(string.IsNullOrWhiteSpace(title) ? id : title,
                CollabStatus.StateText(state), turns, offset, step, take, steps, query);
        }

        private static ChatIndexEntry EntryOf(string id)
            => ChatHistory.Index().FirstOrDefault(e => string.Equals(e?.Id, id, StringComparison.OrdinalIgnoreCase));

        private static string TitleOf(string id) => EntryOf(id)?.Title;

        private static IReadOnlyList<SessionTurnText> Project(IEnumerable<ChatEntry> entries)
            => (entries ?? []).Select(e => new SessionTurnText
            {
                User = e.User, Tools = e.ToolLines, Assistant = e.Assistant
            }).ToList();

        /// <summary>
        /// agent 自动插入一条消息（协作监测汇报）：空闲直接开跑，运行中插到队首并标记 Auto，
        /// 当前轮在下一个 step 前收尾后先发它（汇报不该等整轮跑完）。界面据此用特殊底色区分
        /// 用户敲的与 agent 塞的。已停止（暂停）的会话只排队，不因监测汇报自己动起来。
        /// <paramref name="suppressUi"/> = 回调轮：用户行界面隐藏（回调全文已回挂发起轮 Notes）。
        /// </summary>
        public bool EnqueueAuto(string id, string text, string tag = "collab", bool immediate = true,
            bool suppressUi = false)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            lock (_lock)
            {
                // 板身份（A-xxx）、裸短 id 都能对上：A 的会话 id 现在自带 A- 前缀，私信/监测投递剥前缀来查
                if (!_sessions.TryGetValue(id ?? "", out var session)
                    && !(id?.Length > 2 && _sessions.TryGetValue(id[2..], out session)))
                    return false;
                session.Revision++;
                if (session.State == Running || session.Paused)
                {
                    // 协作汇报要抢在下一 step 前送达（immediate）；后台回调、宿主提醒排在队尾，
                    // 别顶掉用户已经排好的消息。
                    var item = new PendingSend
                    {
                        Text = text, Tag = tag ?? "collab", Auto = true, Immediate = immediate,
                        SuppressUi = suppressUi
                    };
                    if (immediate) session.Pending.Insert(0, item);
                    else session.Pending.Add(item);
                }
                else
                    Start(session, tag ?? "collab", text, noticeKind: tag ?? "collab", suppressUi: suppressUi);
            }

            RaiseChanged(id);
            return true;
        }

        /// <summary>
        /// 建一个协作会话：与发起方同工作区、平级。inheritFrom 非空且模型相同时把发起方
        /// 已完成的轮次拷过去——前缀一致，服务端缓存能直接复用；不同模型拷过去只有坏处，不拷。
        /// </summary>
        public WorkerSessionSnapshot CreateCollab(string id, string workspace, string model, string effort,
            Func<AppSettings> settings, string inheritFrom)
        {
            var snapshot = Create(workspace, model, effort, settings, id);
            if (string.IsNullOrWhiteSpace(inheritFrom)) return snapshot;

            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var target)) return snapshot;
                if (!_sessions.TryGetValue(inheritFrom, out var source)) return snapshot;
                if (!string.Equals(source.Model, target.Model, StringComparison.OrdinalIgnoreCase)) return snapshot;
                // 发起方已因空闲释放到磁盘：先把它的历史按对话文件重建回来再拷（否则继承出来的是空历史）
                EnsureHistory(source);

                foreach (var turn in source.Turns)
                {
                    // 正在跑的这一轮还没有最终 transcript，拷过去只会塞进半截正文
                    if (turn.Streaming) break;
                    target.Turns.Add(new WorkerTurn
                    {
                        User = turn.User,
                        Assistant = turn.Assistant,
                        Reasoning = turn.Reasoning,
                        ToolLines = turn.ToolLines,
                        ToolDetails = turn.ToolDetails?.ToList() ?? [],
                        Timeline = turn.Timeline,
                        Phases = turn.Phases?.ToList() ?? [],
                        Steps = turn.Steps,
                        ModelSteps = turn.ModelSteps,
                        Ms = turn.Ms,
                        Transcript = turn.Transcript?.ToList()
                    });
                }
                target.HistoryPruned = true;
                target.Revision++;
            }
            return snapshot;
        }

        /// <summary>发起方会话重建（A 重启后的探活接管）时接着盯上次登记的协作。</summary>
        private void ResumeCollab(string initiatorId, string workspace)
        {
            if (string.IsNullOrWhiteSpace(initiatorId)) return;
            var watch = CollabSidecar.Load(workspace, initiatorId);
            if (watch == null || watch.Sessions.Count == 0) return;
            StartCollabLoop(watch);
        }

        private int PollSeconds(string initiatorId)
        {
            Session session;
            lock (_lock) _sessions.TryGetValue(initiatorId ?? "", out session);
            int seconds = session?.Settings?.Invoke()?.CollabPollSeconds ?? 30;
            return Math.Clamp(seconds, 5, 3600);
        }

        /// <summary>轮询用的轻量投影：状态与计数照旧，轮次只留最后一轮（状态行要的那几个字段）。</summary>
        private WorkerSessionSnapshot Tail(string id)
        {
            var session = EnsureSession(id);
            if (session == null) return null;
            lock (_lock)
            {
                var snapshot = brief(session);
                var last = session.Turns.LastOrDefault();
                // session.Steps 只在轮次收尾时写回：跑的这轮按 turn.Steps 报真实进度，
                // 否则签名一直不变，30 秒一轮的汇报就再也不出现了
                if (last != null) snapshot.Steps = CollabStatus.EffectiveSteps(snapshot.Steps, last.Steps);
                if (last != null)
                {
                    snapshot.Turns =
                    [
                        new WorkerTurn
                        {
                            Assistant = last.Assistant,
                            ToolLines = last.ToolLines,
                            Status = last.Status,
                            Failed = last.Failed,
                            Steps = last.Steps,
                            ModelSteps = last.TimelineRun?.StepCount ?? last.ModelSteps
                        }
                    ];
                }
                return snapshot;
            }
        }

        /// <summary>
        /// 取会话：在内存里就直接用；A 重启后会话是懒建的（内存空），按对话文件建回来，
        /// 监测才看得见「还在跑」而不是首轮就把不在内存的会话判成「会话已不存在」并收工。
        /// 建不回来（没有落盘历史）才返回 null。
        /// </summary>
        private Session EnsureSession(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            lock (_lock)
                if (_sessions.TryGetValue(id, out var live)) return live;

            var link = SessionLineage.Get(id);
            string workspace = link?.Workspace;
            if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace)) return null;
            if (!File.Exists(ChatHistory.PathFor(workspace, id))) return null;
            try
            {
                // 建会话只为了看状态：别再顺带打模型起标题
                Create(workspace, null, null, () => AppSettings.Load(), id, autoTitle: false);
                lock (_lock) return _sessions.TryGetValue(id, out var created) ? created : null;
            }
            catch (Exception ex)
            {
                AppLog.Warn("协作监测重建会话失败：" + id + "：" + ex.Message);
                return null;
            }
        }

        /// <summary>发起方还在等几个协作会话的回调：监测清单里仍在跑的数量。</summary>
        private int CollabWaitingOf(string initiatorId)
        {
            if (string.IsNullOrWhiteSpace(initiatorId)) return 0;
            lock (_lock)
                return _collabWatches.TryGetValue(initiatorId, out var watch)
                    ? watch.Sessions.Count(id => _sessions.TryGetValue(id, out var s) && s.State == Running)
                    : 0;
        }

        /// <summary>
        /// 发起方正在跑的协作监测：进侧栏「后台」页的任务列表（内部工具，没有进程/日志）。
        /// 监测循环结束会从 _collabWatches 移除，下一帧快照自然不再带它。
        /// </summary>
        private List<OpenLoop.Core.Tools.Builtin.BackgroundTaskView> CollabBackgroundOf(string initiatorId)
        {
            if (string.IsNullOrWhiteSpace(initiatorId)) return [];
            lock (_lock)
                return _collabWatches.TryGetValue(initiatorId, out var watch)
                    ? [watch.BackgroundView()]
                    : [];
        }

        private void StartCollabLoop(CollabWatch watch)
        {
            var cts = new CancellationTokenSource();
            lock (_lock)
            {
                if (_collabLoops.TryGetValue(watch.Initiator, out var old)) old.Cancel();
                _collabLoops[watch.Initiator] = cts;
                _collabWatches[watch.Initiator] = watch;
            }
            _ = Task.Run(() => CollabLoopAsync(watch, cts));
        }

        /// <summary>
        /// 监测循环：每轮把各会话状态拼成一条消息插进发起方队列（有变化才插，免得刷屏）；
        /// 全部会话都不再运行时汇报最后一次并收工。发起方会话消失也收工。
        /// </summary>
        private async Task CollabLoopAsync(CollabWatch watch, CancellationTokenSource cts)
        {
            var ct = cts.Token;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(PollSeconds(watch.Initiator)), ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) break;

                    if (Get(watch.Initiator) == null) break;

                    // 只要状态 + 最后一轮：Get 会把整段历史都投影出来，30 秒一次的轮询不该付这个代价
                    var snapshots = watch.Sessions.Select(Tail).ToList();
                    string signature = CollabStatus.Signature(snapshots);
                    bool alive = snapshots.Any(s => s != null && s.State == Running);
                    bool changed = !string.Equals(signature, watch.Signature, StringComparison.Ordinal);

                    if (!changed && alive) continue;
                    if (!changed && !alive) break;

                    var sb = new StringBuilder(alive ? "[协作监测] 有会话仍在进行：" : "[协作监测] 全部会话已结束：");
                    for (int i = 0; i < watch.Sessions.Count; i++)
                        sb.AppendLine().Append(CollabStatus.Line(snapshots[i]));

                    watch.Signature = signature;
                    CollabSidecar.Save(watch);
                    EnqueueAuto(watch.Initiator, sb.ToString(), "collab");

                    if (!alive) break;
                }
            }
            catch (OperationCanceledException)
            {
                // 被新的监测请求或会话结束取代
            }
            catch (Exception ex)
            {
                AppLog.Warn("协作监测失败：" + ex.Message);
            }
            finally
            {
                lock (_lock)
                {
                    if (_collabLoops.TryGetValue(watch.Initiator, out var current) && ReferenceEquals(current, cts))
                        _collabLoops.Remove(watch.Initiator);
                    if (_collabWatches.TryGetValue(watch.Initiator, out var watched) && ReferenceEquals(watched, watch))
                        _collabWatches.Remove(watch.Initiator);
                }
                // resume 接手的监测收工时保留 sidecar：会话可能还会被重新拉起再续跑，
                // 正常收工才删（新会话重建时不必把已结束的旧协作又捞起来）。
                if (!watch.Resumed && (Get(watch.Initiator) == null || !watch.Sessions.Any(id => Get(id)?.State == Running)))
                    CollabSidecar.Delete(watch.Workspace, watch.Initiator);
                cts.Dispose();
            }
        }

        /// <summary>会话清单：id 与标题都给，主控要拿它去 CollabMonitor / ReadSession。</summary>
        internal static string Listing(IReadOnlyList<WorkerSessionSnapshot> sessions)
        {
            if (sessions == null || sessions.Count == 0) return "（没有会话）";
            var sb = new StringBuilder("会话（session 可填 id、id 前缀或标题）：");
            foreach (var s in sessions)
            {
                sb.AppendLine();
                sb.Append("- ").Append(s.Id).Append(' ').Append(CollabStatus.StateText(s.State));
                if (!string.IsNullOrWhiteSpace(s.Title)) sb.Append(" · 标题 ").Append(s.Title);
                if (!string.IsNullOrWhiteSpace(s.Parent)) sb.Append(" · 发起方 ").Append(s.Parent);
                sb.Append(" · ").Append(s.Steps).Append(" 步 · ").Append(s.Workspace);
            }
            return sb.ToString();
        }
    }
}
