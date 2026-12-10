namespace OpenLoop.Service.Storage
{
    /// <summary>关系图上的一个会话节点：只带画图要用的信息（标题、角色、工作区、状态、模型、总步数、最后活动时间）。</summary>
    public sealed class LineageNode
    {
        public string Id { get; init; } = "";
        public string Role { get; init; } = "";          // worker | loop
        public string Workspace { get; init; } = "";
        public string Title { get; init; } = "";
        /// <summary>展示状态（小写机器词：running | waiting | done | interrupted | idle），画图时再转成界面文案与颜色。</summary>
        public string State { get; init; } = "";
        public string Model { get; init; } = "";
        /// <summary>全会话累计步数（各轮工具步数之和）：不是最后一轮的步数。</summary>
        public int Steps { get; init; }
        public DateTime ActiveAt { get; init; }
    }

    /// <summary>关系图上的一条衍生边：From（源会话）→ To（衍生会话）。</summary>
    public sealed class LineageEdge
    {
        public string From { get; init; } = "";
        public string To { get; init; } = "";
        public string Purpose { get; init; } = "";       // SessionLineage 的用途常量
    }

    /// <summary>一张会话关系图：节点 + 边 + 被上限截掉的会话数。</summary>
    public sealed class LineageGraph
    {
        public IReadOnlyList<LineageNode> Nodes { get; init; } = [];
        public IReadOnlyList<LineageEdge> Edges { get; init; } = [];
        public int Dropped { get; init; }
        public bool Truncated => Dropped > 0;
        public bool IsEmpty => Nodes.Count == 0;
    }

    /// <summary>
    /// 会话关系图的取数规则（纯函数，壳只负责把结果画出来）：
    /// 节点 = 传进来的可见会话（标签栏开着的 ∪ 正在跑的），超过上限按最后活动时间取最近的若干个；
    /// 边 = lineage 记录里两端都在节点集合里的那些。父会话不在集合里时子节点照画，只是没有入边。
    /// 一条会话最多一条入边（SessionLineage 按衍生会话 Id upsert），所以结果是一张森林。
    /// </summary>
    public static class SessionLineageGraph
    {
        /// <summary>节点上限：再多就画不下了（也不值得读），按最近活动截断。</summary>
        public const int DefaultLimit = 200;

        public static LineageGraph Build(IEnumerable<LineageNode> visible, IEnumerable<SessionLink> links,
            int limit = DefaultLimit)
        {
            var byId = new Dictionary<string, LineageNode>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in visible ?? [])
            {
                if (node == null || string.IsNullOrWhiteSpace(node.Id)) continue;
                // 同一 id 出现两次（例如 Worker 列表与 Loop 索引各给一份）：留最后给的那条
                byId[node.Id] = node;
            }

            int total = byId.Count;
            var kept = byId.Values
                .OrderByDescending(n => n.ActiveAt)
                .ThenBy(n => n.Id, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Max(1, limit))
                .ToList();

            var ids = new HashSet<string>(kept.Select(n => n.Id), StringComparer.OrdinalIgnoreCase);
            var edges = new List<LineageEdge>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var link in links ?? [])
            {
                if (link == null) continue;
                string from = link.SourceId ?? "";
                string to = link.Id ?? "";
                if (from.Length == 0 || to.Length == 0) continue;
                if (string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) continue;
                if (!ids.Contains(from) || !ids.Contains(to)) continue;
                if (!seen.Add(from + "\u0001" + to)) continue;
                edges.Add(new LineageEdge { From = from, To = to, Purpose = link.Purpose ?? "" });
            }

            return new LineageGraph
            {
                Nodes = kept,
                Edges = edges,
                Dropped = Math.Max(0, total - kept.Count)
            };
        }
    }
}
