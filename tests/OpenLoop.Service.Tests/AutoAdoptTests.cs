using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;
using OpenLoop.Service.Loop;
using Xunit;

namespace OpenLoop.Service.Tests;

public sealed class AutoAdoptTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-autoadopt", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private void Report(string candidateId, string winner, string status = "valid")
    {
        EvalReportStore.Save(_root, new EvalReport
        {
            Kind = "task-eval",
            CandidateId = candidateId,
            Status = status,
            Winner = winner,
            BaselineVersion = new VersionNumber(1, 0),
            CandidateVersion = new VersionNumber(1, 1)
        });
    }

    [Fact]
    public void Tally_counts_only_valid_task_eval_reports()
    {
        var list = new List<EvalReport>
        {
            new() { Kind = "task-eval", Winner = "B", Status = "valid" },
            new() { Kind = "task-eval", Winner = "b", Status = "valid" },
            new() { Kind = "task-eval", Winner = "A", Status = "valid" },
            new() { Kind = "task-eval", Winner = "tie", Status = "valid" },
            new() { Kind = "task-eval", Winner = "B", Status = "invalid" },
            new() { Kind = "gate", Winner = "B", Status = "valid" }
        };
        var (wins, losses, ties) = AutoAdopt.Tally(list);
        Assert.Equal(2, wins);
        Assert.Equal(1, losses);
        Assert.Equal(1, ties);
    }

    [Fact]
    public void Pick_needs_min_evals_and_win_rate_on_same_line_after_baseline()
    {
        var cand = new CandidateMeta { Id = "C-1", Status = CandidateStore.StatusEvaluated, Version = new VersionNumber(1, 1), ParentVersion = new VersionNumber(1, 0) };
        var otherLine = new CandidateMeta { Id = "C-2", Status = CandidateStore.StatusEvaluated, Version = new VersionNumber(1, 2), ParentVersion = new VersionNumber(1, 1) };
        var beforeBaseline = new CandidateMeta { Id = "C-0", Status = CandidateStore.StatusEvaluated, Version = new VersionNumber(1, 0), ParentVersion = new VersionNumber(1, 0) };

        // 只有 3 份有效评测（<5）→ 不达标
        for (int i = 0; i < 3; i++) Report("C-1", "B");
        Assert.Null(AutoAdopt.Pick(_root, new VersionNumber(1, 0), [cand], 5, 0.70));

        // 补到 5 份、4 胜 1 负 = 0.8 ≥ 0.70 → 达标
        Report("C-1", "B");
        Report("C-1", "A");
        var pick = AutoAdopt.Pick(_root, new VersionNumber(1, 0), [cand, otherLine, beforeBaseline], 5, 0.70);
        Assert.NotNull(pick);
        Assert.Equal("C-1", pick.Candidate.Id);
        Assert.Equal(4, pick.Wins);
        Assert.Equal(1, pick.Losses);

        // 活跃基线已是 1.1（候选号 ≤ 基线）→ 不再达标
        Assert.Null(AutoAdopt.Pick(_root, new VersionNumber(1, 1), [cand], 5, 0.70));
        // 不同 major 线不参与
        Assert.Null(AutoAdopt.Pick(_root, new VersionNumber(2, 0), [cand], 5, 0.70));
    }

    [Fact]
    public void Quota_blocks_when_daily_limit_or_cooldown_hit()
    {
        var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.FromHours(8));
        var fresh = new AutoEvolveState();
        Assert.True(AutoAdopt.AllowedByQuota(fresh, 60, 1, now, out _));

        var sameDay = new AutoEvolveState { Day = "2026-12-15", AdoptCount = 1 };
        Assert.False(AutoAdopt.AllowedByQuota(sameDay, 60, 1, now, out string r1));
        Assert.Contains("自动采纳", r1);

        var cooling = new AutoEvolveState { Day = "2026-12-14", AdoptAt = now.AddMinutes(-10).ToString("O") };
        Assert.False(AutoAdopt.AllowedByQuota(cooling, 60, 1, now, out string r2));
        Assert.Contains("冷却", r2);
    }
}
