using System.Text;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Source;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Web;
using OpenLoop.Service.Worker;
using Session = OpenLoop.Service.Sessions.HostSession<OpenLoop.Service.Loop.LoopTurn>;
using PendingSend = OpenLoop.Service.Sessions.PendingSend;
using Prompt = OpenLoop.Service.Sessions.HostPrompt;

namespace OpenLoop.Service.Loop
{
    /// <summary>
    /// LoopSessionHost 的协作宿主：协作会话是同工作区、平级的其他 Loop 会话（都在本宿主的会话表里）。
    /// 监测关系落盘 CollabWatch/CollabSidecar（与 A 侧同一份 sidecar），
    /// I 重启后发起方会话重建（Create）时 ResumeCollab 接着盯——与 WorkerSessionHost.Collab 同语义。
    /// </summary>
    public sealed partial class LoopSessionHost : ICollabHost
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
                string id = AgentIdentity.IdFor("I", Guid.NewGuid().ToString("N")[..8]);
                // 协作会话一律沿用发起方的模型与强度（与 Worker 侧 StartCollab 同口径）
                var created = Create(workspace, initiator.Model, initiator.Effort, settings, id);
                lock (_lock) _collabParent[id] = initiatorId;
                SessionLineage.Link(new SessionLink
                {
                    Id = id,
                    Role = "loop",
                    Workspace = workspace,
                    SourceId = initiatorId,
                    SourceRole = "loop",
                    SourceWorkspace = workspace,
                    Purpose = SessionLineage.Collab
                });
                // 协作会话要立刻出现在壳的 [Loop] 列表里：不等第一轮落盘就登进 loops.json（带任务标题）
                LoopLedgerTouch(workspace, id, 0, string.IsNullOrWhiteSpace(task.Title) ? null : task.Title);

                // reuse：把发起方已完成的轮次写到新会话名下，前缀一致才能复用服务端缓存
                if (reuse)
                {
                    try
                    {
                        var entries = ChatHistory.Read(workspace, initiatorId);
                        if (entries.Count > 0) ChatHistory.Write(workspace, id, entries);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("协作会话沿用上下文失败：" + ex.Message);
                    }
                }

                string prompt = CollabTools.Brief(AgentIdentity.IdForLoop(initiatorId, workspace))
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

