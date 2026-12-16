using OpenLoop.Service.Storage;

namespace OpenLoop.Service.Eval
{
    /// <summary>
    /// 评测快照清理（docs/DESIGN-HARNESS-EVOLUTION.md §6.2 / §11 EvalCleanup）：
    /// 过期 eval ref（时间窗 + 未被 case 引用）与历史 <c>refs/openloop/&lt;stamp&gt;</c>（保留被 Checkpoint 引用的 + 最近 200）。
    /// </summary>
    public static class EvalCleanup
    {
        private static readonly object ThrottleGate = new();
        private static readonly Dictionary<string, DateTime> LastRunUtc = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>默认每 6 小时最多真正扫一次（清理要扫全部会话对话文件，不能每轮都跑）。</summary>
        public static TimeSpan Throttle { get; set; } = TimeSpan.FromHours(6);

        /// <summary>节流调用入口：同一工作区在 <see cref="Throttle"/> 内只跑一次；后台跑，不阻塞调用方。</summary>
        public static bool RunThrottled(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return false;
            string key = Path.GetFullPath(workspace);
            var now = DateTime.UtcNow;
            lock (ThrottleGate)
            {
                if (LastRunUtc.TryGetValue(key, out var last) && now - last < Throttle) return false;
                LastRunUtc[key] = now;
            }
            _ = Task.Run(() => { try { Run(workspace); } catch { } });
            return true;
        }

        public sealed class Result
        {
            public List<string> RemovedEvalRefs { get; set; } = [];
            public List<string> RemovedHistoryRefs { get; set; } = [];
        }

        /// <summary>跑一次清理（只删 ref，不动对象；对象交 git gc）。</summary>
        public static Result Run(string workspace)
        {
            var result = new Result();
            if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace)) return result;

            try
            {
                int days = OpenLoop.Core.Store.FeatureCatalog.EvalSnapshotDaysOf(workspace);
                result.RemovedEvalRefs = OpenLoop.Core.Eval.EvalStore.CleanupEvalRefs(workspace, days);
            }
            catch
            {
            }

            try
            {
                // 历史 ref 不超过 keep 时一个都不会删（被引用的也保留，其余全在 keep 名额内）：
                // 这时不必扫全部会话对话文件找 Checkpoint，省掉一次全量读盘。
                bool needReferenced = OpenLoop.Core.Eval.EvalStore.ListHistoryRefs(workspace).Count
                    > OpenLoop.Core.Eval.EvalStore.DefaultKeepHistory;
                var referenced = needReferenced ? ReferencedTrees() : [];
                result.RemovedHistoryRefs = OpenLoop.Core.Eval.EvalStore.CleanupHistoryRefs(workspace, referenced,
                    OpenLoop.Core.Eval.EvalStore.DefaultKeepHistory);
            }
            catch
            {
            }

            return result;
        }

        /// <summary>扫所有会话轮次（ChatHistory 索引）里被 <c>Checkpoint</c> 引用的 tree。</summary>
        private static IEnumerable<string> ReferencedTrees()
        {
            var trees = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in ChatHistory.Index())
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Workspace)) continue;
                var entries = ChatHistory.Read(item.Workspace, item.Id);
                foreach (var entry in entries)
                    if (!string.IsNullOrWhiteSpace(entry?.Checkpoint)) trees.Add(entry.Checkpoint);
            }
            // 内存中活动会话的 turn.Checkpoint：中途快照落盘前它们还没进对话文件，漏了会被当无主 ref 删掉（F-5540e2be）
            foreach (var pair in MemoryCheckpointProviders)
            {
                try
                {
                    foreach (string sha in pair.Value() ?? [])
                        if (!string.IsNullOrWhiteSpace(sha)) trees.Add(sha);
                }
                catch
                {
                }
            }
            return trees;
        }

        /// <summary>内存里活动会话的 Checkpoint 提供者（Worker / Loop 宿主注册；弱键按宿主实例持有，宿主回收即失效）。</summary>
        public static void RegisterMemoryCheckpoints(object owner, Func<IEnumerable<string>> provider)
        {
            if (owner != null && provider != null) MemoryCheckpointProviders.AddOrUpdate(owner, provider);
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Func<IEnumerable<string>>> MemoryCheckpointProviders = new();
    }
}
