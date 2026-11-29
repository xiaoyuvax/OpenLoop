using OpenLoop.Core.Store;
using Xunit;

namespace OpenLoop.Core.Tests;

/// <summary>工作区可读名：默认文件夹名，重名上溯；host 与 /report 类型前缀是保留名。</summary>
public sealed class WorkspaceNamesTests
{
    private static string Full(string path) => Path.GetFullPath(path);

    [Fact]
    public void Map_uses_folder_names_and_disambiguates_duplicates()
    {
        string root = Path.Combine(Path.GetTempPath(), "openloop-names", Guid.NewGuid().ToString("N"));
        string oldMan = Path.Combine(root, "old", "veniceman");
        string newMan = Path.Combine(root, "new", "veniceman");
        string other = Path.Combine(root, "proj");

        var map = WorkspaceNames.Map([oldMan, newMan, other]);

        Assert.Equal("old/veniceman", map[Full(oldMan)]);
        Assert.Equal("new/veniceman", map[Full(newMan)]);
        Assert.Equal("proj", map[Full(other)]);
    }

    [Fact]
    public void Map_reserves_host_and_type_prefixes()
    {
        string root = Path.Combine(Path.GetTempPath(), "openloop-names", Guid.NewGuid().ToString("N"));
        string host = Path.Combine(root, "a", "host");
        string code = Path.Combine(root, "b", "code");

        var map = WorkspaceNames.Map([host, code]);

        Assert.Equal("a/host", map[Full(host)]);
        Assert.Equal("b/code", map[Full(code)]);
    }

    [Fact]
    public void Resolve_accepts_host_and_unique_names()
    {
        string root = Path.Combine(Path.GetTempPath(), "openloop-names", Guid.NewGuid().ToString("N"));
        string host = Path.Combine(root, "openloop");
        string other = Path.Combine(root, "other");

        Assert.Equal(Full(host), WorkspaceNames.Resolve("host", [host, other], host));
        Assert.Equal(Full(other), WorkspaceNames.Resolve("other", [host, other], host));
        Assert.Null(WorkspaceNames.Resolve("missing", [host, other], host));
        Assert.Null(WorkspaceNames.Resolve("host", [host], ""));
    }
}
