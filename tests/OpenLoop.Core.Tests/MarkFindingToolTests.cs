using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class MarkFindingToolTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-mark-tests", Guid.NewGuid().ToString("N"));

    public MarkFindingToolTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static ToolArgs Args(params (string, object)[] pairs)
        => new(pairs.ToDictionary(p => p.Item1, p => p.Item2));

    [Fact]
    public async Task Triage_only_records_direction_and_keeps_item_open()
    {
        string id = FindingsLog.Append(_root, "行高算错", target: FindingTriage.Unknown);
        var tool = new MarkFindingTool(_root);

        var result = await tool.ExecuteAsync(
            Args(("id", id), ("target", "source"), ("note", "壳里算的行高")), default);

        Assert.True(result.Ok, result.Error);
        var entry = Assert.Single(FindingTriage.Entries(_root));
        Assert.Equal(FindingTriage.Source, entry.Target);
        Assert.Equal(FindingTriage.Open, entry.Status);
        Assert.Single(FindingTriage.OpenEntries(_root));
    }

    [Fact]
    public async Task Status_only_still_defaults_to_done()
    {
        string id = FindingsLog.Append(_root, "修好了", target: FindingTriage.Source);

        await new MarkFindingTool(_root).ExecuteAsync(Args(("id", id)), default);

        Assert.Equal(FindingTriage.Done, FindingTriage.StatusOf(_root, id));
        Assert.Empty(FindingTriage.OpenEntries(_root));
    }

    [Fact]
    public async Task Frozen_regression_allows_classification_tags_but_rejects_results()
    {
        string id = FindingsLog.Append(_root, "换版后核验", regression: true, verifyVersion: "9.0.0");
        var tool = new MarkFindingTool(_root, runningVersion: "1.0.0");

        // 分类标签（第 1/2 轮：verifyKind / verifyGate、第 3 轮：verify=manual|puppet）冻结期间放行，且不推进状态
        var kind = await tool.ExecuteAsync(Args(("id", id), ("verifyKind", FindingTriage.VerifyKindVisual)), default);
        Assert.True(kind.Ok, kind.Error);
        var gate = await tool.ExecuteAsync(Args(("id", id), ("verifyGate", FindingTriage.VerifyGateVersion)), default);
        Assert.True(gate.Ok, gate.Error);
        var classify = await tool.ExecuteAsync(Args(("id", id), ("verify", FindingTriage.VerifyPuppet)), default);
        Assert.True(classify.Ok, classify.Error);
        var entry = Assert.Single(FindingTriage.Entries(_root), e => e.Finding.Regression);
        Assert.Equal(FindingTriage.Open, entry.Status);
        Assert.Equal(FindingTriage.VerifyPuppet, entry.Verify);
        Assert.Equal(FindingTriage.VerifyKindVisual, entry.VerifyKind);
        Assert.Equal(FindingTriage.VerifyGateVersion, entry.VerifyGate);

        // 纯 note / target 回写也不推状态
        var noteOnly = await tool.ExecuteAsync(Args(("id", id), ("note", "只记一句")), default);
        Assert.True(noteOnly.Ok, noteOnly.Error);
        Assert.Equal(FindingTriage.Open, FindingTriage.StatusOf(_root, id));

        // 结果回写仍拒：status=verified / done / processing 与 verify=passed/failed
        foreach (var (key, value) in new[] { ("status", "verified"), ("status", "done"), ("status", "processing"), ("verify", "passed"), ("verify", "failed") })
        {
            var rejected = await tool.ExecuteAsync(Args(("id", id), (key, value)), default);
            Assert.False(rejected.Ok, $"{key}={value} 应在冻结期被拒");
        }
        Assert.Equal(FindingTriage.Open, FindingTriage.StatusOf(_root, id));

        // 删除（dropped）= 放弃核验，放行
        var drop = await tool.ExecuteAsync(Args(("id", id), ("status", FindingTriage.Dropped)), default);
        Assert.True(drop.Ok, drop.Error);
        Assert.Equal(FindingTriage.Dropped, FindingTriage.StatusOf(_root, id));
    }

    [Fact]
    public async Task Frozen_comes_from_triage_verifyVersion_when_finding_has_none()
    {
        string id = FindingsLog.Append(_root, "换版后核验", regression: true);
        FindingTriage.Append(_root, id, status: null, verifyVersion: "9.0.0", note: "用户手动设置");
        var tool = new MarkFindingTool(_root, runningVersion: "1.0.0");

        var rejected = await tool.ExecuteAsync(Args(("id", id), ("status", "verified")), default);
        Assert.False(rejected.Ok);
        var tag = await tool.ExecuteAsync(Args(("id", id), ("verify", FindingTriage.VerifyManual)), default);
        Assert.True(tag.Ok, tag.Error);
        var entry = Assert.Single(FindingTriage.Entries(_root), e => e.Finding.Regression);
        Assert.Equal(FindingTriage.Open, entry.Status);
        Assert.Equal(FindingTriage.VerifyManual, entry.Verify);
    }
}
