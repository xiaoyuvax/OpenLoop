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
}
