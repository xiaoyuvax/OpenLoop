using System.Text;
using ChatFlow;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;

namespace OpenLoop.App
{
    /// <summary>
    /// Loop 侧的协作宿主：协作会话是同工作区的其他 Loop 会话（平级，不是子 agent，没有父子调用栈）。
    /// 会话本体在壳里（LoopView），所以启动与列举都走宿主注入的委托；
    /// 监测汇报作为仿用户消息进发起方队列（PendingItem.Auto，队列栏用特殊底色标出）。
    /// 监测关系落盘（CollabWatch，与 Worker 侧同一份 sidecar）：壳重启后由发起方恢复监测。
    /// </summary>
    internal sealed class LoopCollabHost : ICollabHost
    {
        private readonly LoopView _initiator;
        private readonly Func<CollabTask, LoopView> _open;
        private readonly Func<IReadOnlyList<LoopView>> _peers;
        private readonly Action<LoopView, IReadOnlyList<LoopView>> _grouped;

        /// <summary>本会话启动过的协作会话 id（CollabMonitor 省略 sessions 时盯这些）。</summary>
        private readonly List<string> _spawned = [];

        private readonly Dictionary<string, CancellationTokenSource> _loops = new(StringComparer.OrdinalIgnoreCase);

        public LoopCollabHost(LoopView initiator, Func<CollabTask, LoopView> open,
            Func<IReadOnlyList<LoopView>> peers, Action<LoopView, IReadOnlyList<LoopView>> grouped = null)
        {
            _initiator = initiator;
            _open = open;
            _peers = peers;
            _grouped = grouped;
        }

        public string StartCollab(string initiatorId, IReadOnlyList<CollabTask> tasks)
        {
            if (_open == null) return "宿主没有提供协作会话的创建方式";
            if (tasks == null || tasks.Count == 0) return "没有任务";

            var sb = new StringBuilder();
            sb.Append("已启动 ").Append(tasks.Count)
              .AppendLine(" 个协作会话（同工作区、平级的 Loop 会话；各自独立跑，不是你的子 agent）：");
            var views = new List<LoopView>();
            foreach (var task in tasks)
            {
                LoopView view;
                try
                {
                    view = _open(task);
                }
                catch (Exception ex)
                {
                    sb.Append("- （启动失败）").AppendLine(task.Title + "：" + ex.Message);
                    continue;
                }
                if (view == null)
                {
                    sb.Append("- （启动失败）").AppendLine(task.Title);
                    continue;
                }

                _spawned.Add(view.SessionId);
                views.Add(view);
                string prompt = CollabTools.Brief(_initiator.BoardIdValue)
                    + (string.IsNullOrWhiteSpace(task.Context)
                        ? task.Prompt
                        : "## 你被交代的上下文\n" + task.Context.Trim() + "\n\n## 你要做的\n" + task.Prompt);
                view.Post(prompt);
                sb.Append("- ").Append(view.SessionId).Append(' ').Append(task.Title)
                  .Append("（模型 ").Append(view.Model).AppendLine("）");
            }

            if (views.Count > 0) _grouped?.Invoke(_initiator, views);
            sb.Append("下一步：调用 CollabMonitor（省略 sessions 即盯这些会话），它们的进展会作为仿用户消息进入你的队列。");
            return sb.ToString();
        }

