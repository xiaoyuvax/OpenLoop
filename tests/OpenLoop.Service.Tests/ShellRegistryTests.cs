using OpenLoop.Service.Shell;
using Xunit;

namespace OpenLoop.Service.Tests;

/// <summary>
/// 在场壳清单（§2.5）：A/I 父壳退出时据此改守护在场的另一个壳；
/// 多壳共用 Puppet 时按 pid 精确找端点。这里只验证登记/摘除/查找的纯逻辑。
/// </summary>
[Collection("shell-registry")]
public sealed class ShellRegistryTests
{
    [Fact]
    public void FindLiveShell_skips_self_and_dead_pids()
    {
        // 只验语义：自己那条不会被选；返回 0 或一个活着的别人 pid。
        int found = ShellRegistry.FindLiveShell("shell");
        Assert.NotEqual(Environment.ProcessId, found);
    }

    [Fact]
    public void PuppetEndpointOf_returns_null_for_unknown_pid()
    {
        Assert.Null(ShellRegistry.PuppetEndpointOf(0));
        Assert.Null(ShellRegistry.PuppetEndpointOf(-1));
    }

    [Fact]
    public void Register_then_read_contains_this_process()
    {
        ShellRegistry.Register("bot", "/tmp/ws", "测试 Bot", "127.0.0.1:9091");
        try
        {
            var entry = ShellRegistry.Read().FirstOrDefault(e => e.Pid == Environment.ProcessId);
            Assert.NotNull(entry);
            Assert.Equal("bot", entry.Kind);
            Assert.Equal("测试 Bot", entry.Name);
            Assert.Equal("127.0.0.1:9091", entry.PuppetEndpoint);
        }
        finally
        {
            ShellRegistry.Unregister();
        }

        Assert.DoesNotContain(ShellRegistry.Read(), e => e.Pid == Environment.ProcessId);
    }
}
