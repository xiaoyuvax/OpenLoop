using OpenLoop.Service.Source;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 自愈盘点的纯函数：ilspycmd 列表解析与类型名归一。
    /// 真正的反编译与差集要跑外部进程与整棵源码树，只在运行时做。
    /// </summary>
    public sealed class SourceSelfHealTests
    {
        [Fact]
        public void ParseTypes_keeps_user_types_and_drops_compiler_generated()
        {
            const string output = """
                Class <Module>
                Class <>f__AnonymousType0`4
                Class OpenLoop.Core.Tools.IToolExtensions
                Interface OpenLoop.Core.Tools.ITool
                Enum OpenLoop.Core.Safety.ApprovalKind
                Delegate OpenLoop.Core.Agent.Decide
                """;

            var types = SourceSelfHeal.ParseTypes(output);

            Assert.Equal(
            [
                "OpenLoop.Core.Tools.IToolExtensions",
                "OpenLoop.Core.Tools.ITool",
                "OpenLoop.Core.Safety.ApprovalKind",
                "OpenLoop.Core.Agent.Decide"
            ], types);
        }

        [Theory]
        [InlineData("OpenLoop.A.Program", "Program")]
        [InlineData("OpenLoop.Core.Store.Ledger`1", "Ledger")]
        [InlineData("Outer+Inner", "Inner")]
        [InlineData("Bare", "Bare")]
        public void SimpleName_takes_last_segment_without_generic_arity(string full, string simple)
            => Assert.Equal(simple, SourceSelfHeal.SimpleName(full));
    }
}
