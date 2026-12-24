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
    public async Task Saved_candidate_marks_its_findings_in_progress_with_candidate_id()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var baseline = ledger.Current;
        string id = FindingsLog.Append(_root, "护栏被误删", target: FindingTriage.Harness, objectKind: "guard");
        FindingTriage.Append(_root, id, FindingTriage.Open, target: FindingTriage.Harness, note: "分诊：harness");
        var meta = new CandidateMeta
        {
            Id = "C-tool-3", Status = CandidateStore.StatusDraft,
            ParentVersion = baseline.Version, Version = new VersionNumber(1, 1), Findings = [id]
        };
        CandidateStore.WriteMeta(_root, meta);

        var tool = new SaveCandidateTool(_root, "C-tool-3");
        var result = await tool.ExecuteAsync(
            Args("调大上限", """[{"id":"guard.repeat_call","params":{"enabled":true,"max":12}}]"""), default);

        Assert.True(result.Ok, result.Error);
        var entry = Assert.Single(FindingTriage.Entries(_root), e => e.Finding.Id == id);
        Assert.Equal(FindingTriage.Processing, entry.Status);
        Assert.Equal("C-tool-3", entry.Batch);
        Assert.Empty(FindingTriage.OpenEntries(_root));
    }

    [Fact]
    public async Task Saved_candidate_inherits_parent_candidate_findings()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var baseline = ledger.Current;
        string first = FindingsLog.Append(_root, "第一条", target: FindingTriage.Harness, objectKind: "guard");
        string second = FindingsLog.Append(_root, "第二条", target: FindingTriage.Harness, objectKind: "guard");
        FindingTriage.Append(_root, first, FindingTriage.Open, target: FindingTriage.Harness);
        FindingTriage.Append(_root, second, FindingTriage.Open, target: FindingTriage.Harness);

        var parentMeta = new CandidateMeta
        {
            Id = "C-tool-4", Status = CandidateStore.StatusDraft,
            ParentVersion = baseline.Version, Version = new VersionNumber(1, 1), Findings = [first]
        };
        var parent = new ActivationRecord
        {
            Version = new VersionNumber(1, 1), At = DateTimeOffset.UtcNow.ToString("O"), By = "loop",
            Features = [new FeatureRef { Id = "guard.repeat_call" }]
        };
        CandidateStore.Save(_root, parent, parentMeta);

        var childMeta = new CandidateMeta
        {
            Id = "C-tool-5", Status = CandidateStore.StatusDraft,
            ParentVersion = new VersionNumber(1, 1), Version = new VersionNumber(1, 2), Findings = [second]
        };
        CandidateStore.WriteMeta(_root, childMeta);

        var tool = new SaveCandidateTool(_root, "C-tool-5");
        var result = await tool.ExecuteAsync(
            Args("补第二条", """[{"id":"guard.repeat_call","params":{"enabled":true,"max":12}}]"""), default);

        Assert.True(result.Ok, result.Error);
        var saved = CandidateStore.ReadMeta(_root, "C-tool-5");
        Assert.Contains(first, saved.Findings);
        Assert.Contains(second, saved.Findings);
        Assert.Equal(FindingTriage.Processing, FindingTriage.StatusOf(_root, first));
    }

    [Fact]
    public void Releasing_stale_candidate_returns_only_its_own_findings_to_open()
    {
        _ = Ledger.Open(_root);
        string mine = FindingsLog.Append(_root, "候选的", target: FindingTriage.Harness, objectKind: "guard");
        string other = FindingsLog.Append(_root, "别的处理会话的", target: FindingTriage.Harness, objectKind: "guard");
        FindingTriage.MarkInCandidate(_root, "C-stale", [mine]);
        FindingTriage.Append(_root, other, FindingTriage.Processing, "C-other", "已启动处理会话");

        FindingTriage.ReleaseFromCandidate(_root, "C-stale", [mine, other]);

        Assert.Equal(FindingTriage.Open, FindingTriage.StatusOf(_root, mine));
        Assert.Equal(FindingTriage.Processing, FindingTriage.StatusOf(_root, other));
    }

    [Fact]
    public async Task Rules_param_registers_new_rule_feature_and_includes_it_in_features()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        CandidateStore.WriteMeta(_root, new CandidateMeta
        {
            Id = "C-tool-rules", Status = CandidateStore.StatusDraft,
            ParentVersion = ledger.Current.Version, Version = new VersionNumber(1, 1)
        });

        using var doc = JsonDocument.Parse("""
            {"note":"收紧读前先写","features":[{"id":"guard.repeat_call","params":{"enabled":true,"max":6}}],
             "rules":[{"name":"读后必写","text":"读文件后立刻落笔，不要再次读同一文件。"}]}
            """);
        var tool = new SaveCandidateTool(_root, "C-tool-rules");
        var result = await tool.ExecuteAsync(new ToolArgs(new Dictionary<string, object>
        {
            ["note"] = "收紧读前先写",
            ["features"] = doc.RootElement.GetProperty("features").Clone(),
            ["rules"] = doc.RootElement.GetProperty("rules").Clone()
        }), default);

        Assert.True(result.Ok, result.Error);
        var activation = CandidateStore.ReadActivation(_root, "C-tool-rules");
        Assert.NotNull(activation);
        string ruleId = activation.Features.Select(f => f.Id).Single(id => id.StartsWith("rule.", StringComparison.Ordinal));
        Assert.NotNull(ledger.FindFeature(ruleId));
        Assert.Contains("读文件后立刻落笔", ledger.FindFeature(ruleId).Payload.GetString());
    }

    [Fact]
    public async Task Rules_with_empty_text_are_rejected_and_nothing_is_written()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        int before = ledger.Features().Count;
        CandidateStore.WriteMeta(_root, new CandidateMeta
        {
            Id = "C-tool-rules-bad", Status = CandidateStore.StatusDraft,
            ParentVersion = ledger.Current.Version, Version = new VersionNumber(1, 1)
        });

        using var doc = JsonDocument.Parse("""[{"name":"空","text":"  "}]""");
        var tool = new SaveCandidateTool(_root, "C-tool-rules-bad");
        var result = await tool.ExecuteAsync(new ToolArgs(new Dictionary<string, object>
        {
            ["note"] = "x",
            ["features"] = doc.RootElement.Clone(),
            ["rules"] = doc.RootElement.Clone()
        }), default);

        Assert.False(result.Ok);
        Assert.Contains("非空", result.Error);
        Assert.Equal(before, ledger.Features().Count);
        Assert.Null(CandidateStore.ReadActivation(_root, "C-tool-rules-bad"));
    }

    [Fact]
    public async Task Prompt_and_agents_are_staged_only_in_eval_mode()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        CandidateStore.WriteMeta(_root, new CandidateMeta
        {
            Id = "C-tool-prompt", Status = CandidateStore.StatusDraft,
            ParentVersion = ledger.Current.Version, Version = new VersionNumber(1, 1)
        });

        using var doc = JsonDocument.Parse("""[{"id":"guard.repeat_call"}]""");
        var tool = new SaveCandidateTool(_root, "C-tool-prompt");
        var rejected = await tool.ExecuteAsync(new ToolArgs(new Dictionary<string, object>
        {
            ["note"] = "x",
            ["features"] = doc.RootElement.Clone(),
            ["prompt"] = "新提示词正文"
        }), default);
        Assert.False(rejected.Ok);
        Assert.Contains("A/B 评测模式", rejected.Error);
        Assert.False(File.Exists(PromptCatalog.CandidatePath(_root, PromptCatalog.SystemKind)));

        HarnessMode.Set(_root, HarnessMode.Eval);
        var accepted = await tool.ExecuteAsync(new ToolArgs(new Dictionary<string, object>
        {
            ["note"] = "改提示词",
            ["features"] = doc.RootElement.Clone(),
            ["prompt"] = "新提示词正文"
        }), default);
        Assert.True(accepted.Ok, accepted.Error);
        Assert.Equal("新提示词正文", File.ReadAllText(PromptCatalog.CandidatePath(_root, PromptCatalog.SystemKind)));
        var activation = CandidateStore.ReadActivation(_root, "C-tool-prompt");
        Assert.Contains(activation.Features, f => f.Id.StartsWith(PromptCatalog.FeaturePrefix, StringComparison.Ordinal));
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
