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

        // IsFree 依赖私有静态 _models，测试进程里目录恒为空：正好覆盖「目录未命中 → 按名兜底」的主路径。
        [Theory]
        [InlineData("opencode/deepseek-v4.1-flash-free@opencode")]
        [InlineData("opencode/deepseek-v4.1-flash-free")]
        public void IsFree_falls_back_to_name_when_catalogue_empty(string model)
            => Assert.True(OpenCodeHub.IsFree(model));

        [Theory]
        [InlineData("opencode/claude-sonnet-4@opencode")]
        [InlineData("opencode/deepseek-v4.1-flash")]
        public void IsFree_is_false_when_catalogue_empty_and_name_not_free(string model)
            => Assert.False(OpenCodeHub.IsFree(model));
    }
}
