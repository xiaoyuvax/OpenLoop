using OpenLoop.Service.Shell;
using Xunit;

namespace OpenLoop.Service.Tests;

/// <summary>
/// 在场壳清单（§2.5）：A/I 父壳退出时据此改守护在场的另一个壳；
/// 多壳共用 Puppet 时按 pid 精确找端点。这里只验证登记/摘除/查找的纯逻辑。
/// </summary>
[Collection("shell-registry")]
public sealed class ShellRegistryTests : IDisposable
{
    private readonly string _registry = Path.Combine(Path.GetTempPath(), "openloop-shells-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly string _previous;

    public ShellRegistryTests()
    {
        _previous = ShellRegistry.FilePathOverride;
        ShellRegistry.FilePathOverride = _registry;
    }

    public void Dispose()
    {
        ShellRegistry.FilePathOverride = _previous;
        try { File.Delete(_registry); } catch { }
    }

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
    public void LiveEndpoint_skips_excluded_pid_and_self()
    {
        // 壳退出时正是用它决定「发现文件让给谁」：拿到自己就是白让，拿到已死的条目等于没让。
        ShellRegistry.Register("bot", "/tmp/ws", "测试 Bot", "127.0.0.1:9091");
        try
        {
            Assert.NotEqual("127.0.0.1:9091", ShellRegistry.LiveEndpoint("bot", Environment.ProcessId));
            Assert.NotEqual("127.0.0.1:9091", ShellRegistry.LiveEndpoint(null, Environment.ProcessId));
        }
        finally
        {
            ShellRegistry.Unregister();
        }
    }

    [Fact]
    public void Heartbeat_restores_own_entry_after_it_was_cleaned()
    {
        // 正式壳原先只在启动时登记一次：条目过期/被别的壳清理后就从清单里消失，
        // 之后 A/I 与别的壳都再也找不到它。心跳要能把自己那条补回来。
        ShellRegistry.Register("shell", "", "OpenLoop", "127.0.0.1:9095");
        ShellRegistry.Unregister();
        try
        {
            ShellRegistry.Heartbeat("127.0.0.1:9095", "shell", "", "OpenLoop");
            var entry = ShellRegistry.Read().FirstOrDefault(e => e.Pid == Environment.ProcessId);
            Assert.NotNull(entry);
            Assert.Equal("shell", entry.Kind);
            Assert.Equal("127.0.0.1:9095", entry.PuppetEndpoint);
        }
        finally
        {
            ShellRegistry.Unregister();
        }
    }

    [Fact]
    public void IsLiveEndpoint_rejects_unregistered_endpoint()
    {
        Assert.False(ShellRegistry.IsLiveEndpoint(null));
        Assert.False(ShellRegistry.IsLiveEndpoint(""));
        Assert.False(ShellRegistry.IsLiveEndpoint("127.0.0.1:1"));
    }

    [Fact]
    public void PublishShellEndpoint_keeps_a_live_shell_and_lets_formal_shell_take_over_bot()
    {
        // 文件只有一份：Bot 壳不抢活壳的，正式壳可以接管 Bot 壳留下的。
        string file = OpenLoop.Service.Web.PuppetBridge.ShellEndpointFile;
        string backup = null;
        try
        {
            if (File.Exists(file)) backup = File.ReadAllText(file);

            ShellRegistry.Unregister();
            File.WriteAllText(file, "127.0.0.1:9091");
            // 没有活壳登记这个端点（9091 是「已退出的壳」留下的）：任何壳都能写
            OpenLoop.Service.Web.PuppetBridge.PublishShellEndpoint("127.0.0.1:9092", "bot");
            Assert.Equal("127.0.0.1:9092", File.ReadAllText(file).Trim());

            // 现在 9092 是本进程（bot）登记的活壳端点：另一个 bot 不能抢
            ShellRegistry.Register("bot", "/tmp/ws", "测试 Bot", "127.0.0.1:9092");
            OpenLoop.Service.Web.PuppetBridge.PublishShellEndpoint("127.0.0.1:9093", "bot");
            Assert.Equal("127.0.0.1:9092", File.ReadAllText(file).Trim());

            // 正式壳可以接管 bot 占着的那份
            OpenLoop.Service.Web.PuppetBridge.PublishShellEndpoint("127.0.0.1:9094", "shell");
            Assert.Equal("127.0.0.1:9094", File.ReadAllText(file).Trim());
        }
        finally
        {
            ShellRegistry.Unregister();
            if (backup != null) File.WriteAllText(file, backup);
            else if (File.Exists(file)) File.Delete(file);
        }
    }

    [Fact]
    public void PickEndpoint_prefers_parent_then_live_shell_over_a_dead_file()
    {
        // 取值顺序是纯函数（不碰共享的 puppet.endpoint 文件：运行中的壳会不停改写它）。
        // 现场 F-ddaee96c：Bot 被强杀后文件停在死端口，清单里还有活壳——必须按清单走。
        Assert.Equal("127.0.0.1:9090",
            OpenLoop.Service.Web.PuppetBridge.PickEndpoint("127.0.0.1:9092", null, null, null, 0, "127.0.0.1:9090", false));
        // 父壳端点最优先（按 pid 精确取，不受发现文件影响）
        Assert.Equal("127.0.0.1:9091",
            OpenLoop.Service.Web.PuppetBridge.PickEndpoint("127.0.0.1:9092", "127.0.0.1:9091", null, null, 6148,
                "127.0.0.1:9090", false));
        // 文件里那份确实是活壳的：照它用
        Assert.Equal("127.0.0.1:9092",
            OpenLoop.Service.Web.PuppetBridge.PickEndpoint("127.0.0.1:9092", null, null, null, 0, "127.0.0.1:9090", true));
        // 壳自己：用自己的监听地址
        Assert.Equal("127.0.0.1:9093",
            OpenLoop.Service.Web.PuppetBridge.PickEndpoint("127.0.0.1:9092", null, null, "127.0.0.1:9093", 0,
                "127.0.0.1:9090", true));
        // 全都空：退回文件里那份（宁可照它试也别报「壳未运行」）
        Assert.Equal("127.0.0.1:9097",
            OpenLoop.Service.Web.PuppetBridge.PickEndpoint("127.0.0.1:9097", null, null, null, 0, null, false));
        Assert.Null(OpenLoop.Service.Web.PuppetBridge.PickEndpoint(null, null, null, null, 0, null, false));
    }

    [Fact]
    public void PickHandOver_replaces_a_dead_endpoint_with_a_live_shell()
    {
        // Bot 被强杀后文件停在死端口：让渡要把活壳端点写回去，不能因为「文件存在」就跳过（F-ddaee96c）。
        Assert.Equal("127.0.0.1:9098",
            OpenLoop.Service.Web.PuppetBridge.PickHandOver("127.0.0.1:1", false, "127.0.0.1:9098", "127.0.0.1:9099"));
        // 文件里那份仍是活壳的：不动
        Assert.Null(OpenLoop.Service.Web.PuppetBridge.PickHandOver("127.0.0.1:9090", true,
            "127.0.0.1:9098", "127.0.0.1:9099"));
        // 只有 Bot 壳活着：让给任意活壳
        Assert.Equal("127.0.0.1:9099",
            OpenLoop.Service.Web.PuppetBridge.PickHandOver("127.0.0.1:1", false, null, "127.0.0.1:9099"));
        // 没有别的活壳：什么都不写
        Assert.Null(OpenLoop.Service.Web.PuppetBridge.PickHandOver("127.0.0.1:1", false, null, null));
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

    [Fact]
    public void WebEndpoint_is_registered_looked_up_and_preserved_by_heartbeat()
    {
        Assert.Null(ShellRegistry.WebEndpointOf(0));
        Assert.Null(ShellRegistry.WebEndpointOf(-1));

        ShellRegistry.Register("shell", "", "OpenLoop", "127.0.0.1:9090", "127.0.0.1:9190");
        try
        {
            var entry = ShellRegistry.Read().FirstOrDefault(e => e.Pid == Environment.ProcessId);
            Assert.NotNull(entry);
            Assert.Equal("127.0.0.1:9190", entry.WebEndpoint);
            Assert.Equal("127.0.0.1:9190", ShellRegistry.WebEndpointOf(Environment.ProcessId));
            Assert.True(ShellRegistry.IsLiveWebEndpoint("127.0.0.1:9190"));

            // 现有 4 参数心跳不带 WebEndpoint 时保留已登记的值
            ShellRegistry.Heartbeat("127.0.0.1:9090", "shell", "", "OpenLoop");
            Assert.Equal("127.0.0.1:9190", ShellRegistry.WebEndpointOf(Environment.ProcessId));

            ShellRegistry.Heartbeat(null, null, null, null, "127.0.0.1:9191");
            Assert.Equal("127.0.0.1:9191", ShellRegistry.WebEndpointOf(Environment.ProcessId));
        }
        finally
        {
            ShellRegistry.Unregister();
        }

        Assert.Null(ShellRegistry.WebEndpointOf(Environment.ProcessId));
        Assert.False(ShellRegistry.IsLiveWebEndpoint("127.0.0.1:9190"));
    }

    [Fact]
    public void InstanceName_separates_formal_shell_from_bots()
    {
        // 多壳同时在场时实例名不能重复（DESIGN-BOT-MODE §2.6 第 3 条）
        Assert.Equal("MainForm", ShellRegistry.InstanceName("shell", "OpenLoop"));
        Assert.Equal("MainForm", ShellRegistry.InstanceName(null, null));
        Assert.Equal("Bot-测试 Bot", ShellRegistry.InstanceName("bot", " 测试 Bot "));
        Assert.Equal("Bot-bot", ShellRegistry.InstanceName("bot", ""));
    }
}
