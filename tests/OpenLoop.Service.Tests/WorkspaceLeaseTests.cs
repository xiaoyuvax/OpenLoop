using OpenLoop.Service.Shell;
using Xunit;

namespace OpenLoop.Service.Tests;

/// <summary>
/// 工作区租约（§7.1）：只防「同一工作区起两个 Bot」。v4 起正式壳不参与，
/// 所以 kind=shell 的旧记录、别机记录、已死进程的记录都应被接管。
/// </summary>
[Collection("workspace-lease")]
public sealed class WorkspaceLeaseTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-workspace-lease", Guid.NewGuid().ToString("N"));

    public WorkspaceLeaseTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void First_acquire_succeeds_and_writes_owner_file()
    {
        var lease = WorkspaceLease.Acquire(_root, WorkspaceLease.Bot, "日报", out string holder);

        Assert.NotNull(lease);
        Assert.Null(holder);
        Assert.True(File.Exists(WorkspaceLease.PathFor(_root)));
        Assert.Equal(Environment.ProcessId, lease.Pid);
        Assert.Equal(WorkspaceLease.Bot, lease.Kind);
    }

    [Fact]
    public void Reacquire_by_the_same_process_succeeds()
    {
        WorkspaceLease.Acquire(_root, WorkspaceLease.Bot, "日报", out _);
        var again = WorkspaceLease.Acquire(_root, WorkspaceLease.Bot, "日报", out string holder);

        Assert.NotNull(again);
        Assert.Null(holder);
    }

    [Fact]
    public void Stale_shell_record_is_taken_over()
    {
        // v3 时代留下的 kind=shell 记录：v4 起正式壳不再持租约，一律视为残留
        WriteOwner(pid: int.MaxValue, kind: WorkspaceLease.Shell, machine: Environment.MachineName);

        var lease = WorkspaceLease.Acquire(_root, WorkspaceLease.Bot, "日报", out string holder);

        Assert.NotNull(lease);
        Assert.Null(holder);
        Assert.Equal(WorkspaceLease.Bot, lease.Kind);
    }

    [Fact]
    public void Lease_from_another_machine_is_taken_over()
    {
        // 跨机器没有共享 pid 命名空间：别机的记录一律算残留
        WriteOwner(pid: Environment.ProcessId, kind: WorkspaceLease.Bot, machine: "OTHER-PC");

        var lease = WorkspaceLease.Acquire(_root, WorkspaceLease.Bot, "日报", out string holder);

        Assert.NotNull(lease);
        Assert.Null(holder);
    }

    [Fact]
    public void Dead_pid_is_taken_over()
    {
        WriteOwner(pid: int.MaxValue, kind: WorkspaceLease.Bot, machine: Environment.MachineName);

        var lease = WorkspaceLease.Acquire(_root, WorkspaceLease.Bot, "日报", out string holder);

        Assert.NotNull(lease);
        Assert.Null(holder);
    }

    [Fact]
    public void Release_removes_the_owner_file()
    {
        WorkspaceLease.Acquire(_root, WorkspaceLease.Bot, "日报", out _);
        WorkspaceLease.Release(_root);

        Assert.False(File.Exists(WorkspaceLease.PathFor(_root)));
    }

    private void WriteOwner(int pid, string kind, string machine)
    {
        string path = WorkspaceLease.PathFor(_root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string json = $$"""
        {
          "kind": "{{kind}}",
          "pid": {{pid}},
          "name": "旧壳",
          "machine": "{{machine}}",
          "since": "{{DateTimeOffset.Now:O}}",
          "heartbeat": "{{DateTimeOffset.Now:O}}"
        }
        """;
        File.WriteAllText(path, json);
    }
}
