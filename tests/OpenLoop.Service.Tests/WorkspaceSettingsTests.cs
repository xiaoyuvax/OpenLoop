using OpenLoop.Service.Config;
using Xunit;

namespace OpenLoop.Service.Tests;

/// <summary>
/// 工作区级 settings 覆盖层（§4.4）：Bot 换模型写工作区那份，不污染全局默认模型。
/// </summary>
public sealed class WorkspaceSettingsTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-workspace-settings", Guid.NewGuid().ToString("N"));
    private readonly string _workspace;

    public WorkspaceSettingsTests()
    {
        _workspace = Path.Combine(_root, "ws");
        Directory.CreateDirectory(_workspace);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Missing_overlay_means_no_override_and_no_directory_created()
    {
        Assert.Null(WorkspaceSettings.Load(_workspace));
        Assert.False(WorkspaceSettings.Exists(_workspace));
        // 只读方法不建目录
        Assert.False(Directory.Exists(Path.Combine(_workspace, ".openloop")));
    }

    [Fact]
    public void Overlay_only_overrides_the_fields_it_sets()
    {
        var global = new AppSettings
        {
            Model = "global/model",
            ReasoningEffort = "low",
            FullAccess = false,
            ReadFileBoost = true
        };

        var overlay = new WorkspaceSettings { Model = "bot/model" };
        var merged = overlay.Apply(global);

        Assert.Equal("bot/model", merged.Model);
        // 没设的字段沿用全局
        Assert.Equal("low", merged.ReasoningEffort);
        Assert.False(merged.FullAccess);
        Assert.True(merged.ReadFileBoost);
        // 全局那份没被改动
        Assert.Equal("global/model", global.Model);
    }

    [Fact]
    public void Saved_overlay_round_trips()
    {
        new WorkspaceSettings
        {
            Model = "bot/model",
            ReasoningEffort = "high",
            OnlyFreeModels = false,
            FullAccess = true
        }.Save(_workspace);

        Assert.True(WorkspaceSettings.Exists(_workspace));

        var loaded = WorkspaceSettings.Load(_workspace);
        Assert.NotNull(loaded);
        Assert.Equal("bot/model", loaded.Model);
        Assert.Equal("high", loaded.ReasoningEffort);
        Assert.False(loaded.OnlyFreeModels);
        Assert.True(loaded.FullAccess);
    }

    [Fact]
    public void Capture_then_apply_preserves_effective_values()
    {
        var effective = new AppSettings
        {
            Model = "m1",
            ReasoningEffort = "medium",
            WebFetchMode = "ask",
            ToolOutputCompress = false
        };

        var captured = WorkspaceSettings.Capture(effective);
        var merged = captured.Apply(new AppSettings());

        Assert.Equal("m1", merged.Model);
        Assert.Equal("medium", merged.ReasoningEffort);
        Assert.Equal("ask", merged.WebFetchMode);
        Assert.False(merged.ToolOutputCompress);
    }

    [Fact]
    public void ModelProps_overlay_overrides_matching_keys_and_keeps_global_keys()
    {
        var global = new AppSettings { Model = "g" };
        global.ModelProps["a"] = new ModelProps { ContextLimit = 1 };
        global.ModelProps["b"] = new ModelProps { ContextLimit = 2 };

        var overlay = new WorkspaceSettings
        {
            ModelProps = new Dictionary<string, ModelProps>
            {
                ["a"] = new ModelProps { ContextLimit = 9 }
            }
        };

        var merged = overlay.Apply(global);

        Assert.Equal(9, merged.ModelProps["a"].ContextLimit);
        Assert.Equal(2, merged.ModelProps["b"].ContextLimit);
        Assert.Equal(1, global.ModelProps["a"].ContextLimit);
        Assert.Equal("g", merged.Model);
    }
}
