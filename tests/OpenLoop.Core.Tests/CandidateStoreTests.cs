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

    [Fact]
    public void Package_is_single_and_summary_tracks_both_sides()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var baseline = ledger.Current;
        var candidate = new ActivationRecord
        {
            Version = baseline.Version + 1,
            At = DateTimeOffset.UtcNow.ToString("O"),
            By = "loop",
            Note = "测试候选",
            Features = baseline.Features.ToList()
        };
        var meta = new CandidateMeta
        {
            Id = "C-1",
            Batch = "B-1",
            Status = "draft",
            BaselineVersion = baseline.Version
        };

        CandidateStore.Save(_root, candidate, meta);
        Assert.Equal("draft", CandidateStore.ReadMeta(_root).Status);
        Assert.Equal("候选包：等待评测", CandidateStore.Summary(_root));

        // 重复评测只更新同一个包，不新增第二个候选
        CandidateStore.WriteResult(_root, new EvalRoleResult { Role = "baseline", State = "done", Passed = 1, Total = 3 });
        CandidateStore.WriteResult(_root, new EvalRoleResult { Role = "candidate", State = "done", Passed = 2, Total = 3 });
        meta.Status = "ready";
        CandidateStore.WriteMeta(_root, meta);

        Assert.Contains("可采纳", CandidateStore.Summary(_root));
        Assert.Single(Directory.GetFiles(CandidateStore.DirectoryPath(_root), "activation.json"));
        Assert.Equal(2, CandidateStore.ReadResult(_root, "candidate").Passed);
        Assert.Equal(candidate.Note, CandidateStore.ReadActivation(_root).Note);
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
