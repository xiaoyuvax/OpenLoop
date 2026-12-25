using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// 侧栏「最近会话」的展示条数 = 视口高度 ÷ 行高（向下取整），让条数随屏幕/窗口高度变化，
    /// 并保证恰好填满视口、不出现纵向滚动条。
    /// </summary>
    public class SidebarRecentCapacityTests
    {
        [Theory]
        [InlineData(300, 30, 10)]
        [InlineData(600, 30, 20)]
        [InlineData(450, 30, 15)]
        [InlineData(599, 30, 19)]
        [InlineData(29, 30, 0)]
        public void Capacity_is_full_rows_fitting_viewport(int viewportHeight, int itemHeight, int expected)
        {
            Assert.Equal(expected, SidebarExplorer.RecentCapacity(viewportHeight, itemHeight));
        }

        [Theory]
        [InlineData(0, 30)]
        [InlineData(-1, 30)]
        [InlineData(300, 0)]
        [InlineData(300, -30)]
        [InlineData(0, 0)]
        public void Capacity_is_zero_for_empty_or_invalid_viewport(int viewportHeight, int itemHeight)
        {
            Assert.Equal(0, SidebarExplorer.RecentCapacity(viewportHeight, itemHeight));
        }

        [Fact]
        public void Capacity_grows_with_viewport_and_shrinks_with_item_height()
        {
            Assert.True(SidebarExplorer.RecentCapacity(900, 30) > SidebarExplorer.RecentCapacity(450, 30));
            Assert.True(SidebarExplorer.RecentCapacity(600, 40) < SidebarExplorer.RecentCapacity(600, 30));
        }
    }
}
