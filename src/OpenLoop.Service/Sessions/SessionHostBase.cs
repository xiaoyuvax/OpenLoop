using System;
using System.Collections.Generic;
using System.Linq;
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
                session.UserEpoch++;
                // 用户又说话了：上一轮「停止」留下的暂停到此为止，轮后队列照常续发
                session.Paused = false;
                if (!string.IsNullOrWhiteSpace(imageModel)) session.ImageModel = imageModel;
                if (session.State == Running)
                {
                    if (immediate)
                    {
                        session.Pending.Insert(0, new PendingSend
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
            // 只有「立即」项才算插队：同伴播报这类顺带告知排在队尾、不标 Immediate（F-e5cec5a7）
            lock (_lock) return session.Interrupt || session.Pending.Exists(p => p.Immediate);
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
