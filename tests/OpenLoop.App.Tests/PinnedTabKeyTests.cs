using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// 「固定到头部」的键解析：修剪与摘除都靠它区分 Worker（w|会话id）与 Loop（l|工作区|会话id）。
    /// 解析错一个字符，删会话时就会把别人的固定记录摘掉（或该摘的没摘、settings.json 里攒死键）。
    /// </summary>
    public class PinnedTabKeyTests
    {
        [Fact]
        public void Parses_worker_key()
        {
            var (kind, workspace, id) = MainForm.ParsePinnedKey("w|a1b2c3d4");
            Assert.Equal("w", kind);
            Assert.Equal("", workspace);
            Assert.Equal("a1b2c3d4", id);
        }

        [Fact]
        public void Parses_loop_key_with_workspace_separators()
        {
            // 工作区里本来就带冒号和反斜杠，Split('|', 2) 不能再按第二个分隔符切碎 id
            var (kind, workspace, id) = MainForm.ParsePinnedKey(@"l|D:\PUB\OpenLoop\src\openloop|loop-1234");
            Assert.Equal("l", kind);
            Assert.Equal(@"D:\PUB\OpenLoop\src\openloop", workspace);
            Assert.Equal("loop-1234", id);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("a1b2c3d4")]
        [InlineData("x|whatever")]
        [InlineData("l|only-workspace")]
        public void Rejects_unknown_shapes(string key)
        {
            var (kind, workspace, id) = MainForm.ParsePinnedKey(key);
            Assert.Equal("", kind);
            Assert.Equal("", workspace);
            Assert.Equal("", id);
        }
    }
}
