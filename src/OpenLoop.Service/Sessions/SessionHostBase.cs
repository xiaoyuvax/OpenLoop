using System;
using System.Collections.Generic;
using System.Linq;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Media;

namespace OpenLoop.Service.Sessions
{
    /// <summary>
    /// Worker / Loop 两个会话宿主共用的控制面：状态常量、会话表与锁、变化通知，以及逐字相同的
    /// 队列/停止/撤回/审批动作。角色差异只经 <see cref="Start"/>（开一轮）与 <see cref="Persist"/>（落盘）注入，
    /// 运行循环、快照投影、建会话、协作仍留在各自宿主里。
    /// </summary>
    public abstract class SessionHostBase<TTurn> where TTurn : SessionTurn
    {
        public const string Idle = "idle";
        public const string Running = "running";
        public const string Done = "done";
        public const string Interrupted = "interrupted";

        private protected readonly Dictionary<string, HostSession<TTurn>> _sessions = new(StringComparer.OrdinalIgnoreCase);
        private protected readonly object _lock = new();

        /// <summary>会话有任何变化时触发（参数是会话 id）。可能在线程池线程上触发。</summary>
        public event Action<string> Changed;

        private protected void RaiseChanged(string id) => Changed?.Invoke(id);

        /// <summary>静默看门狗的节拍：只做内存判断，到点才碰会话（15 秒的粒度对分钟级阈值足够）。</summary>
        private readonly System.Threading.Timer _silenceTimer;

        protected SessionHostBase()
        {
            _silenceTimer = new System.Threading.Timer(_ => { SweepSilence(); SweepIdle(); }, null,
                TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(15));
        }

