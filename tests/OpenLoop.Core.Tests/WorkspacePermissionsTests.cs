using OpenLoop.Core.Store;
using Xunit;

namespace OpenLoop.Core.Tests;

/// <summary>工作区级审批豁免的读写与损坏兜底：侧栏详情页两个开关只落本工作区。</summary>
public sealed class WorkspacePermissionsTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-workspace-permissions", Guid.NewGuid().ToString("N"));

    public WorkspacePermissionsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Get_WithoutFile_RequiresApproval()
    {
        Assert.Equal((false, false), WorkspacePermissions.Get(_root));
        Assert.Equal((false, false), WorkspacePermissions.Get(""));
    }

    [Fact]
    public void Set_RoundTrips()
    {
        WorkspacePermissions.Set(_root, outside: true, sensitive: false);
        Assert.Equal((true, false), WorkspacePermissions.Get(_root));

        WorkspacePermissions.Set(_root, outside: false, sensitive: true);
        Assert.Equal((false, true), WorkspacePermissions.Get(_root));
    }

    [Fact]
    public void Get_CorruptFile_FallsBackToApproval()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".openloop"));
        File.WriteAllText(WorkspacePermissions.PathFor(_root), "{ half");
        Assert.Equal((false, false), WorkspacePermissions.Get(_root));
    }
}
