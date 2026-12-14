using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Models;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;
using Session = OpenLoop.Service.Sessions.HostSession<OpenLoop.Service.Loop.LoopTurn>;
using PendingSend = OpenLoop.Service.Sessions.PendingSend;
using Prompt = OpenLoop.Service.Sessions.HostPrompt;

namespace OpenLoop.Service.Loop
{
    /// <summary>
    /// 手动压缩上下文（/compact）：与 <see cref="WorkerSessionHost.Compact"/> 同一套判据。
    /// 壳内本地运行时退役后，Loop 会话的历史与轮次循环都只在这里，压缩也必须在这里做——
    /// 否则壳压缩的是自己那份副本，下一次发送拿到 I 的快照就丢了。
    /// </summary>
    public sealed partial class LoopSessionHost
    {
        private readonly Func<WorkerCompactRequest, CancellationToken, Task<List<LlmMessage>>> _compactor;

        /// <param name="compactor">摘要调用（默认走真实模型）；测试可注入假实现，不联网。</param>
        public LoopSessionHost(Func<WorkerCompactRequest, CancellationToken, Task<List<LlmMessage>>> compactor = null)
            => _compactor = compactor ?? CompactWithModel;

        private static async Task<List<LlmMessage>> CompactWithModel(WorkerCompactRequest request,
            CancellationToken ct)
        {
            var reasoner = Reasoners.Create(request.Settings, request.Model, request.Effort,
                request.Workspace, _ => Core.Safety.ApprovalDecision.Deny);
            return await CompressionStep.CompressAsync(request.History, reasoner, ct,
                request.TailTokens, request.KeepMessages);
        }

        /// <summary>
        /// 把较早的消息换成模型摘要，写进最近一轮的 transcript，下一轮起沿用。
        /// 运行中拒绝；压缩期间置 Compacting（防止并发触发与误判空闲），
        /// 压缩期间用户又动了会话就丢弃这次结果。摘要调用失败时把真实原因返回给界面。
        /// </summary>
        public async Task<WorkerCompactResult> Compact(string id)
        {
            Session session;
            List<LlmMessage> history;
            int epoch;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out session)) return null;
                if (session.State == Running) return new() { Error = "当前轮还在跑，先停止再压缩。" };
                if (session.Compacting) return new() { Error = "正在压缩中，请稍候。" };
                EnsureHistory(session);
                history = BuildHistory(session.Turns);
                epoch = session.UserEpoch;
                session.Compacting = true;
                session.Revision++;
            }
            try
            {
                if (history.Count < 2) return new() { Error = "上下文太短，没有可压缩的部分。" };

                int before = AgentContext.EstimateTokens(history);
                var settings = session.Settings();
                var policy = FeatureCatalog.PolicyOf(session.Workspace);
                List<LlmMessage> compacted;
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
                    compacted = await _compactor(new WorkerCompactRequest
                    {
                        Settings = settings,
                        Workspace = session.Workspace,
                        Model = session.Model,
                        Effort = session.Effort,
                        History = history,
                        KeepMessages = policy.CompressKeepMessages,
                        TailTokens = AgentContext.TailTokenBudget(
                            ModelCatalog.ContextLimit(session.Model, settings), policy.CompressKeepTokens)
                    }, timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    AppLog.Warn("手动压缩超时（120 秒）");
                    return new() { Error = "压缩超时（120 秒），模型没响应；稍后可重试。" };
                }
                catch (Exception ex)
                {
                    AppLog.Warn("手动压缩失败：" + ex.Message);
                    return new() { Error = "压缩调用失败：" + ex.Message };
                }

                if (compacted == null || compacted.Count == 0)
                    return new() { Error = "上下文太短，没有可压缩的中间部分。" };

                int after;
                lock (_lock)
                {
                    if (session.State == Running || session.UserEpoch != epoch)
                        return new() { Error = "会话有新动作，本次压缩已丢弃。" };
                    after = ApplyCompacted(session.Turns, compacted, before);
                    if (after < 0) return new() { Error = "没有可压缩的上下文。" };
                    session.ContextTokens = after;
                    session.UserEpoch++;
                    session.Revision++;
                }

                RaiseChanged(id);
                Persist(session);
                return new() { Ok = true, Before = before, After = after, Messages = compacted };
            }
            finally
            {
                lock (_lock)
                {
                    session.Compacting = false;
                    session.Revision++;
                }
                RaiseChanged(id);
            }
        }

        /// <summary>把压缩结果挂到最近一轮，下一轮的 BuildHistory 就以它为准；返回压缩后的估算 token。</summary>
        private static int ApplyCompacted(List<LoopTurn> turns, IReadOnlyList<LlmMessage> compacted, int before)
        {
            if (turns == null || turns.Count == 0 || compacted == null) return -1;
            var list = compacted
                .Where(m => m != null && !string.IsNullOrEmpty(m.Content)
                    && !string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase))
                .Select(m => new LlmMessage(m.Role, m.Content))
                .ToList();
            if (list.Count == 0) return -1;
            // 挂到最后一条真实轮次（宿主消息轮 User 为空，压缩结果挂上去界面上看不到）
            var anchor = turns.LastOrDefault(t => !string.IsNullOrEmpty(t.User)) ?? turns[^1];
            anchor.Transcript = list;
            int after = AgentContext.EstimateTokens(list);
            anchor.Notes.Add(new ChatNoteEntry
            {
                Kind = "compact",
                Text = ChatHistory.CompactionNote(before, after, AgentContext.SummaryOf(list))
            });
            return after;
        }
    }
}
