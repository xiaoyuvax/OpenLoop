using OpenLoop.App;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// 钉住 WS_EX_COMPOSITED 动态开关的位逻辑：MainForm / FloatingSessionForm 在「显示时合成治 showing 白块、
    /// 运行中非合成防 ChatFlow 文字闪烁」的 Hide开/Show关 方案里，经 UiStyle.SetComposited 调 WithComposited 改 ExStyle 位。
    /// 这里只测纯位运算，P/Invoke 与窗口句柄部分由人工在真实壳核验（UI 核验项 V-d74be5de）。
    /// </summary>
    public sealed class WithCompositedTests
    {
        private const long WS_EX_COMPOSITED = 0x02000000;

        [Fact]
        public void Open_adds_bit()
        {
            long ex = 0x00080000;   // 任意既有 ExStyle（如 WS_EX_TOPMOST）
            Assert.Equal(0x00080000 | WS_EX_COMPOSITED, UiStyle.WithComposited(ex, true));
        }

        [Fact]
        public void Open_when_already_open_is_noop()
        {
            long ex = 0x00080000 | WS_EX_COMPOSITED;
            Assert.Equal(ex, UiStyle.WithComposited(ex, true));
        }

        [Fact]
        public void Close_removes_bit()
        {
            long ex = 0x00080000 | WS_EX_COMPOSITED;
            Assert.Equal(0x00080000, UiStyle.WithComposited(ex, false));
        }

        [Fact]
        public void Close_when_already_closed_is_noop()
        {
            long ex = 0x00080000;
            Assert.Equal(ex, UiStyle.WithComposited(ex, false));
        }

        [Fact]
        public void Toggle_roundtrip_restores_original()
        {
            long ex = 0x00040000;
            long afterOpen = UiStyle.WithComposited(ex, true);
            long afterClose = UiStyle.WithComposited(afterOpen, false);
            Assert.Equal(ex, afterClose);
            Assert.NotEqual(afterOpen, afterClose);
        }
    }
}
