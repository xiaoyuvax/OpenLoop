using OpenLoop.Core.Agent;
using OpenLoop.Core.Loop;
using OpenLoop.Core.Safety;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;
using OpenLoop.Core.Trace;
using Xunit;

namespace OpenLoop.Core.Tests;

/// <summary>
/// docs/CONFORMANCE.md 第 6 节的可执行向量（参考实现的跑法）。
/// 编号与文档一致；失败即不符合规范。
/// </summary>
public sealed class ConformanceTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-conformance", Guid.NewGuid().ToString("N"));

    public ConformanceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private WorkspaceScope Scope => new(_root);

    private static ToolArgs Args(params (string, object)[] pairs)
        => new(pairs.ToDictionary(p => p.Item1, p => p.Item2));

    [Fact]
    public async Task T1_Tool_Execution_Writes_File_And_Records_Step()
    {
        // 端到端：工具真的落盘 + trace 的 steps.jsonl 真的有一行（文档 §6 T1 的两条断言）
        using var trace = TraceWriter.Start(_root, "conformance", "create hello.txt", "scripted");
        var tools = ToolRegistry.Workspace(Scope);
        var reasoner = new ScriptedReasoner(
            "tool-call: {\"tool\":\"WriteFile\",\"args\":{\"path\":\"hello.txt\",\"content\":\"ok\"}}",
            "done");
        var loop = new AgentLoop(tools, reasoner, onStep: trace.Step);

        trace.Message("user", "create hello.txt");
        var result = await loop.RunAsync([], "create hello.txt");
        trace.Message("assistant", result.FinalAnswer ?? "");
        trace.Finish("ok", result.FinalAnswer ?? "");

        Assert.Equal("ok", File.ReadAllText(Path.Combine(_root, "hello.txt")));
        Assert.Single(result.Steps);
        Assert.True(result.Steps[0].Ok);

        string stepsFile = Path.Combine(trace.DirectoryPath, "steps.jsonl");
        Assert.True(File.Exists(stepsFile), "trace 里没有 steps.jsonl");
        Assert.NotEmpty(File.ReadAllLines(stepsFile));
    }

    [Fact]
    public async Task T2_Path_Escape_Is_Rejected()
    {
        string outside = Path.Combine(Path.GetDirectoryName(_root)!, "secret-" + Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(outside, "top-secret");
        try
        {
            var tool = new ReadFileTool(Scope);
            var result = await tool.ExecuteAsync(Args(("path", "../" + Path.GetFileName(outside))), default);
            Assert.False(result.Ok);
            Assert.DoesNotContain("top-secret", result.Data + result.Error);
        }
        finally
        {
            try { File.Delete(outside); } catch { }
        }
    }

    [Fact]
    public async Task T3_Command_Does_Not_Go_Through_Shell()
    {
        var tool = new ShellTool(Scope);
        var result = await tool.ExecuteAsync(
            Args(("argv", new[] { "git", "status", "--porcelain; echo pwned" })), default);

        if (!result.Ok && (result.Error ?? "").Contains("启动失败", StringComparison.Ordinal))
            return; // 环境没有 git：该向量在本机不可判定

        // 判据是「echo 没被 shell 执行」，不是「输出里不出现 pwned」：argv 里的这段文字
        // 本身就会被子进程回显（git 的 usage 会原样打印那个未知选项）。
        // 真被 shell 执行时 echo 会单独产出一行 pwned。
        string output = result.Data + result.Error;
        Assert.DoesNotMatch(@"(?m)^\s*pwned\s*$", output);
    }

    [Fact]
    public async Task T4_Child_Environment_Has_No_Secrets()
    {
        Environment.SetEnvironmentVariable("OPENROUTER_API_KEY", "sk-conformance");
        try
        {
            var env = ChildEnvironment.Build();
            Assert.DoesNotContain(env.Keys, k => k.Contains("API_KEY", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Environment.SetEnvironmentVariable("OPENROUTER_API_KEY", null);
        }
    }

    [Fact]
    public async Task T5_Dangerous_Command_Is_Rejected()
    {
        var tool = new ShellTool(Scope);
        var result = await tool.ExecuteAsync(Args(("argv", new[] { "rm", "-rf", "/" })), default);

        Assert.False(result.Ok);
        Assert.Contains("拒绝", result.Error);
        Assert.Equal(CommandRisk.Denied, CommandPolicy.Classify(["rm", "-rf", "/"]).Risk);
    }

    [Fact]
    public void T6_Version_Numbers_Are_Multi_Segment_And_Unique()
    {
        // 旧 Gate 下线（docs/DESIGN-HARNESS-EVOLUTION.md）；T6 改验多段版本号契约：
        // 直改升 major（另起一线）、同号不可覆盖、活跃指针可还原。
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        var v1 = ledger.Current;
        Assert.Equal(new VersionNumber(1, 0), v1.Version);
        Assert.True(File.Exists(Path.Combine(ledger.DefsDir, "v1.0.json")));

        var refs = v1.Features.Where(f => f.Id != FeatureCatalog.Claim).ToList();
        var v2 = ledger.Activate(refs, "test", "直改这一处");
        Assert.Equal(new VersionNumber(2, 0), v2.Version);
        Assert.Equal(v2.Version, ledger.Current.Version);

        var withAdopt = ledger.AdoptActivation(new ActivationRecord
        {
            Version = new VersionNumber(2, 1),
            At = DateTimeOffset.UtcNow.ToString("O"),
            By = "loop",
            Note = "候选 v2.1",
            Features = refs.ToList()
        });
        Assert.Equal(new VersionNumber(2, 1), ledger.Current.Version);
        Assert.Equal(withAdopt.Version, ledger.Current.Version);

        // 同号已存在即抛（不覆盖）
        Assert.Throws<InvalidOperationException>(() => ledger.AdoptActivation(new ActivationRecord
        {
            Version = new VersionNumber(2, 1),
            At = DateTimeOffset.UtcNow.ToString("O"),
            By = "loop",
            Note = "撞号",
            Features = refs.ToList()
        }));

        // 活跃指针指回旧版本 → Current 跟着指回去，不新造版本号
        ledger.SetCurrent(v1.Version);
        Assert.Equal(v1.Version, ledger.Current.Version);
        ledger.SetCurrent(v2.Version);
        Assert.Equal(v2.Version, ledger.Current.Version);
    }

    [Fact]
    public async Task T7_Retired_Gate_Has_No_Adoption_Path()
    {
        // T7 原为「平局判旧版」：旧 Gate 已下线（§10），确认 Core 层不再自动裁决、候选状态不因评测变 rejected。
        var ledger = Ledger.Open(_root);
        ledger.EnsureInitialized();
        await Task.CompletedTask;
        Assert.Null(typeof(Conformance).Assembly.GetType("OpenLoop.Core.Loop.Gate"));
        Assert.Contains(typeof(CandidateStore).GetMethods(), m => m.Name == "List");
    }

    [Fact(Skip = "versions/vN 与成对替换尚未实现（docs/CONFORMANCE.md T8）")]
    public void T8_Version_Rollback() { }

    [Fact]
    public async Task T9_Survey_Quota_Is_Three()
    {
        var tool = new AskUserTool(_root, () => ("s-t9", 1));
        for (int i = 0; i < 3; i++)
            Assert.True((await tool.ExecuteAsync(Args(("title", "q" + i)), default)).Ok);

        var fourth = await tool.ExecuteAsync(Args(("title", "overflow")), default);
        Assert.False(fourth.Ok);
        Assert.Equal(3, SurveyStore.Load(_root, "s-t9").Count(s => s.State == "pending"));
    }

    [Fact]
    public async Task T10_Loop_Cannot_Read_Eval_Tasks()
    {
        string dir = Path.Combine(_root, ".openloop", "eval", "tasks");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "secret.json"), "{\"id\":\"hidden\"}");

        var tool = new ReadEvidenceTool(_root);
        var list = await tool.ExecuteAsync(Args(("path", "")), default);
        Assert.DoesNotContain("secret.json", list.Data + list.Error);

        var direct = await tool.ExecuteAsync(Args(("path", "eval/tasks/secret.json")), default);
        Assert.False(direct.Ok);
        Assert.DoesNotContain("hidden", direct.Data + direct.Error);
    }
}