            // resume 之后视图就该回来：I 重启后协作会话在内存里没有（懒建），
            // 只靠监测首轮 Tail 补的话要等一个轮询间隔，期间壳的会话列表与「还有几个在跑」都是空的。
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
            IReadOnlyList<LoopSessionSnapshot> all;
            lock (_lock)
            {
                // 空闲释放过的会话：读轮次前按对话文件把历史重建回来，否则 ReadSession 只看到空表
                foreach (var s in _sessions.Values) EnsureHistory(s);
                // 不只限本会话工作区：/complain 的来源会话可能是别的工作区里的 Loop 会话，
                // 读范围按 InReadScope（沿衍生关系回溯）判，不在这里按工作区裁掉（F-73bb7db9）。
                all = _sessions.Values.Select(snapshot).ToList();
            }
            all = all.Where(s => InReadScope(initiatorId, s.Workspace)).ToList();
            // 自己的会话也留着可查：上下文被压缩丢掉（「较早的对话已省略」）时只剩这条路能读回任务；
            // 列清单时仍不重复列出自己。
            var peers = all
                .Where(s => !string.Equals(s.Id, initiatorId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (string.IsNullOrWhiteSpace(sessionId)) return Listing(peers) + WorkerListing(initiatorId);

            // session="self"/"本会话"：上下文被压缩后模型未必记得自己的 id
            if (SessionQuery.IsSelf(sessionId)) sessionId = initiatorId;

            // 板身份（I-xxxx / A-xxxx）、旧 loop- 前缀、裸短 id 都归一成会话 id 再查（F-be9737af / F-4609a2f3）。
            sessionId = AgentIdentity.Bare(sessionId);
            // 只写了前缀（"A-"）：空串会被 StartsWith 命中第一个会话，按列清单处理
            if (sessionId.Length == 0) return Listing(peers) + WorkerListing(initiatorId);

            // 先按 id / id 前缀查本进程的 Loop 会话（协作会话），再查 Worker 会话——
            // /complain 的来源会话跑在 A，本进程的会话表里根本没有它（F-73bb7db9）。
            // 快照 id 可能仍带板前缀（I-xxxx）：剥前缀后与 sessionId 同一形态再比（F-e3d90ab0）。
            static string Bare(string sid) => AgentIdentity.Bare(sid);
            var byId = all.FirstOrDefault(v => string.Equals(Bare(v.Id), sessionId, StringComparison.OrdinalIgnoreCase))
                       ?? all.FirstOrDefault(v => (Bare(v.Id) ?? "").StartsWith(sessionId, StringComparison.OrdinalIgnoreCase));
            if (byId != null)
                return RenderLoop(byId, offset, step, count, steps, query);

            // 再按标题：来源会话是 Worker（/complain 一个 Worker 会话）时先查 Worker 会话——
            // 消息里给的标题就是它的，标题相同也可能撞上某个 Loop 会话（F-73bb7db9）。
            bool workerSource = SourceIsWorker(initiatorId);
            if (workerSource)
            {
                string fromWorker = WorkerRead(initiatorId, sessionId, offset, step, count, steps, query);
                if (fromWorker != null) return fromWorker;
            }

            var byTitle = all.FirstOrDefault(v => string.Equals(v.Title, sessionId, StringComparison.OrdinalIgnoreCase));
            if (byTitle != null)
                return RenderLoop(byTitle, offset, step, count, steps, query);

            if (!workerSource)
            {
                string worker = WorkerRead(initiatorId, sessionId, offset, step, count, steps, query);
                if (worker != null) return worker;
            }

            var match = all.FirstOrDefault(v => !string.IsNullOrEmpty(v.Title)
                && v.Title.Contains(sessionId, StringComparison.OrdinalIgnoreCase));
            if (match == null)
                return $"没有找到会话：{sessionId}\n" + Listing(peers)
                       + WorkerListing(initiatorId);
            return RenderLoop(match, offset, step, count, steps, query);
        }

        private static string RenderLoop(LoopSessionSnapshot match,
            int offset, int step, int count, int steps, string query)
        {
            int take = count > 0 ? count : FeatureCatalog.SessionReadTurnsOf(match.Workspace);
            return SessionQuery.Render(match.Title ?? match.Id, CollabStatus.StateText(match.State),
                Project(match.Turns), offset, step, take, steps, query);
        }

        /// <summary>
        /// 按 Worker 会话读：找到就返回渲染结果，没有这个会话返回 null（继续查 Loop 会话）。
        /// 读边界照样生效：只给读范围内的内容，别的项目的会话只给标题。
        /// </summary>
        private string WorkerRead(string initiatorId, string sessionId,
            int offset, int step, int count, int steps, string query)
        {
            try
            {
                var reader = new WorkerSessionReader(WorkerSessions);
                return reader.Read(sessionId, Workspace => InReadScope(initiatorId, Workspace),
                    offset, step, count, steps, query);
            }
            catch (Exception ex)
            {
                AppLog.Warn("读 Worker 会话失败（只查 Loop 会话）：" + ex.Message);
                return null;
            }
        }

        private string WorkerListing(string initiatorId)
        {
            try
            {
                // 只列读范围内的（本会话工作区 + 来源会话工作区），其余工作区报个数量就够：
                // 用户项目一多，整份索引列出来只会淹掉模型。
                var rows = new WorkerSessionReader(WorkerSessions).Rows();
                var visible = rows.Where(r => InReadScope(initiatorId, r.Workspace)).ToList();
                string text = WorkerSessionReader.Listing(visible, _ => true);
                int hidden = rows.Count - visible.Count;
                if (hidden > 0)
                    text += $"\n（另有 {hidden} 个其它工作区的 Worker 会话未列出）";
                return string.IsNullOrWhiteSpace(text) ? "" : "\n\n" + text;
            }
            catch (Exception ex)
            {
                AppLog.Warn("列 Worker 会话失败：" + ex.Message);
                return "";
            }
        }

        private static bool SameWorkspace(string left, string right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
            try
            {
                return string.Equals(Path.GetFullPath(left.Trim()).TrimEnd('\\', '/'),
                    Path.GetFullPath(right.Trim()).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>来源会话是 Worker 会话（沿衍生关系回溯，Loop 转发过来的也认）：标题优先查 A。</summary>
        private static bool SourceIsWorker(string initiatorId)
        {
            string id = initiatorId;
            for (int hop = 0; hop < 4 && !string.IsNullOrWhiteSpace(id); hop++)
            {
                var link = SessionLineage.Get(id);
                if (link == null) return false;
                if (string.Equals(link.SourceRole, "worker", StringComparison.OrdinalIgnoreCase)) return true;
                id = link.SourceId;
            }
            return false;
        }

        /// <summary>
        /// 读范围：本 Loop 会话工作区、来源会话的工作区（沿衍生关系回溯，最多 4 跳——
        /// /complain 可能来自另一个 Loop 会话，真正的来源会话在它自己的来源工作区里）、
        /// 以及安装/配置路径（与 LoopScope 同一口径）。
        /// </summary>
        private bool InReadScope(string initiatorId, string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return false;
            if (SameWorkspace(workspace, WorkspaceOf(initiatorId))) return true;

            string id = initiatorId;
            for (int hop = 0; hop < 4 && !string.IsNullOrWhiteSpace(id); hop++)
            {
                var link = SessionLineage.Get(id);
                if (link == null) break;
                if (SameWorkspace(workspace, link.SourceWorkspace)) return true;
                id = link.SourceId;
            }

            return Under(workspace, AppPaths.DataRoot) || Under(workspace, SourceSync.InstallRoot);
        }

        private static bool Under(string path, string root)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(root)) return false;
            try
            {
                string full = Path.GetFullPath(path.Trim()).TrimEnd(Path.DirectorySeparatorChar);
                string prefix = Path.GetFullPath(root.Trim()).TrimEnd(Path.DirectorySeparatorChar);
                return full.Equals(prefix, StringComparison.OrdinalIgnoreCase)
                       || full.StartsWith(prefix + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static IReadOnlyList<SessionTurnText> Project(IEnumerable<LoopTurn> turns)
            => (turns ?? []).Select(t => new SessionTurnText
            {
                User = t.User, Tools = t.ToolLines, Assistant = t.Assistant
            }).ToList();

        private string WorkspaceOf(string sessionId)
        {
            lock (_lock)
                if (_sessions.TryGetValue(sessionId ?? "", out var s)) return s.Workspace;
            // I 重启后会话是懒建的（壳还没来轮询）：工作区从衍生关系补，否则读范围与同伴清单都空
            return SessionLineage.Get(sessionId)?.Workspace;
        }

        /// <summary>发起方会话重建（I 重启后的探活接管）时接着盯上次登记的协作。</summary>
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
        private LoopSessionSnapshot Tail(string id)
        {
            var session = EnsureSession(id);
            if (session == null) return null;
            lock (_lock)
            {
                var s = snapshot(session);
                var last = session.Turns.LastOrDefault();
                // session.Steps 只在轮次收尾时写回：跑的这轮按 turn.Steps 报真实进度
                if (last != null) s.Steps = CollabStatus.EffectiveSteps(s.Steps, last.Steps);
                if (last != null)
                    s.Turns =
                    [
                        new LoopTurn
                        {
                            Assistant = last.Assistant,
                            ToolLines = last.ToolLines,
                            Status = last.Status,
                            Failed = last.Failed,
                            Steps = last.Steps,
                            ModelSteps = last.TimelineRun?.StepCount ?? last.ModelSteps
                        }
                    ];
                return s;
            }
        }

        /// <summary>
        /// 取会话：在内存里就直接用；I 重启后 Loop 会话是懒建的（内存空），按衍生关系里的工作区
        /// 从对话历史建回来，监测才看得见「还在跑」而不是首轮就报「会话已不存在」并收工。
        /// 建不回来（没有落盘历史、不是本工作区的会话）才返回 null。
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
                // 建会话只为了看状态：别再顺带打模型起标题、也别在这里重新登记监测
                var snapshot = Create(workspace, null, null, () => AppSettings.Load(), id, autoTitle: false);
                lock (_lock) return _sessions.TryGetValue(id ?? "", out var created) ? created : null;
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
        /// 运行中但签名一直没变（卡在长工具、发起方正跑长轮）时按 <see cref="HeartbeatEvery"/> 次轮询
        /// 发一条低频心跳，让用户看到监测还在跑，而不是「监测很久才发起一次」（F-073b32a2）。
        /// </summary>
        private async Task CollabLoopAsync(CollabWatch watch, CancellationTokenSource cts)
        {
            // 心跳节奏：每 N 次轮询发一次（默认 30s×4 = 2 分钟）。本地常量，不进账本。
            const int HeartbeatEvery = 4;
            var ct = cts.Token;
            int unchanged = 0;
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(PollSeconds(watch.Initiator)), ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) break;

                    if (Get(watch.Initiator) == null) break;

                    // 只要状态 + 最后一轮：Get 会把整段历史都投影出来，30 秒一次的轮询不该付这个代价
                    var snapshots = watch.Sessions.Select(Tail).ToList();
                    string signature = SignatureOf(snapshots);
                    bool alive = snapshots.Any(s => s?.State == Running);
                    bool changed = !string.Equals(signature, watch.Signature, StringComparison.Ordinal);

                    if (!changed && alive)
                    {
                        // 有会话在跑但没有任何新进展：每 HeartbeatEvery 次轮询发一条心跳，别让发起方以为监测停了
                        if (++unchanged >= HeartbeatEvery)
                        {
                            unchanged = 0;
                            var hb = new StringBuilder("[协作监测] 仍在监听：");
                            foreach (var s in snapshots)
                                hb.AppendLine().Append(s == null ? "- （会话已不存在）" : LineOf(s));
                            hb.AppendLine().Append("（状态没有新变化，这是例行心跳；无需处理）");
                            EnqueueAuto(watch.Initiator, hb.ToString(), "collab");
                        }
                        continue;
                    }
                    if (!changed && !alive) break;

                    unchanged = 0;
                    var sb = new StringBuilder(alive ? "[协作监测] 有会话仍在进行：" : "[协作监测] 全部会话已结束：");
                    foreach (var s in snapshots)
                        sb.AppendLine().Append(s == null ? "- （会话已不存在）" : LineOf(s));
                    if (!alive)
                        sb.AppendLine().Append("监测已收工。如需重新监测，向发起方发送消息或手动重挂（CollabMonitor）。");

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
                AppLog.Warn("Loop 协作监测失败：" + ex.Message);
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
                if (!watch.Resumed && (Get(watch.Initiator) == null || !watch.Sessions.Any(sid => Get(sid)?.State == Running)))
                    CollabSidecar.Delete(watch.Workspace, watch.Initiator);
                cts.Dispose();
            }
        }

        /// <summary>监测汇报的一行：状态 + 步数 + 正在做什么/结尾（与 CollabStatus.Line 同一格式）。</summary>
        private static string LineOf(LoopSessionSnapshot s)
        {
            string text = $"- {s.Id} {CollabStatus.StateText(s.State)} · {s.Steps} 步";
            var last = s.Turns?.LastOrDefault();
            if (s.State == Running)
            {
                string doing = !string.IsNullOrWhiteSpace(last?.Status) ? last.Status
                    : !string.IsNullOrWhiteSpace(last?.ToolLines) ? LastLine(last.ToolLines)
                    : "";
                doing = doing.Trim().TrimStart('>').Trim();
                if (doing.Length > 0) text += " · 正在：" + CollabTools_Clip(doing, 160);
            }
            else if (last != null)
            {
                string tail = last.Failed && !string.IsNullOrWhiteSpace(last.Assistant)
                    ? "错误：" + CollabTools_Clip(last.Assistant, 240)
                    : "结尾：" + CollabTools_Clip(string.IsNullOrWhiteSpace(last.Assistant) ? last.ToolLines : last.Assistant, 200);
                text += " · " + tail;
            }
            return text;
        }

        /// <summary>状态签名：状态 + 轮数 + 步数都变了才算「有新进展」（复用 CollabStatus.Signature）。</summary>
        private static string SignatureOf(IReadOnlyList<LoopSessionSnapshot> snapshots)
            => CollabStatus.Signature((snapshots ?? []).Select(ToWorkerLike).ToList());

        private static string LastLine(string text)
        {
            var lines = (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return lines.Length == 0 ? "" : lines[^1].Trim();
        }

        internal static string CollabTools_Clip(string text, int max)
            => string.IsNullOrEmpty(text) || text.Length <= max ? text ?? "" : text[..max] + "…";

        /// <summary>CollabStatus.Signature 吃 WorkerSessionSnapshot：包一层最小投影复用同一判据。</summary>
        private static OpenLoop.Service.Worker.WorkerSessionSnapshot ToWorkerLike(LoopSessionSnapshot s)
            => s == null ? null : new OpenLoop.Service.Worker.WorkerSessionSnapshot
            {
                Id = s.Id,
                State = s.State,
                Steps = s.Steps,
                Turns = s.Turns?.Select(t => new OpenLoop.Service.Worker.WorkerTurn
                {
                    Assistant = t.Assistant,
                    ToolLines = t.ToolLines,
                    Failed = t.Failed,
                    Status = t.Status,
                    Steps = t.Steps,
                    ModelSteps = t.ModelSteps
                }).ToList() ?? []
            };

        /// <summary>会话清单：id 与标题都给，主控要拿它去 CollabMonitor / ReadSession。</summary>
        private static string Listing(IReadOnlyList<LoopSessionSnapshot> sessions)
        {
            if (sessions == null || sessions.Count == 0) return "（本工作区没有其他 Loop 会话）";
            var sb = new StringBuilder("本工作区的 Loop 会话（session 可填 id、id 前缀或标题）：");
            foreach (var s in sessions)
            {
                sb.AppendLine();
                sb.Append("- ").Append(s.Id).Append(' ').Append(CollabStatus.StateText(s.State));
                if (!string.IsNullOrWhiteSpace(s.Title)) sb.Append(" · 标题 ").Append(s.Title);
                sb.Append(" · ").Append(s.Steps).Append(" 步");
            }
            return sb.ToString();
        }
    }
}
