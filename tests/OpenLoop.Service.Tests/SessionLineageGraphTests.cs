using System;
using System.Collections.Generic;
using System.Linq;
using OpenLoop.Service.Storage;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 会话关系图的取数规则：节点只取「标签栏开着的 ∪ 正在跑的」，边只取两端都在节点集里的 lineage，
    /// 超出上限按最后活动时间截断。壳只负责画，判定全在这里（纯函数）。
    /// </summary>
    public sealed class SessionLineageGraphTests
    {
        private static LineageNode Node(string id, int minutesAgo, string role = "worker")
            => new()
            {
                Id = id, Role = role, Workspace = @"D:\w", Title = "标题 " + id,
                ActiveAt = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc).AddMinutes(-minutesAgo)
            };

        private static SessionLink Link(string id, string sourceId, string purpose = SessionLineage.Fork)
            => new() { Id = id, SourceId = sourceId, Purpose = purpose, Role = "worker" };

        [Fact]
        public void Edges_need_both_ends_visible()
        {
            var graph = SessionLineageGraph.Build(
                [Node("A-1", 1), Node("A-2", 2)],
                [Link("A-2", "A-1"), Link("A-3", "A-1"), Link("A-2", "A-9")]);

            var edge = Assert.Single(graph.Edges);
            Assert.Equal("A-1", edge.From);
            Assert.Equal("A-2", edge.To);
            Assert.Equal(SessionLineage.Fork, edge.Purpose);
        }

        [Fact]
        public void Nodes_without_lineage_stay_as_isolated_vertices()
        {
            var graph = SessionLineageGraph.Build([Node("A-1", 1), Node("A-2", 2)], []);

            Assert.Equal(2, graph.Nodes.Count);
            Assert.Empty(graph.Edges);
            Assert.False(graph.Truncated);
        }

        [Fact]
        public void Over_limit_keeps_the_most_recent_nodes_and_reports_the_rest()
        {
            var nodes = Enumerable.Range(1, 5).Select(i => Node("A-" + i, i)).ToList();
            var graph = SessionLineageGraph.Build(nodes,
                [Link("A-5", "A-4"), Link("A-2", "A-1")], limit: 2);

            Assert.Equal(["A-1", "A-2"], graph.Nodes.Select(n => n.Id).ToArray());
            Assert.Equal(3, graph.Dropped);
            Assert.True(graph.Truncated);
            // A-5 → A-4 两端都被截掉了：不留半截边
            var edge = Assert.Single(graph.Edges);
            Assert.Equal(("A-1", "A-2"), (edge.From, edge.To));
        }

        [Fact]
        public void Duplicate_ids_keep_the_last_supplied_copy()
        {
            var graph = SessionLineageGraph.Build(
                [Node("A-1", 5, "worker"), Node("A-1", 1, "loop")], []);

            var node = Assert.Single(graph.Nodes);
            Assert.Equal("loop", node.Role);
        }

        [Fact]
        public void Self_edges_and_duplicates_are_dropped()
        {
            var graph = SessionLineageGraph.Build(
                [Node("A-1", 1), Node("A-2", 2)],
                [Link("A-1", "A-1"), Link("A-2", "A-1"), Link("A-2", "A-1", SessionLineage.Complain)]);

            var edge = Assert.Single(graph.Edges);
            Assert.Equal(SessionLineage.Fork, edge.Purpose);   // 同一对节点只留第一条
        }

        [Fact]
        public void Empty_input_gives_an_empty_graph()
        {
            var graph = SessionLineageGraph.Build(null, null);

            Assert.True(graph.IsEmpty);
            Assert.Empty(graph.Edges);
            Assert.False(graph.Truncated);
        }

        [Fact]
        public void Private_messages_need_both_ends_visible_and_resolve_short_ids()
        {
            var nodes = new[] { Node("A-1234abcd", 1), Node("I-5678efgh", 2, "loop") };
            var messages = new[]
            {
                Message("A-1234abcd", "I-5678", "第一条"),
                Message("A-1234abcd", "A-9", "接收方不在图上"),
                Message("A-1234abcd", "A-1234abcd", "发给自己"),
                Message("I-5678efgh", "1234", "第二条")
            };

            var kept = SessionLineageGraph.FilterMessages(nodes, messages);

            Assert.Equal(2, kept.Count);
            Assert.Equal(("A-1234abcd", "I-5678efgh", "第一条"), (kept[0].From, kept[0].To, kept[0].Text));
            Assert.Equal(("I-5678efgh", "A-1234abcd", "第二条"), (kept[1].From, kept[1].To, kept[1].Text));
        }

        private static LineageMessage Message(string from, string to, string text, int minutesAgo = 0)
            => new()
            {
                From = from, To = to, Text = text, Host = "@A", Seq = minutesAgo,
                At = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc).AddMinutes(minutesAgo)
            };
    }
}
