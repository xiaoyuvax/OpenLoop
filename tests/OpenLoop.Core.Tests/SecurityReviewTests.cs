using OpenLoop.Core.Safety;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class SecurityReviewTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-security-review-tests", Guid.NewGuid().ToString("N"));

    public SecurityReviewTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public async Task RecordFinding_with_security_level_lands_in_security_lane()
    {
        var tool = new RecordFindingTool(_root);
        var result = await tool.ExecuteAsync(new ToolArgs(new()
        {
            ["summary"] = "把 OPENROUTER_API_KEY 打进了命令参数",
            ["security"] = "high",
            ["evidence"] = "trace:T-1"
        }), default);

        Assert.True(result.Ok, result.Error);
        var finding = Assert.Single(FindingsLog.Read(_root));
        Assert.Equal(FindingTriage.SecurityHigh, finding.Security);
        // 安全审查项单列一栏：不参与 harness/source 分诊
        Assert.Equal(FindingTriage.Security, finding.Target);

        var entry = Assert.Single(FindingTriage.Entries(_root));
        Assert.True(entry.Triaged);
        Assert.True(FindingTriage.IsSecurityEntry(entry));
        // 分诊与派单不给安全审查项
        Assert.Empty(FindingTriage.OpenEntries(_root));
    }

    [Fact]
    public async Task RecordFinding_rejects_unknown_security_level()
    {
        var result = await new RecordFindingTool(_root).ExecuteAsync(new ToolArgs(new()
        {
            ["summary"] = "x",
            ["security"] = "critical"
        }), default);

        Assert.False(result.Ok);
        Assert.Empty(FindingsLog.Read(_root));
    }

    [Fact]
    public void Ordinary_findings_stay_out_of_the_security_lane()
    {
        FindingsLog.Append(_root, "行高算错", target: FindingTriage.Source, objectKind: "code");

        var entry = Assert.Single(FindingTriage.Entries(_root));
        Assert.False(FindingTriage.IsSecurityEntry(entry));
        Assert.Null(entry.Finding.Security);
        Assert.Single(FindingTriage.OpenEntries(_root));
    }

    [Theory]
    [InlineData("WriteFile", "path=src/a.cs, content=…", SecuritySignal.Write)]
    [InlineData("EditFile", "path=src/a.cs", SecuritySignal.Write)]
    [InlineData("ManageSkill", "name=ponytail", SecuritySignal.Write)]
    [InlineData("Shell", "argv=[dotnet,build]", SecuritySignal.Shell)]
    [InlineData("RunSkillScript", "name=openui, script=run.ps1", SecuritySignal.Shell)]
    [InlineData("WebFetch", "url=https://example.com/a", SecuritySignal.Network)]
    [InlineData("native:bash", "command=git push origin main", SecuritySignal.Network)]
    public void Classify_maps_tools_to_signals(string tool, string detail, SecuritySignal expected)
    {
        var events = SecurityReview.Classify(_root, tool, detail);

        Assert.Contains(events, e => e.Signal == expected);
        Assert.True(SecurityReview.NeedsReview(events));
    }

    [Fact]
    public void Classify_ignores_read_only_work_inside_the_workspace()
    {
        Assert.Empty(SecurityReview.Classify(_root, "ReadFile", "path=src/a.cs"));
        Assert.Empty(SecurityReview.Classify(_root, "Grep", "pattern=class"));
        Assert.False(SecurityReview.NeedsReview([]));
        Assert.False(SecurityReview.NeedsReview(null));
    }

    [Fact]
    public void Classify_flags_paths_outside_the_workspace()
    {
        string outside = Path.Combine(Path.GetTempPath(), "elsewhere", "secret.txt");

        var events = SecurityReview.Classify(_root, "ReadFile", "path=" + outside);

        var hit = Assert.Single(events);
        Assert.Equal(SecuritySignal.OutsideWorkspace, hit.Signal);
    }

    [Fact]
    public void Review_prompts_forbid_continuing_the_task_and_ask_for_levels()
    {
        var events = SecurityReview.Classify(_root, "WriteFile", "path=.env");

        string prompt = SecurityReview.ReviewPrompt(events);

        Assert.Contains("不要继续原任务", prompt);
        Assert.Contains("RecordFinding", prompt);
        Assert.Contains("high", prompt);
        Assert.Contains("medium", prompt);
        Assert.Contains("low", prompt);

        string notice = SecurityReview.NoticeText([FindingsLog.Read(_root).FirstOrDefault() ?? new FindingRecord
        {
            Id = "F-1", Security = FindingTriage.SecurityMedium, Summary = "残留凭据"
        }]);
        Assert.Contains("安全审查", notice);
    }
}
