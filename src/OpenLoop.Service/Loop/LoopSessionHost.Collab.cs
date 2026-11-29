using System.Text;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Web;
using OpenLoop.Service.Worker;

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

        private string ParentOf(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return null;
            lock (_lock) return _collabParent.TryGetValue(sessionId, out string parent) ? parent : null;
        }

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
                string id = "loop-" + Guid.NewGuid().ToString("N")[..8];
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
                Send(id, "task", prompt);

                sb.Append("- ").Append(id).Append(' ').AppendLine(task.Title);
            }
            sb.Append("下一步：调用 CollabMonitor（省略 sessions 即盯这些会话），它们的进展会作为仿用户消息进入你的队列。");
            return sb.ToString();
        }

        /// <summary>登记监测：之后按设置的间隔把各会话状态作为仿用户消息插进发起方队列，全部收尾后自动停。</summary>
        public string MonitorCollab(string initiatorId, IReadOnlyList<string> sessionIds)
        {
            if (string.IsNullOrWhiteSpace(initiatorId)) return "缺少发起方会话 id";

            Session initiator;
            lock (_lock)
                if (!_sessions.TryGetValue(initiatorId, out initiator)) return "找不到发起方会话：" + initiatorId;

            var ids = (sessionIds ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
            if (ids.Count == 0)
                lock (_lock)
                    ids = _collabParent
                        .Where(p => string.Equals(p.Value, initiatorId, StringComparison.OrdinalIgnoreCase))
                        .Select(p => p.Key).ToList();

            if (ids.Count == 0) return "没有可监测的协作会话：先用 CollabStart 启动，或用 sessions 指定 id";

            var watch = new CollabWatch { Initiator = initiatorId, Workspace = initiator.Workspace, Sessions = ids };
            CollabSidecar.Save(watch);
            StartCollabLoop(watch);

            int seconds = PollSeconds(initiatorId);
            return $"已开始监测 {ids.Count} 个会话（每 {seconds} 秒检查一次，有进展才汇报；全部结束后自动停）："
                   + string.Join("、", ids);
        }

        /// <summary>读一个会话的轮次与当前状态；不给 id 时列发起方工作区的会话。</summary>
        public string ReadSession(string initiatorId, string sessionId, int offset, int step, int count, int steps, string query)
        {
            IReadOnlyList<LoopSessionSnapshot> peers;
            lock (_lock)
                peers = _sessions.Values
                    .Where(s => string.Equals(s.Workspace, WorkspaceOf(initiatorId), StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(s.Id, initiatorId, StringComparison.OrdinalIgnoreCase))
                    .Select(snapshot).ToList();

            if (string.IsNullOrWhiteSpace(sessionId)) return Listing(peers);

            var match = peers.FirstOrDefault(v => string.Equals(v.Id, sessionId, StringComparison.OrdinalIgnoreCase))
                        ?? peers.FirstOrDefault(v => v.Id.StartsWith(sessionId, StringComparison.OrdinalIgnoreCase))
                        ?? peers.FirstOrDefault(v => string.Equals(v.Title, sessionId, StringComparison.OrdinalIgnoreCase))
                        ?? peers.FirstOrDefault(v => !string.IsNullOrEmpty(v.Title)
                            && v.Title.Contains(sessionId, StringComparison.OrdinalIgnoreCase));
            if (match == null) return $"没有找到会话：{sessionId}\n" + Listing(peers);

            count = count > 0 ? count : FeatureCatalog.SessionReadTurnsOf(match.Workspace);
            return SessionQuery.Render(match.Title ?? match.Id, CollabStatus.StateText(match.State),
                Project(match.Turns), offset, step, count, steps, query);
        }

        private static IReadOnlyList<SessionTurnText> Project(IEnumerable<LoopTurn> turns)
            => (turns ?? []).Select(t => new SessionTurnText
            {
                User = t.User, Tools = t.ToolLines, Assistant = t.Assistant
            }).ToList();

        private string WorkspaceOf(string sessionId)
        {
            lock (_lock) return _sessions.TryGetValue(sessionId ?? "", out var s) ? s.Workspace : null;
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
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return null;
                var s = snapshot(session);
                var last = session.Turns.LastOrDefault();
                if (last != null)
                    s.Turns =
                    [
                        new LoopTurn
                        {
                            Assistant = last.Assistant,
                            ToolLines = last.ToolLines,
                            Status = last.Status,
                            Failed = last.Failed,
                            Steps = last.Steps
                        }
                    ];
                return s;
            }
        }

        private void StartCollabLoop(CollabWatch watch)
        {
            var cts = new CancellationTokenSource();
            lock (_lock)
            {
                if (_collabLoops.TryGetValue(watch.Initiator, out var old)) old.Cancel();
                _collabLoops[watch.Initiator] = cts;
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
                    string signature = SignatureOf(snapshots);
                    bool alive = snapshots.Any(s => s?.State == Running);
                    bool changed = !string.Equals(signature, watch.Signature, StringComparison.Ordinal);

                    if (!changed && alive) continue;
                    if (!changed && !alive) break;

                    var sb = new StringBuilder(alive ? "[协作监测] 有会话仍在进行：" : "[协作监测] 全部会话已结束：");
                    foreach (var s in snapshots)
                        sb.AppendLine().Append(s == null ? "- （会话已不存在）" : LineOf(s));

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
                    if (_collabLoops.TryGetValue(watch.Initiator, out var current) && ReferenceEquals(current, cts))
                        _collabLoops.Remove(watch.Initiator);
                // 全部收尾后不留档案：下次重建会话不会把已经结束的协作又捞起来
                if (Get(watch.Initiator) == null || !watch.Sessions.Any(sid => Get(sid)?.State == Running))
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
                    Steps = t.Steps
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
