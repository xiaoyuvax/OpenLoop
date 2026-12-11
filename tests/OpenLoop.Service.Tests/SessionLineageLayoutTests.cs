using System;
using System.Collections.Generic;
using System.Linq;
using OpenLoop.Service.Storage;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 会话关系图的排版规则：父在左、子往右，同列纵向堆叠，任何两个节点都不重叠（含环与孤立节点）。
    /// 壳只按结果画，判定全在这里（纯函数）。
    /// </summary>
    public sealed class SessionLineageLayoutTests
    {
        private static readonly LineageSize Card = new(100, 40);

        private static LineageSize Measure(LineageNode _) => Card;

        private static LineageGraph Graph(IEnumerable<string> ids, params (string From, string To)[] edges)
            => new()
            {
                Nodes = ids.Select(id => new LineageNode
                {
                    Id = id, Role = "worker", Workspace = @"D:\w", Title = "标题 " + id,
                    ActiveAt = DateTime.UnixEpoch
                }).ToList(),
                Edges = edges.Select(e => new LineageEdge { From = e.From, To = e.To, Purpose = SessionLineage.Fork }).ToList()
            };

        private static LineagePlacement Find(LineageLayout layout, string id)
            => layout.Nodes.Single(n => n.Id == id);

        private static bool Overlaps(LineagePlacement a, LineagePlacement b)
            => a.X < b.X + b.Width && b.X < a.X + a.Width
               && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;

        private static void AssertNoOverlap(LineageLayout layout)
        {
            for (int i = 0; i < layout.Nodes.Count; i++)
                for (int j = i + 1; j < layout.Nodes.Count; j++)
                    Assert.False(Overlaps(layout.Nodes[i], layout.Nodes[j]),
                        $"{layout.Nodes[i].Id} 与 {layout.Nodes[j].Id} 重叠");
        }

        private static void AssertInsideCanvas(LineageLayout layout)
        {
            foreach (var node in layout.Nodes)
            {
                Assert.True(node.X >= 0 && node.Y >= 0, node.Id + " 跑到画布外了");
                Assert.True(node.X + node.Width <= layout.Width + 0.001, node.Id + " 超出画布宽度");
                Assert.True(node.Y + node.Height <= layout.Height + 0.001, node.Id + " 超出画布高度");
            }
        }

        [Fact]
        public void Child_sits_right_of_parent_without_overlap()
        {
            var layout = SessionLineageLayout.Build(Graph(["A", "B"], ("A", "B")), Measure);

            var parent = Find(layout, "A");
            var child = Find(layout, "B");
            Assert.True(child.X >= parent.X + parent.Width);
            AssertNoOverlap(layout);
            AssertInsideCanvas(layout);
        }

        [Fact]
        public void Siblings_share_a_column_and_stack_without_overlap()
        {
            var layout = SessionLineageLayout.Build(Graph(["A", "B", "C"], ("A", "B"), ("A", "C")), Measure);

            var first = Find(layout, "B");
            var second = Find(layout, "C");
            Assert.Equal(first.X, second.X, 3);
            Assert.True(Math.Min(first.Y, second.Y) + Card.Height <= Math.Max(first.Y, second.Y));
            AssertNoOverlap(layout);
        }

        [Fact]
        public void Siblings_share_the_column_width_so_edges_leave_one_column()
        {
            // 同列节点宽度不一（C 特别宽）时也得统一出框，否则连线一头在框内、一头在框外
            var layout = SessionLineageLayout.Build(
                Graph(["A", "B", "C"], ("A", "B"), ("A", "C")),
                node => node.Id == "C" ? new LineageSize(320, 40) : new LineageSize(100, 40));

            var parent = Find(layout, "A");
            var first = Find(layout, "B");
            var second = Find(layout, "C");
            Assert.Equal(first.X, second.X, 3);
            Assert.Equal(first.Width, second.Width, 3);
            Assert.True(second.Width >= 320, "整列应按最宽的那个会话出框");
            Assert.True(first.X - (parent.X + parent.Width) >= SessionLineageLayout.DefaultGapX - 0.001,
                "父子之间要留出可画连线与线上文字的空隙");
        }

        [Fact]
        public void Chain_advances_one_column_per_level()
        {
            var layout = SessionLineageLayout.Build(Graph(["A", "B", "C"], ("A", "B"), ("B", "C")), Measure);

            Assert.True(Find(layout, "B").X > Find(layout, "A").X);
            Assert.True(Find(layout, "C").X > Find(layout, "B").X);
            AssertNoOverlap(layout);
            AssertInsideCanvas(layout);
        }

        [Fact]
        public void Isolated_sessions_are_placed_and_never_overlap()
        {
            var layout = SessionLineageLayout.Build(Graph(["A", "B", "C"]), Measure);

            Assert.Equal(3, layout.Nodes.Count);
            Assert.Equal(3, layout.BranchCount);
            AssertNoOverlap(layout);
            AssertInsideCanvas(layout);
        }

        [Fact]
        public void Branches_follow_connected_components()
        {
            // A→B 一条 lineage，C 与 D 另一条；同一条 lineage 的会话同色（同 Branch）
            var layout = SessionLineageLayout.Build(
                Graph(["A", "B", "C", "D"], ("A", "B"), ("C", "D")), Measure);

            Assert.Equal(2, layout.BranchCount);
            Assert.Equal(Find(layout, "A").Branch, Find(layout, "B").Branch);
            Assert.Equal(Find(layout, "C").Branch, Find(layout, "D").Branch);
            Assert.NotEqual(Find(layout, "A").Branch, Find(layout, "C").Branch);
        }

        [Fact]
        public void Cycle_does_not_hang_and_every_node_gets_a_place()
        {
            var layout = SessionLineageLayout.Build(Graph(["A", "B"], ("A", "B"), ("B", "A")), Measure);

            Assert.Equal(2, layout.Nodes.Count);
            AssertNoOverlap(layout);
        }

        [Fact]
        public void Empty_graph_yields_empty_layout()
        {
            var layout = SessionLineageLayout.Build(Graph([]), Measure);

            Assert.True(layout.IsEmpty);
            Assert.Equal(0, layout.Width, 3);
            Assert.Equal(0, layout.Height, 3);
        }

        [Fact]
        public void Same_input_lays_out_the_same_way_twice()
        {
            var graph = Graph(["A", "B", "C", "D"], ("A", "B"), ("A", "C"), ("B", "D"));
            var first = SessionLineageLayout.Build(graph, Measure);
            var second = SessionLineageLayout.Build(graph, Measure);

            Assert.Equal(first.Nodes.Select(n => (n.Id, n.X, n.Y)), second.Nodes.Select(n => (n.Id, n.X, n.Y)));
        }
    }
}
