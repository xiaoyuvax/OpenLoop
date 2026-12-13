using System.Globalization;
using System.Text.Json;
using OpenLoop.Service.Runtime;

namespace OpenLoop.App
{
    /// <summary>
    /// 一条 Loop 会话。Id 是对话文件的 kind：旧索引没有 Id，当时每个工作区只存一份（kind="loop"）。
    /// </summary>
    internal sealed record LoopRef(string Workspace, DateTimeOffset UpdatedAt, string Id = null, string Title = null,
        int Steps = 0, DateTimeOffset StartedAt = default)
    {
        /// <summary>标题只是建会话时的占位（「反馈 15:19」）：自动总结可以覆盖，不算已有标题。</summary>
        public bool Seed { get; init; }

        public const string LegacyId = "loop";

        [System.Text.Json.Serialization.JsonIgnore]
        public string SessionId => string.IsNullOrWhiteSpace(Id) ? LegacyId : Id;
    }

    /// <summary>
    /// Loop 会话小账本：对话正文仍按「工作区|会话 id」存，这里只记有哪些 Loop 会话，
    /// 供项目列表底部的 [Loop] 页列出全部。同一个工作区可以有多条（新建会话 = 新 id = 新对话）。
    /// </summary>
    internal static class LoopIndex
    {
        private static string FilePath => Path.Combine(AppPaths.DataRoot, "loops.json");

        public static void Touch(string workspace, string sessionId, int? steps = null)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return;
            string id = string.IsNullOrWhiteSpace(sessionId) ? LoopRef.LegacyId : sessionId;
            try
            {
                var items = List();
                var existing = items.FirstOrDefault(i => Same(i, workspace, id));
                items = items.Where(i => !Same(i, workspace, id)).ToList();
                // 开始时间只在首次登账时取一次：Touch 每轮都会走到，不能每轮刷新，否则「开始」跟着往前跑
                var started = existing?.StartedAt ?? default;
                if (started == default) started = DateTimeOffset.Now;
                items.Add(new LoopRef(workspace, DateTimeOffset.Now, id, existing?.Title,
                    steps ?? existing?.Steps ?? 0, started) { Seed = existing?.Seed ?? false });
                Write(items);
            }
            catch
            {
            }
        }