        public string MonitorCollab(string initiatorId, IReadOnlyList<string> sessionIds)
        {
            var ids = (sessionIds ?? []).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
            if (ids.Count == 0) ids = [.. _spawned];
            if (ids.Count == 0) return "没有可监测的协作会话：先用 CollabStart 启动，或用 sessions 指定 id";

            var known = Peers().Select(v => v.SessionId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var missing = ids.Where(id => !known.Contains(id)).ToList();
            ids = ids.Where(known.Contains).ToList();
            if (ids.Count == 0)
                return "没有找到这些会话（它们可能已被关闭）：" + string.Join("、", missing);

            var watch = new CollabWatch { Initiator = _initiator.SessionId, Workspace = _initiator.Workspace, Sessions = ids };
            CollabSidecar.Save(watch);
            StartLoop(ids);

            int seconds = PollSeconds();
            string text = $"已开始监测 {ids.Count} 个会话（每 {seconds} 秒检查一次，有进展才汇报；全部结束后自动停）："
                          + string.Join("、", ids);
            if (missing.Count > 0) text += "\n没找到（已忽略）：" + string.Join("、", missing);
            return text;
        }

        public string ReadSession(string initiatorId, string sessionId, int offset, int step, int count, int steps, string query)
        {
            var peers = Peers();
            if (string.IsNullOrWhiteSpace(sessionId)) return Listing(peers);

            var match = peers.FirstOrDefault(v => string.Equals(v.SessionId, sessionId, StringComparison.OrdinalIgnoreCase))
                        ?? peers.FirstOrDefault(v => v.SessionId.StartsWith(sessionId, StringComparison.OrdinalIgnoreCase))
                        ?? peers.FirstOrDefault(v => string.Equals(PlainTitle(v), sessionId, StringComparison.OrdinalIgnoreCase))
                        ?? peers.FirstOrDefault(v => PlainTitle(v).Contains(sessionId, StringComparison.OrdinalIgnoreCase));
            if (match == null) return $"没有找到会话：{sessionId}\n" + Listing(peers);

            return Describe(match, offset, step, count, steps, query);
        }

        /// <summary>发起方会话关掉/退出时停止监测。</summary>
        public void Stop()
        {
            lock (_loops)
            {
                foreach (var cts in _loops.Values)
                {
                    try { cts.Cancel(); } catch (ObjectDisposedException) { }
                }
                _loops.Clear();
            }
        }

        private IReadOnlyList<LoopView> Peers()
            => (_peers?.Invoke() ?? [])
                .Where(v => v != null && !ReferenceEquals(v, _initiator) && v.Workspace == _initiator.Workspace)
                .ToList();

        private LoopView Find(string id)
            => Peers().FirstOrDefault(v => string.Equals(v.SessionId, id, StringComparison.OrdinalIgnoreCase));

        private int PollSeconds()
            => Math.Clamp(OpenLoop.Service.Config.AppSettings.Load()?.CollabPollSeconds ?? 30, 5, 3600);

        /// <summary>监测关系落盘（与 Worker 侧同一份 CollabWatch/CollabSidecar）：壳重启后由发起方接回。</summary>
        private void SaveWatch(IReadOnlyList<string> ids, string signature)
        {
            try
            {
                CollabSidecar.Save(new CollabWatch
                {
                    Initiator = _initiator.SessionId,
                    Workspace = _initiator.Workspace,
                    Sessions = [.. ids],
                    Signature = signature
                });
            }
            catch (Exception ex)
            {
                OpenLoop.Service.Logging.AppLog.Warn("Loop 协作监测落盘失败：" + ex.Message);
            }
        }

        private void StartLoop(IReadOnlyList<string> ids)
        {
            var cts = new CancellationTokenSource();
            lock (_loops)
            {
                if (_loops.TryGetValue(_initiator.SessionId, out var old)) old.Cancel();
                _loops[_initiator.SessionId] = cts;
            }
            _ = Task.Run(() => MonitorAsync(ids, cts));
        }

        /// <summary>
        /// 壳重启后恢复监测（档案里登记的协作）。Loop 会话跑在壳进程里，重启后必然都已停止：
        /// 这里的「恢复」= 按对话文件补一次收尾汇报（每段的最终状态与结尾），然后清档案——
        /// 与 Worker 侧「全部收尾后不留档案」同语义，不让死档案反复复活。
        /// </summary>
        public void Resume(IReadOnlyList<string> sessionIds)
        {
            var sb = new StringBuilder("[协作监测] 壳重启，补记上次协作的收尾：");
            bool any = false;
            foreach (string id in sessionIds ?? [])
            {
                string text = LastTextOf(id);
                if (text == null) continue;
                sb.AppendLine().Append("- ").Append(id).Append(' ').Append(text);
                any = true;
            }
            if (any)
            {
                _initiator.EnqueueAuto(sb.ToString());
                OpenLoop.Service.Logging.AppLog.Info(
                    $"Loop 协作监测已按档案补记收尾：{_initiator.SessionId} ← {string.Join("、", sessionIds ?? [])}");
            }
            CollabSidecar.Delete(_initiator.Workspace, _initiator.SessionId);
        }

        /// <summary>从对话文件读一个会话最后一轮的状态行；读不到（会话已删）返回 null。</summary>
        private string LastTextOf(string sessionId)
        {
            try
            {
                var turns = ChatStore.Turns(ChatHistory.Read(_initiator.Workspace, sessionId));
                var last = turns.LastOrDefault();
                if (last == null) return null;
                string assistant = last.AssistantText ?? "";
                bool failed = OpenLoop.Core.Messages.ServerNotice.IsNotice(assistant);
                string tail = !string.IsNullOrWhiteSpace(assistant) ? assistant : last.ToolCallLines;
                return $"{StateTextOf(last, failed)} · {(failed ? Localization.T("错误：") : Localization.T("结尾："))}" + Clip(tail ?? "", 200);
            }
            catch
            {
                return null;
            }
        }

        private static string StateTextOf(ChatTurn last, bool failed)
        {
            // 空白正文按落盘时的补说明规则已是「已结束」口径；协作提示轮（Notice）没有正文不算失败
            return failed ? Localization.T("已停止/异常结束") : Localization.T("已正常结束");
        }

        /// <summary>
        /// 监测循环：每轮把各会话状态拼成一条消息插进发起方队列（有变化才插，免得刷屏）；
        /// 全部会话都不再运行时汇报最后一次并收工。发起方视图销毁也收工。
        /// </summary>
        private async Task MonitorAsync(IReadOnlyList<string> ids, CancellationTokenSource cts)
        {
            var ct = cts.Token;
            string signature = "";
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(PollSeconds()), ct).ConfigureAwait(false);
                    if (ct.IsCancellationRequested) break;
                    if (_initiator.IsDisposed) break;

                    var views = ids.Select(Find).ToList();
                    string current = Signature(views);
                    bool alive = views.Any(v => v != null && v.Running);
                    bool changed = !string.Equals(current, signature, StringComparison.Ordinal);

                    if (!changed && alive) continue;
                    if (!changed && !alive) break;

                    var sb = new StringBuilder(alive ? "[协作监测] 有会话仍在进行：" : "[协作监测] 全部会话已结束：");
                    foreach (var view in views)
                        sb.AppendLine().Append(Line(view));

                    signature = current;
                    SaveWatch(ids, signature);
                    _initiator.EnqueueAuto(sb.ToString());
                    if (!alive) break;
                }
            }
            catch (OperationCanceledException)
            {
                // 被新的监测请求或会话关闭取代
            }
            catch (Exception ex)
            {
                OpenLoop.Service.Logging.AppLog.Warn("Loop 协作监测失败：" + ex.Message);
            }
            finally
            {
                lock (_loops)
                    if (_loops.TryGetValue(_initiator.SessionId, out var current) && ReferenceEquals(current, cts))
                        _loops.Remove(_initiator.SessionId);
                // 全部收尾后不留档案（与 Worker 侧同语义）：下次壳重启不会把已结束的协作又捞起来
                bool anyRunning = ids.Any(id => Find(id)?.Running == true);
                if (_initiator.IsDisposed || !anyRunning)
                    CollabSidecar.Delete(_initiator.Workspace, _initiator.SessionId);
                cts.Dispose();
            }
        }

        /// <summary>状态签名：状态 + 轮数 + 步数变了才算有新进展。</summary>
        private static string Signature(IReadOnlyList<LoopView> views)
            => string.Join("|", views.Select(v =>
            {
                if (v == null) return "-";
                var turns = v.TurnSnapshot();
                return $"{v.SessionId}:{v.State}:{turns.Count}:{turns.LastOrDefault()?.ToolStepCount ?? 0}";
            }));

        private static string Line(LoopView view)
        {
            if (view == null) return "- （会话已关闭）";

            var turns = view.TurnSnapshot();
            var last = turns.LastOrDefault();
            string text = $"- {view.SessionId} {StateText(view.State)} · {turns.Count} 轮";
            if (last != null && last.ToolStepCount > 0) text += $" · {last.ToolStepCount} 步";

            if (view.Running)
            {
                if (!string.IsNullOrWhiteSpace(last?.ToolCallLines))
                    text += " · 正在：" + Clip(LastLine(last.ToolCallLines), 160);
            }
            else if (last != null)
            {
                // 失败轮的正文就是接口报错，别只报一句「异常结束」
                bool failed = OpenLoop.Core.Messages.ServerNotice.IsNotice(last.AssistantText);
                text += failed
                    ? " · 错误：" + Clip(last.AssistantText, 240)
                    : " · 结尾：" + Clip(string.IsNullOrWhiteSpace(last.AssistantText) ? last.ToolCallLines : last.AssistantText, 200);
            }
            return text;
        }

        /// <summary>会话标题（不含工作区前缀）：ReadSession 按标题找 Loop 会话时用。</summary>
        internal static string PlainTitle(LoopView view)
        {
            try { return view.Title ?? ""; } catch { return ""; }
        }

        /// <summary>状态词：与 Worker 侧 CollabStatus.StateText 同一套说法。</summary>
        internal static string StateText(SessionState state) => state switch
        {
            SessionState.Running => Localization.T("运行中"),
            SessionState.Done => Localization.T("已正常结束"),
            SessionState.Interrupted => Localization.T("已停止/异常结束"),
            _ => Localization.T("空闲（尚未开跑）")
        };

        internal static string Listing(IReadOnlyList<LoopView> views)
        {
            if (views == null || views.Count == 0) return "（本工作区没有其他 Loop 会话）";
            var sb = new StringBuilder("本工作区的 Loop 会话（session 可填 id 或前缀）：");
            foreach (var view in views)
                sb.AppendLine().Append(Line(view));
            return sb.ToString();
        }

        internal static string Describe(LoopView view, int offset, int step, int count, int steps, string query)
            => OpenLoop.Core.Tools.SessionQuery.Render(PlainTitle(view), StateText(view.State),
                SessionMemoryTool.TurnsOf(view.TurnSnapshot()), offset, step, count, steps, query);

        private static string LastLine(string text)
        {
            var lines = (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return lines.Length == 0 ? "" : lines[^1].Trim();
        }

        private static string Clip(string text, int max)
            => string.IsNullOrEmpty(text) || text.Length <= max ? text ?? "" : text[..max] + "…";
    }
}
