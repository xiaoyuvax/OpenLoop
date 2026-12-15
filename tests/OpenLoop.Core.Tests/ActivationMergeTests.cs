using OpenLoop.Core.Skills;
using OpenLoop.Core.Store;
using Xunit;

namespace OpenLoop.Core.Tests;

/// <summary>
/// 「读 Current → 算 refs → 写下一版」必须在写锁里做完（<see cref="Ledger.ActivateWith"/>）。
/// 否则两个写者并发时版本号不撞、但后写者会拿旧快照覆盖前者的改动。
/// </summary>
public sealed class ActivationMergeTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-activation-merge", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static void WriteSkill(string workspace, string name, string body)
    {
        string dir = Path.Combine(workspace, ".openloop", "skills", name);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"),
            $"---\nname: {name}\ndescription: {name} 技能\n---\n{body}\n");
    }

    [Fact]
    public void ActivateWith_merges_into_the_current_activation_inside_the_lock()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var baseline = ledger.Current.Version;

        // 两个写者各自「基于当前激活集 + 自己的一处改动」提交；ActivateWith 保证后者看见前者。
        var first = ledger.ActivateWith(current =>
        {
            var refs = (current?.Features ?? []).ToList();
            refs.Add(new FeatureRef { Id = "limit.steps" });
            return refs;
        }, "test", "writer-1");

        var second = ledger.ActivateWith(current =>
        {
            Assert.Contains(current.Features, r => r.Id == "limit.steps");
            var refs = current.Features.ToList();
            refs.Add(new FeatureRef { Id = "limit.poll" });
            return refs;
        }, "test", "writer-2");

        Assert.NotNull(first);
        Assert.NotNull(second);
        // 直改各自另起一线（major + 1）：两次改动都在，第二版建在第一版之上，活跃指针指向后者。
        Assert.True(second.Version > first.Version);
        Assert.Equal(new VersionNumber(2, 0), first.Version);
        Assert.Equal(new VersionNumber(3, 0), second.Version);
        // 两次改动都在 —— 合并，不是覆盖。
        Assert.Contains(second.Features, r => r.Id == "limit.steps");
        Assert.Contains(second.Features, r => r.Id == "limit.poll");
        Assert.Equal(baseline.NextMajor().NextMajor(), second.Version);
    }

    [Fact]
    public void ActivateWith_returns_null_when_nothing_changes()
    {
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var before = ledger.Current.Version;

        var result = ledger.ActivateWith(_ => null, "test", "no-op");

        Assert.Null(result);
        Assert.Equal(before, ledger.Current.Version);
    }

    [Fact]
    public void Skill_sync_does_not_drop_a_concurrent_prompt_registration()
    {
        Directory.CreateDirectory(_root);
        WriteSkill(_root, "alpha", "alpha 正文");

        // 先把提示词模板登记进激活集，再跑技能同步：技能同步不能把它挤掉。
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(
            Path.Combine(_root, ".openloop", "prompts")).FullName, "system.md"), "自定义系统提示词");
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        string promptId = PromptCatalog.Sync(ledger, _root);
        Assert.NotNull(promptId);

        var catalog = SkillCatalog.Load(_root);
        var skills = SkillCatalog.Sync(ledger, catalog, out _);

        Assert.Contains(skills, s => s.Name == "alpha");
        Assert.Contains(ledger.Current.Features, r => r.Id == promptId);
    }
}
