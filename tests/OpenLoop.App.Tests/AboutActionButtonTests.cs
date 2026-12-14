using System.Drawing;
using System.Windows.Forms;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// 「关于」窗口底部两个按钮的宽度：AntdUI 的 AutoSize(PSize) 用 Canvas.MeasureText 估宽，
    /// 中文长文案会被截字（现象：「拖最新原仓源码并迭代」显示不全）。改由 TextRenderer 实测。
    /// </summary>
    public class AboutActionButtonTests
    {
        private static Font TestFont() => new("Microsoft YaHei UI", 9F);

        [Fact]
        public void Chinese_long_label_gets_wider_than_the_old_172_minimum()
        {
            using var font = TestFont();
            int width = AboutForm.ActionButtonWidth("拖最新原仓源码并迭代", font, hasIcon: false, 0, 96);

            Assert.True(width > 172, $"应比旧的最小宽度 172 更宽，实际 {width}");
        }

        [Fact]
        public void Measured_width_covers_text_plus_slack_and_never_shrinks_below_the_minimum()
        {
            using var font = TestFont();
            Size text = TextRenderer.MeasureText("拖最新原仓源码并迭代", font, Size.Empty, TextFormatFlags.NoPrefix);

            int withIcon = AboutForm.ActionButtonWidth("拖最新原仓源码并迭代", font, hasIcon: true, 0, 96);
            int withoutIcon = AboutForm.ActionButtonWidth("拖最新原仓源码并迭代", font, hasIcon: false, 0, 96);

            Assert.True(withIcon > text.Width, $"按钮宽 {withIcon} 必须大于文字宽 {text.Width}");
            Assert.True(withIcon > withoutIcon, "有图标时应比无图标更宽");
            Assert.Equal(172, AboutForm.ActionButtonWidth("退回", font, hasIcon: true, 0, 96));
        }

        [Fact]
        public void English_label_and_high_dpi_and_large_font_scale_up()
        {
            using var font = TestFont();
            int english96 = AboutForm.ActionButtonWidth("Pull latest source and iterate", font, false, 0, 96);
            int english144 = AboutForm.ActionButtonWidth("Pull latest source and iterate", font, false, 0, 144);
            int chinese96 = AboutForm.ActionButtonWidth("拖最新原仓源码并迭代", font, false, 0, 96);
            int chineseLarge = AboutForm.ActionButtonWidth("拖最新原仓源码并迭代", font, false, 0, 96, fontScale: 12f / 9f);

            Assert.True(english96 > 172);
            Assert.True(english144 > english96, "高 DPI 的左右留白应按比例放大");
            Assert.True(chinese96 > 172, "中文长文案也要超过最小宽度");
            Assert.True(chineseLarge > chinese96, "大号字体档要按放大后的字号量宽度");
        }
    }
}
