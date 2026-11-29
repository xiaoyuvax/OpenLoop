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

        /// <summary>
        /// 来源会话的工作区不能盖掉本 Loop 会话的工作区：派生会话的工作区由它自己的值决定，
        /// 来源那一行必须明确标成只读的检视对象。
        /// </summary>
        [Fact]
        public void Text_keeps_the_loop_workspace_and_marks_the_source_read_only()
        {
            string text = LayoutGuide.Text(@"D:\PUB\OpenLoop\src\openloop", @"D:\PUB\OpenLoop\src\openloop",
                @"C:\Apps\OpenLoop", sourceWorkspace: @"C:\Users\me\source\repos\VeniceMan");

            Assert.Contains(@"本 Loop 会话工作区 = D:\PUB\OpenLoop\src\openloop", text);
            Assert.Contains(@"来源会话工作区 = C:\Users\me\source\repos\VeniceMan，只读", text);
            Assert.Contains("工作区是只读的检视对象", text);
        }

        [Fact]
        public void Text_flags_a_session_workspace_that_is_not_the_source_root()
        {
            // 旧版本把 /complain 派生的 Loop 会话建在源会话的项目工作区：这种会话要被告知按 OpenLoop 工作区读证据、记 findings
            string text = LayoutGuide.Text(@"C:\Users\me\source\repos\VeniceMan", @"D:\PUB\OpenLoop\src\openloop",
                @"C:\Apps\OpenLoop", sourceWorkspace: @"C:\Users\me\source\repos\VeniceMan");

            Assert.Contains(@"本 Loop 会话工作区 = C:\Users\me\source\repos\VeniceMan", text);
            Assert.Contains("不是源码根", text);
            Assert.Contains("不要往这个项目的账上记", text);
        }

        [Fact]
        public void Text_is_empty_without_a_source_root()
            => Assert.Equal("", LayoutGuide.Text(@"D:\PUB\OpenLoop", ""));
    }
}
