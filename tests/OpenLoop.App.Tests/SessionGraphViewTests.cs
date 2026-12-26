using System.Threading;
using OpenLoop.App;
using OpenLoop.Service.Storage;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// 关系图计数在后台也要跟着会话增减走（F-d978e8c2）：静默挂入的 Loop 页不触发选中事件，
    /// 计数标签不能停在旧数字；画布留到切回前台再重建。
    /// </summary>
    public class SessionGraphViewTests
    {
        private static void OnSta(Action action)
        {
            Exception error = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { error = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(error);
        }

        private static LineageGraph GraphOf(params string[] ids)
        {
            var nodes = new List<LineageNode>();
            foreach (string id in ids)
                nodes.Add(new LineageNode
                {
                    Id = id,
                    Role = "loop",
                    Workspace = @"D:\ws",
                    Title = id,
                    State = "idle",
                    Kind = "loop",
                    ActiveAt = DateTime.UtcNow
                });
            return SessionLineageGraph.Build(nodes, []);
        }

        private static string Expected(int count)
            => string.Format(Localization.T("关系图节点数"), count);

        [Fact]
        public void Background_refresh_updates_count_without_rebuilding_canvas()
        {
            OnSta(() =>
            {
                using var view = new SessionGraphView();
                string[] ids = ["I-1"];
                view.Source = () => GraphOf(ids);

                view.SetActive(false);
                view.RefreshGraph(force: true);
                Assert.Equal(Expected(1), view.CountText);
                Assert.Equal(0, view.NodeCount);

                ids = ["I-1", "I-2", "I-3", "I-4", "I-5"];
                view.RefreshGraph(force: true);
                Assert.Equal(Expected(5), view.CountText);
                Assert.Equal(0, view.NodeCount);

                view.SetActive(true);
                Assert.Equal(5, view.NodeCount);
                Assert.Equal(Expected(5), view.CountText);
            });
        }

        [Fact]
        public void Active_refresh_rebuilds_canvas_when_nodes_change()
        {
            OnSta(() =>
            {
                using var view = new SessionGraphView();
                string[] ids = ["I-1", "I-2"];
                view.Source = () => GraphOf(ids);

                view.SetActive(true);
                Assert.Equal(2, view.NodeCount);
                Assert.Equal(Expected(2), view.CountText);

                ids = ["I-1", "I-2", "I-3"];
                view.RefreshGraph(force: true);
                Assert.Equal(3, view.NodeCount);
                Assert.Equal(Expected(3), view.CountText);
            });
        }
    }
}
