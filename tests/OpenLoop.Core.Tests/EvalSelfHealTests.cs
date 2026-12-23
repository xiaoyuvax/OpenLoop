using OpenLoop.Core.Eval;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class EvalSelfHealTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-eval-heal", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Sweep_removes_candidate_and_report_referencing_missing_version()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();

        // 正常候选（parent=v1.0 存在）与引用缺失版本的候选
        var good = new CandidateMeta { Id = "C-good", Status = CandidateStore.StatusDraft, ParentVersion = new VersionNumber(1, 0), Version = new VersionNumber(1, 1) };
        CandidateStore.Save(_root, ledger.Current, good);
        var bad = new CandidateMeta { Id = "C-bad", Status = CandidateStore.StatusDraft, ParentVersion = new VersionNumber(9, 9), Version = new VersionNumber(9, 10) };
        CandidateStore.Save(_root, ledger.Current, bad);

        // 报告：一份基线指向缺失版本 v9.9，一份正常（CandidateVersion 是候选预配号，不必在 defs 里存在）
        EvalReportStore.Save(_root, new EvalReport
        {
            Id = "r-bad", Kind = "task-eval", CandidateId = "C-bad", Status = "valid", Winner = "B",
            BaselineVersion = new VersionNumber(9, 9), CandidateVersion = new VersionNumber(9, 10)
        });
        EvalReportStore.Save(_root, new EvalReport
        {
            Id = "r-good", Kind = "task-eval", CandidateId = "C-good", Status = "valid", Winner = "B",
            BaselineVersion = new VersionNumber(1, 0), CandidateVersion = new VersionNumber(1, 1)
        });

        var result = EvalSelfHeal.Sweep(_root);

        Assert.Contains("candidate:C-bad", result.Removed);
        Assert.Contains("report:r-bad", result.Removed);
        Assert.Null(CandidateStore.ReadMeta(_root, "C-bad"));
        Assert.NotNull(CandidateStore.ReadMeta(_root, "C-good"));
        Assert.Single(EvalReportStore.List(_root), r => r.Id == "r-good");
    }

    [Fact]
    public void Sweep_removes_stale_orphan_placeholder_but_keeps_fresh_and_complete_ones()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();

        // 孤儿占位：draft、只有 meta、创建于很久以前（生成中断留下的）
        var orphan = new CandidateMeta
        {
            Id = "C-orphan", Status = CandidateStore.StatusDraft,
            ParentVersion = new VersionNumber(1, 0), Version = new VersionNumber(1, 1),
            CreatedAt = DateTimeOffset.UtcNow.AddHours(-2).ToString("O")
        };
        CandidateStore.WriteMeta(_root, orphan);

        // 刚写的占位（正在生成）：宽限期内不清理
        var fresh = new CandidateMeta
        {
            Id = "C-fresh", Status = CandidateStore.StatusDraft,
            ParentVersion = new VersionNumber(1, 0), Version = new VersionNumber(1, 2),
            CreatedAt = DateTimeOffset.UtcNow.ToString("O")
        };
        CandidateStore.WriteMeta(_root, fresh);

        // 正常候选：有 activation.json
        var good = new CandidateMeta
        {
            Id = "C-good", Status = CandidateStore.StatusDraft,
            ParentVersion = new VersionNumber(1, 0), Version = new VersionNumber(1, 3),
            CreatedAt = DateTimeOffset.UtcNow.AddHours(-2).ToString("O")
        };
        CandidateStore.Save(_root, ledger.Current, good);

        var result = EvalSelfHeal.Sweep(_root);

        Assert.Contains("candidate:C-orphan", result.Removed);
        Assert.Null(CandidateStore.ReadMeta(_root, "C-orphan"));
        Assert.NotNull(CandidateStore.ReadMeta(_root, "C-fresh"));
        Assert.NotNull(CandidateStore.ReadMeta(_root, "C-good"));
    }

    [Fact]
    public void Sweep_fixes_dangling_pointer_and_reports_missing_verdict_versions()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var v1 = ledger.Current.Version;
        // 制造一个不存在的更高版本指针
        File.WriteAllText(ledger.CurrentPath, "{\"version\":\"7.7\"}");
        ledger.AppendVerdict(new VerdictRecord
        {
            Id = "V-x", Decision = "adopted",
            BaselineVersion = new VersionNumber(1, 0), ResultVersion = new VersionNumber(8, 8),
            Judge = "user", Note = "x", At = DateTimeOffset.UtcNow.ToString("O")
        });

        var result = EvalSelfHeal.Sweep(_root);

        Assert.Equal(v1, ledger.Current.Version);   // 悬空指针回退到现存最高号
        Assert.Contains("pointer", result.Removed);
        Assert.Contains(result.Messages, m => m.Contains("V-x"));
    }
}
