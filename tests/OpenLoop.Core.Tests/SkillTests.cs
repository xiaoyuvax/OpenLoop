using System.Text;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Skills;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class SkillTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-skill-tests", Guid.NewGuid().ToString("N"));

    public SkillTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Load_Parses_FrontMatter_And_Hashes_File()
    {
        WriteSkill("demo", "demo-skill", "做演示", "# 正文\n步骤一");

        var skill = Assert.Single(SkillCatalog.Load(_root));
        Assert.Equal("demo-skill", skill.Name);
        Assert.Equal("做演示", skill.Description);
        Assert.Contains("步骤一", skill.Body);
        Assert.DoesNotContain("name:", skill.Body);
        Assert.Matches("^[0-9a-f]{64}$", skill.Sha256);
        Assert.Equal(".openloop/skills/demo/SKILL.md", skill.Source);
    }

    [Fact]
    public async Task ReadSkill_Returns_Body_And_Rejects_Unknown()
    {
        WriteSkill("demo", "demo-skill", "做演示", "# 正文\n步骤一");
        var tool = new ReadSkillTool(SkillCatalog.Load(_root));

        var ok = await tool.ExecuteAsync(
            new ToolArgs(new() { ["name"] = "demo-skill" }), CancellationToken.None);
        Assert.True(ok.Ok, ok.Error);
        Assert.Contains("步骤一", ok.Data);

        var bad = await tool.ExecuteAsync(
            new ToolArgs(new() { ["name"] = "nope" }), CancellationToken.None);
        Assert.False(bad.Ok);
        Assert.Contains("未知技能", bad.Error);
    }

    [Fact]
    public void Prompt_Indexes_Skills_Without_Body()
    {
        var skills = new[]
        {
            new SkillInfo { Name = "demo", Description = "做演示", Body = "秘密步骤", Sha256 = "x", Source = "s" }
        };

        string prompt = SystemPromptBuilder.Build([], 10, skills: skills);

        Assert.Contains("# 可用技能", prompt);
        Assert.Contains("demo", prompt);
        Assert.Contains("做演示", prompt);
        Assert.DoesNotContain("秘密步骤", prompt);
    }

    [Fact]
    public void Registry_Adds_ReadSkill_Only_When_Skills_Present()
    {
        var scope = new WorkspaceScope(_root);
        var skills = new[]
        {
            new SkillInfo { Name = "demo", Description = "做演示", Body = "正文", Sha256 = "x", Source = "s" }
        };

        Assert.Null(ToolRegistry.Workspace(scope).Find("ReadSkill"));
        Assert.NotNull(ToolRegistry.Workspace(scope, null, skills).Find("ReadSkill"));
    }

    [Fact]
    public async Task Registry_Tells_The_Model_To_Use_ReadSkill_When_A_Skill_Name_Is_Called_As_A_Tool()
    {
        var skills = new[]
        {
            new SkillInfo { Name = "finesse-ui", Description = "做界面", Body = "正文", Sha256 = "x", Source = "s" }
        };
        var registry = ToolRegistry.Workspace(new WorkspaceScope(_root), null, skills);

        var wrong = await registry.ExecuteAsync("finesse-ui", [], CancellationToken.None);
        Assert.False(wrong.Ok);
        Assert.Contains("ReadSkill(name=\"finesse-ui\")", wrong.Error);

        var unknown = await registry.ExecuteAsync("nope", [], CancellationToken.None);
        Assert.Equal("未知工具：nope", unknown.Error);
    }

    [Fact]
    public void Activation_Enables_Pinned_Skill_And_Rejects_Changed_Content()
    {
        WriteSkill("demo", "demo-skill", "做演示", "# 正文\n步骤一");
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var catalog = SkillCatalog.Load(_root);
        SkillCatalog.RegisterFeatures(ledger, catalog);

        var skillFeature = Assert.Single(ledger.Features(), f => f.Kind == "skill");
        Assert.StartsWith("skill.demo-skill@", skillFeature.Id);

        var refs = ledger.Current.Features
            .Append(new FeatureRef { Id = skillFeature.Id })
            .ToList();
        var activation = ledger.Activate(refs, "test", "enable skill");
        var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);

        var active = SkillCatalog.Active(activation, features, catalog, out var problems);
        Assert.Single(active);
        Assert.Empty(problems);
        Assert.Empty(CandidateValidator.Validate(
            new ActivationRecord { Features = [new FeatureRef { Id = skillFeature.Id }] }, features));

        File.AppendAllText(SkillPath("demo"), "\nchanged", new UTF8Encoding(false));
        var changed = SkillCatalog.Load(_root);
        var after = SkillCatalog.Active(activation, features, changed, out var changedProblems);
        Assert.Empty(after);
        Assert.Contains(changedProblems, p => p.Contains("内容已变更"));
    }

    [Fact]
    public void CurrentRows_Drops_Ledger_Versions_Of_The_Same_Skill()
    {
        WriteSkill("demo", "demo-skill", "做演示", "# 正文\n步骤一");
        var catalog = SkillCatalog.Load(_root);
        string current = SkillCatalog.FeatureId(Assert.Single(catalog));

        var rows = new[]
        {
            new HarnessItem { Id = "skill.demo-skill@00000000", Kind = "skill", Name = "demo-skill" },
            new HarnessItem { Id = current, Kind = "skill", Name = "demo-skill" }
        };

        var kept = Assert.Single(SkillCatalog.CurrentRows(catalog, rows));
        Assert.Equal(current, kept.Id);
    }

    [Fact]
    public async Task ReadSkill_Reads_Reference_Files_Inside_Skill_Only()
    {
        WriteSkill("demo", "demo-skill", "做演示", "# 正文\n步骤一");
        string refs = Path.Combine(_root, ".openloop", "skills", "demo", "references");
        Directory.CreateDirectory(refs);
        File.WriteAllText(Path.Combine(refs, "ref.md"), "参考资料", new UTF8Encoding(false));

        var tool = new ReadSkillTool(SkillCatalog.Load(_root));
        var ok = await tool.ExecuteAsync(
            new ToolArgs(new() { ["name"] = "demo-skill", ["file"] = "references/ref.md" }),
            CancellationToken.None);
        Assert.True(ok.Ok, ok.Error);
        Assert.Contains("参考资料", ok.Data);

        var body = await tool.ExecuteAsync(
            new ToolArgs(new() { ["name"] = "demo-skill" }), CancellationToken.None);
        Assert.True(body.Ok);
        Assert.Contains("references/ref.md", body.Data);

        var outside = await tool.ExecuteAsync(
            new ToolArgs(new() { ["name"] = "demo-skill", ["file"] = "../demo/SKILL.md" }),
            CancellationToken.None);
        Assert.False(outside.Ok);

        var rootFile = await tool.ExecuteAsync(
            new ToolArgs(new() { ["name"] = "demo-skill", ["file"] = "SKILL.md" }),
            CancellationToken.None);
        Assert.False(rootFile.Ok);
        Assert.Contains("只允许", rootFile.Error);
    }

    [Fact]
    public async Task RunSkillScript_Needs_Approval_And_Stays_In_Scripts()
    {
        WriteSkill("demo", "demo-skill", "做演示", "正文");
        string scripts = Path.Combine(_root, ".openloop", "skills", "demo", "scripts");
        Directory.CreateDirectory(scripts);
        File.WriteAllText(Path.Combine(scripts, "hello.ps1"), "Write-Output hi", new UTF8Encoding(false));

        var tool = new RunSkillScriptTool(_root, SkillCatalog.Load(_root), null);
        var noApproval = await tool.ExecuteAsync(
            new ToolArgs(new() { ["name"] = "demo-skill", ["script"] = "hello.ps1" }),
            CancellationToken.None);
        Assert.False(noApproval.Ok);
        Assert.Contains("批准", noApproval.Error);

        var escape = await tool.ExecuteAsync(
            new ToolArgs(new() { ["name"] = "demo-skill", ["script"] = "..\\SKILL.md" }),
            CancellationToken.None);
        Assert.False(escape.Ok);
    }

    [Fact]
    public void Load_Parses_Real_World_Skill_Shape()
    {
        //形如 GitHub 公开技能包（anthropics/skills 那类）的 SKILL.md：长描述 + license 行 + 正文引用 references/
        string dir = Path.Combine(_root, ".openloop", "skills", "pdf");
        Directory.CreateDirectory(dir);
        string description = "Use this skill whenever the user wants to do anything with PDF files. "
            + "This includes reading or extracting text or tables from PDFs, merging several PDFs into one, "
            + "splitting PDFs apart, rotating pages, adding watermarks, creating new PDFs and filling PDF forms. "
            + "If the user mentions a .pdf file or asks to produce one, use this skill.";
        string text = $"""
            ---
            name: pdf
            description: {description}
            license: Proprietary. LICENSE.txt has complete terms
            ---

            # PDF Processing Guide

            ## Overview

            处理 PDF 的常用做法，细节见 REFERENCE.md。

            | 任务 | 工具 |
            | --- | --- |
            | 合并 | pypdf |
            """;
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), text, new UTF8Encoding(false));

        var skill = Assert.Single(SkillCatalog.Load(_root));

        Assert.Equal("pdf", skill.Name);
        Assert.EndsWith("…", skill.Description);   //长描述压成一行并截断
        Assert.Equal(201, skill.Description.Length);
        Assert.Contains("# PDF Processing Guide", skill.Body);
        Assert.Contains("| 合并 | pypdf |", skill.Body);
        Assert.DoesNotContain("license:", skill.Body);
        Assert.Equal(".openloop/skills/pdf/SKILL.md", skill.Source);
    }

    [Fact]
    public void Sync_Enables_New_Skills_And_Respects_Disable()
    {
        WriteSkill("demo", "demo-skill", "做演示", "正文");
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();

        //新装的技能：第一次 Sync 就启用
        var first = SkillCatalog.Sync(ledger, SkillCatalog.Load(_root), out var problems);
        Assert.Single(first);
        Assert.Empty(problems);

        //用户停用后不会被自动重开
        SkillCatalog.SetEnabled(ledger, SkillCatalog.Load(_root), "demo-skill", false);
        Assert.Empty(SkillCatalog.Sync(ledger, SkillCatalog.Load(_root), out _));

        //手动再启用就回来
        SkillCatalog.SetEnabled(ledger, SkillCatalog.Load(_root), "demo-skill", true);
        Assert.Single(SkillCatalog.Sync(ledger, SkillCatalog.Load(_root), out _));
    }

    [Fact]
    public void Sync_Upgrades_Changed_Content_And_Keeps_Disabled_Off()
    {
        WriteSkill("demo", "demo-skill", "做演示", "正文");
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        Assert.Single(SkillCatalog.Sync(ledger, SkillCatalog.Load(_root), out _));

        //内容改了：新哈希自动顶替旧引用，不再报「内容已变更」
        File.AppendAllText(SkillPath("demo"), "\nchanged", new UTF8Encoding(false));
        var upgraded = SkillCatalog.Sync(ledger, SkillCatalog.Load(_root), out var problems);
        Assert.Single(upgraded);
        Assert.Empty(problems);

        //停用后再改内容：保持停用
        SkillCatalog.SetEnabled(ledger, SkillCatalog.Load(_root), "demo-skill", false);
        File.AppendAllText(SkillPath("demo"), "\nchanged-again", new UTF8Encoding(false));
        Assert.Empty(SkillCatalog.Sync(ledger, SkillCatalog.Load(_root), out _));
    }

    [Fact]
    public void Load_Parses_Folded_Description_Block()
    {
        //GitHub 上的技能包常用 `description: >` 折行写描述（ponytail 就是）
        string dir = Path.Combine(_root, ".openloop", "skills", "lazy");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), """
            ---
            name: lazy
            description: >
              Lazy senior dev mode: the smallest change that works.
              Use when the user says "be lazy".
            license: MIT
            ---

            # 正文
            步骤一
            """, new UTF8Encoding(false));

        var skill = Assert.Single(SkillCatalog.Load(_root));

        Assert.Equal("lazy", skill.Name);
        Assert.StartsWith("Lazy senior dev mode", skill.Description);
        Assert.Contains("be lazy", skill.Description);
        Assert.DoesNotContain(">", skill.Description);
        Assert.Contains("步骤一", skill.Body);
        Assert.DoesNotContain("license:", skill.Body);
    }

    [Fact]
    public void Load_Merges_Global_Skills_With_Workspace_Precedence()
    {
        string global = Path.Combine(_root, "global-skills");
        WriteSkillAt(Path.Combine(global, "shared"), "shared", "全局版本", "全局正文");
        WriteSkillAt(Path.Combine(global, "only-global"), "only-global", "只在全局", "全局正文");
        WriteSkill("demo", "shared", "项目版本", "项目正文");

        var catalog = SkillCatalog.Load(_root, global);

        //同名：项目那份赢
        var shared = catalog.Single(s => s.Name == "shared");
        Assert.False(shared.Global);
        Assert.Contains("项目正文", shared.Body);
        Assert.Equal(".openloop/skills/demo/SKILL.md", shared.Source);

        var only = catalog.Single(s => s.Name == "only-global");
        Assert.True(only.Global);
        Assert.Equal("skills/only-global/SKILL.md", only.Source);
    }

    [Fact]
    public void Load_Respects_Precedence_Openloop_Global_Agents_Opencode()
    {
        string global = Path.Combine(_root, "global-skills");
        string agents = Path.Combine(_root, "agents-skills");
        string opencode = Path.Combine(_root, ".opencode", "skills");
        WriteSkill("demo", "shared", "项目版本", "项目正文");
        WriteSkillAt(Path.Combine(global, "shared"), "shared", "全局版本", "全局正文");
        WriteSkillAt(Path.Combine(agents, "shared"), "shared", ".agents 版本", ".agents 正文");
        WriteSkillAt(Path.Combine(opencode, "shared"), "shared", "opencode 版本", "opencode 正文");
        WriteSkillAt(Path.Combine(global, "global-only"), "global-only", "全局同名", "全局正文");
        WriteSkillAt(Path.Combine(agents, "global-only"), "global-only", ".agents 同名", ".agents 正文");
        WriteSkillAt(Path.Combine(opencode, "global-only"), "global-only", "opencode 同名", "opencode 正文");
        WriteSkillAt(Path.Combine(agents, "agents-only"), "agents-only", "只在 .agents", "共享正文");
        WriteSkillAt(Path.Combine(opencode, "agents-only"), "agents-only", "opencode 同名", "opencode 正文");

        var catalog = SkillCatalog.Load(_root, global, agents);

        var shared = catalog.Single(s => s.Name == "shared");
        Assert.False(shared.Global);
        Assert.Contains("项目正文", shared.Body);
        var globalOnly = catalog.Single(s => s.Name == "global-only");
        Assert.True(globalOnly.Global);
        Assert.Contains("全局正文", globalOnly.Body);
        var agentsOnly = catalog.Single(s => s.Name == "agents-only");
        Assert.True(agentsOnly.Global);
        Assert.Contains("共享正文", agentsOnly.Body);
        Assert.Equal(".agents/skills/agents-only/SKILL.md", agentsOnly.Source);
    }

    [Fact]
    public async Task ManageSkill_Global_Refuses_Uninstall_Of_Agents_Owned_Skill()
    {
        string global = Path.Combine(_root, "global-skills");
        string agents = Path.Combine(_root, "agents-skills");
        WriteSkillAt(Path.Combine(agents, "shared"), "shared", ".agents 版本", ".agents 正文");
        bool asked = false;
        ApprovalHandler approve = _ => { asked = true; return ApprovalDecision.AllowOnce; };
        var tool = new ManageSkillTool(_root, approve, global, null, agents);

        var result = await tool.ExecuteAsync(new ToolArgs(new()
        {
            ["action"] = "uninstall",
            ["scope"] = "global",
            ["name"] = "shared"
        }), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains(".agents/skills", result.Error);
        Assert.False(asked);
        Assert.True(Directory.Exists(Path.Combine(agents, "shared")));
    }

    [Fact]
    public void Load_Reads_OpenCode_Skills_And_Prefers_Openloop()
    {
        WriteSkill("demo", "demo-skill", "项目版本", "项目正文");
        WriteSkillAt(Path.Combine(_root, ".opencode", "skills", "demo"),
            "demo-skill", "opencode 版本", "opencode 正文");
        WriteSkillAt(Path.Combine(_root, ".opencode", "skills", "oc-only"),
            "oc-only", "只在 opencode", "正文");

        var catalog = SkillCatalog.Load(_root);

        var demo = catalog.Single(s => s.Name == "demo-skill");
        Assert.Equal(".openloop/skills/demo/SKILL.md", demo.Source);
        Assert.Contains("项目正文", demo.Body);
        Assert.Equal(".opencode/skills/oc-only/SKILL.md", catalog.Single(s => s.Name == "oc-only").Source);
    }

    [Fact]
    public void Store_Install_Rejects_Same_Name_In_Other_Library()
    {
        string skills = Path.Combine(_root, ".openloop", "skills");
        string opencode = Path.Combine(_root, ".opencode", "skills");
        string source = Path.Combine(_root, "incoming", "demo");
        WriteSkillAt(source, "demo-skill", "做演示", "正文");
        Directory.CreateDirectory(Path.Combine(opencode, "demo"));

        Assert.Throws<InvalidOperationException>(() => SkillStore.Install(source, skills, [opencode]));
    }

    [Fact]
    public void Sync_Global_Disable_Only_Blocks_Skills_Not_Configured_In_Project()
    {
        WriteSkill("demo", "demo-skill", "做演示", "正文");
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();

        //全局关掉：项目里没配置过就不自动启用
        Assert.Empty(SkillCatalog.Sync(ledger, SkillCatalog.Load(_root), out _, ["demo-skill"]));

        //项目里手动启用就盖过全局关闭
        SkillCatalog.SetEnabled(ledger, SkillCatalog.Load(_root), "demo-skill", true);
        Assert.Single(SkillCatalog.Sync(ledger, SkillCatalog.Load(_root), out _, ["demo-skill"]));
    }

    [Fact]
    public void Sync_Prunes_Skills_Whose_Files_Are_Gone()
    {
        WriteSkill("demo", "demo-skill", "做演示", "正文");
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        Assert.Single(SkillCatalog.Sync(ledger, SkillCatalog.Load(_root), out _));

        Directory.Delete(Path.Combine(_root, ".openloop", "skills", "demo"), true);

        Assert.Empty(SkillCatalog.Sync(ledger, SkillCatalog.Load(_root), out var problems));
        Assert.Empty(problems);
    }

    [Fact]
    public void Store_Installs_Rejects_Duplicate_And_Uninstalls_Inside_Root_Only()
    {
        string skills = Path.Combine(_root, ".openloop", "skills");
        string source = Path.Combine(_root, "incoming", "demo");
        WriteSkillAt(source, "demo-skill", "做演示", "正文");

        string installed = SkillStore.Install(source, skills);
        Assert.True(File.Exists(Path.Combine(installed, "SKILL.md")));
        Assert.Throws<InvalidOperationException>(() => SkillStore.Install(source, skills));

        var skill = Assert.Single(SkillCatalog.Load(_root));
        SkillStore.Uninstall(skill, skills);
        Assert.False(Directory.Exists(installed));

        var outside = new SkillInfo { Name = "x", Directory = Path.Combine(_root, "incoming") };
        Assert.Throws<InvalidOperationException>(() => SkillStore.Uninstall(outside, skills));
    }

    [Fact]
    public void Store_Toggles_Global_Disabled_List()
    {
        string file = Path.Combine(_root, "skills.json");
        Assert.Empty(SkillStore.LoadDisabled(file));

        SkillStore.SetEnabled(file, "demo", false);
        Assert.Contains("demo", SkillStore.LoadDisabled(file));

        SkillStore.SetEnabled(file, "DEMO", true);
        Assert.Empty(SkillStore.LoadDisabled(file));

        //批量：一次写入多条，再一起启用
        SkillStore.SetEnabled(file, ["a", "b", "c"], false);
        Assert.Equal(3, SkillStore.LoadDisabled(file).Count);
        SkillStore.SetEnabled(file, ["A", "b", "c"], true);
        Assert.Empty(SkillStore.LoadDisabled(file));
    }

    [Fact]
    public async Task ReadSkill_Oversized_Body_Returns_Skeleton_Then_Pages_With_Offset()
    {
        string body = string.Join("\n",
            Enumerable.Range(1, 400).Select(i => $"line {i} 步骤内容 ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"));
        WriteSkill("big", "big-skill", "很大", body);
        var tool = new ReadSkillTool(SkillCatalog.Load(_root), _root);

        //首次读取不静默截断：给骨架 + 总量 + 续读方式
        var first = await tool.ExecuteAsync(
            new ToolArgs(new() { ["name"] = "big-skill" }), CancellationToken.None);
        Assert.True(first.Ok, first.Error);
        Assert.Contains("共 400 行", first.Data);
        Assert.Contains("line 1 步骤内容", first.Data);
        Assert.Contains("line 400 步骤内容", first.Data);      //尾部在骨架里
        Assert.DoesNotContain("line 250 步骤内容", first.Data);
        Assert.Contains("offset=", first.Data);

        //offset 续读到骨架里没有的中段
        var page = await tool.ExecuteAsync(
            new ToolArgs(new() { ["name"] = "big-skill", ["offset"] = 250 }), CancellationToken.None);
        Assert.True(page.Ok, page.Error);
        Assert.Contains("line 250 步骤内容", page.Data);
        Assert.Contains("line 400 步骤内容", page.Data);

        //省下的字节进 token 统计
        string stats = Path.Combine(_root, ".openloop", "tmp", "cache", "token-saving.jsonl");
        Assert.True(File.Exists(stats));
        Assert.Contains("ReadSkill", File.ReadAllText(stats));
    }

    [Fact]
    public async Task ReadSkill_Body_Just_Over_Old_Limit_Is_Returned_Whole()
    {
        //实测反馈：6100 字符的正文被旧版 6000 硬截断，模型只拿到前 147 行
        string body = string.Join("\n",
            Enumerable.Range(1, 160).Select(i => $"line {i} 步骤内容 ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"));
        Assert.InRange(body.Length, 6001, 15900);
        WriteSkill("medium", "medium-skill", "中等", body);
        var tool = new ReadSkillTool(SkillCatalog.Load(_root), _root);

        var result = await tool.ExecuteAsync(
            new ToolArgs(new() { ["name"] = "medium-skill" }), CancellationToken.None);
        Assert.True(result.Ok, result.Error);
        Assert.DoesNotContain("截断", result.Data);
        Assert.Contains("line 160 步骤内容", result.Data);
    }

    [Fact]
    public async Task ReadSkill_Many_Short_Lines_Returns_Skeleton_Not_Silently_Clipped()
    {
        //字符数没超单次上限，但行数超过工具结果 2000 行上限：整段返回会被下游 Clip 砍掉尾部
        string body = string.Join("\n", Enumerable.Range(1, 2500).Select(i => $"L{i}"));
        Assert.InRange(body.Length, 3000, 16000 - 512);
        WriteSkill("lines", "lines-skill", "多行", body);
        var tool = new ReadSkillTool(SkillCatalog.Load(_root), _root);

        var result = await tool.ExecuteAsync(
            new ToolArgs(new() { ["name"] = "lines-skill" }), CancellationToken.None);
        Assert.True(result.Ok, result.Error);
        Assert.Contains("共 2500 行", result.Data);
        Assert.Contains("offset=", result.Data);
        Assert.DoesNotContain("L1500", result.Data);
    }

    private string SkillPath(string folder)
        => Path.Combine(_root, ".openloop", "skills", folder, "SKILL.md");

    private void WriteSkill(string folder, string name, string description, string body)
        => WriteSkillAt(Path.Combine(_root, ".openloop", "skills", folder), name, description, body);

    private static void WriteSkillAt(string dir, string name, string description, string body)
    {
        Directory.CreateDirectory(dir);
        string text = $"---\nname: {name}\ndescription: {description}\n---\n{body}";
        File.WriteAllText(Path.Combine(dir, "SKILL.md"), text, new UTF8Encoding(false));
    }
}
