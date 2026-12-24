using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Storage;
using Xunit;

namespace OpenLoop.Service.Tests;

public sealed class CandidateSessionTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-candidate-session", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Candidate_purpose_is_detected_from_lineage_target()
    {
        SessionLineage.Link(new SessionLink
        {
            Id = "I-cand-1", Role = "loop", Workspace = _root,
            Purpose = SessionLineage.Candidate, Target = "C-20261224-000000-abcd"
        });

        Assert.Equal("C-20261224-000000-abcd", CandidateSession.CandidateIdOf("I-cand-1"));
        Assert.Equal("", CandidateSession.CandidateIdOf("I-other"));
    }

    [Fact]
    public void Begin_candidate_writes_placeholder_meta_without_activation()
    {
        Directory.CreateDirectory(_root);
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var loop = new LoopService();

        var meta = loop.BeginCandidate(_root, "m", "high", ["F-1", " F-2 "]);

        Assert.StartsWith("C-", meta.Id);
        Assert.Equal(CandidateStore.StatusDraft, meta.Status);
        Assert.Equal(["F-1", "F-2"], meta.Findings);
        Assert.Equal(ledger.Current.Version, meta.ParentVersion);
        Assert.True(meta.Version.Minor > ledger.Current.Version.Minor);
        Assert.Null(CandidateStore.ReadActivation(_root, meta.Id));
        Assert.NotNull(CandidateStore.ReadMeta(_root, meta.Id));
    }

    [Fact]
    public void Appendix_lists_candidate_and_parameter_ranges()
    {
        Directory.CreateDirectory(_root);
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var loop = new LoopService();
        var meta = loop.BeginCandidate(_root, "m", "", []);

        string text = CandidateSession.Appendix(_root, meta.Id);

        Assert.Contains(meta.Id, text);
        Assert.Contains("SaveCandidate", text);
        Assert.Contains("base ∈ [1, 60]", text);
    }
}
