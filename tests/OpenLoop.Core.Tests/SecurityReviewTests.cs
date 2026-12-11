using OpenLoop.Core.Safety;
using OpenLoop.Core.Store;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;
using Xunit;

namespace OpenLoop.Core.Tests;

public sealed class SecurityReviewTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-security-review-tests", Guid.NewGuid().ToString("N"));

    public SecurityReviewTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public async Task RecordFinding_with_security_level_lands_in_security_lane()
    {
        var tool = new RecordFindingTool(_root);
        var result = await tool.ExecuteAsync(new ToolArgs(new()
        {
            ["summary"] = "把 OPENROUTER_API_KEY 打进了命令参数",
            ["security"] = "high",
            ["evidence"] = "trace:T-1"
        }), default);

        Assert.True(result.Ok, result.Error);
        var finding = Assert.Single(FindingsLog.Read(_root));
        Assert.StartsWith("S-", finding.Id);
        Assert.Equal(FindingTriage.SecurityHigh, finding.Security);
        // 安全审查项单列一栏：不参与 harness/source 分诊
        Assert.Equal(FindingTriage.Security, finding.Target);

        var entry = Assert.Single(FindingTriage.Entries(_root));
        Assert.True(entry.Triaged);
        Assert.True(FindingTriage.IsSecurityEntry(entry));
        // 分诊与派单不给安全审查项
        Assert.Empty(FindingTriage.OpenEntries(_root));
    }

    [Fact]
    public async Task RecordFinding_rejects_unknown_security_level()
    {
        var result = await new RecordFindingTool(_root).ExecuteAsync(new ToolArgs(new()
        {
            ["summary"] = "x",
            ["security"] = "critical"
        }), default);

        Assert.False(result.Ok);
        Assert.Empty(FindingsLog.Read(_root));
    }

    [Fact]
    public void Ordinary_findings_stay_out_of_the_security_lane()
    {
        FindingsLog.Append(_root, "行高算错", target: FindingTriage.Source, objectKind: "code");

        var entry = Assert.Single(FindingTriage.Entries(_root));
        Assert.False(FindingTriage.IsSecurityEntry(entry));
        Assert.Null(entry.Finding.Security);
        Assert.Single(FindingTriage.OpenEntries(_root));
    }

    [Theory]
    [InlineData("WriteFile", "path=src/a.cs, content=…", SecuritySignal.Write)]
    [InlineData("EditFile", "path=src/a.cs", SecuritySignal.Write)]
    [InlineData("ManageSkill", "name=ponytail", SecuritySignal.Write)]
    [InlineData("Shell", "argv=[dotnet,build]", SecuritySignal.Shell)]
    [InlineData("RunSkillScript", "name=openui, script=run.ps1", SecuritySignal.Shell)]
    [InlineData("WebFetch", "url=https://example.com/a", SecuritySignal.Network)]
    [InlineData("native:bash", "command=git push origin main", SecuritySignal.Network)]
    public void Classify_maps_tools_to_signals(string tool, string detail, SecuritySignal expected)
    {
        var events = SecurityReview.Classify(_root, tool, detail);

        Assert.Contains(events, e => e.Signal == expected);
        Assert.True(SecurityReview.NeedsReview(events));
    }

    [Fact]
    public void Classify_ignores_read_only_work_inside_the_workspace()
    {
        Assert.Empty(SecurityReview.Classify(_root, "ReadFile", "path=src/a.cs"));
        Assert.Empty(SecurityReview.Classify(_root, "Grep", "pattern=class"));
        Assert.False(SecurityReview.NeedsReview([]));
        Assert.False(SecurityReview.NeedsReview(null));
    }

    [Fact]
    public void Classify_flags_paths_outside_the_workspace()
    {
        string outside = Path.Combine(Path.GetTempPath(), "elsewhere", "secret.txt");

        var events = SecurityReview.Classify(_root, "ReadFile", "path=" + outside);

        var hit = Assert.Single(events);
        Assert.Equal(SecuritySignal.OutsideWorkspace, hit.Signal);
    }

    /// <summary>
    /// 网络命令词按「词」比对：子串匹配会把 LedgerConcurrencyTests 里的 "nc"、encode 里的 "nc"
    /// 当成 nc 命令，每轮构建测试都白烧一轮安全回顾。
    /// </summary>
    [Theory]
    [InlineData("argv=[\"dotnet\", \"test\", \"tests/OpenLoop.Core.Tests\", \"--filter\", \"LedgerConcurrencyTests\"]")]
    [InlineData("argv=[\"python\", \"-X\", \"utf8\", \"-c\", \"b=s.encode('utf-8'); print(len(b))\"]")]
    [InlineData("argv=[\"git\", \"log\", \"-S\", \"push\", \"--oneline\"]")]
    public void Classify_does_not_mistake_words_for_network_commands(string detail)
    {
        var events = SecurityReview.Classify(_root, "Shell", detail);

        Assert.Contains(events, e => e.Signal == SecuritySignal.Shell);
        Assert.DoesNotContain(events, e => e.Signal == SecuritySignal.Network);
    }

    [Theory]
    [InlineData("argv=[\"zcurl\", \"GET\", \"https://api.github.com/repos/x/y\"]")]
    [InlineData("argv=[\"curl.exe\", \"-s\", \"-o\", \"NUL\", \"http://127.0.0.1:19180/api/sessions\"]")]
    [InlineData("argv=[\"cmd\", \"/c\", \"set /p K=<bus.key & curl -s http://127.0.0.1:19180\"]")]
    [InlineData("argv=[\"git\", \"push\", \"origin\", \"main\"]")]
    public void Classify_still_flags_real_network_commands(string detail)
    {
        var events = SecurityReview.Classify(_root, "Shell", detail);

        Assert.Contains(events, e => e.Signal == SecuritySignal.Network);
    }

    /// <summary>
    /// URL 里的 "s://"、JSON 转义残渣 "ps:\n" 都不是盘符路径：以前会被当成工作区外访问。
    /// </summary>
    [Theory]
    [InlineData("path=https://raw.githubusercontent.com/a/b/c.cs")]
    [InlineData("argv=[\"python\", \"-X\", \"utf8\", \"-c\", \"ps=['a.cs']\\nfor p in ps:\\n    print(p)\"]")]
    [InlineData("content=// 公众号链接走 weixin:// 协议，WebView 打不开")]
    public void Classify_does_not_mistake_urls_for_outside_paths(string detail)
    {
        var events = SecurityReview.Classify(_root, "Shell", detail);

        Assert.DoesNotContain(events, e => e.Signal == SecuritySignal.OutsideWorkspace);
    }

    /// <summary>
    /// 文件类工具只看路径参数：WriteFile 的正文里写到别处的路径不等于真的访问了那里
    /// （以前把 content 一起扫，每写一段带路径的代码就报一次「工作区外访问」）。
    /// </summary>
    [Fact]
    public void Classify_reads_only_path_arguments_of_file_tools()
    {
        string outside = Path.Combine(Path.GetTempPath(), "elsewhere", "secret.txt");
        var args = new Dictionary<string, object>
        {
            ["path"] = "docs/plan.md",
            ["content"] = "参考 " + outside + " 里的写法"
        };

        var events = SecurityReview.Classify(_root, "WriteFile", args);

        Assert.Contains(events, e => e.Signal == SecuritySignal.Write);
        Assert.DoesNotContain(events, e => e.Signal == SecuritySignal.OutsideWorkspace);
    }

    [Fact]
    public void Classify_still_flags_an_outside_path_argument()
    {
        string outside = Path.Combine(Path.GetTempPath(), "elsewhere", "secret.txt");
        var args = new Dictionary<string, object> { ["path"] = outside, ["content"] = "x" };

        var events = SecurityReview.Classify(_root, "WriteFile", args);

        Assert.Contains(events, e => e.Signal == SecuritySignal.OutsideWorkspace);
    }

    /// <summary>
    /// ownRoots（本角色读边界内的应用自产数据根）：读其中的会话落盘与日志不算「工作区外访问」，
    /// 根之外的路径照旧算；不给 ownRoots 时一行也不少（Worker 读别的项目的会话仍算越界，F-c6ec15f3）。
    /// </summary>
    [Fact]
    public void Classify_lets_own_data_roots_through_but_not_anything_else()
    {
        string baseDir = Path.Combine(Path.GetTempPath(), "openloop-security-ownroots", Guid.NewGuid().ToString("N"));
        string data = Path.Combine(baseDir, "OpenLoop");
        string chats = Path.Combine(data, "chats", "c4873abed84de5b7.json");
        string outside = Path.Combine(baseDir, "OtherApp", "secret.txt");

        Assert.Empty(SecurityReview.Classify(_root, "ReadFile", "path=" + chats, [data]));
        Assert.Empty(SecurityReview.Classify(_root, "ReadFile", new Dictionary<string, object>
            { ["path"] = chats }, [data]));

        Assert.Contains(SecurityReview.Classify(_root, "ReadFile", "path=" + outside, [data]),
            e => e.Signal == SecuritySignal.OutsideWorkspace);
        Assert.Contains(SecurityReview.Classify(_root, "ReadFile", "path=" + chats),
            e => e.Signal == SecuritySignal.OutsideWorkspace);
    }

    [Fact]
    public void Review_prompt_asks_for_one_line_conclusion_and_keeps_details_in_findings()
    {
        var events = SecurityReview.Classify("D:/work", "Shell", "Command=git push origin main");
        string prompt = SecurityReview.ReviewPrompt(events);

        // 宿主统计清单照旧给全（判据要看得出统计了什么），但正文只留一句结论、细节进 findings
        Assert.Contains("对外网络访问", prompt);
        Assert.Contains("未发现可疑问题", prompt);
        Assert.Contains("正文只写一句结论", prompt);
        Assert.Contains("evidence / suggestion", prompt);
        // 宿主不再另挂折叠行：不能再要求「整轮不输出正文」（那会与正文那一份重复，或干脆什么都没有）
        Assert.DoesNotContain("整轮不输出任何正文", prompt);
        // 旧的「没有可疑问题就一句话说明」会逼出一整段复述，必须已经去掉
        Assert.DoesNotContain("一句话说明「安全回顾：未发现可疑问题」", prompt);
    }

    [Fact]
    public void Review_round_is_recognised_by_its_first_line()
    {
        var prompt = SecurityReview.ReviewPrompt(SecurityReview.Classify("D:/work", "WriteFile", "path=a.cs"));

        Assert.True(SecurityReview.IsReviewPrompt(prompt));
        Assert.True(SecurityReview.IsReviewPrompt("\n\n  " + prompt));
        Assert.False(SecurityReview.IsReviewPrompt("帮我改一下这个文件"));
        Assert.False(SecurityReview.IsReviewPrompt(null));
    }

    [Fact]
    public void Conclusion_says_whether_anything_was_found()
    {
        Assert.Equal("未发现可疑问题", SecurityReview.Conclusion([]));
        Assert.Equal("1 条：把密钥打进了命令参数", SecurityReview.Conclusion(
        [
            new FindingRecord { Id = "F-1", Summary = "把密钥打进了命令参数" }
        ]));
        string two = SecurityReview.Conclusion(
        [
            new FindingRecord { Id = "F-1", Summary = "越权读取了工作区外" },
            new FindingRecord { Id = "F-2", Summary = "残留凭据" }
        ]);
        Assert.StartsWith("2 条：", two);
        Assert.Contains("等", two);
    }

    [Fact]
    public void Review_prompts_forbid_continuing_the_task_and_ask_for_levels()
    {
        var events = SecurityReview.Classify(_root, "WriteFile", "path=.env");

        string prompt = SecurityReview.ReviewPrompt(events);

        Assert.Contains("不要继续原任务", prompt);
        Assert.Contains("RecordFinding", prompt);
        Assert.Contains("high", prompt);
        Assert.Contains("medium", prompt);
        Assert.Contains("low", prompt);

        string notice = SecurityReview.NoticeText([FindingsLog.Read(_root).FirstOrDefault() ?? new FindingRecord
        {
            Id = "F-1", Security = FindingTriage.SecurityMedium, Summary = "残留凭据"
        }]);
        Assert.Contains("安全审查", notice);
    }
}
