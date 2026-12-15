using System.Drawing;
using System.Windows.Forms;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// Puppet 测试面（TestSurface）的定位规则与账本核验页的筛选文案：
    /// Find 要能在「同文本 / 同类型多控件并存」时选中当前可见那一份，并支持 A&gt;B&gt;C 路径前缀；
    /// 账本筛选后的「筛出 N / 共 M 条」与筛空提示由纯函数产出，无需真实窗口即可验。
    /// </summary>
    public class LedgerTestSurfaceTests
    {
        private static Form BuildForm()
        {
            var form = new Form { Name = "TestHost", ClientSize = new Size(600, 400), StartPosition = FormStartPosition.Manual };
            form.Location = new Point(-32000, -32000);
            return form;
        }

        [Fact]
        public void Find_prefers_the_control_that_is_on_screen_when_text_and_type_match()
        {
            using var form = BuildForm();
            var visible = new Button { Name = "btnOn", Text = "核验通过", Left = 10, Top = 10, Width = 100, Height = 30 };
            var hiddenPage = new Panel { Name = "offScreenPage", Left = -5000, Top = -5000, Width = 300, Height = 200 };
            var offscreen = new Button { Name = "btnOff", Text = "核验通过", Left = 10, Top = 10, Width = 100, Height = 30 };
            hiddenPage.Controls.Add(offscreen);
            form.Controls.Add(hiddenPage);
            form.Controls.Add(visible);

            form.Show();
            try
            {
                var surface = new TestSurface(form, selfOnly: true);
                // 两者 Text 相同：屏幕外那一份坐标在窗体可视区外（同控件的 Visible 可能仍为 true）
                Assert.Equal("btnOn", surface.Run("prop", "核验通过", "Name"));
            }
            finally { form.Close(); }
        }

        [Fact]
        public void Find_resolves_path_prefix_segments_through_the_form()
        {
            using var form = BuildForm();
            var page = new Panel { Name = "pageVerifyPuppet", Width = 400, Height = 300 };
            var list = new CheckedListBox { Name = "lstVerifyPuppet" };
            list.Items.Add("row-a");
            list.Items.Add("row-b");
            page.Controls.Add(list);
            form.Controls.Add(page);
            form.Controls.Add(new CheckedListBox { Name = "lstVerifyManual" });

            var surface = new TestSurface(form, selfOnly: true);
            Assert.Equal("lstVerifyPuppet", surface.Run("prop", "TestHost>pageVerifyPuppet>lstVerifyPuppet", "Name"));
            string[] rows = (string[])surface.Run("items", "TestHost>pageVerifyPuppet>lstVerifyPuppet");
            Assert.Equal(2, rows.Length);
            Assert.Equal("[ ] row-a", rows[0]);

            // 路径里中间的 "..." 段跳过（照抄 Tree 输出的截断写法也能用）
            Assert.Equal("lstVerifyPuppet", surface.Run("prop", "TestHost>...>lstVerifyPuppet", "Name"));

            // 缺失的路径段给出明确错误
            var ex = Assert.Throws<InvalidOperationException>(
                () => surface.Run("prop", "TestHost>noSuchPage>lstVerifyPuppet", "Name"));
            Assert.Contains("noSuchPage", ex.Message);
        }

        [Fact]
        public void Check_sets_the_row_on_a_named_checked_list_box()
        {
            using var form = BuildForm();
            var page = new Panel { Name = "pageVerifyPuppet", Width = 400, Height = 300 };
            var list = new CheckedListBox { Name = "lstVerifyPuppet" };
            list.Items.Add("row-a");
            page.Controls.Add(list);
            form.Controls.Add(page);

            var surface = new TestSurface(form, selfOnly: true);
            Assert.Equal("row 0 -> checked", surface.Run("check", "lstVerifyPuppet", "0"));
            Assert.True(list.GetItemChecked(0));
            Assert.Throws<InvalidOperationException>(() => surface.Run("check", "lstVerifyPuppet", "9"));
        }

        [Fact]
        public void TabText_uses_compact_pending_over_total_form()
        {
            // 页签标题用精简格式「未分诊 10/80」（待处置/总数），七个页签才排得进一行
            Assert.Equal("未分诊 10/80", LedgerForm.TabText("未分诊", 10, 80));
            Assert.Equal("记忆 0/12", LedgerForm.TabText("记忆", 0, 12));
            Assert.Equal("源码 3/3", LedgerForm.TabText("源码", 3, 3));
        }

        [Fact]
        public void Verify_page_filter_suffix_and_empty_hint_describe_the_filtered_state()
        {
            // 没在筛：不追加后缀
            Assert.Equal("", LedgerForm.VerifyFilteredSuffix(false, 0, 108));
            // 筛出 0 / 共 108（分类下拉命中 0 条时用户能看出筛选确实生效了）
            Assert.Contains("0", LedgerForm.VerifyFilteredSuffix(true, 0, 108));
            Assert.Contains("108", LedgerForm.VerifyFilteredSuffix(true, 0, 108));

            // 分类筛选命中 0 条：给「分类下没有条目」而不是白板
            string byKind = LedgerForm.VerifyEmptyMessage(shown: 0, pool: 108, kindFiltered: true, anyFilter: true);
            Assert.NotEqual("", byKind);
            Assert.Contains("108", byKind);

            // 其它筛选（状态/搜索）命中 0 条
            string byOther = LedgerForm.VerifyEmptyMessage(shown: 0, pool: 108, kindFiltered: false, anyFilter: true);
            Assert.NotEqual("", byOther);
            Assert.Contains("108", byOther);

            // 有结果 / 没在筛 / 候选本身就是空：不显示空提示
            Assert.Equal("", LedgerForm.VerifyEmptyMessage(3, 108, true, true));
            Assert.Equal("", LedgerForm.VerifyEmptyMessage(0, 108, true, false));
            Assert.Equal("", LedgerForm.VerifyEmptyMessage(0, 0, true, true));
        }
    }
}
