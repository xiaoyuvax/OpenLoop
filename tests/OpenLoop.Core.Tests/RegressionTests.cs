using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class RegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-regression-tests", Guid.NewGuid().ToString("N"));

    public RegressionTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static ToolArgs Args(params (string, object)[] pairs)
        => new(pairs.ToDictionary(p => p.Item1, p => p.Item2));

    [Fact]
    public async Task Record_regression_stays_out_of_triage_queue()
    {
        var result = await new RecordRegressionTool(_root).ExecuteAsync(
            Args(("summary", "换版后确认新页签能打开"), ("evidence", "LedgerForm.cs:40")), default);

        Assert.True(result.Ok, result.Error);
        var finding = Assert.Single(FindingsLog.Read(_root));
        Assert.StartsWith("V-", finding.Id);
        Assert.True(finding.Regression);
        Assert.Contains("V-", result.Data);
        Assert.Equal(FindingTriage.Unknown, finding.Target);
        Assert.Empty(FindingTriage.OpenFindings(_root));
        Assert.Empty(FindingTriage.OpenEntries(_root));

        var entry = Assert.Single(FindingTriage.Entries(_root));
        Assert.Null(entry.Verify);
    }

    [Fact]
    public async Task Classify_keeps_open_and_pass_closes()
    {
        string id = FindingsLog.Append(_root, "换版后确认", regression: true);
        var tool = new MarkFindingTool(_root);

        var classified = await tool.ExecuteAsync(
            Args(("id", id), ("verify", FindingTriage.VerifyPuppet)), default);
        Assert.True(classified.Ok, classified.Error);
        var entry = Assert.Single(FindingTriage.Entries(_root));
        Assert.Equal(FindingTriage.VerifyPuppet, entry.Verify);
        Assert.Equal(FindingTriage.Open, entry.Status);

        var passed = await tool.ExecuteAsync(
            Args(("id", id), ("status", FindingTriage.Verified)), default);
        Assert.True(passed.Ok, passed.Error);
        entry = Assert.Single(FindingTriage.Entries(_root));
        Assert.Equal(FindingTriage.Verified, entry.Status);
        Assert.Equal(FindingTriage.VerifyPassed, entry.Verify);
    }

    [Fact]
    public async Task Verified_is_rejected_for_plain_findings()
    {
        string id = FindingsLog.Append(_root, "普通问题");

        var result = await new MarkFindingTool(_root).ExecuteAsync(
            Args(("id", id), ("status", FindingTriage.Verified)), default);

        Assert.False(result.Ok);
        Assert.Equal(FindingTriage.Open, FindingTriage.StatusOf(_root, id));
    }
}