        /// <summary>旧小账本没有步数：每份对话文件读一次取最后一轮步数写回（不动最后活动时间）。</summary>
        public static int BackfillSteps()
        {
            var items = List();
            int filled = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Steps > 0 || string.IsNullOrWhiteSpace(item.Workspace)) continue;
                int steps = OpenLoop.Service.Storage.ChatHistory.Read(item.Workspace, item.SessionId)
                    .LastOrDefault()?.Steps ?? 0;
                if (steps <= 0) continue;
                items[i] = item with { Steps = steps };
                filled++;
            }
            if (filled > 0) Write(items);
            return filled;
        }

        /// <summary>会话开始时间（首次登账那一刻）；旧账本没有这一项时返回 null。</summary>
        public static DateTimeOffset? StartedAt(string workspace, string sessionId)
        {
            string id = string.IsNullOrWhiteSpace(sessionId) ? LoopRef.LegacyId : sessionId;
            var item = List().FirstOrDefault(i => Same(i, workspace, id));
            return item == null || item.StartedAt == default ? null : item.StartedAt;
        }

        /// <summary>总结出来的标题：存在小账本里，重开这个 Loop 会话时页头直接用它。</summary>
        public static string Title(string workspace, string sessionId)
        {
            string id = string.IsNullOrWhiteSpace(sessionId) ? LoopRef.LegacyId : sessionId;
            return List().FirstOrDefault(i => Same(i, workspace, id))?.Title;
        }

        /// <summary>真正总结出来的标题：有它就不再自动覆盖（新会话开跑 5 秒那次除外）。</summary>
        public static bool HasTitle(string workspace, string sessionId)
            // 状态词（「持续进行中」「无法继续处理」）也算没标题：旧提示词生成过这种，看着有标题其实认不出会话
            => !OpenLoop.Service.Worker.SessionTitles.NeedsTitle(Title(workspace, sessionId))
               && !IsSeedTitle(workspace, sessionId);

        /// <summary>标题是建会话时的占位（「反馈 15:19」「转交 09:05」）：自动总结可以盖掉它。</summary>
        public static bool IsSeedTitle(string workspace, string sessionId)
        {
            string id = string.IsNullOrWhiteSpace(sessionId) ? LoopRef.LegacyId : sessionId;
            var item = List().FirstOrDefault(i => Same(i, workspace, id));
            return item != null && (item.Seed || LooksSeeded(item.Title));
        }

        /// <summary>旧账本没记 Seed：按形状认占位标题（短前缀 + 空格 + 时:分），只可能撞上真实标题的极小概率。</summary>
        private static bool LooksSeeded(string title)
            => title != null && title.Length > 6 && title[^6] == ' '
               && DateTime.TryParseExact(title[^5..], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

        public static void Rename(string workspace, string sessionId, string title, bool seed = false)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return;
            string id = string.IsNullOrWhiteSpace(sessionId) ? LoopRef.LegacyId : sessionId;
            try
            {
                var items = List();
                var existing = items.FirstOrDefault(i => Same(i, workspace, id));
                if (existing == null)
                {
                    items.Add(new LoopRef(workspace, DateTimeOffset.Now, id, title) { Seed = seed, StartedAt = DateTimeOffset.Now });
                }
                else
                {
                    items[items.IndexOf(existing)] = existing with { Title = title, Seed = seed };
                }
                Write(items);
            }
            catch
            {
            }
        }

        public static void Remove(string workspace, string sessionId)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return;
            string id = string.IsNullOrWhiteSpace(sessionId) ? LoopRef.LegacyId : sessionId;
            try
            {
                Write(List().Where(i => !Same(i, workspace, id)).ToList());
            }
            catch
            {
            }
        }

        public static List<LoopRef> List()
        {
            try
            {
                if (!File.Exists(FilePath)) return [];
                var items = JsonSerializer.Deserialize<List<LoopRef>>(File.ReadAllText(FilePath))
                            ?? [];
                // 幽灵登记不列：工作区目录与对话文件都不在的条目，只会让 [Loop] 列表堆满打不开的
                // 空壳（F-b974e732：孤儿文件清理只删 chats 文件、没删登记）。0 步空会话文件不存在
                // 但工作区还在，是正常的新建未跑会话，保留。
                return items.Where(i => !IsGhost(i)).ToList();
            }
            catch
            {
                return [];
            }
        }

        /// <summary>幽灵登记 = 工作区目录与对话文件都不存在，或工作区本身是测试临时目录
        /// （.openloop\tmp\temp 下，collab/队列/会话探针产物）。临时目录的登记是测试残留，
        /// 文件即使还在也不该出现在 [Loop] 列表（F-b974e732：换版后 MigrateOrphans 会按 lineage
        /// 把这类「有文件没登记」的测试会话补回 loops.json，列表重新堆满打不开的空壳）。</summary>
        private static bool IsGhost(LoopRef item)
        {
            if (string.IsNullOrWhiteSpace(item?.Workspace)) return true;
            if (IsTempWorkspace(item.Workspace)) return true;
            if (Directory.Exists(item.Workspace)) return false;
            return !OpenLoop.Service.Storage.ChatHistory.Exists(item.Workspace, item.SessionId);
        }

        /// <summary>测试临时工作区：位于 <c>&lt;仓库&gt;\.openloop\tmp\temp\</c> 或 %TEMP% 下的 openloop-* 目录。
        /// 单测/探针/协作测试会话都建在这类目录，不是用户的真实工作区。</summary>
        internal static bool IsTempWorkspace(string workspace)
            => OpenLoop.Service.Storage.ChatHistory.IsTempWorkspace(workspace);

        /// <summary>
        /// 显式清理幽灵登记：把「工作区目录与对话文件都不在」的条目从小账本里移除。
        /// List() 只是过滤不显示，这里才真正落盘清理；返回移除条数。0 步空会话（工作区在）不动。
        /// </summary>
        public static int PruneGhosts()
        {
            try
            {
                var items = JsonSerializer.Deserialize<List<LoopRef>>(File.ReadAllText(FilePath)) ?? [];
                var kept = items.Where(i => !IsGhost(i)).ToList();
                if (kept.Count == items.Count) return 0;
                Write(kept);
                return items.Count - kept.Count;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// 启动兜底（F-a5a7ee95）：12-04 换版把 Loop 会话 id 从 <c>loop-xxx</c> 改成 <c>I-xxx</c>、登记文件从
        /// index.json 改成 loops.json 时没迁移旧登记，结果 chats 里的旧 Loop 对话两个索引都没有，界面上整批消失。
        /// 这里按 lineage 反查「衍生会话 → 工作区」把有文件却没登记的补进 loops.json：
        /// 只补登记、不动正文与时间（活动时间取索引里的，没有就取文件 mtime），已经登记的一律跳过。
        /// 反查不到工作区的（哈希文件名无从还原）不猜，留给调用方列给用户认领。
        /// </summary>
        public static int MigrateOrphans()
        {
            var items = List();
            var seen = items.Select(i => i.SessionId).ToHashSet(StringComparer.Ordinal);
            var index = OpenLoop.Service.Storage.ChatHistory.Index()
                .Where(e => e?.Id != null)
                .GroupBy(e => e.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            int added = 0;
            foreach (var link in OpenLoop.Service.Storage.SessionLineage.All())
            {
                string id = link?.Id?.Trim();
                string workspace = link?.Workspace?.Trim();
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(workspace)) continue;
                // 只认 Loop 会话的 id 形状：lineage 里 Worker 会话更多，不能把它们的对话搬进 Loop 账本
                if (!IsLoopId(id)) continue;
                // 测试临时工作区（.openloop\tmp\temp 下的 openloop-* 目录）不补：这些是单测/探针/协作
                // 测试会话，补回来只会让 [Loop] 列表堆满打不开的空壳（F-b974e732）
                if (IsTempWorkspace(workspace)) continue;
                if (seen.Contains(id)) continue;
                if (!OpenLoop.Service.Storage.ChatHistory.Exists(workspace, id)) continue;

                index.TryGetValue(id, out var entry);
                var updated = entry != null && entry.UpdatedAt != default ? entry.UpdatedAt : MtimeOf(workspace, id);
                if (updated == default) updated = DateTime.UtcNow;
                var started = entry != null && entry.CreatedAt != default ? entry.CreatedAt : updated;
                items.Add(new LoopRef(workspace, new DateTimeOffset(DateTime.SpecifyKind(updated, DateTimeKind.Utc)),
                    id, entry?.Title, entry?.Steps ?? 0,
                    new DateTimeOffset(DateTime.SpecifyKind(started, DateTimeKind.Utc))));
                seen.Add(id);
                added++;
            }
            if (added > 0)
            {
                try { Write(items); } catch { return 0; }
            }
            return added;
        }

        /// <summary>Loop 会话 id 的形状：旧版字面量 loop、旧哈希 loop-xxx、新版板身份 I-xxx。</summary>
        private static bool IsLoopId(string id)
            => string.Equals(id, LoopRef.LegacyId, StringComparison.OrdinalIgnoreCase)
               || id.StartsWith("loop-", StringComparison.OrdinalIgnoreCase)
               || id.StartsWith("I-", StringComparison.Ordinal);

        private static DateTime MtimeOf(string workspace, string id)
        {
            try
            {
                return File.Exists(OpenLoop.Service.Storage.ChatHistory.PathFor(workspace, id))
                    ? File.GetLastWriteTimeUtc(OpenLoop.Service.Storage.ChatHistory.PathFor(workspace, id))
                    : default;
            }
            catch
            {
                return default;
            }
        }

        /// <summary>会话在不在小账本里（工作区按路径同义比较）。</summary>
        public static bool Contains(string workspace, string sessionId)
            => List().Any(i => Same(i, workspace, sessionId));

        /// <summary>工作区按路径同义比较 + 会话 id 相等的匹配谓词（供调用方 List 后自行筛选）。</summary>
        public static bool Match(LoopRef item, string workspace, string sessionId)
            => Same(item, workspace, sessionId);

        private static bool Same(LoopRef item, string workspace, string sessionId)
            => Paths.Same(item.Workspace, workspace)
               && string.Equals(item.SessionId, sessionId, StringComparison.Ordinal);

        private static void Write(List<LoopRef> items)
        {
            Directory.CreateDirectory(AppPaths.DataRoot);
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp,
                JsonSerializer.Serialize(items.OrderByDescending(i => i.UpdatedAt).ToList()),
                new System.Text.UTF8Encoding(false));
            File.Move(temp, FilePath, true);
        }
    }
}
