using System.Text.Json;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class SaveCandidateToolTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-savecandidate", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static ToolArgs Args(string note, string featuresJson)
    {
        using var doc = JsonDocument.Parse(featuresJson);
        return new ToolArgs(new Dictionary<string, object>
        {
            ["note"] = note,
            ["features"] = doc.RootElement.Clone()
        });
    }

    [Fact]
    public async Task Valid_features_are_saved_as_candidate_activation()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var baseline = ledger.Current;
        var meta = new CandidateMeta
        {
            Id = "C-tool-1", Status = CandidateStore.StatusDraft,
            ParentVersion = baseline.Version, Version = new VersionNumber(1, 1)
        };
        CandidateStore.WriteMeta(_root, meta);

        var tool = new SaveCandidateTool(_root, "C-tool-1");
        var result = await tool.ExecuteAsync(
            Args("调大重复调用上限", """[{"id":"guard.repeat_call","params":{"enabled":true,"max":12}}]"""), default);

        Assert.True(result.Ok, result.Error);
        var activation = CandidateStore.ReadActivation(_root, "C-tool-1");
        Assert.NotNull(activation);
        Assert.Equal("调大重复调用上限", activation.Note);
        Assert.Contains(activation.Features, f => f.Id == "guard.repeat_call");
        Assert.Equal("调大重复调用上限", CandidateStore.ReadMeta(_root, "C-tool-1").Note);
    }

    [Fact]
    public async Task Out_of_range_params_are_rejected_and_nothing_is_written()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        CandidateStore.WriteMeta(_root, new CandidateMeta
        {
            Id = "C-tool-2", Status = CandidateStore.StatusDraft,
            ParentVersion = ledger.Current.Version, Version = new VersionNumber(1, 1)
        });

        var tool = new SaveCandidateTool(_root, "C-tool-2");
        var result = await tool.ExecuteAsync(
            Args("乱填参数", """[{"id":"guard.connect_retry","params":{"base":1000,"max":3}}]"""), default);

        Assert.False(result.Ok);
        Assert.Contains("超出允许范围", result.Error);
        Assert.Null(CandidateStore.ReadActivation(_root, "C-tool-2"));
    }

    [Fact]
    public async Task Unknown_candidate_placeholder_is_reported()
    {
        Ledger.Open(_root).EnsureInitialized();
        var tool = new SaveCandidateTool(_root, "C-missing");
        var result = await tool.ExecuteAsync(
            Args("x", """[{"id":"guard.repeat_call"}]"""), default);

        Assert.False(result.Ok);
        Assert.Contains("候选占位不存在", result.Error);
    }

    [Fact]
    public void Params_description_lists_allowed_ranges()
    {
        string text = CandidateValidator.ParamsDescription(FeatureCatalog.ConnectRetry);
        Assert.Contains("base ∈ [1, 60]", text);
        Assert.Contains("max ∈ [5, 3600]", text);
        Assert.Contains("value ∈ [1, 64]", CandidateValidator.ParamsDescription(FeatureCatalog.OutputTokenRatio));
    }
}
