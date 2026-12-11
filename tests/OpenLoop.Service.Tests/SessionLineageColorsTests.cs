using System.Collections.Generic;
using System.Linq;
using OpenLoop.Service.Storage;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 关系图配色：一条 lineage 一个颜色、记在祖会话上，衍生会话继承源会话的颜色（子会话不单独记色）。
    /// 会话留在图上期间不变色；祖会话离开时颜色传给继任的根，子孙不变色；
    /// 整条 lineage 从图上消失才释放，下次重新出现重新分配。纯逻辑，壳只按槽位取调色板颜色。
    /// </summary>
    public sealed class SessionLineageColorsTests
    {
        private static IReadOnlyList<LineagePlacement> Nodes(params (string Id, int Branch)[] nodes)
            => nodes.Select(n => new LineagePlacement { Id = n.Id, Branch = n.Branch }).ToList();

        private static IReadOnlyList<LineageEdge> Edges(params (string From, string To)[] edges)
            => edges.Select(e => new LineageEdge { From = e.From, To = e.To, Purpose = SessionLineage.Fork }).ToList();

        [Fact]
        public void Derived_session_inherits_the_source_color()
        {
            var colors = new SessionLineageColors(8);
            int a = colors.Assign(Nodes(("A", 0)), Edges())["A"];

            var map = colors.Assign(Nodes(("A", 0), ("B", 0)), Edges(("A", "B")));

            Assert.Equal(a, map["B"]);
            Assert.Equal(a, map["A"]);
        }

        [Fact]
        public void Slot_of_a_session_never_changes_while_it_stays_on_the_graph()
        {
            var colors = new SessionLineageColors(8);
            int first = colors.Assign(Nodes(("A", 0), ("B", 1)), Edges())["A"];

            // 每次刷新都会按连通分量重新编号 branch：颜色不能跟着 branch 漂
            for (int shift = 0; shift < 4; shift++)
            {
                var map = colors.Assign(
                    Nodes(("X" + shift, 2 + shift), ("A", 0), ("B", 1)), Edges());
                Assert.Equal(first, map["A"]);
            }
        }

        [Fact]
        public void Children_keep_their_color_after_the_ancestor_leaves()
        {
            var colors = new SessionLineageColors(8);
            var before = colors.Assign(Nodes(("A", 0), ("B", 0), ("C", 0)), Edges(("A", "B"), ("B", "C")));

            // 祖会话 A 关掉，子孙 B、C 还在图上
            var after = colors.Assign(Nodes(("B", 0), ("C", 0)), Edges(("B", "C")));

            Assert.Equal(before["B"], after["B"]);
            Assert.Equal(before["C"], after["C"]);
        }

        [Fact]
        public void Whole_lineage_disappearing_releases_the_color()
        {
            var colors = new SessionLineageColors(2);
            Assert.Equal(0, colors.Assign(Nodes(("A", 0)), Edges())["A"]);
            Assert.Equal(1, colors.Assign(Nodes(("A", 0), ("B", 1)), Edges())["B"]);

            var map = colors.Assign(Nodes(("B", 1)), Edges());        // A 那支全部离开

            Assert.False(map.ContainsKey("A"));
            Assert.Equal(1, map["B"]);                               // 还在图上的不变色
        }

        [Fact]
        public void Released_color_is_reusable_by_a_new_lineage()
        {
            var colors = new SessionLineageColors(1);
            Assert.Equal(0, colors.Assign(Nodes(("A", 0)), Edges())["A"]);

            colors.Assign(Nodes(), Edges());                         // A 离开，颜色释放
            var map = colors.Assign(Nodes(("D", 0)), Edges());        // 新的 lineage 重新拿到这个颜色

            Assert.Equal(0, map["D"]);
        }

        [Fact]
        public void Slots_are_distinct_until_the_palette_runs_out()
        {
            var colors = new SessionLineageColors(3);

            var map = colors.Assign(Nodes(("A", 0), ("B", 1), ("C", 2)), Edges());

            Assert.Equal(3, map.Values.Distinct().Count());
            Assert.All(map.Values, slot => Assert.InRange(slot, 0, 2));
        }

        [Fact]
        public void More_lineages_than_colors_still_gets_a_valid_slot()
        {
            var colors = new SessionLineageColors(2);

            var map = colors.Assign(Nodes(("A", 0), ("B", 1), ("C", 2)), Edges());

            Assert.All(map.Values, slot => Assert.InRange(slot, 0, 1));
            Assert.Equal(3, map.Count);
        }
    }
}
