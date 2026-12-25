using OpenLoop.Service.Source;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 迭代进度/报告/计划文案的语言：英文界面下不再夹中文（界面语言由设置决定，测试用 LanguageOverride 固定）。
    /// </summary>
    public class IterationTextTests
    {
        private static T WithLanguage<T>(bool english, Func<T> run)
        {
            bool? previous = IterationText.LanguageOverride;
            try
            {
                IterationText.LanguageOverride = english;
                return run();
            }
            finally
            {
                IterationText.LanguageOverride = previous;
            }
        }

        /// <summary>既有测试按中文断言文案：显式固定中文界面，不受本机设置语言影响。</summary>
        public static T InChinese<T>(Func<T> run) => WithLanguage(false, run);

        [Fact]
        public void ReportText_is_english_when_the_ui_language_is_english()
        {
            string text = WithLanguage(true, () => IterationRunner.ReportText(new IterationReport
            {
                Version = "0.2.0",
                At = "2026-11-06T00:00:00+08:00",
                Ok = false,
                RolledBack = true,
                PublishMode = Iteration.AotMode,
                Plan = [new RolePlan("a", "Worker（A）", "0.1.0", "0.2.0", true, "")],
                Steps = [new Iteration.Step("build", true, "ok"), new Iteration.Step("restart a", false, "timeout")]
            }));

            Assert.Contains("Result: failed", text);
            Assert.Contains("Publish mode: Native AOT", text);
            Assert.Contains("Automatically rolled back to the pre-iteration version", text);
            Assert.Contains("Worker (A) 0.1.0 → 0.2.0 (bumped)", text);
            Assert.Contains("Steps: 2 total, 1 ok, 1 failed", text);
            Assert.Contains("✓ Build", text);
            Assert.Contains("✗ Restart A (Worker)", text);
            Assert.DoesNotContain("结果", text);
            Assert.DoesNotContain("步骤", text);
        }

        [Fact]
        public void ProgressLine_and_plan_lines_follow_the_ui_language()
        {
            Assert.Equal("OK Publish A (Worker) versions/a/x",
                WithLanguage(true, () => IterationRunner.ProgressLine("OK publish a versions/a/x")));
            Assert.Equal("FAIL Restart A (Worker) timeout",
                WithLanguage(true, () => IterationRunner.ProgressLine("FAIL restart a timeout")));
            Assert.Equal("plan Worker (A) 0.1.0→0.2.0 bump | Shell 0.1.0→0.2.0 bump",
                WithLanguage(true, () => IterationRunner.ProgressLine("plan Worker（A） 0.1.0→0.2.0 升版 | 壳 0.1.0→0.2.0 升版")));
            Assert.Equal("Failed; rolling back to the pre-iteration version…",
                WithLanguage(true, () => IterationRunner.ProgressLine("失败，回退到迭代前的版本…")));

            // 中文界面保持原文
            Assert.Equal("OK 发布 A（Worker） versions/a/x",
                WithLanguage(false, () => IterationRunner.ProgressLine("OK publish a versions/a/x")));
        }

        [Fact]
        public void Summary_and_step_details_are_translated_line_by_line()
        {
            string summary = WithLanguage(true, () => IterationText.Localize(
                "未提交改动：2 个文件\n  src/a.cs\n最近提交：\n  abc123 init\n工作树干净（按版本号判断）"));

            Assert.Contains("Uncommitted changes: 2 file(s)", summary);
            Assert.Contains("  src/a.cs", summary);
            Assert.Contains("Recent commits:", summary);
            Assert.Contains("  abc123 init", summary);
            Assert.Contains("Worktree clean (judged by version)", summary);
            Assert.DoesNotContain("未提交", summary);

            string detail = WithLanguage(true, () => IterationText.Localize(
                "提示：框架依赖形态的 A/I 需要本机安装 ASP.NET Core 共享框架（Microsoft.AspNetCore.App，Puppet.Core 的内建 Web 服务要用）；只装 .NET Desktop Runtime 的机器会启动失败。改用「自带框架」或「本机 AOT」形态，或给目标机装上 ASP.NET Core Runtime。（本机未检测到该共享框架）"));
            Assert.Contains("framework-dependent A/I needs the ASP.NET Core shared framework", detail);
            Assert.Contains("shared framework not found on this machine", detail);
            Assert.DoesNotContain("共享框架", detail);
        }

        [Fact]
        public void Chinese_ui_keeps_the_original_text_untouched()
        {
            string text = "结果：失败\n步骤：共 2 步，成功 1、失败 1";
            Assert.Equal(text, WithLanguage(false, () => IterationText.Localize(text)));
        }
    }
}
