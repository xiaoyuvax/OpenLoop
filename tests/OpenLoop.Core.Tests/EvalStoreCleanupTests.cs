using System.Diagnostics;
using System.Text.Json;
using OpenLoop.Core.Eval;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Store;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class EvalStoreCleanupTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-eval-cleanup", Guid.NewGuid().ToString("N"));

    public EvalStoreCleanupTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Cleanup_uses_persisted_creation_time_even_after_pack_refs()
    {
        if (!GitAvailable()) return;
        string repo = NewRepo();

        string treeOld = PinEvalRef(repo, "s-old", 0, "old");
        string treeNew = PinEvalRef(repo, "s-new", 1, "new");
        // 模拟「老 ref」：索引里创建时间改成 30 天前
        var times = EvalStore.ReadTimes(repo);
        times[EvalStore.EndRef("s-old", 0)] = DateTime.UtcNow.AddDays(-30).ToString("O");
        File.WriteAllText(EvalStore.TimesPath(repo), JsonSerializer.Serialize(times));

        // pack-refs 后 loose ref 消失、mtime 全变成打包时刻（旧实现会因此永不清理）
        Git(repo, "pack-refs", "--all");

        var removed = EvalStore.CleanupEvalRefs(repo, 7, DateTime.UtcNow);

        Assert.Contains(EvalStore.EndRef("s-old", 0), removed);
        Assert.DoesNotContain(EvalStore.EndRef("s-new", 1), removed);
        Assert.False(EvalStore.RefExists(repo, EvalStore.EndRef("s-old", 0)));
        Assert.True(EvalStore.RefExists(repo, EvalStore.EndRef("s-new", 1)));
    }

    [Fact]
    public void Cleanup_treats_unindexed_old_ref_as_expired_but_keeps_case_referenced()
    {
        if (!GitAvailable()) return;
        string repo = NewRepo();

        string treeKept = PinEvalRef(repo, "s-case", 2, "case");
        string treeOrphan = PinEvalRef(repo, "s-orphan", 3, "orphan");
        // 删掉索引：模拟旧 ref / 索引丢失（拿不到创建时间）
        File.Delete(EvalStore.TimesPath(repo));

        EvalCaseStore.Save(repo, new EvalCase
        {
            Id = "case-1", SourceSession = "s-case", SourceTurn = 2,
            StartTree = treeKept, EndTree = treeKept
        });

        var removed = EvalStore.CleanupEvalRefs(repo, 7, DateTime.UtcNow);

        Assert.Contains(EvalStore.EndRef("s-orphan", 3), removed);
        Assert.DoesNotContain(EvalStore.EndRef("s-case", 2), removed);
        Assert.False(EvalStore.RefExists(repo, EvalStore.EndRef("s-orphan", 3)));
        Assert.True(EvalStore.RefExists(repo, EvalStore.EndRef("s-case", 2)));
        Assert.NotEqual(treeKept, treeOrphan);
    }

    private string NewRepo()
    {
        string repo = Path.Combine(_root, "repo-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(repo);
        Git(repo, "init", "-q");
        Git(repo, "config", "user.email", "test@example.com");
        Git(repo, "config", "user.name", "test");
        File.WriteAllText(Path.Combine(repo, "a.txt"), "a");
        Git(repo, "add", "-A");
        Git(repo, "commit", "-qm", "init");
        return repo;
    }

    private static string PinEvalRef(string repo, string sessionId, int turn, string content)
    {
        File.WriteAllText(Path.Combine(repo, "a.txt"), content);
        string tree = Snapshots.Tree(repo);
        Assert.False(string.IsNullOrEmpty(tree));
        Assert.True(EvalStore.Pin(repo, EvalStore.EndRef(sessionId, turn), tree));
        return tree;
    }

    private static bool GitAvailable()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "git",
                Arguments = "--version",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            process?.WaitForExit(5000);
            return process != null && process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static void Git(string workspace, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workspace,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("git 启动失败");
        process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, "git " + string.Join(" ", args) + "：" + error);
    }
}
