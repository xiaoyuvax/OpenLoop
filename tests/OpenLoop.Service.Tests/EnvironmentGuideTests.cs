using OpenLoop.Service.Source;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 环境自足：缺口写进系统提示词与开场宿主提示，且不替用户做补救动作。
    /// 只测纯函数（不跑 git、不打网络）。源码类缺口只对 OpenLoop 自身工作区成立。
    /// </summary>
    public class EnvironmentGuideTests
    {
        private static string OwnWorkspace => SourceSync.SourceRoot;
        private static readonly string OtherWorkspace = Path.Combine(Path.GetTempPath(), "env-other-project");

        [Fact]
        public void Healthy_environment_adds_nothing()
        {
            var facts = new EnvironmentFacts
            {
                GitAvailable = true,
                SourceState = SourceState.UpToDate,
                SourceVersion = "0.1.0",
                RunningVersion = "0.1.0"
            };

            Assert.False(facts.HasGap);
            Assert.Equal("", EnvironmentGuide.Text(facts, OwnWorkspace));
            Assert.Equal("", EnvironmentGuide.Notice(facts, OwnWorkspace));
            Assert.True(facts.CanIterate);
            Assert.Equal("", EnvironmentGuide.BlockReason(facts));
        }

        [Fact]
        public void Hard_prerequisites_block_iteration()
        {
            // 缺 git / dotnet SDK / 源码树是硬前提，三条各给一句可复用原因
            Assert.Contains("git", EnvironmentGuide.BlockReason(new EnvironmentFacts { GitAvailable = false }));
            Assert.Contains("dotnet", EnvironmentGuide.BlockReason(new EnvironmentFacts { DotnetAvailable = false }));
            Assert.Contains("源码", EnvironmentGuide.BlockReason(new EnvironmentFacts { SourcePresent = false }));
            Assert.False(new EnvironmentFacts { DotnetAvailable = false }.CanIterate);
            Assert.False(new EnvironmentFacts { SourcePresent = false }.CanIterate);
        }

        [Fact]
        public void Soft_gaps_do_not_block_iteration()
        {
            // 源码过旧 / 拉不下来 / 只有本地副本都能继续迭代，不触发硬阻断
            var facts = new EnvironmentFacts
            {
                SourceState = SourceState.Older,
                SourceUnavailable = true,
                PushBlocked = true
            };
            Assert.True(facts.CanIterate);
            Assert.Equal("", EnvironmentGuide.BlockReason(facts));
        }

        [Fact]
        public void Missing_git_asks_the_user_to_install_it()
        {
            var facts = new EnvironmentFacts { GitAvailable = false, GitDetail = "找不到 git" };

            string text = EnvironmentGuide.Text(facts, OwnWorkspace);
            Assert.Contains("# 环境自足", text);
            Assert.Contains("装 git", text);
            // 不能让 agent 自己装：要求先问用户、且不改系统环境
            Assert.Contains("不要自己下载安装包", text);
            Assert.Contains("【环境自足】", EnvironmentGuide.Notice(facts, OwnWorkspace));

            // 用户项目工作区也依赖 git（撤回/版本溯源），照样提示
            Assert.Contains("装 git", EnvironmentGuide.Text(facts, OtherWorkspace));
        }

        [Fact]
        public void Older_source_offers_both_options_and_waits_for_the_user()
        {
            var facts = new EnvironmentFacts
            {
                SourceState = SourceState.Older,
                SourceVersion = "0.1.0",
                RunningVersion = "0.2.0"
            };

            string text = EnvironmentGuide.Text(facts, OwnWorkspace);
            Assert.Contains("保持现状", text);
            Assert.Contains("反编译", text);
            Assert.Contains("token", text);
            Assert.Contains("不要自己动手反编译", text);
        }

        [Fact]
        public void Source_gaps_do_not_leak_into_other_workspaces()
        {
            var facts = new EnvironmentFacts
            {
                SourceState = SourceState.Older,
                SourceVersion = "0.1.0",
                RunningVersion = "0.2.0",
                SourceUnavailable = true,
                SourceDetail = "读不到源码版本",
                PushBlocked = true,
                PushDetail = "没有配置远端（origin）"
            };

            // 用户项目工作区里说「源码过旧 / 拉不下来 / 只有本地副本」是纯噪音：一句都不该出现
            Assert.Equal("", EnvironmentGuide.Text(facts, OtherWorkspace));
            Assert.Equal("", EnvironmentGuide.Notice(facts, OtherWorkspace));
            Assert.Contains("源码版本", EnvironmentGuide.Text(facts, OwnWorkspace));

            // 拉不下来与只有本地副本只进提示词、不进开场提示（第 3 条要静默）
            string notice = EnvironmentGuide.Notice(facts, OwnWorkspace);
            Assert.Contains("源码版本", notice);
            Assert.DoesNotContain("拉不下来", notice);
            Assert.DoesNotContain("只有本地副本", notice);
        }

        [Fact]
        public void Unavailable_source_keeps_the_binary_running()
        {
            var facts = new EnvironmentFacts { SourceUnavailable = true, SourceDetail = "克隆失败：timeout" };

            string text = EnvironmentGuide.Text(facts, OwnWorkspace);
            Assert.Contains("二进制照常运行", text);
            Assert.Contains("迭代", text);
            Assert.Contains("不要反复重试", text);
        }

        [Fact]
        public void Local_only_repo_warns_that_push_does_nothing()
        {
            var facts = new EnvironmentFacts
            {
                PushBlocked = true,
                PushDetail = "origin 指向官方仓库 https://github.com/xiaoyuvax/OpenLoop.git，非作者没有推送权限"
            };

            string text = EnvironmentGuide.Text(facts, OwnWorkspace);
            Assert.Contains("只有本地副本", text);
            Assert.Contains("推送", text);
            Assert.Contains("自己的远程仓库", text);
        }
    }
}
