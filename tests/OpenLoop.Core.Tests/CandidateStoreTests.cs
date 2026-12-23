using OpenLoop.Core.Store;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class CandidateStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-candidate-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static ActivationRecord For(ActivationRecord parent, VersionNumber version, string note = "测试候选")
        => new()
        {
            Version = version,
            At = DateTimeOffset.UtcNow.ToString("O"),
            By = "loop",
            Note = note,
            Features = parent.Features.ToList()
        };

    [Fact]
    public void Candidates_are_stored_per_id_and_listed_by_version()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var baseline = ledger.Current;

        var first = new CandidateMeta
        {
            Id = "C-1",
            Status = CandidateStore.StatusDraft,
            ParentVersion = baseline.Version,
            Version = CandidateStore.NextVersion(_root, baseline.Version.Major),
            Note = "第一条"
        };
        CandidateStore.Save(_root, For(baseline, first.Version), first);

        var second = new CandidateMeta
        {
            Id = "C-2",
            Status = CandidateStore.StatusDraft,
            ParentVersion = first.Version,
            Version = CandidateStore.NextVersion(_root, baseline.Version.Major),
            Note = "第二条"
        };
        CandidateStore.Save(_root, For(baseline, second.Version, "第二条"), second);

        var list = CandidateStore.List(_root);
        Assert.Equal(2, list.Count);
        Assert.Equal(new VersionNumber(1, 1), list[0].Version);
        Assert.Equal(new VersionNumber(1, 2), list[1].Version);
        Assert.Equal("C-2", CandidateStore.Latest(_root).Id);
        Assert.Equal("C-2", CandidateStore.Latest(_root, 1).Id);
        Assert.Equal(first.Version, CandidateStore.ReadMeta(_root, "C-1").Version);
        Assert.Equal("第二条", CandidateStore.ReadActivation(_root, "C-2").Note);
        Assert.Contains("已评测", CandidateStore.Summary(new CandidateMeta
        {
            Id = "C-3", Version = new VersionNumber(1, 3), Status = CandidateStore.StatusEvaluated
        }));
    }

    [Fact]
    public void Next_version_skips_taken_numbers()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        Assert.Equal(new VersionNumber(1, 1), CandidateStore.NextVersion(_root, 1));   // 1.0 已被种子占
        Assert.Equal(new VersionNumber(2, 0), CandidateStore.NextVersion(_root, 2));

        var meta = new CandidateMeta
        {
            Id = "C-9",
            Status = CandidateStore.StatusDraft,
            ParentVersion = new VersionNumber(1, 0),
            Version = new VersionNumber(1, 1)
        };
        CandidateStore.Save(_root, For(ledger.Current, meta.Version), meta);
        Assert.Equal(new VersionNumber(1, 2), CandidateStore.NextVersion(_root, 1));
    }

    [Fact]
    public void Diff_lists_added_removed_and_changed_features()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var parent = ledger.Current;
        var candidate = new ActivationRecord
        {
            Version = new VersionNumber(1, 1),
            At = DateTimeOffset.UtcNow.ToString("O"),
            By = "loop",
            Note = "diff",
            Features = parent.Features.Where(f => f.Id != FeatureCatalog.Claim).ToList()
        };
        candidate.Features.Add(new FeatureRef { Id = "limit.steps" });

        string diff = CandidateStore.Diff(parent, candidate);

        Assert.Contains("- " + FeatureCatalog.Claim, diff);
        // limit.steps 在种子里已有；新增必须用种子里没有的特征 id
        var withNew = new ActivationRecord
        {
            Version = new VersionNumber(1, 2),
            At = DateTimeOffset.UtcNow.ToString("O"),
            By = "loop",
            Note = "diff2",
            Features = parent.Features.ToList()
        };
        withNew.Features.Add(new FeatureRef { Id = "rule.test_added" });
        Assert.Contains("+ rule.test_added", CandidateStore.Diff(parent, withNew));
    }

    [Fact]
    public void Resolve_parent_skips_and_drops_orphan_placeholder()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var baseline = ledger.Current;

        var good = new CandidateMeta
        {
            Id = "C-good", Status = CandidateStore.StatusDraft,
            ParentVersion = baseline.Version, Version = new VersionNumber(1, 1), Note = "好候选"
        };
        CandidateStore.Save(_root, For(baseline, good.Version, "好候选"), good);

        // 生成中断留下的孤儿占位：只有 meta.json，没有 activation.json
        var orphan = new CandidateMeta
        {
            Id = "C-orphan", Status = CandidateStore.StatusDraft,
            ParentVersion = baseline.Version, Version = new VersionNumber(1, 2)
        };
        CandidateStore.WriteMeta(_root, orphan);

        Assert.True(CandidateStore.IsOrphanPlaceholder(_root, orphan));
        Assert.Equal("C-orphan", CandidateStore.Latest(_root, 1).Id);
        Assert.Equal("C-good", CandidateStore.LatestValid(_root, 1).Id);

        var parent = CandidateStore.ResolveParent(_root, 1);

        Assert.Equal("好候选", parent.Note);
        Assert.Equal(CandidateStore.StatusDropped, CandidateStore.ReadMeta(_root, "C-orphan").Status);
    }

    [Fact]
    public void Resolve_parent_returns_null_when_only_orphan_placeholder()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var orphan = new CandidateMeta
        {
            Id = "C-orphan", Status = CandidateStore.StatusDraft,
            ParentVersion = ledger.Current.Version, Version = new VersionNumber(1, 1)
        };
        CandidateStore.WriteMeta(_root, orphan);

        Assert.Null(CandidateStore.ResolveParent(_root, 1));
        Assert.Equal(CandidateStore.StatusDropped, CandidateStore.ReadMeta(_root, "C-orphan").Status);
    }

    [Fact]
    public void Entries_join_findings_with_latest_status()
    {
        string id = FindingsLog.Append(_root, "行高算错",
            target: FindingTriage.Source, objectKind: "code");
        FindingTriage.Append(_root, id, FindingTriage.Processing, note: "已启动处理会话");
        FindingTriage.Append(_root, id, FindingTriage.Done, note: "修好");

        var entry = Assert.Single(FindingTriage.Entries(_root));

        Assert.Equal(id, entry.Finding.Id);
        Assert.Equal(FindingTriage.Done, entry.Status);
        Assert.Equal("修好", entry.Note);
        // 落账时自报的方向只是初判：没有带 target 的分诊记录就不算分诊过
        Assert.Equal(FindingTriage.Source, entry.Target);
        Assert.False(entry.Triaged);

        FindingTriage.Append(_root, id, FindingTriage.Open, target: FindingTriage.Harness);
        entry = Assert.Single(FindingTriage.Entries(_root));
        Assert.True(entry.Triaged);
        Assert.Equal(FindingTriage.Harness, entry.Target);
    }
}
