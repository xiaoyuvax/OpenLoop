using OpenLoop.Core.Store;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class LedgerCleanupTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-ledger-cleanup", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static long FileBytes(string path) => new FileInfo(path).Length;

    [Fact]
    public void Plan_counts_only_dropped_and_reports_bytes()
    {
        string dropped = FindingsLog.Append(_root, "删掉的观察");
        string kept = FindingsLog.Append(_root, "留着的观察");
        FindingTriage.Append(_root, dropped, FindingTriage.Dropped, note: "用户删除", by: "user");
        FindingTriage.Append(_root, kept, FindingTriage.Done, note: "修好");

        long findingsBefore = FileBytes(FindingsLog.FilePath(_root));
        long triageBefore = FileBytes(FindingTriage.FilePath(_root));

        var plan = LedgerCleanup.Plan(_root);

        var item = Assert.Single(plan.Items);
        Assert.Equal(dropped, item.Id);
        Assert.True(item.Bytes > 0);
        Assert.Equal(findingsBefore, plan.FindingsBytes);
        Assert.Equal(triageBefore, plan.TriageBytes);
        // 盘点只读：文件大小没变
        Assert.Equal(findingsBefore, FileBytes(FindingsLog.FilePath(_root)));
        Assert.Equal(triageBefore, FileBytes(FindingTriage.FilePath(_root)));
    }

    [Fact]
    public void Apply_removes_dropped_lines_from_both_ledgers()
    {
        string dropped = FindingsLog.Append(_root, "删掉的观察");
        string kept = FindingsLog.Append(_root, "留着的观察");
        FindingTriage.Append(_root, dropped, FindingTriage.Dropped, note: "用户删除", by: "user");
        FindingTriage.Append(_root, kept, FindingTriage.Done, note: "修好");

        long findingsBefore = FileBytes(FindingsLog.FilePath(_root));
        long triageBefore = FileBytes(FindingTriage.FilePath(_root));

        var result = LedgerCleanup.Apply(_root);

        long findingsAfter = FileBytes(FindingsLog.FilePath(_root));
        long triageAfter = FileBytes(FindingTriage.FilePath(_root));

        Assert.Equal(1, result.Removed);
        Assert.Equal((findingsBefore - findingsAfter) + (triageBefore - triageAfter), result.FreedBytes);
        Assert.True(findingsAfter < findingsBefore);
        Assert.True(triageAfter < triageBefore);

        var remaining = Assert.Single(FindingsLog.Read(_root));
        Assert.Equal(kept, remaining.Id);
        Assert.DoesNotContain(FindingTriage.Read(_root), r => r.Id == dropped);
        Assert.Equal(FindingTriage.Done, FindingTriage.StatusOf(_root, kept));

        // 清完再盘点：没有可清理条目，账本还能正常读
        Assert.Empty(LedgerCleanup.Plan(_root).Items);
        Assert.Equal(0, LedgerCleanup.Apply(_root).Removed);
    }

    [Fact]
    public void Apply_keeps_entries_whose_latest_status_is_not_dropped()
    {
        string id = FindingsLog.Append(_root, "先删又重开");
        FindingTriage.Append(_root, id, FindingTriage.Dropped, note: "用户删除");
        FindingTriage.Append(_root, id, FindingTriage.Open, target: FindingTriage.Source, note: "重新打开");

        Assert.Empty(LedgerCleanup.Plan(_root).Items);
        Assert.Equal(0, LedgerCleanup.Apply(_root).Removed);
        Assert.Single(FindingsLog.Read(_root));
        Assert.Equal(2, FindingTriage.Read(_root).Count);
    }

    [Fact]
    public void Empty_workspace_plan_is_empty_and_apply_writes_nothing()
    {
        string empty = Path.Combine(_root, "empty");

        var plan = LedgerCleanup.Plan(empty);

        Assert.Empty(plan.Items);
        Assert.Equal(0, plan.TotalBytes);
        Assert.Equal(0, LedgerCleanup.Apply(empty).Removed);
        Assert.False(Directory.Exists(Path.Combine(empty, ".openloop")));
    }

    [Fact]
    public void PlanMany_collects_dropped_from_every_workspace_and_tags_them()
    {
        string a = Path.Combine(_root, "ws-a");
        string b = Path.Combine(_root, "ws-b");
        string droppedA = FindingsLog.Append(a, "A 删掉的");
        string droppedB = FindingsLog.Append(b, "B 删掉的");
        string keptB = FindingsLog.Append(b, "B 留着的");
        FindingTriage.Append(a, droppedA, FindingTriage.Dropped, note: "用户删除", by: "user");
        FindingTriage.Append(b, droppedB, FindingTriage.Dropped, note: "用户删除", by: "user");
        FindingTriage.Append(b, keptB, FindingTriage.Done, note: "修好");

        var plan = LedgerCleanup.PlanMany([a, b, a]);

        Assert.Equal(2, plan.Count);
        Assert.Equal(droppedB, plan.Items[0].Id);   // 按 at 倒序，后写的那条在前
        Assert.Contains(plan.Items, item => item.Id == droppedA && item.Workspace == a);
        Assert.Contains(plan.Items, item => item.Id == droppedB && item.Workspace == b);
        Assert.DoesNotContain(plan.Items, item => item.Id == keptB);
    }

    [Fact]
    public void PlanMany_skips_unreadable_workspaces_and_keeps_the_rest()
    {
        string good = Path.Combine(_root, "good");
        string dropped = FindingsLog.Append(good, "删掉的观察");
        FindingTriage.Append(good, dropped, FindingTriage.Dropped, note: "用户删除", by: "user");

        // 不存在的目录、空字符串都不该让整次盘点失败
        var plan = LedgerCleanup.PlanMany([Path.Combine(_root, "missing"), "", good]);

        var item = Assert.Single(plan.Items);
        Assert.Equal(dropped, item.Id);
        Assert.Equal(good, item.Workspace);
        Assert.False(Directory.Exists(Path.Combine(_root, "missing", ".openloop")));
    }

    [Fact]
    public void ApplyMany_cleans_each_workspace_and_reports_totals()
    {
        string a = Path.Combine(_root, "ws-a");
        string b = Path.Combine(_root, "ws-b");
        string droppedA = FindingsLog.Append(a, "A 删掉的");
        string droppedB = FindingsLog.Append(b, "B 删掉的");
        string keptB = FindingsLog.Append(b, "B 留着的");
        FindingTriage.Append(a, droppedA, FindingTriage.Dropped, note: "用户删除", by: "user");
        FindingTriage.Append(b, droppedB, FindingTriage.Dropped, note: "用户删除", by: "user");
        FindingTriage.Append(b, keptB, FindingTriage.Done, note: "修好");

        var result = LedgerCleanup.ApplyMany([a, b]);

        Assert.Equal(2, result.Removed);
        Assert.True(result.FreedBytes > 0);
        Assert.Empty(FindingsLog.Read(a));
        var remaining = Assert.Single(FindingsLog.Read(b));
        Assert.Equal(keptB, remaining.Id);
        Assert.Equal(FindingTriage.Done, FindingTriage.StatusOf(b, keptB));
        Assert.Empty(LedgerCleanup.PlanMany([a, b]).Items);
        Assert.Equal(0, LedgerCleanup.ApplyMany([a, b]).Removed);
    }
}
