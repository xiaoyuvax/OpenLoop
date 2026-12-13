using System.Text;
using OpenLoop.Service.Shell;
using OpenLoop.Service.Source;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// `/init` 工作区初始化与 `--init [bot]` 解析：幂等、强制覆盖 + 备份、技术栈识别、
    /// 与 BotInit 的转发关系。设计见 docs/DESIGN-INIT.md。
    /// </summary>
    public sealed class WorkspaceInitTests : IDisposable
    {
        private readonly string _dir;

        public WorkspaceInitTests()
        {
            _dir = Path.Combine(Path.GetTempPath(), "openloop-init-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(_dir);
        }

        public void Dispose()
        {
            try { Directory.Delete(_dir, recursive: true); } catch { /* 清理失败不影响结论 */ }
        }

        private string P(string name) => Path.Combine(_dir, name);

        private int Run(bool force = false, StringWriter output = null)
            => WorkspaceInit.Run(_dir, force, output ?? new StringWriter());

        [Fact]
        public void Init_creates_agents_pair_skeleton_and_ledger()
        {
            Assert.Equal(0, Run());

            Assert.True(File.Exists(P("AGENTS.md")));
            Assert.True(File.Exists(P("AGENTS.2.md")));
            Assert.True(File.Exists(P(".gitignore")));
            Assert.True(File.Exists(P(Path.Combine(".openloop", "ledger.jsonl"))));

            foreach (string dir in new[]
                     {
                         ".openloop/prompts", ".openloop/traces", ".openloop/eval/tasks",
                         ".openloop/eval/runs", ".openloop/eval/candidates",
                         ".openloop/loop/dispatch", ".openloop/tmp", ".openloop/skills"
                     })
                Assert.True(Directory.Exists(P(dir.Replace('/', Path.DirectorySeparatorChar))), dir);

            // AGENTS.md 必须带分层规则与 AGENTS.2.md 的使用指引
            string agents = File.ReadAllText(P("AGENTS.md"), Encoding.UTF8);
            Assert.Contains("AGENTS.2.md", agents);
            Assert.Contains("这个会话不知道它就一定做错吗", agents);
        }

        [Fact]
        public void Init_is_idempotent()
        {
            Assert.Equal(0, Run());
            string before = File.ReadAllText(P("AGENTS.md"), Encoding.UTF8);
            var stamp = File.GetLastWriteTimeUtc(P("AGENTS.md"));

            Assert.Equal(0, Run());

            Assert.Equal(before, File.ReadAllText(P("AGENTS.md"), Encoding.UTF8));
            Assert.Equal(stamp, File.GetLastWriteTimeUtc(P("AGENTS.md")));
            Assert.False(File.Exists(P("AGENTS.md.bak")));
        }

        [Fact]
        public void Init_does_not_overwrite_existing_agents_unless_forced()
        {
            File.WriteAllText(P("AGENTS.md"), "手写内容", new UTF8Encoding(false));

            Run();
            Assert.Equal("手写内容", File.ReadAllText(P("AGENTS.md"), Encoding.UTF8));

            Run(force: true);
            Assert.Equal("手写内容", File.ReadAllText(P("AGENTS.md.bak"), Encoding.UTF8));
            Assert.Contains("AGENTS.2.md", File.ReadAllText(P("AGENTS.md"), Encoding.UTF8));
        }

        [Fact]
        public void Gitignore_only_appends_missing_entries()
        {
            File.WriteAllText(P(".gitignore"), "keep-me\r\n", new UTF8Encoding(false));

            Run();

            string text = File.ReadAllText(P(".gitignore"), Encoding.UTF8);
            Assert.StartsWith("keep-me", text);
            Assert.Contains(".openloop/", text);
            Assert.Contains("obj/", text);
        }

        [Fact]
        public void Detects_dotnet_stack()
        {
            File.WriteAllText(P("Demo.slnx"), "<Solution />", new UTF8Encoding(false));

            var stacks = TechStackDetector.Detect(_dir);

            Assert.Contains(stacks, s => s.Label.Contains(".NET"));
            Assert.Contains(stacks, s => s.Build.Contains("dotnet build"));
        }

        [Fact]
        public void Detects_multiple_stacks_without_picking_one()
        {
            File.WriteAllText(P("package.json"), "{}", new UTF8Encoding(false));
            File.WriteAllText(P("go.mod"), "module x", new UTF8Encoding(false));

            var stacks = TechStackDetector.Detect(_dir);

            Assert.Contains(stacks, s => s.Label.Contains("Node.js"));
            Assert.Contains(stacks, s => s.Label.Contains("Go"));
        }

        [Fact]
        public void Unknown_stack_is_reported_not_guessed()
        {
            var stacks = TechStackDetector.Detect(_dir);
            Assert.Empty(stacks);

            string section = TechStackDetector.RenderEnvironmentSection(stacks, null);
            Assert.Contains("未识别技术栈", section);
        }

        [Fact]
        public void Noisy_dirs_are_skipped()
        {
            Directory.CreateDirectory(P("node_modules"));
            File.WriteAllText(Path.Combine(P("node_modules"), "package.json"), "{}", new UTF8Encoding(false));

            Assert.Empty(TechStackDetector.Detect(_dir));
        }

        [Theory]
        [InlineData(new[] { "--init" }, "")]
        [InlineData(new[] { "-init" }, "")]
        [InlineData(new[] { "--init", "bot" }, "bot")]
        [InlineData(new[] { "--init", "BOT" }, "bot")]
        [InlineData(new[] { "--init", "bot", "--portable" }, "bot")]
        [InlineData(new[] { "--workspace", "x", "--init" }, "")]
        [InlineData(new[] { "--init", "--force" }, "")]
        public void ParseVerb_accepts_predicate_plus_object(string[] args, string expected)
        {
            Assert.Equal(expected, WorkspaceInit.ParseVerb(args, out string error));
            Assert.Null(error);
        }

        [Fact]
        public void ParseVerb_rejects_unknown_object()
        {
            Assert.Null(WorkspaceInit.ParseVerb(["--init", "skills"], out string error));
            Assert.Contains("未知", error);
        }

        [Fact]
        public void BotInit_is_requested_only_by_init_bot()
        {
            Assert.True(BotInit.IsRequested(["--init", "bot"]));
            Assert.False(BotInit.IsRequested(["--init"]));
            // 旧写法不再识别：以 --init bot 为唯一规范
            Assert.False(BotInit.IsRequested(["--bot-init"]));
        }
    }
}
