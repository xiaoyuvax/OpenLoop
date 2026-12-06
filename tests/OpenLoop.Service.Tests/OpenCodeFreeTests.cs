using OpenLoop.Service.Models;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>目录里查不到模型时的免费判定兜底：额度耗尽自愈靠它决定要不要叫 ConnMan。</summary>
    public class OpenCodeFreeTests
    {
        [Theory]
        [InlineData("opencode/deepseek-v4.1-flash-free@opencode")]
        [InlineData("opencode/deepseek-v4.1-flash-free")]
        public void Free_model_id_is_free_even_without_catalogue(string model)
            => Assert.True(OpenCodeHub.IsFreeByName(model));

        [Theory]
        [InlineData("opencode/claude-sonnet-4@opencode")]
        [InlineData("opencode/deepseek-v4.1-flash")]
        [InlineData("deepseek-v4.1-flash-free")]
        [InlineData("")]
        public void Paid_or_foreign_model_is_not_free(string model)
            => Assert.False(OpenCodeHub.IsFreeByName(model));
    }
}
