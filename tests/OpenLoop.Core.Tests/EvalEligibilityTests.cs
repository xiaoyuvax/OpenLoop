using OpenLoop.Core.Eval;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class EvalEligibilityTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-eval-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private void EvalMode()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".openloop", "loop"));
        HarnessMode.Set(_root, HarnessMode.Eval);
    }

    [Fact]
    public void Eligible_when_eval_mode_ok_tools_whitelisted_no_approval()
    {
        EvalMode();
        bool ok = EvalEligibility.Check(_root, "ok", false, "", " >> ReadFile[x.txt] · 1ms\n >> WriteFile[a] · 2ms",
            false, false, "tree1", out string reason);
        Assert.True(ok);
        Assert.Null(reason);
    }

    [Fact]
    public void Rejected_in_direct_mode_or_with_offending_tool_or_notice()
    {
        // 直配模式：不是 A/B 评测
        HarnessMode.Set(_root, HarnessMode.Direct);
        Assert.False(EvalEligibility.Check(_root, "ok", false, "", "", false, false, "t", out string r1));
        Assert.Contains("A/B", r1);

        EvalMode();
        // Shell 不在白名单
        Assert.False(EvalEligibility.Check(_root, "ok", false, "", " >> Shell[git status] · 5ms", false, false, "t", out string r2));
        Assert.Contains("Shell", r2);
        // 宿主提示轮
        Assert.False(EvalEligibility.Check(_root, "ok", true, "host", "", false, false, "t", out _));
        // 非 ok 收尾
        Assert.False(EvalEligibility.Check(_root, "error", false, "", "", false, false, "t", out _));
        // 有审批交互
        Assert.False(EvalEligibility.Check(_root, "ok", false, "", "", true, false, "t", out _));
        // 没有起点快照
        Assert.False(EvalEligibility.Check(_root, "ok", false, "", "", false, false, "", out _));
        // 评测会话自身
        Assert.False(EvalEligibility.Check(_root, "ok", false, "", "", false, true, "t", out _));
    }

    [Fact]
    public void Task_eval_report_is_listed_for_candidate_only_when_valid()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var report = new EvalReport
        {
            Id = "r-1",
            Kind = "task-eval",
            CaseId = "case-1",
            CandidateId = "C-1",
            BaselineVersion = new VersionNumber(1, 0),
            CandidateVersion = new VersionNumber(1, 1),
            Status = "valid",
            Winner = "B",
            Reason = "候选更简洁"
        };
        report.Dimensions.Add(new EvalDimension { Name = "步数", Baseline = "8", Candidate = "5", Delta = "-3" });
        EvalReportStore.Save(_root, report);

        var invalid = new EvalReport
        {
            Id = "r-2", Kind = "task-eval", CaseId = "case-2", CandidateId = "C-1",
            Status = "invalid", InvalidReason = "无结构化评测结论"
        };
        EvalReportStore.Save(_root, invalid);

        var hit = Assert.Single(EvalReportStore.ForCandidate(_root, "C-1"));
        Assert.Equal("r-1", hit.Id);
        Assert.Single(hit.Dimensions);
        Assert.Contains("肩并肩对比", File.ReadAllText(Path.Combine(EvalReportStore.FullDirectory(_root, hit), "report.md")));
    }
}
