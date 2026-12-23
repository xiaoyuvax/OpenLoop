using OpenLoop.App;
using Xunit;

namespace OpenLoop.App.Tests
{
    public sealed class CommandArgsTests
    {
        [Theory]
        [InlineData("/new ")]
        [InlineData("/new")]
        [InlineData("/report ")]
        [InlineData("/agentsmd ")]
        [InlineData("/init ")]
        [InlineData("/puppet ")]
        public void Optional_argument_is_not_suggested_before_first_letter(string text)
        {
            Assert.False(CommandArgs.Detect(text, out _));
        }

        [Theory]
        [InlineData("/new h")]
        [InlineData("/report h")]
        [InlineData("/agentsmd g")]
        [InlineData("/puppet c")]
        [InlineData("/tcf ")]
        [InlineData("/. ")]
        [InlineData("/dir ")]
        [InlineData("/ls ")]
        public void Argument_is_suggested_once_typed_or_for_tcf(string text)
        {
            Assert.True(CommandArgs.Detect(text, out _));
        }
    }
}