        /// <summary>
        /// 空闲释放（F-37d32f82）：会话非运行、无队列/等待中的后台/审批/压缩等动作，且闲置超过账本
        /// <c>limit.session_idle</c>（默认 30 分钟，0 = 关闭）时，先落盘再把轮次从内存清掉，只留计数。
        /// 之后 <see cref="EnsureHistory"/> 按对话文件重建；释放期间 <see cref="Persist"/> 由各宿主跳过，绝不写短表。
        /// </summary>
        private void SweepIdle()
        {
            List<HostSession<TTurn>> candidates = null;
            try
            {
                lock (_lock)
                {
                    DateTime now = DateTime.UtcNow;
                    foreach (var session in _sessions.Values)
                    {
                        if (session.HistoryReleased || session.Turns.Count == 0)
                        {
                            session.IdleSinceUtc = null;
                            continue;
                        }
                        if (session.State == Running || session.Pending.Count > 0 || session.Prompts.Count > 0
                            || session.Background.Count > 0 || session.AgentTasks.Count > 0 || session.Compacting
                            || session.Inbox.Count > 0 || session.InboxHanded.Count > 0)
                        {
                            session.IdleSinceUtc = null;
                            continue;
                        }
                        int minutes = FeatureCatalog.SessionIdleMinutesOf(session.Workspace);
                        if (minutes <= 0)
                        {
                            session.IdleSinceUtc = null;
                            continue;
                        }
                        session.IdleSinceUtc ??= now;
                        if ((now - session.IdleSinceUtc.Value).TotalMinutes < minutes) continue;
                        (candidates ??= []).Add(session);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("空闲释放检查失败：" + ex.Message);
                return;
            }

            if (candidates == null) return;
            foreach (var session in candidates)
            {
                try
                {
                    int released;
                    lock (_lock)
                    {
                        if (session.HistoryReleased || session.Turns.Count == 0) continue;
                        // 先落盘：写失败就让这次释放抛出去，下一拍再试（数据安全优先于内存）
                        Persist(session);
                        released = session.Turns.Count;
                        session.ReleasedTurns = released;
                        session.ReleasedTotalSteps = TotalStepsOf(session);
                        session.Turns.Clear();
                        session.HistoryReleased = true;
                        session.IdleSinceUtc = null;
                        session.Revision++;
                    }
                    AppLog.Info($"会话空闲释放：{session.Id}（{released} 轮，已落盘后清出内存）");
                    RaiseChanged(session.Id);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("会话空闲释放失败（" + session.Id + "）：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 释放过的会话要用 Turns 之前的唯一入口：按对话文件把轮次投影回来（各宿主实现 <see cref="HydrateTurns"/>）。
        /// 已重建或从未释放时是空操作；调用方一般已持有 <see cref="_lock"/>。
        /// </summary>
        private protected void EnsureHistory(HostSession<TTurn> session)
        {
            if (session == null || !session.HistoryReleased) return;
            lock (_lock)
            {
                if (!session.HistoryReleased) return;
                int had = session.ReleasedTurns;
                session.Turns.Clear();
                HydrateTurns(session);
                session.HistoryReleased = false;
                session.ReleasedTurns = 0;
                session.ReleasedTotalSteps = 0;
                session.IdleSinceUtc = null;
                session.Revision++;
                if (session.Turns.Count == 0 && had > 0)
                    AppLog.Warn($"会话 {session.Id} 释放后重建历史为空（释放前 {had} 轮）：对话文件读取失败或为空");
            }
        }

        /// <summary>按对话文件把轮次填进 <c>session.Turns</c>（由 EnsureHistory 调用，调用方持有 _lock）。</summary>
        private protected abstract void HydrateTurns(HostSession<TTurn> session);

        /// <summary>
        /// 立即跑一次空闲释放检查（测试与诊断用；生产由 15 秒节拍定时器调 <see cref="SweepIdle"/>）。
        /// </summary>
        internal void SweepIdleNow() => SweepIdle();

        /// <summary>给测试/诊断用：强制释放一个会话（先把轮次落盘，再清内存）。只在非运行且无队列动作时生效。</summary>
        internal bool ReleaseHistoryNow(string id)
        {
            lock (_lock)
            {
                if (string.IsNullOrWhiteSpace(id) || !_sessions.TryGetValue(id, out var session)) return false;
                if (session.HistoryReleased || session.Turns.Count == 0) return false;
                if (session.State == Running) return false;
                Persist(session);
                session.ReleasedTurns = session.Turns.Count;
                session.ReleasedTotalSteps = TotalStepsOf(session);
                session.Turns.Clear();
                session.HistoryReleased = true;
                session.IdleSinceUtc = null;
                session.Revision++;
            }
            RaiseChanged(id);
            return true;
        }

        /// <summary>全会话累计步数：各轮工具步数之和（回调轮不算；与壳侧详情页/表格视图同一口径）。</summary>
        private protected static int TotalStepsOf(HostSession<TTurn> session)
        {
            int steps = 0;
            foreach (var turn in session.Turns)
                if (!string.IsNullOrEmpty(turn.User) && !turn.SuppressUi) steps += turn.Steps;
            return steps;
        }

        /// <summary>快照/列表用的累计步数：释放过的会话用释放时记下的值（Turns 已清空）。</summary>
        private protected static int TotalStepsFor(HostSession<TTurn> session)
            => session.HistoryReleased ? session.ReleasedTotalSteps : TotalStepsOf(session);

        /// <summary>开轮时把账本里的静默阈值读进会话（与 CheckpointEvery 同一口径：每轮读一次文件）。</summary>
        private protected static void BeginRound(HostSession<TTurn> session)
        {
            AgentPolicy policy = FeatureCatalog.PolicyOf(session.Workspace);
            session.SleepAfterSeconds = Math.Max(0, policy.SilenceSleepSeconds);
            session.SilenceRecoverSeconds = Math.Max(0, policy.SilenceRecoverSeconds);
            session.MaxSilenceRecoveries = Math.Max(0, policy.MaxSilenceRecoveries);
            session.SilenceRecoveryEnabled = policy.SilenceRecovery;
            session.LastSignalAt = DateTime.UtcNow;
            session.LastNoticeAt = DateTime.UtcNow;
            session.LastNoticeText = "";
            session.ToolsInFlight = 0;
            // 安全回顾只统计「本轮」的动作：空跑一场就清零，回顾轮自己不再往外滚
            session.SecurityEvents.Clear();
        }

        /// <summary>记录一次真实输出（思维链/正文/工具开始或收尾）：睡眠标志与静默自愈从此刻重新计时。</summary>
        private protected static void Signal(HostSession<TTurn> session)
            => session.LastSignalAt = DateTime.UtcNow;

        /// <summary>记录一次状态通报（等待模型/重试/审批）：这些受控流程不该被静默自愈打断。</summary>
        private protected static void MarkNotice(HostSession<TTurn> session, string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            session.LastNoticeAt = DateTime.UtcNow;
            session.LastNoticeText = text;
        }

        /// <summary>
        /// 「从错误文案学到的真实上限」（只降不升）：轮次收尾把它落到会话上，界面占用占比与下一次压缩都跟着变。
        /// 会读一次落盘文件，所以只在锁外调用，结果再在锁内写进会话。
        /// </summary>
        private protected static int LearnedLimitFor(HostSession<TTurn> session)
        {
            try
            {
                // 上游实际压过/挂过的量是事实，不是猜测：即便显式选了更大窗口也要收紧生效窗口（下拉仍显示覆盖值）。
                // 错误文案解析出的 LearnedContextLimit 仍是猜测，只在自动档位生效。
                var settings = session.EffectiveSettings();
                int stalled = OpenLoop.Core.OpenCode.OpenCodeStallBudget.Limit(session.Model);
                string bare = settings?.BareModel(session.Model);
                if (!string.IsNullOrWhiteSpace(bare) && !string.Equals(bare, session.Model, StringComparison.OrdinalIgnoreCase))
                {
                    int bareStalled = OpenLoop.Core.OpenCode.OpenCodeStallBudget.Limit(bare);
                    if (bareStalled > 0) stalled = stalled > 0 ? Math.Min(stalled, bareStalled) : bareStalled;
                }
                if (OpenLoop.Service.Models.ModelCatalog.OverriddenLimit(session.Model, settings) > 0) return stalled;
                int learned = OpenLoop.Core.Agent.LearnedContextLimit.Limit(session.Model);
                // 两条取小（与 ModelCatalog.ContextLimit 同口径）
                return stalled > 0 && (learned <= 0 || stalled < learned) ? stalled : learned;
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取学到的上下文上限失败：" + ex.Message);
                return 0;
            }
        }

        /// <summary>
        /// 计时型自愈：运行中的会话长时间既没有真实输出、也没有状态通报时，断开当前请求并把「继续」排进队列，
        /// 由收尾路径开下一轮（与免费额度自愈同一个落点）。没有错误号参与，只看时间。
        /// </summary>
        private void SweepSilence()
        {
            List<string> changed = null;
            try
            {
                lock (_lock)
                {
                    DateTime now = DateTime.UtcNow;
                    foreach (var session in _sessions.Values)
                    {
                        if (session.State != Running || session.Paused || session.Interrupt
                            || session.Compacting || session.Prompts.Count > 0) continue;
                        if (!session.SilenceRecoveryEnabled
                            || session.SilenceRecoveries >= session.MaxSilenceRecoveries
                            || session.SilenceRecoverSeconds <= 0) continue;
                        // 工具还在跑（长构建/长命令）不算静默：它的输出本来就要等结束才回来
                        if (session.ToolsInFlight > 0) continue;
                        // 本地限流等待与 reasoner 自己的退避重试都是受控等待，别把它们打断
                        if (OpenLoop.Core.Reasoning.CallRate.IsWaiting(session.Model)) continue;
                        if ((now - session.LastSignalAt).TotalSeconds < session.SilenceRecoverSeconds) continue;
                        if ((now - session.LastNoticeAt).TotalSeconds < session.SilenceRecoverSeconds) continue;

                        session.SilenceRecoveries++;
                        session.Pending.Add(new PendingSend
                        {
                            Text = $"（宿主）已经 {Math.Max(1, (int)Math.Round((now - session.LastSignalAt).TotalMinutes))} 分钟没有收到任何输出，已断开这次连接并继续。",
                            Tag = "task",
                            NoticeKind = "host"
                        });
                        // 用软停止语义收尾：本轮正文不被补「已停止」，队列里的「继续」紧接着开下一轮
                        session.Interrupt = true;
                        session.LastSignalAt = now;
                        session.Cancel?.Cancel();
                        session.Revision++;
                        (changed ??= []).Add(session.Id);
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("静默自愈检查失败：" + ex.Message);
            }

            if (changed == null) return;
            foreach (string id in changed) RaiseChanged(id);
        }

        /// <summary>空闲时开一轮（调用方持有 <see cref="_lock"/>）。</summary>
        private protected abstract void Start(HostSession<TTurn> session, string tag, string text,
            string imageModel, IReadOnlyList<string> attachments, string context, string noticeKind,
            bool suppressUi = false);

        /// <summary>把会话落盘（chats/ 或 loops.json）。</summary>
        private protected abstract void Persist(HostSession<TTurn> session);

        /// <summary>空闲时立即开跑；运行中则排队，等当前轮结束按顺序执行。immediate=运行中插到队首并软打断本轮。</summary>
        /// <param name="noticeKind">非空 = 宿主生成的提示（不是用户敲的）：界面折成一行、淡黄底。</param>
        public bool Send(string id, string tag, string text, bool immediate = false,
            string imageModel = null, IReadOnlyList<string> attachments = null, string context = null,
            string noticeKind = null)
        {
            if (string.IsNullOrWhiteSpace(text) && (attachments == null || attachments.Count == 0)) return false;
            // 宿主消息与用户消息完全分开：宿主消息不带附件（调用方误传也丢掉，丢完没正文就不发）
            if (!string.IsNullOrWhiteSpace(noticeKind))
            {
                attachments = null;
                if (string.IsNullOrWhiteSpace(text)) return false;
            }

            string described = Attachments.Describe(attachments);
            if (described.Length > 0)
                text = string.IsNullOrWhiteSpace(text) ? described : text.TrimEnd() + "\n\n" + described;

            HostSession<TTurn> session;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out session)) return false;
                EnsureHistory(session);
                session.UserEpoch++;
                // 用户又说话了：上一轮「停止」留下的暂停到此为止，轮后队列照常续发；
                // 静默自愈的连续次数也从这里重新计数（自动续跑带 noticeKind，不清零）
                session.Paused = false;
                if (string.IsNullOrWhiteSpace(noticeKind)) session.SilenceRecoveries = 0;
                if (!string.IsNullOrWhiteSpace(imageModel)) session.ImageModel = imageModel;
                if (session.State == Running)
                {
                    if (immediate)
                    {
                        // 「立即」也要保持输入顺序：队列里已有排队项时，新消息插到最后一个排队项之后，
                        // 而不是无条件插队首——连续输入多条时后敲的会反超先敲的。
                        // 打断由 Immediate 标记驱动（ShouldStopRun 用 Exists 判断），与位置无关，照常触发。
                        int insertAt = session.Pending.Count;
                        for (int i = session.Pending.Count - 1; i >= 0; i--)
                            if (!session.Pending[i].Held) { insertAt = i + 1; break; }
                        session.Pending.Insert(insertAt, new PendingSend
                        {
                            Text = text, Tag = tag ?? "task", Immediate = true,
                            ImageModel = imageModel, Attachments = attachments, Context = context,
                            NoticeKind = noticeKind
                        });
                    }
                    else session.Pending.Add(new PendingSend
                    {
                        Text = text, Tag = tag ?? "task",
                        ImageModel = imageModel, Attachments = attachments, Context = context,
                        NoticeKind = noticeKind
                    });
                    session.Revision++;
                }
                else
                {
                    Start(session, tag ?? "task", text, imageModel, attachments, context, noticeKind);
                }
            }

            RaiseChanged(id);
            return true;
        }

        /// <summary>停止当前轮，并暂停自动续跑（队列保留）。StopSource 不在此预写（收尾时推断）。</summary>
        public bool Stop(string id)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                session.Paused = true;
                session.Cancel?.Cancel();
                session.UserEpoch++;
                session.Revision++;
            }

            RaiseChanged(id);
            return true;
        }

        /// <summary>用户点「跳过限流」：本地限流对当前模型暂停一段时间（代价是可能触发上游 429）。</summary>
        public bool SkipThrottle(string id, int minutes)
        {
            if (minutes <= 0) return false;
            string model;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                model = session.Model;
            }
            OpenLoop.Core.Reasoning.CallRate.Skip(model, TimeSpan.FromMinutes(minutes));
            RaiseChanged(id);
            return true;
        }

        /// <summary>丢掉第 keepTurns 轮之后的历史（界面「撤回对话」）。服务端不删文件，下一次发送会把撤回的轮次带回来。</summary>
        public bool Truncate(string id, int keepTurns)
        {
            HostSession<TTurn> session;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out session)) return false;
                if (session.State == Running) return false;
                EnsureHistory(session);
                int keep = Math.Clamp(keepTurns, 0, session.Turns.Count);
                if (keep == session.Turns.Count) return true;
                session.Turns.RemoveRange(keep, session.Turns.Count - keep);
                session.UserEpoch++;
                session.Revision++;
            }

