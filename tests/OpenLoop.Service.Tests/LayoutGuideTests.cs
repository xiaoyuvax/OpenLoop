using OpenLoop.Service.Source;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>Loop 系统提示词的「布局与路径」一节：按运行现场判布局，并给出实际的 AGENTS.md 与临时目录。</summary>
    public class LayoutGuideTests
    {
        [Fact]
        public void Text_describes_the_development_layout()
        {
            string text = LayoutGuide.Text(@"D:\PUB\OpenLoop", @"D:\PUB\OpenLoop\src\openloop", @"C:\Apps\OpenLoop");

            Assert.Contains("开发布局", text);
            Assert.Contains(@"D:\PUB\OpenLoop\src\openloop", text);
            Assert.Contains(@"D:\PUB\OpenLoop\src\PuppetCore", text);
            Assert.Contains(@"D:\PUB\OpenLoop\src\openloop\AGENTS.md", text);
            Assert.Contains(@"D:\PUB\OpenLoop\.openloop\tmp", text);
            Assert.DoesNotContain("backends", text);
        }

        [Fact]
        public void Text_describes_the_deployment_layout()
        {
            string text = LayoutGuide.Text(@"D:\PUB\OpenLoop", @"C:\Apps\OpenLoop\src\openloop", @"C:\Apps\OpenLoop");

            Assert.Contains("部署布局", text);
            Assert.Contains(@"C:\Apps\OpenLoop\backends", text);
            Assert.DoesNotContain("开发布局", text);
            Assert.Contains(@"C:\Apps\OpenLoop\src\ChatFlow", text);
            Assert.Contains(@"C:\Apps\OpenLoop\src\openloop\AGENTS.md", text);
            Assert.Contains(@"D:\PUB\OpenLoop\.openloop\tmp", text);
        }

        [Fact]
        public void Text_falls_back_to_the_source_root_without_a_session_workspace()
        {
            string text = LayoutGuide.Text("", @"D:\PUB\OpenLoop\src\openloop", @"C:\Apps\OpenLoop");

            Assert.Contains(@"D:\PUB\OpenLoop\src\openloop\.openloop\tmp", text);
            Assert.DoesNotContain("来源会话工作区", text);
        }

        [Fact]
        public void Text_is_empty_without_a_source_root()
            => Assert.Equal("", LayoutGuide.Text(@"D:\PUB\OpenLoop", ""));
    }
}
