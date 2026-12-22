using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using OpenLoop.Core.Store;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;

namespace OpenLoop.Service.Sessions
{
    /// <summary>
    /// Worker / Loop 两个会话宿主共用的协作监测控制面：监测登记表、重启后的探活接管、轮询间隔与懒建会话。
    /// 角色差异只在「建会话」与「监测循环本体」两处由宿主注入（<see cref="CreateForCollab"/> / <see cref="CollabLoopAsync"/>）。
    /// </summary>
    public abstract class CollabHostBase<TTurn> : SessionHostBase<TTurn> where TTurn : SessionTurn
    {
        /// <summary>发起方 id → 监测循环的取消源（同一发起方只留一个循环）。</summary>
        private protected readonly Dictionary<string, CancellationTokenSource> _collabLoops = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>发起方 id → 正在盯的协作关系：快照据此报告「还有几个协作会话在跑」。</summary>
        private protected readonly Dictionary<string, CollabWatch> _collabWatches = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>监测循环本体：按宿主自己的快照类型拼汇报。</summary>
        private protected abstract Task CollabLoopAsync(CollabWatch watch, CancellationTokenSource cts);

        /// <summary>按 id 把落盘的会话建回内存（只为了看状态：不打模型起标题、不登记监测）。</summary>
        private protected abstract void CreateForCollab(string workspace, string id);

        /// <summary>发起方会话重建（重启后的探活接管）时接着盯上次登记的协作。</summary>
        private protected void ResumeCollab(string initiatorId, string workspace)
        {
            if (string.IsNullOrWhiteSpace(initiatorId)) return;
            var watch = CollabSidecar.Load(workspace, initiatorId);
            if (watch == null || watch.Sessions.Count == 0) return;
            StartCollabLoop(watch);
        }

        private protected int PollSeconds(string initiatorId)
        {
            HostSession<TTurn> session;
            lock (_lock) _sessions.TryGetValue(initiatorId ?? "", out session);
            int seconds = session?.Settings?.Invoke()?.CollabPollSeconds ?? 30;
            return Math.Clamp(seconds, 5, 3600);
        }

        /// <summary>
        /// 取会话：在内存里就直接用；宿主重启后会话是懒建的（内存空），按衍生关系里的工作区
        /// 从对话历史建回来，监测才看得见「还在跑」而不是首轮就把不在内存的会话判成「会话已不存在」并收工。
        /// 建不回来（没有落盘历史）才返回 null。
        /// </summary>
        private protected HostSession<TTurn> EnsureSession(string id)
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
                CreateForCollab(workspace, id);
                lock (_lock) return _sessions.TryGetValue(id ?? "", out var created) ? created : null;
            }
            catch (Exception ex)
            {
                AppLog.Warn("协作监测重建会话失败：" + id + "：" + ex.Message);
                return null;
            }
        }

        /// <summary>发起方还在等几个协作会话的回调：监测清单里仍在跑的数量。</summary>
        private protected int CollabWaitingOf(string initiatorId)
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
        private protected List<OpenLoop.Core.Tools.Builtin.BackgroundTaskView> CollabBackgroundOf(string initiatorId)
        {
            if (string.IsNullOrWhiteSpace(initiatorId)) return [];
            lock (_lock)
                return _collabWatches.TryGetValue(initiatorId, out var watch)
                    ? [watch.BackgroundView()]
                    : [];
        }

        private protected void StartCollabLoop(CollabWatch watch)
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
    }
}
