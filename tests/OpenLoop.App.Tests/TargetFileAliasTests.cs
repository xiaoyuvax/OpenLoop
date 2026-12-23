using OpenLoop.App;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// `/.`、`/dir`、`/ls` 是 `/tcf` 的同义写法：不带参数都打开工作区根文件夹。
    /// 走 SessionView.TargetFileCommand 这条唯一入口（Worker 与 Loop 共用）。
    /// </summary>
    public sealed class TargetFileAliasTests
    {
        [Theory]
        [InlineData("/.")]
        [InlineData("/dir")]
        [InlineData("/ls")]
        [InlineData("/tcf")]
        public void Alias_without_argument_opens_workspace_folder(string text)
        {
            Assert.True(SessionView.TargetFileCommand(text, out string path, out string request));
            Assert.Equal("", path);
            Assert.Equal("", request);
        }

        [Theory]
        [InlineData("/. docs\\plan.md 改一下", "docs\\plan.md", "改一下")]
        [InlineData("/dir plan.md", "plan.md", "")]
        [InlineData("/ls \"docs\\a b.md\" 精简", "docs\\a b.md", "精简")]
        public void Alias_takes_path_and_request_like_tcf(string text, string expectPath, string expectRequest)
        {
            Assert.True(SessionView.TargetFileCommand(text, out string path, out string request));
            Assert.Equal(expectPath, path);
            Assert.Equal(expectRequest, request);
        }

        [Theory]
        [InlineData("/directory")]
        [InlineData("/lsa")]
        [InlineData("/..")]
        public void Other_words_are_not_aliases(string text)
        {
            Assert.False(SessionView.TargetFileCommand(text, out _, out _));
        }
    }
}
