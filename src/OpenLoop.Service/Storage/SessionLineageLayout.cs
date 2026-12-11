using System;
using System.Collections.Generic;

namespace OpenLoop.Service.Storage
{
    /// <summary>节点在画布上的尺寸（由壳按字体量出来，这一层不碰字体与 DPI）。</summary>
    public readonly struct LineageSize
    {
        public LineageSize(double width, double height)
        {
            Width = width;
            Height = height;
        }

        public double Width { get; }
        public double Height { get; }
    }

    /// <summary>画布上的一个节点：左上角 + 尺寸 + 所属衍生关系序号（同序号同颜色）。</summary>
    public sealed class LineagePlacement
    {
        public string Id { get; init; } = "";
        public double X { get; init; }
        public double Y { get; init; }
        public double Width { get; init; }
        public double Height { get; init; }
        public int Branch { get; init; }
    }

    /// <summary>排完的结果：每个节点的位置 + 画布尺寸 + 衍生关系数。</summary>
    public sealed class LineageLayout
    {
        public IReadOnlyList<LineagePlacement> Nodes { get; init; } = [];
        public double Width { get; init; }
        public double Height { get; init; }
        public int BranchCount { get; init; }
        public bool IsEmpty => Nodes.Count == 0;
    }

    /// <summary>
    /// 会话关系图的排版（纯函数，壳只负责按结果画）：
    /// lineage 是一张森林（每条衍生会话只有一个源），所以按「父在左、子往右」分层；
    /// 同一列的节点按遍历顺序纵向堆叠、统一按该列最宽节点的宽度出框（整列左右对齐），
    /// 列间距 = 固定间隙 —— 间隙给连线和线上的字留出空间，框不会重叠。
    /// 环（数据不该有，但别让它卡死）里的节点退化成各自的根。
    /// </summary>
    public static class SessionLineageLayout
    {
        public const double DefaultGapX = 190;
        public const double DefaultGapY = 18;
        public const double DefaultMargin = 28;

        public static LineageLayout Build(LineageGraph graph, Func<LineageNode, LineageSize> measure,
            double gapX = DefaultGapX, double gapY = DefaultGapY, double margin = DefaultMargin)
        {
            if (graph == null || graph.Nodes == null || graph.Nodes.Count == 0) return new LineageLayout();

            var order = new List<LineageNode>();
            var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in graph.Nodes)
            {
                if (node == null || string.IsNullOrWhiteSpace(node.Id)) continue;
                if (index.ContainsKey(node.Id)) continue;
                index[node.Id] = order.Count;
                order.Add(node);
            }
            int count = order.Count;
            if (count == 0) return new LineageLayout();

            var size = new LineageSize[count];
            for (int i = 0; i < count; i++)
            {
                var measured = measure?.Invoke(order[i]) ?? default;
                size[i] = new LineageSize(Math.Max(1, measured.Width), Math.Max(1, measured.Height));
            }

            var children = new List<int>[count];
            var neighbours = new List<int>[count];
            var incoming = new int[count];
            foreach (var edge in graph.Edges ?? [])
            {
                if (edge == null) continue;
                if (!index.TryGetValue(edge.From ?? "", out int from)) continue;
                if (!index.TryGetValue(edge.To ?? "", out int to)) continue;
                if (from == to) continue;
                incoming[to]++;
                Add(children, from, to);
                Add(neighbours, from, to);
                Add(neighbours, to, from);
            }

            // 先排根（没有入边的节点），再排剩下没被走到过的（环里的）——它们各自当根，保证每个节点都有位置。
            var visited = new bool[count];
            var columns = new List<List<int>>();
            var pending = new List<int>();
            for (int i = 0; i < count; i++) if (incoming[i] == 0) pending.Add(i);
            for (int i = 0; i < count; i++) if (incoming[i] != 0) pending.Add(i);

            var stack = new Stack<(int Node, int Depth)>();
            foreach (int root in pending)
            {
                if (visited[root]) continue;
                stack.Push((root, 0));
                while (stack.Count > 0)
                {
                    var (node, depth) = stack.Pop();
                    if (visited[node]) continue;
                    visited[node] = true;
                    while (columns.Count <= depth) columns.Add(new List<int>());
                    columns[depth].Add(node);
                    var kids = children[node];
                    if (kids == null) continue;
                    for (int k = kids.Count - 1; k >= 0; k--)
                        if (!visited[kids[k]]) stack.Push((kids[k], depth + 1));
                }
            }

            // 衍生关系 = 无向连通分量：同一条 lineage 的会话同色，孤立的会话各自一色。
            var branch = new int[count];
            for (int i = 0; i < count; i++) branch[i] = -1;
            int branchCount = 0;
            var queue = new Queue<int>();
            for (int i = 0; i < count; i++)
            {
                if (branch[i] >= 0) continue;
                branch[i] = branchCount;
                queue.Enqueue(i);
                while (queue.Count > 0)
                {
                    int current = queue.Dequeue();
                    var links = neighbours[current];
                    if (links == null) continue;
                    foreach (int next in links)
                    {
                        if (branch[next] >= 0) continue;
                        branch[next] = branchCount;
                        queue.Enqueue(next);
                    }
                }
                branchCount++;
            }

            var columnWidth = new double[columns.Count];
            var columnHeight = new double[columns.Count];
            for (int d = 0; d < columns.Count; d++)
            {
                double widest = 0;
                double tall = 0;
                foreach (int node in columns[d])
                {
                    widest = Math.Max(widest, size[node].Width);
                    tall += size[node].Height;
                }
                if (columns[d].Count > 1) tall += gapY * (columns[d].Count - 1);
                columnWidth[d] = widest;
                columnHeight[d] = tall;
            }

            double canvasHeight = 0;
            foreach (double height in columnHeight) canvasHeight = Math.Max(canvasHeight, height);

            var placements = new LineagePlacement[count];
            double x = margin;
            for (int d = 0; d < columns.Count; d++)
            {
                // 每列在自己的高度里居中，看起来像一棵横着长的树，而不是靠顶对齐的一堆字。
                double y = margin + (canvasHeight - columnHeight[d]) / 2;
                foreach (int node in columns[d])
                {
                    placements[node] = new LineagePlacement
                    {
                        Id = order[node].Id,
                        X = x,
                        Y = y,
                        // 同列等宽：整列左右边都对齐，连线从同一条竖线进出，不会一深一浅
                        Width = columnWidth[d],
                        Height = size[node].Height,
                        Branch = branch[node]
                    };
                    y += size[node].Height + gapY;
                }
                x += columnWidth[d] + gapX;
            }

            return new LineageLayout
            {
                Nodes = placements,
                Width = columns.Count == 0 ? 0 : x - gapX + margin,
                Height = canvasHeight + margin * 2,
                BranchCount = branchCount
            };
        }

        private static void Add(List<int>[] buckets, int key, int value)
        {
            (buckets[key] ??= []).Add(value);
        }
    }
}
