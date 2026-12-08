using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;
using Xunit;

namespace OpenLoop.Core.Tests;

/// <summary>
/// ReportHost 的三级投递（§6.3）：宿主工作区存在就直写；不存在投共享投递箱（**不在安装目录凭空造目录**）；
/// 投递箱也写不了才落本工作区，并明确告知未上报。
/// </summary>
public sealed class ReportHostToolTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-report-host", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static Dictionary<string, object> Args(string summary) => new()
    {
        ["summary"] = summary,
        ["target"] = "source",
        ["object"] = "code",
        ["severity"] = "warn"
    };

    [Fact]
    public async Task Writes_directly_when_host_workspace_exists()
    {
        string host = Path.Combine(_root, "host");
        string local = Path.Combine(_root, "local");
        string inbox = Path.Combine(_root, "inbox");
        Directory.CreateDirectory(host);
        Directory.CreateDirectory(local);

        var tool = new ReportHostTool(host, inbox, local);
        var result = await tool.ExecuteAsync(new ToolArgs(Args("直写宿主")), default);

        Assert.True(result.Ok);
        Assert.Contains("已呈递给 OpenLoop 工作区", result.Data);
        Assert.Single(FindingsLog.Read(host));
        // 没走投递箱，也没写本地
        Assert.Empty(HostInbox.Pending(inbox));
        Assert.Empty(FindingsLog.Read(local));
    }

    [Fact]
    public async Task Falls_back_to_inbox_when_host_workspace_is_missing()
    {
        // Bot 成品部署的形状：宿主工作区路径根本不存在
        string host = Path.Combine(_root, "missing-host", "src", "openloop");
        string local = Path.Combine(_root, "local");
        string inbox = Path.Combine(_root, "inbox");
        Directory.CreateDirectory(local);

        var tool = new ReportHostTool(host, inbox, local);
        var result = await tool.ExecuteAsync(new ToolArgs(Args("投递箱")), default);

        Assert.True(result.Ok);
        Assert.Contains("共享投递箱", result.Data);
        // 关键：不在安装目录里凭空造目录
        Assert.False(Directory.Exists(host));
        var pending = HostInbox.Pending(inbox);
        Assert.Single(pending);
        Assert.Equal("投递箱", pending[0].Record.Summary);
        Assert.Equal(local, pending[0].Record.OriginWorkspace);
        Assert.Empty(FindingsLog.Read(local));
    }

    [Fact]
    public async Task Falls_back_to_local_when_inbox_is_unavailable()
    {
        string host = Path.Combine(_root, "missing-host");
        string local = Path.Combine(_root, "local");
        Directory.CreateDirectory(local);

        // inboxDir 传空 = 跳过投递这一级
        var tool = new ReportHostTool(host, inboxDir: "", localWorkspace: local);
        var result = await tool.ExecuteAsync(new ToolArgs(Args("仅本地")), default);

        Assert.True(result.Ok);
        Assert.Contains("仅本地", result.Data);
        Assert.Single(FindingsLog.Read(local));
    }

    [Fact]
    public async Task Missing_summary_is_rejected()
    {
        var tool = new ReportHostTool(Path.Combine(_root, "host"));
        var result = await tool.ExecuteAsync(new ToolArgs(new Dictionary<string, object>()), default);

        Assert.False(result.Ok);
        Assert.Contains("summary", result.Error);
    }
}
