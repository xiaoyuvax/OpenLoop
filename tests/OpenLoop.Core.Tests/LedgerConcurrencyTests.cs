using OpenLoop.Core.Store;
using Xunit;

namespace OpenLoop.Core.Tests;

/// <summary>
/// 激活集写入的并发语义（§7.3）：两个写者同时 Activate 时各自落成独立版本（直改各开一条 major 线），
/// 不覆盖、也不抛「版本已存在」。这条由「锁内重读 Current 取版本号 + 撞号重试」保证。
/// </summary>
public sealed class LedgerConcurrencyTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-ledger-concurrency", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private Ledger OpenInitialized()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        return ledger;
    }

    [Fact]
    public void Concurrent_activations_all_survive_as_distinct_versions()
    {
        var seed = OpenInitialized();
        var baseline = seed.Current;
        Assert.NotNull(baseline);

        // 两个写者各自基于同一个 baseline 算 refs（这正是「配置会话改 AGENTS.md」与
        // 「Bot 壳重扫技能」并发的形状），同时写。
        const int writers = 2;
        var errors = new Exception[writers];
        var versions = new VersionNumber[writers];
        using var start = new Barrier(writers);

        var threads = Enumerable.Range(0, writers).Select(i => new Thread(() =>
        {
            try
            {
                start.SignalAndWait();
                var ledger = Ledger.Open(_root);
                var refs = (ledger.Current?.Features ?? []).ToList();
                var record = ledger.Activate(refs, "test", $"writer-{i}");
                versions[i] = record.Version;
            }
            catch (Exception ex)
            {
                errors[i] = ex;
            }
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());

        Assert.All(errors, e => Assert.Null(e));

        // 两次写都落成了独立版本，版本号互不相同、都是新的 major 线（直改升 major）
        Assert.Equal(writers, versions.Distinct().Count());
        Assert.All(versions, v => Assert.True(v > baseline.Version));
        Assert.All(versions, v => Assert.Equal(0, v.Minor));
        Assert.Equal(versions.Select(v => v.Major).Order(), versions.Select(v => v.Major).Order().OrderBy(m => m));

        var all = Ledger.Open(_root).Activations();
        Assert.Equal(baseline.Version, all[0].Version);
        Assert.All(all, a => Assert.NotEmpty(a.Features));
        Assert.Equal(writers + 1, all.Count);
    }
}
