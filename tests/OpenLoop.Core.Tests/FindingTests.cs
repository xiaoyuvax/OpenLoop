using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class FindingTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-finding-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Theory]
    [InlineData("/report 改模型后按钮仍显示旧值", "unknown", "other", "改模型后按钮仍显示旧值")]
    [InlineData("harness 思考链闪现太快", "harness", "other", "思考链闪现太快")]
    [InlineData("prompt 输出规则太啰嗦", "harness", "prompt", "输出规则太啰嗦")]
    [InlineData("code ChatFlow 行高算错", "source", "code", "ChatFlow 行高算错")]
    [InlineData("harness", "unknown", "other", "harness")]
    public void Report_prefix_selects_target_and_object(
        string text, string target, string objectKind, string summary)
    {
        var parsed = FindingTriage.ParseReport(text);

        Assert.Equal(target, parsed.Target);
        Assert.Equal(objectKind, parsed.ObjectKind);
        Assert.Equal(summary, parsed.Summary);
    }

    [Fact]
    public void Append_reads_back_and_legacy_line_still_opens()
    {
        string id = FindingsLog.Append(_root, "新观察", source: "user",
            target: FindingTriage.Source, objectKind: "code", severity: "warn");
        string legacyId = "F-legacy";
        File.AppendAllText(FindingsLog.FilePath(_root),
            "{\"id\":\"F-legacy\",\"kind\":\"quality\",\"severity\":\"info\",\"summary\":\"旧行\"}\n");

        var all = FindingsLog.Read(_root);
        Assert.Equal(2, all.Count);
        Assert.Equal(id, all[0].Id);
        Assert.Equal("code", all[0].Object);
        Assert.Equal(legacyId, all[1].Id);
        Assert.Null(all[1].Target);

        Assert.Equal(2, FindingTriage.OpenFindings(_root).Count);
    }

    [Fact]
    public void Append_uses_distinct_prefix_per_kind()
    {
        string plain = FindingsLog.Append(_root, "普通问题");
        string regression = FindingsLog.Append(_root, "换版后确认", regression: true);
        string security = FindingsLog.Append(_root, "安全项", security: FindingTriage.SecurityHigh);

        Assert.StartsWith("F-", plain);
        Assert.StartsWith("V-", regression);
        Assert.StartsWith("S-", security);
    }

    [Fact]
    public void Only_plain_findings_take_part_in_triage()
    {
        string plain = FindingsLog.Append(_root, "普通问题");
        FindingsLog.Append(_root, "换版后确认", regression: true);
        FindingsLog.Append(_root, "安全项", security: FindingTriage.SecurityHigh);

        var entries = FindingTriage.Entries(_root);
        var finding = Assert.Single(entries, FindingTriage.IsFinding);
        Assert.Equal(plain, finding.Finding.Id);
        Assert.Single(entries, e => e.Finding.Regression);
        Assert.Single(entries, FindingTriage.IsSecurityEntry);
        Assert.Single(FindingTriage.OpenEntries(_root));
    }

    [Fact]
    public void Triage_status_is_append_only_and_removes_from_open()
    {
        string id = FindingsLog.Append(_root, "观察");

        FindingTriage.Append(_root, id, FindingTriage.Dispatched, "B-1");
        Assert.Equal(FindingTriage.Dispatched, FindingTriage.StatusOf(_root, id));
        Assert.Empty(FindingTriage.OpenFindings(_root));

        // 再追加一条 open = 重新打开，不覆盖历史
        FindingTriage.Append(_root, id, FindingTriage.Open);
        Assert.Single(FindingTriage.OpenFindings(_root));
        Assert.Equal(2, FindingTriage.Read(_root).Count);
    }

    [Fact]
    public void Triage_direction_survives_targetless_status_updates()
    {
        // 分诊判 source 后，后续不带 target 的 processing/done（处理会话/账本按钮写的）
        // 不能把方向遮蔽回「未分诊」，否则条目会在账本两栏之间跳（2026-11-28 用户报告）
        string id = FindingsLog.Append(_root, "行高算错", target: FindingTriage.Source, objectKind: "code");
        FindingTriage.Append(_root, id, FindingTriage.Open, target: FindingTriage.Source, note: "分诊：源码");

        FindingTriage.Append(_root, id, FindingTriage.Processing, note: "已启动处理会话");
        var entry = Assert.Single(FindingTriage.Entries(_root));
        Assert.True(entry.Triaged);
        Assert.Equal(FindingTriage.Source, entry.Target);
        Assert.Equal(FindingTriage.Processing, entry.Status);

        FindingTriage.Append(_root, id, FindingTriage.Done, note: "修好");
        entry = Assert.Single(FindingTriage.Entries(_root));
        Assert.True(entry.Triaged);
        Assert.Equal(FindingTriage.Source, entry.Target);
        Assert.Equal(FindingTriage.Done, entry.Status);

        // 显式带 target 的改判仍然生效
        FindingTriage.Append(_root, id, FindingTriage.Open, target: FindingTriage.Harness, note: "改判");
        entry = Assert.Single(FindingTriage.Entries(_root));
        Assert.True(entry.Triaged);
        Assert.Equal(FindingTriage.Harness, entry.Target);
    }

    [Fact]
    public void Report_lands_user_finding_without_side_effects()
    {
        var (ok, message) = FindingTriage.Report(_root, "/report prompt 输出规则太啰嗦");

        Assert.True(ok);
        Assert.Contains("F-", message);
        var finding = FindingsLog.Read(_root).Single();
        Assert.Equal("user", finding.Source);
        Assert.Equal(FindingTriage.Harness, finding.Target);
        Assert.Equal("prompt", finding.Object);
        Assert.Single(FindingTriage.OpenFindings(_root));
        // 只落账：报告入口不产生处置记录
        Assert.Empty(FindingTriage.Read(_root));

        Assert.False(FindingTriage.Report(_root, "/report").Ok);
    }

    [Fact]
    public void Dispatch_work_order_lists_source_findings()
    {
        string id = FindingsLog.Append(_root, "行高算错",
            target: FindingTriage.Source, objectKind: "code", suggestion: "重算");
        var finding = FindingsLog.Read(_root).Single(f => f.Id == id);

        string path = FindingTriage.WriteDispatch(_root, "B-1", [finding]);

        Assert.NotNull(path);
        string text = File.ReadAllText(path!);
        Assert.Contains("B-1", text);
        Assert.Contains("行高算错", text);
        Assert.Contains("重算", text);
    }

    [Fact]
    public void Report_can_target_a_named_workspace_or_host()
    {
        string current = Path.Combine(_root, "current");
        string other = Path.Combine(_root, "other");
        string host = Path.Combine(_root, "openloop");
        string[] all = [current, other, host];

        Assert.True(FindingTriage.Report(current, "/report other 行高算错", host, all).Ok);
        Assert.Single(FindingsLog.Read(other));
        Assert.Empty(FindingsLog.Read(current));

        Assert.True(FindingTriage.Report(current, "/report host harness 思考链太快", host, all).Ok);
        var finding = Assert.Single(FindingsLog.Read(host));
        Assert.Equal(FindingTriage.Harness, finding.Target);

        Assert.True(FindingTriage.Report(current, "/report 默认记本工作区", host, all).Ok);
        Assert.Single(FindingsLog.Read(current));
    }

    [Fact]
    public async Task ReportHost_writes_worker_finding_to_openloop_workspace()
    {
        string project = Path.Combine(_root, "project");
        string host = Path.Combine(_root, "openloop");
        // 宿主工作区真实存在时才直写（Bot 成品部署里那个路径不存在，改投投递箱——见 ReportHostToolTests）
        Directory.CreateDirectory(host);
        var tool = new ReportHostTool(host, localWorkspace: project);

        var result = await tool.ExecuteAsync(new ToolArgs(new Dictionary<string, object>
        {
            ["summary"] = "宿主提示词漏了收尾规则",
            ["target"] = "harness",
            ["object"] = "prompt"
        }), default);

        Assert.True(result.Ok, result.Error);
        var finding = Assert.Single(FindingsLog.Read(host));
        Assert.Equal("worker", finding.Source);
        Assert.Equal(FindingTriage.Harness, finding.Target);
        Assert.Equal("prompt", finding.Object);
        Assert.Empty(FindingsLog.Read(project));
    }

    [Fact]
    public async Task ReportHost_rejects_missing_summary_or_host()
    {
        var missing = await new ReportHostTool(Path.Combine(_root, "openloop"))
            .ExecuteAsync(new ToolArgs(new Dictionary<string, object>()), default);
        Assert.False(missing.Ok);

        var noHost = await new ReportHostTool("")
            .ExecuteAsync(new ToolArgs(new Dictionary<string, object> { ["summary"] = "x" }), default);
        Assert.False(noHost.Ok);
    }

    // ── 换版目标版本号（回归核验冻结） ───────────────────────────────

    [Fact]
    public void FrozenByVersion_compares_running_against_target()
    {
        // 无目标 / 读不到运行版本 / 无法解析：都不冻结（宁放行不误冻）
        Assert.False(FindingTriage.FrozenByVersion(null, "1.2.3"));
        Assert.False(FindingTriage.FrozenByVersion("", "1.2.3"));
        Assert.False(FindingTriage.FrozenByVersion("1.2.3", ""));
        Assert.False(FindingTriage.FrozenByVersion("abc", "1.2.3"));

        // 低于目标 → 冻结；等于 / 高于 → 解冻
        Assert.True(FindingTriage.FrozenByVersion("1.2.0", "1.1.9"));
        Assert.False(FindingTriage.FrozenByVersion("1.2.0", "1.2.0"));
        Assert.False(FindingTriage.FrozenByVersion("1.2.0", "1.3.0"));

        // 预发布/构建后缀只取数字点分段比较
        Assert.True(FindingTriage.FrozenByVersion("1.2.0-beta1", "1.1.9"));
        Assert.False(FindingTriage.FrozenByVersion("1.2.0+build5", "1.2.1"));
    }

    [Fact]
    public void VerifyVersion_survives_triage_append_and_is_sticky()
    {
        string id = FindingsLog.Append(_root, "换版后核验", regression: true, verifyVersion: "1.2.0");

        // 落账字段可读
        var entry = Assert.Single(FindingTriage.Entries(_root), e => e.Finding.Regression);
        Assert.Equal("1.2.0", entry.VerifyVersion);

        // triage 追加的 verifyVersion 优先（sticky），可事后设置/更新
        FindingTriage.Append(_root, id, status: null, verifyVersion: "1.3.0", note: "用户手动设置");
        entry = Assert.Single(FindingTriage.Entries(_root), e => e.Finding.Regression);
        Assert.Equal("1.3.0", entry.VerifyVersion);
    }

    [Fact]
    public void VerifyKind_and_VerifyGate_survive_triage_append_and_are_sticky()
    {
        string id = FindingsLog.Append(_root, "换版后核验", regression: true);

        // 只打标签（不带 verify）：留在 open，标签读回
        FindingTriage.Append(_root, id, status: null, verifyKind: FindingTriage.VerifyKindVisual,
            verifyGate: FindingTriage.VerifyGateVersion, note: "三轮分类");
        var entry = Assert.Single(FindingTriage.Entries(_root), e => e.Finding.Regression);
        Assert.Equal(FindingTriage.Open, entry.Status);
        Assert.Equal(FindingTriage.VerifyKindVisual, entry.VerifyKind);
        Assert.Equal(FindingTriage.VerifyGateVersion, entry.VerifyGate);

        // sticky：后续只写 verify 的记录不遮蔽标签
        FindingTriage.Append(_root, id, status: null, verify: FindingTriage.VerifyPuppet, note: "第 3 轮");
        entry = Assert.Single(FindingTriage.Entries(_root), e => e.Finding.Regression);
        Assert.Equal(FindingTriage.VerifyPuppet, entry.Verify);
        Assert.Equal(FindingTriage.VerifyKindVisual, entry.VerifyKind);
        Assert.Equal(FindingTriage.VerifyGateVersion, entry.VerifyGate);
    }

    [Fact]
    public async Task MarkFinding_accepts_verifyKind_and_verifyGate_tags()
    {
        string id = FindingsLog.Append(_root, "视觉核验项", regression: true);
        var tool = new MarkFindingTool(_root);

        var tagged = await tool.ExecuteAsync(new ToolArgs(new Dictionary<string, object>
        {
            ["id"] = id, ["verify"] = "manual", ["verifyKind"] = "visual", ["verifyGate"] = "versiongate"
        }), default);
        Assert.True(tagged.Ok, tagged.Error);
        var entry = Assert.Single(FindingTriage.Entries(_root), e => e.Finding.Regression);
        Assert.Equal(FindingTriage.VerifyKindVisual, entry.VerifyKind);
        Assert.Equal(FindingTriage.VerifyGateVersion, entry.VerifyGate);

        // 非法值被拒
        var bad = await tool.ExecuteAsync(new ToolArgs(new Dictionary<string, object>
        {
            ["id"] = id, ["verifyKind"] = "color"
        }), default);
        Assert.False(bad.Ok);
    }

    [Fact]
    public async Task MarkFinding_rejects_verify_when_frozen_by_version()
    {
        string id = FindingsLog.Append(_root, "换版后核验", regression: true, verifyVersion: "9.0.0");

        // 运行版本 1.0.0 低于目标 9.0.0：核验结果回写（verified / failed）被拒，
        // 分类标签（verify=manual/puppet、verifyKind、verifyGate）放行且不改状态
        var tool = new MarkFindingTool(_root, runningVersion: "1.0.0");
        var pass = await tool.ExecuteAsync(new ToolArgs(new Dictionary<string, object>
        {
            ["id"] = id, ["status"] = "verified"
        }), default);
        Assert.False(pass.Ok);

        var fail = await tool.ExecuteAsync(new ToolArgs(new Dictionary<string, object>
        {
            ["id"] = id, ["verify"] = "failed"
        }), default);
        Assert.False(fail.Ok);

        var classify = await tool.ExecuteAsync(new ToolArgs(new Dictionary<string, object>
        {
            ["id"] = id, ["verify"] = "puppet"
        }), default);
        Assert.True(classify.Ok, classify.Error);
        var entry = Assert.Single(FindingTriage.Entries(_root), e => e.Finding.Regression);
        Assert.Equal(FindingTriage.Open, entry.Status);
        Assert.Equal(FindingTriage.VerifyPuppet, entry.Verify);

        // 删除（dropped = 放弃核验）放行
        var drop = await tool.ExecuteAsync(new ToolArgs(new Dictionary<string, object>
        {
            ["id"] = id, ["status"] = "dropped"
        }), default);
        Assert.True(drop.Ok, drop.Error);
    }

    [Fact]
    public async Task MarkFinding_allows_verify_once_version_reached()
    {
        string id = FindingsLog.Append(_root, "换版后核验", regression: true, verifyVersion: "1.2.0");

        // 达标（1.2.0 ≥ 1.2.0）：核验通过放行
        var tool = new MarkFindingTool(_root, runningVersion: "1.2.0");
        var pass = await tool.ExecuteAsync(new ToolArgs(new Dictionary<string, object>
        {
            ["id"] = id, ["status"] = "verified"
        }), default);
        Assert.True(pass.Ok, pass.Error);
    }
}
