using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using OpenLoop.App;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// 深色主题下容器不该留着系统默认 Control 浅灰：resize 新露出的区域会先被它刷出来再被子控件盖住，
    /// 看起来就是闪白（浅色主题 + 系统深色模式时反过来闪深色）。SplitterPanel 不继承父色，是实测会露底的容器。
    /// </summary>
    public class UiThemeBackgroundTests
    {
        private static readonly Color Surface = Color.FromArgb(31, 31, 31);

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

        [Fact]
        public void Splitter_panels_inherit_theme_color()
        {
            OnSta(() =>
            {
                var form = new Form { BackColor = Surface };
                var split = new SplitContainer { BackColor = Surface };
                form.Controls.Add(split);

                UiStyle.InheritDefaultBackColor(form);

                Assert.Equal(Surface, split.Panel1.BackColor);
                Assert.Equal(Surface, split.Panel2.BackColor);
            });
        }

        [Fact]
        public void Container_explicitly_set_to_system_default_inherits_theme_color()
        {
            OnSta(() =>
            {
                var form = new Form { BackColor = Surface };
                var container = new TableLayoutPanel { BackColor = Control.DefaultBackColor };
                form.Controls.Add(container);

                UiStyle.InheritDefaultBackColor(form);

                // 不断言写死的深色值：测试里没调 UiStyle.Apply，Surface 仍是当前主题（默认浅色=白）。
                // 契约是「继承主题色」，所以拿 UiStyle.Surface 断言，主题变了也成立。
                Assert.Equal(UiStyle.Surface, container.BackColor);
            });
        }

        [Fact]
        public void Container_added_later_also_inherits()
        {
            OnSta(() =>
            {
                var form = new Form { BackColor = Surface };
                UiStyle.InheritDefaultBackColor(form);

                var later = new TableLayoutPanel { BackColor = Control.DefaultBackColor };
                form.Controls.Add(later);

                Assert.Equal(UiStyle.Surface, later.BackColor);
            });
        }
    }
}
