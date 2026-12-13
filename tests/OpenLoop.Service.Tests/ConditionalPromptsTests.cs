using OpenLoop.Service.Worker;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 与宿主配置相关的条件提示：协作与安全回顾只在开启时注入，关掉不出现，
    /// 避免「用不上却常驻」的废知识挤占每个会话的上下文。
    /// </summary>
    public sealed class ConditionalPromptsTests
    {
        [Fact]
        public void Findings_section_only_when_enabled()
        {
            string text = ConditionalPrompts.Text(collab: false, securityReview: false, findings: true);
            Assert.Contains("问题记账", text);
            Assert.Contains("RecordRegression", text);
        }

        [Fact]
        public void Security_review_needs_findings_because_it_writes_entries()
        {
            // 记账关掉时安全回顾的结论无处落账，这段提示也不再注入
            string text = ConditionalPrompts.Text(collab: false, securityReview: true, findings: false);
            Assert.Equal("", text);

            string both = ConditionalPrompts.Text(collab: false, securityReview: true, findings: true);
            Assert.Contains("安全回顾", both);
        }

        [Fact]
        public void Nothing_is_injected_when_both_are_off()
        {
            Assert.Equal("", ConditionalPrompts.Text(collab: false, securityReview: false));
        }

        [Fact]
        public void Collab_only_when_enabled()
        {
            string text = ConditionalPrompts.Text(collab: true, securityReview: false);
            Assert.Contains("协作会话", text);
            Assert.Contains("发起方启动协作后不再自己动手", text);
            Assert.DoesNotContain("安全回顾", text);
        }

        [Fact]
        public void Security_review_only_when_enabled()
        {
            string text = ConditionalPrompts.Text(collab: false, securityReview: true, findings: true);
            Assert.Contains("安全回顾", text);
            Assert.Contains("RecordFinding", text);
            Assert.DoesNotContain("协作会话", text);
        }

        [Fact]
        public void Both_sections_when_both_are_on()
        {
            string text = ConditionalPrompts.Text(collab: true, securityReview: true, findings: true);
            Assert.Contains("协作会话", text);
            Assert.Contains("安全回顾", text);
        }

        [Fact]
        public void Append_keeps_existing_appendix_and_is_idempotent_when_off()
        {
            Assert.Equal("已有分节", ConditionalPrompts.Append("已有分节", false, false));

            string joined = ConditionalPrompts.Append("已有分节", true, false);
            Assert.StartsWith("已有分节", joined);
            Assert.Contains("协作会话", joined);
        }

        [Fact]
        public void Append_works_with_empty_appendix()
        {
            string text = ConditionalPrompts.Append(null, false, true, findings: true);
            Assert.StartsWith("## 问题记账", text);
            Assert.Contains("安全回顾", text);
        }
    }
}