            RaiseChanged(id);
            Persist(session);
            return true;
        }

        /// <summary>
        /// 撤回：丢掉第 keepTurns 轮之后的历史，并把工作区还原到被撤回那轮开始前的快照（界面「撤回对话」）。
        /// 还原在锁外跑 git；还原失败不影响历史删除（与 WinForms 的 OnChatUndo 同一口径）。
        /// </summary>
        public bool Undo(string id, int keepTurns, out bool restored, out string backupRef)
        {
            restored = false;
            backupRef = null;
            HostSession<TTurn> session;
            string checkpoint;
            int keep;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out session)) return false;
                if (session.State == Running) return false;
                EnsureHistory(session);
                keep = Math.Clamp(keepTurns, 0, session.Turns.Count);
                if (keep == session.Turns.Count) return true;
                checkpoint = session.Turns[keep].Checkpoint;
            }

            if (!string.IsNullOrWhiteSpace(checkpoint))
                restored = Snapshots.Restore(session.Workspace, checkpoint, out backupRef);

            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out session)) return false;
                if (keep >= session.Turns.Count) return true;   // 还原期间已被别的入口删过
                session.Turns.RemoveRange(keep, session.Turns.Count - keep);
                session.UserEpoch++;
                session.Revision++;
            }

            RaiseChanged(id);
            Persist(session);
            return true;
        }

        public bool RemovePending(string id, int index)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                if (index < 0 || index >= session.Pending.Count) return false;
                session.Pending.RemoveAt(index);
                session.UserEpoch++;
                session.Revision++;
            }

            RaiseChanged(id);
            return true;
        }

        /// <summary>切换排队项的「立即/等本轮」：立即项挪到队首并打断当前轮，改回等本轮时收回打断。</summary>
        public bool TogglePending(string id, int index)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                if (index < 0 || index >= session.Pending.Count) return false;
                var item = session.Pending[index];
                item.Immediate = !item.Immediate;
                if (item.Immediate)
                {
                    session.Pending.RemoveAt(index);
                    session.Pending.Insert(0, item);
                }
                session.UserEpoch++;
                session.Revision++;
            }

            RaiseChanged(id);
            return true;
        }

        /// <summary>改写排队项正文（队列栏「编辑」保存）：空文本视为撤回该项。</summary>
        /// <param name="expected">点「编辑」时那一行的正文：对不上说明队列已变化（条目被发出/前移），不改动返回 false。</param>
        public bool EditPending(string id, int index, string text, string expected = null)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                if (!TryLocatePending(session, ref index, expected)) return false;
                if (string.IsNullOrWhiteSpace(text)) session.Pending.RemoveAt(index);
                else
                {
                    session.Pending[index] = new PendingSend
                    {
                        Text = text.Trim(), Tag = session.Pending[index].Tag, Immediate = session.Pending[index].Immediate,
                        ImageModel = session.Pending[index].ImageModel, Attachments = session.Pending[index].Attachments,
                        Context = session.Pending[index].Context, NoticeKind = session.Pending[index].NoticeKind,
                        Auto = session.Pending[index].Auto, SuppressUi = session.Pending[index].SuppressUi
                    };
                    // 改完这条就算解冻：会话已空闲（轮次结束时冻结项被跳过）就没人再取它，保存后必须续上
                    ResumeQueueIfIdle(session);
                }
                session.UserEpoch++;
                session.Revision++;
            }

            RaiseChanged(id);
            return true;
        }

        /// <summary>
        /// 编辑冻结：用户在队列栏点了「编辑」，先把这一条从自动取走（轮后/步后）的范围里摘出来，
        /// 界面确认冻结成功后才打开输入框——否则点编辑的瞬间它可能正好被发出（2026-12-10 用户反馈）。
        /// </summary>
        /// <param name="expected">点「编辑」时那一行的正文：对不上说明队列已变化，不冻结返回 false。</param>
        public bool HoldPending(string id, int index, bool hold, string expected = null)
        {
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                if (!TryLocatePending(session, ref index, expected)) return false;
                session.Pending[index].Held = hold;
                if (!hold) ResumeQueueIfIdle(session);
                session.UserEpoch++;
                session.Revision++;
            }

            RaiseChanged(id);
            return true;
        }

        /// <summary>
        /// 定位排队项：expected 对不上就说明前面的条目增删让下标移了位，按正文找回；
        /// 找不到 = 已经被发出/撤回，调用方不动队列。
        /// </summary>
        private static bool TryLocatePending(HostSession<TTurn> session, ref int index, string expected)
        {
            if (expected == null) return index >= 0 && index < session.Pending.Count;
            if (index >= 0 && index < session.Pending.Count
                && string.Equals(session.Pending[index].Text, expected, StringComparison.Ordinal)) return true;
            index = session.Pending.FindIndex(p => string.Equals(p.Text, expected, StringComparison.Ordinal));
            return index >= 0;
        }

        /// <summary>
        /// 解冻/改完一条排队项后把队列续上：轮次结束时冻结项被取批跳过（见各宿主的 TakeBatch），
        /// 会话已正常结束就没人再取它——用户保存编辑后这条消息会一直卡在队列里。
        /// 失败轮按规则不续发队列，所以只在正常结束的轮次里补发。
        /// </summary>
        private protected virtual void ResumeQueueIfIdle(HostSession<TTurn> session)
        {
        }

        /// <summary>回答一个等待中的审批/确认：0 = 拒绝，1 = 允许一次，2 = 同类后续都允许。</summary>
        public bool ResolvePrompt(string id, string promptId, int decision)
        {
            HostPrompt prompt;
            lock (_lock)
            {
                if (!_sessions.TryGetValue(id ?? "", out var session)) return false;
                prompt = session.Prompts.FirstOrDefault(p => p.Id == promptId);
            }

            if (prompt == null) return false;
            prompt.Decision.TrySetResult(decision);
            return true;
        }

        /// <summary>当前轮该在下一个 step 前收尾吗：显式软停止，或队列里还有「立即」项。</summary>
        private protected bool ShouldStopRun(HostSession<TTurn> session)
        {
            // 只有「立即」项才算插队：同伴播报这类顺带告知排在队尾、不标 Immediate（F-e5cec5a7）；
            // 正在编辑的那条被冻结，不能触发本轮收尾（否则白打断一轮却什么也不发）
            lock (_lock) return session.Interrupt || session.Pending.Exists(p => p.Immediate && !p.Held);
        }

        /// <summary>
        /// 统计一次安全相关动作：由工具开始回调（onToolStart）与原生工具回调各调一次，
        /// 类别判定在 <see cref="SecurityReview.Classify"/>（工作区外访问 / 写与配置改动 / shell / 对外网络访问）。
        /// 判不出来就不记：宁缺不误报。
        /// </summary>
        private protected void TrackSecurity(HostSession<TTurn> session, string tool, object args)
        {
            if (session == null || string.IsNullOrWhiteSpace(tool)) return;
            try
            {
                var events = args is IReadOnlyDictionary<string, object> map
                    ? SecurityReview.Classify(session.Workspace, tool, map, SelfDataRoots)
                    : SecurityReview.Classify(session.Workspace, tool, ArgsSummary(args), SelfDataRoots);
                if (events.Count == 0) return;
                lock (_lock) session.SecurityEvents.AddRange(events);
            }
            catch (Exception ex)
            {
                AppLog.Warn("安全动作统计失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 本角色自产诊断数据的根（会话落盘、日志）：读它们不算「工作区外访问」——按用户反馈查现场要看这些，
        /// 而且本角色的读边界本来就含配置目录。默认空：Worker 读别的项目的会话仍算越界（F-c6ec15f3）。
        /// </summary>
        private protected virtual IReadOnlyCollection<string> SelfDataRoots => Array.Empty<string>();

        /// <summary>
        /// 参数摘要：结构化参数拼成「名=值」，拿不到结构就用原文。
        /// （AgentLoop.SummarizeArgs 是 Core 的 internal，Service 这边只能自己拼一份粗摘要。）
        /// </summary>
        private protected static string ArgsSummary(object args) => args switch
        {
            null => "",
            string text => text,
            IDictionary<string, object> map => string.Join(", ", map.Select(kv => kv.Key + "=" + kv.Value)),
            _ => args.ToString()
        };

        /// <summary>本轮是不是安全回顾/安全影响评估轮：这两种轮次只做复核，自己的写工具不再触发下一轮回顾。</summary>
        internal static bool IsSecurityReviewRound(string text)
            => (text ?? "").TrimStart().StartsWith("（系统提示·安全回顾评估）", StringComparison.Ordinal)
               || (text ?? "").TrimStart().StartsWith("（系统提示·安全影响评估）", StringComparison.Ordinal);

        /// <summary>
        /// 收尾要不要再发一轮安全回顾：本轮统计到安全动作、本轮不是回顾轮、也没有已排队等着跑的回顾轮、
        /// 且开关打开（全局设置或工作区覆盖）。抽成纯函数便于单测（防无限循环的最后一道判据）。
        /// </summary>
        internal static bool ShouldReview(IReadOnlyList<SecurityEvent> events, bool reviewRound, bool pending,
            bool enabled = true)
            => enabled && !reviewRound && !pending && SecurityReview.NeedsReview(events);

        /// <summary>把本轮统计到的事件摘下来（收尾时调用）：回顾只针对这一轮，摘完清零。</summary>
        private protected List<SecurityEvent> TakeSecurityEvents(HostSession<TTurn> session)
        {
            lock (_lock)
            {
                var batch = session.SecurityEvents.ToList();
                session.SecurityEvents.Clear();
                return batch;
            }
        }

        /// <summary>
        /// 本轮新增、还没处置的安全审查项（模型在回顾轮里用 RecordFinding(security=…) 落的）。
        /// 读盘在锁外做，已知 id 的登记在锁内做；存量登记见 <see cref="EnsureSecuritySeeded"/>。
        /// </summary>
        private protected IReadOnlyList<FindingRecord> TakeSecurityFindings(HostSession<TTurn> session)
        {
            if (session == null || !session.SecuritySeeded) return [];
            IReadOnlyList<FindingEntry> entries;
            try
            {
                entries = FindingTriage.Entries(session.Workspace ?? "");
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取安全审查项失败：" + ex.Message);
                return [];
            }

            List<FindingRecord> fresh;
            lock (_lock)
            {
                var known = session.SecurityKnown;
                fresh = entries.Where(e => FindingTriage.IsSecurityEntry(e) && e.Status == FindingTriage.Open)
                               .Where(e => !known.Contains(e.Finding.Id ?? ""))
                               .Select(e => e.Finding).ToList();
                foreach (var entry in entries)
                    if (!string.IsNullOrWhiteSpace(entry.Finding.Id)) known.Add(entry.Finding.Id);
            }
            return fresh;
        }

        /// <summary>
        /// 会话第一次做安全统计前先登记账本里已有的条目（老问题不该让用户再拍一次板）。
        /// 必须在发回顾轮之前调用，否则回顾轮当场落账的那些会被当成存量吞掉。
        /// </summary>
        private protected void EnsureSecuritySeeded(HostSession<TTurn> session)
        {
            if (session == null || session.SecuritySeeded) return;
            IReadOnlyList<FindingEntry> entries;
            try
            {
                entries = FindingTriage.Entries(session.Workspace ?? "");
            }
            catch (Exception ex)
            {
                AppLog.Warn("读取安全审查项失败：" + ex.Message);
                entries = [];
            }

            lock (_lock)
            {
                foreach (var entry in entries)
                    if (!string.IsNullOrWhiteSpace(entry.Finding.Id)) session.SecurityKnown.Add(entry.Finding.Id);
                session.SecuritySeeded = true;
            }
        }

        /// <summary>
        /// 收尾后自动起标题并写回（Worker 写 chats 索引、Loop 写 loops.json）：已有真标题与用户手动改过的
        /// 不动，占位标题与空标题可以覆盖；失败按会话预算（<see cref="Worker.SessionTitles.MaxAttempts"/>）
        /// 记一次，用尽后落首条需求兜底。角色差异只有两处，经回调注入：<paramref name="hasTitle"/> 看当前
        /// 有没有真标题（Worker 读索引、Loop 读 loops.json），<paramref name="apply"/> 负责把标题写回各自
        /// 的索引并通知留言板；会话本身的 Title/Revision 在这里更新。
        /// </summary>
        /// <param name="settings">调用方给的生效设置（Worker 叠工作区覆盖层，Loop 用注入的那份）。</param>
        /// <param name="useModel">false = 本轮不值得打标题模型（额度类错误）：只落兜底标题，下个成功轮再正常生成。</param>
        private protected void AutoTitle(HostSession<TTurn> session, AppSettings settings, bool useModel,
            Func<bool> hasTitle, Action<string> apply, bool force = false)
        {
            if (session == null) return;
            string model;
            List<(string User, string Assistant)> turns;
            int attempts;
            lock (_lock)
            {
                // 空闲释放过的会话：标题总结要读对话内容，先按对话文件重建历史（否则 turns 为空直接 return）
                EnsureHistory(session);
                // 收尾就试（不限于首轮）：失败一次（429、额度耗尽）之后还有机会补上，
                // 但预算按会话计（SessionTitles.MaxAttempts），不会每轮都打一次模型。
                // 宿主提示轮（/complain 的用户反馈、账本派单）也是这段对话的内容：
                // 这类会话常常只有一轮提示，按「只取普通轮」筛就永远没有可总结的输入。
                turns = Worker.SessionTitles.Dialog(session.Turns.Select(t => (t.User, t.Assistant ?? "", t.Notice)));
                attempts = session.TitleAttempts;
                if (turns.Count == 0 || (useModel && !force && attempts >= Worker.SessionTitles.MaxAttempts)) return;
                model = session.Model;
                // 一次收尾只记一次：记满会让一波 429 窗口烧掉整个会话的预算，之后每轮都直接放弃
                if (useModel && !force) session.TitleAttempts = attempts + 1;
            }

            Action<string> write = title =>
            {
                lock (_lock)
                {
                    session.Title = title;
                    session.Revision++;
                }
                apply(title);
            };

            if (!useModel)
            {
                // 额度类错误时不打模型，但标题不能一直空着：只落兜底标题，成功轮再正常生成
                string fallback = Worker.SessionTitles.Fallback(turns);
                if (fallback.Length == 0 || hasTitle()) return;
                write(fallback);
                return;
            }

            bool started = Worker.SessionTitles.TryAuto(settings, session.Workspace, model, turns, hasTitle, write,
                force ? 1 : Worker.SessionTitles.MaxAttempts - attempts, force);
            // 已有标题时不算一次尝试：把预算还回去
            if (!started) lock (_lock) session.TitleAttempts = attempts;
        }

        /// <summary>
        /// 一轮收尾时的安全回顾评估（必须在锁外调用）：把本轮统计到的动作摘下来，需要就发一轮回顾；
        /// 回顾轮本身不再触发回顾（防无限循环）；回顾轮里落的高等级安全审查项当场问用户要不要处理。
        /// </summary>
        private protected void FinishSecurity(HostSession<TTurn> session, IReadOnlyList<SecurityEvent> securityEvents,
            string roundText, string outcome, CancellationToken ct)
        {
            if (session == null) return;
            var events = securityEvents ?? [];

            // 要统计安全问题的会话先登记存量：待在发回顾轮之前做，回顾轮当场落账的才算「新增」
            if (events.Count > 0) EnsureSecuritySeeded(session);
            bool paused;
            bool reviewRound;
            bool queued;
            lock (_lock)
            {
                // 判据以本轮文本为准（回顾轮的正文由 Core 常量给出）；标记兜住「刚发出去、还没跑」的一段
                reviewRound = IsSecurityReviewRound(roundText) || session.SecurityReviewPending;
                queued = session.Pending.Exists(p =>
                    string.Equals(p.NoticeKind, SecurityReview.NoticeKind, StringComparison.Ordinal));
                session.SecurityReviewPending = false;
                paused = session.Paused;
            }

            bool reviewed = false;
            if (outcome != "error" && !paused
                && ShouldReview(events, reviewRound, queued, session.EffectiveSettings().SecurityReview))
            {
                // 先置标记再发：即便 Send 当场开会话，紧接着那一轮的收尾也认得出自己是回顾轮
                lock (_lock) session.SecurityReviewPending = true;
                if (!Send(session.Id, SecurityReview.PromptCategory, SecurityReview.ReviewPrompt(events),
                        noticeKind: SecurityReview.NoticeKind))
                    lock (_lock) session.SecurityReviewPending = false;
                else reviewed = true;
            }

            // 本轮动过手，或在回顾轮里（模型刚落了账）：看看账本有没有新的安全审查项
            if (events.Count == 0 && !reviewRound) return;
            var fresh = TakeSecurityFindings(session);

            // 回顾轮的结论只留正文那一份（提示词要求「正文只写一句结论」），不再另挂折叠行。
            if (reviewRound) AddSecurityConclusion(session, fresh);
            if (fresh.Count == 0) return;

            var high = fresh.Where(f => string.Equals(f.Security, FindingTriage.SecurityHigh,
                StringComparison.OrdinalIgnoreCase)).ToList();
            // 高等级：当场问用户要不要处理；刚发出的回顾轮不再插问（等它跑完那一轮再问）
            bool asked = high.Count > 0 && !paused && !reviewed;
            bool handled = false;
            if (asked)
            {
                string question = "安全回顾发现 " + high.Count + " 条高等级安全问题："
                    + string.Join("；", high.Select(f => f.Id + " " + f.Summary))
                    + "。现在处理吗？（处理＝先给影响评估与方案，本轮不改文件）";
                if (AskSecurity(session, question, ct) >= 1)
                {
                    lock (_lock) session.SecurityReviewPending = true;
                    handled = Send(session.Id, SecurityReview.PromptCategory, SecurityReview.ImpactPrompt(high),
                        noticeKind: SecurityReview.NoticeKind);
                    if (!handled) lock (_lock) session.SecurityReviewPending = false;
                }
            }

            // 中低等级，以及用户选了「暂不处理」的高等级：只发通知，到账本「安全审查」栏适时处置
            PublishSecurityNotice(session, handled ? fresh.Where(f => !high.Contains(f)).ToList() : fresh);
        }

        /// <summary>
        /// 回顾轮的结论只留正文这一份：提示词要求模型正文写一句结论（「未发现可疑问题」/「N 条：首条摘要」），
        /// 宿主不再往 Notes 里另挂一条折叠行（同一句话出现两次）。模型一个字没写时由宿主补这句，别让轮次空着。
        /// 宿主那份统计清单（用户行）仍在界面隐藏：它只是给模型的输入。
        /// </summary>
        private protected void AddSecurityConclusion(HostSession<TTurn> session, IReadOnlyList<FindingRecord> findings)
        {
            lock (_lock)
            {
                var turn = session.Turns.LastOrDefault();
                if (turn == null) return;
                turn.SuppressUi = true;
                if (string.IsNullOrWhiteSpace(turn.Assistant))
                    turn.Assistant = SecurityReview.ConclusionLabel + SecurityReview.Conclusion(findings);
                session.Revision++;
            }
        }

        /// <summary>安全回顾要问用户的问题（与审批框同一套界面）；实现侧直接转各自的 <c>Ask</c>。</summary>
        private protected abstract int AskSecurity(HostSession<TTurn> session, string text, CancellationToken ct);

        /// <summary>落一条宿主安全通知（中低等级，或高等级但用户选了暂不处理）：界面按 Seq 判断有没有新的要弹。</summary>
        private protected void PublishSecurityNotice(HostSession<TTurn> session, IReadOnlyList<FindingRecord> findings)
        {
            string text = SecurityReview.NoticeText(findings);
            if (string.IsNullOrWhiteSpace(text)) return;
            lock (_lock)
            {
                session.SecurityNoticeSeq++;
                session.SecurityNotice = text;
                session.Revision++;
            }
        }

        /// <summary>会话关闭时留给留言板的最后一句：优先最后一条回答，未完成的任务说清楚。</summary>
        private protected static string LastWords(HostSession<TTurn> session)
        {
            var last = session.Turns.LastOrDefault();
            if (last?.Streaming == true) return "（会话被关闭，任务未完成）";
            return string.IsNullOrWhiteSpace(last?.Assistant) ? "（会话结束）" : last.Assistant;
        }

        private protected static bool IsNotice(PendingSend item)
            => item.Auto || !string.IsNullOrWhiteSpace(item.NoticeKind);
    }
}
