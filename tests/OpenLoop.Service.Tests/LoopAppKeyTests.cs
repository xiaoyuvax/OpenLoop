using OpenLoop.Service.OpenUI;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 独立窗口关闭键：写法归一化（认不出的键名一律不设），以及注入页面用的 keydown 脚本。
    /// 默认没有关闭键——关窗的主要入口是窗口右上角的 X。
    /// </summary>
    public sealed class LoopAppKeyTests
    {
        [Theory]
        [InlineData("Esc", "escape")]
        [InlineData("ctrl + w", "ctrl+w")]
        [InlineData("Shift+Ctrl+F1", "ctrl+shift+f1")]
        [InlineData("Alt+Enter", "alt+enter")]
        [InlineData("Space", " ")]
        [InlineData("", "")]
        [InlineData("Hyper+W", "")]      // 未知修饰键：不设，别让按键永远收不到
        [InlineData("Ctrl+", "")]        // 只有修饰键
        [InlineData("Ctrl+Alt", "")]
        [InlineData("hello", "")]        // 认不出的键名：不设，别让提示骗人
        public void Key_specs_are_normalized(string spec, string expected)
            => Assert.Equal(expected, LoopAppKey.Normalize(spec));

        [Fact]
        public void Script_registers_a_capture_listener_and_calls_the_close_action()
        {
            string script = LoopAppKey.Script("Ctrl+W");
            Assert.Contains("LoopAppKeyClose", script);
            Assert.Contains("e.ctrlKey!==true", script);      // 修饰键按归一化结果精确比对
            Assert.Contains("addEventListener('keydown'", script);
            Assert.Contains(",true)", script);               // 捕获阶段：页面自己的处理抢不到

            // 不合法写法什么都不注入
            Assert.Equal("", LoopAppKey.Script("Hyper+W"));
        }
    }
}
