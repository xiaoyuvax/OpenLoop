using OpenLoop.Assets;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;
using OpenLoop.Service.OpenUI;
using OpenLoop.Service.Worker;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// LoopApp 的落盘与边界：名字归一、create 不覆盖已写的代码、Worker 只能写 .openloop/tmp。
    /// 这几条是「agent 反复迭代同一个应用」与「会话边界」的基础，改坏了很隐蔽。
    /// </summary>
    public sealed class LoopAppTests : IDisposable
    {
        private readonly string _workspace = Path.Combine(Path.GetTempPath(), "openui-ws-" + Guid.NewGuid().ToString("N"));
        private readonly string _skills = Path.Combine(Path.GetTempPath(), "openui-skills-" + Guid.NewGuid().ToString("N"));
        private readonly string _skill;

        public LoopAppTests()
        {
            Directory.CreateDirectory(_workspace);
            // 技能库布局：<root>/openui/{SKILL.md,references/runtime}——FindSkill 只认这个形状
            _skill = Path.Combine(_skills, "openui");
            Directory.CreateDirectory(Path.Combine(_skill, "references", "runtime"));
            File.WriteAllText(Path.Combine(_skill, "SKILL.md"), "# openui");
            File.WriteAllText(Path.Combine(_skill, "references", "runtime", "openui.js"), "// runtime");
            File.WriteAllText(Path.Combine(_skill, "references", "runtime", "openui.css"), "/* runtime */");
        }

        public void Dispose()
        {
            try { Directory.Delete(_workspace, true); } catch { }
            try { Directory.Delete(_skills, true); } catch { }
        }

        [Theory]
        [InlineData("订单看板", "订单看板")]
        [InlineData("sales board", "sales-board")]
        [InlineData("a/b\\c:d", "abcd")]
        [InlineData("   ", "app")]
        [InlineData("", "app")]
        public void Slug_keeps_letters_and_chinese_drops_the_rest(string input, string expect)
            => Assert.Equal(expect, LoopAppPaths.Slug(input));

        [Fact]
        public void Create_copies_the_runtime_and_writes_a_skeleton()
        {
            string dir = LoopAppPaths.Create(_workspace, "sess0001", "demo", _skill, "演示", out string error);

            Assert.Null(error);
            Assert.NotNull(dir);
            Assert.True(File.Exists(Path.Combine(dir, "index.html")));
            Assert.True(File.Exists(Path.Combine(dir, "app.js")));
            Assert.True(File.Exists(Path.Combine(dir, "runtime", "openui.js")));
            // 应用自包含：运行时跟着应用走，能整目录搬走
            Assert.Contains("runtime/openui.js", File.ReadAllText(Path.Combine(dir, "index.html")));
        }

        [Fact]
        public void Create_never_overwrites_the_agent_own_code()
        {
            string dir = LoopAppPaths.Create(_workspace, "sess0001", "demo", _skill, "演示", out _);
            string app = Path.Combine(dir, "app.js");
            File.WriteAllText(app, "// agent 写的界面");

            LoopAppPaths.Create(_workspace, "sess0001", "demo", _skill, "演示", out _);

            // 再 create 一次只补缺的文件：迭代期间不能把 agent 刚写的界面打回骨架
            Assert.Equal("// agent 写的界面", File.ReadAllText(app));
        }

        [Fact]
        public void SyncRuntime_refreshes_an_existing_app_without_touching_its_code()
        {
            string dir = LoopAppPaths.Create(_workspace, "sess0001", "demo", _skill, "演示", out _);
            File.WriteAllText(Path.Combine(dir, "app.js"), "// agent 写的界面");
            File.WriteAllText(Path.Combine(_skill, "references", "runtime", "openui.css"), "/* 新运行时 */");

            Assert.True(LoopAppPaths.SyncRuntime(dir, _skill, out string error));

            Assert.Null(error);
            Assert.Equal("/* 新运行时 */", File.ReadAllText(Path.Combine(dir, "runtime", "openui.css")));
            Assert.Equal("// agent 写的界面", File.ReadAllText(Path.Combine(dir, "app.js")));
        }

        [Fact]
        public void List_reads_the_title_from_app_json()
        {
            string dir = LoopAppPaths.Create(_workspace, "sess0001", "demo", _skill, "演示标题", out _);
            File.WriteAllText(Path.Combine(dir, "app.json"), "{\"title\":\"改过的标题\"}");

            var app = Assert.Single(LoopAppPaths.List(_workspace, "sess0001"));
            Assert.Equal("demo", app.Slug);
            Assert.Equal("改过的标题", app.Title);
        }

        [Fact]
        public async Task Tool_list_gives_absolute_paths_so_the_agent_does_not_guess()
        {
            LoopAppPaths.Create(_workspace, "sess0001", "demo", _skill, "演示", out _);
            var tool = new LoopAppTool(_workspace, "sess0001", new NoopHost());

            var result = await tool.ExecuteAsync(
                new ToolArgs(new Dictionary<string, object> { ["action"] = "list" }),
                CancellationToken.None);
            string text = result.Data;

            // agent 拿到名字后第一件事是找文件：只给 slug 它会去猜路径，白跑几次 Shell
            Assert.Contains(LoopAppPaths.For(_workspace, "sess0001", "demo"), text);
            Assert.Contains(Path.Combine(LoopAppPaths.For(_workspace, "sess0001", "demo"), "app.js"), text);
        }

        private sealed class NoopHost : ILoopAppHost
        {
            public Task<string> OpenAsync(string o, string u, string w, string k, CancellationToken c) => Task.FromResult("");
            public Task<string> EvalAsync(string o, string j, CancellationToken c) => Task.FromResult("");
            public Task<string> TableAsync(string o, string m, string w, CancellationToken c) => Task.FromResult("");
            public Task<string> ReloadAsync(string o, CancellationToken c) => Task.FromResult("");
            public Task<string> ShotAsync(string o, CancellationToken c) => Task.FromResult("");
            public Task<string> StateAsync(string o, CancellationToken c) => Task.FromResult("");
            public Task<string> UndockAsync(string o, string k, CancellationToken c) => Task.FromResult("");
            public Task<string> DockAsync(string o, CancellationToken c) => Task.FromResult("");
            public Task<string> InteractAsync(string o, bool e, CancellationToken c) => Task.FromResult("");
            public Task<string> CloseAsync(string o, CancellationToken c) => Task.FromResult("");
        }

        /// <summary>
        /// 快速表格渲染：生成的注入脚本必须包含表格原文（JSON 转义后）且不触碰磁盘。
        /// 解析逻辑（表头/分隔线/数据行）是注入脚本的运行时行为，此处只保证数据正确嵌入。
        /// </summary>
        [Theory]
        [InlineData("| 名称 | 值 |\n| --- | --- |\n| 甲 | 1 |")]
        [InlineData("| A | B |\n|---|---|\n| 1 | 2 |\n| 3 | 4 |")]
        [InlineData("前文\n\n| C | D |\n| --- | --- |\n| 5 | 6 |")]
        public void TableRender_Script_Embeds_The_Markdown(string markdown)
        {
            string js = LoopAppTableRender.Script(markdown);

            // markdown 以 JSON 字符串嵌入：原文里的 | 与中文都在脚本里
            string escaped = System.Text.Json.JsonSerializer.Serialize(markdown);
            Assert.Contains(escaped, js, StringComparison.Ordinal);
            // 脚本是一次性 IIFE，注入后返回行列数与表格自身的自然宽高（不能量页面高度：模板里 html,body 是 100% 高）
            Assert.Contains("width:tw,height:theight,viewport:window.innerWidth,overflowX:over", js);
            Assert.Contains("tbl.getBoundingClientRect().height", js);
            Assert.DoesNotContain("documentElement.scrollHeight", js);
            // 不写盘：脚本没有任何文件/磁盘操作
            Assert.DoesNotContain("File", js);
            Assert.DoesNotContain("fetch", js);
        }
        [Fact]
        public void Table_metric_is_parsed_from_the_webview_json_string()
        {
            // WebView2 的 ExecuteScriptAsync 对字符串结果会再加一层引号与转义
            string raw = "\"{\\\"header\\\":2,\\\"rows\\\":6,\\\"width\\\":1200,\\\"height\\\":640,\\\"viewport\\\":600,\\\"overflowX\\\":700}\"";
            var metric = LoopAppLayout.ParseTableMetric(raw);
            Assert.NotNull(metric);
            Assert.Equal(1200, metric.Width);
            Assert.Equal(640, metric.Height);
            Assert.Equal(600, metric.Viewport);
            Assert.Equal(700, metric.OverflowX);
            Assert.Null(LoopAppLayout.ParseTableMetric(null));
            Assert.Null(LoopAppLayout.ParseTableMetric(""));
            Assert.Null(LoopAppLayout.ParseTableMetric("null"));
        }

        /// <summary>
        /// 独立窗口客户区 = 内容尺寸 + 留白，封顶屏幕工作区 90%，并换算回物理像素。
        /// 250% DPI 下：内容 680x90 DIP → 728x180 DIP（高度取下限）→ 1820x450 物理像素。
        /// </summary>
        [Fact]
        public void Float_window_client_size_follows_the_content_and_the_screen()
        {
            var small = LoopAppLayout.FitWindow(680, 90, 2560, 1400, 2.5);
            Assert.Equal(1820, small.Width);
            Assert.Equal(450, small.Height);

            // 内容比屏幕还大：封顶工作区 90%（2560x1400 物理 → 921x504 DIP）
            var huge = LoopAppLayout.FitWindow(3000, 2000, 2560, 1400, 2.5);
            Assert.Equal(2302, huge.Width);
            Assert.Equal(1260, huge.Height);

            // 100% DPI：不留 DPI 换算的误差
            var plain = LoopAppLayout.FitWindow(300, 120, 1920, 1080, 1);
            Assert.Equal(348, plain.Width);
            Assert.Equal(180, plain.Height);
        }

        [Fact]
        public void List_does_not_create_the_directory()
        {
            // 读写分离：没建过应用时 list 不能顺手把目录建出来
            Assert.Empty(LoopAppPaths.List(_workspace));
            Assert.False(Directory.Exists(LoopAppPaths.Root(_workspace)));
        }

        [Fact]
        public void Same_app_name_in_two_sessions_does_not_overwrite_each_other()
        {
            // F-b214241c：目录按会话分开，两个会话同名应用各自独立
            string a = LoopAppPaths.Create(_workspace, "sessA", "demo", _skill, "A", out _);
            File.WriteAllText(Path.Combine(a, "app.js"), "// A");
            string b = LoopAppPaths.Create(_workspace, "sessB", "demo", _skill, "B", out _);
            File.WriteAllText(Path.Combine(b, "app.js"), "// B");

            Assert.NotEqual(a, b);
            Assert.Equal("// A", File.ReadAllText(Path.Combine(a, "app.js")));
            Assert.Equal("// B", File.ReadAllText(Path.Combine(b, "app.js")));
            Assert.Equal("sessA/demo", LoopAppPaths.Target("sessA", "demo"));
            Assert.Single(LoopAppPaths.List(_workspace, "sessA"));
            Assert.Equal(2, LoopAppPaths.List(_workspace).Count);
        }

        [Fact]
        public void Legacy_app_is_adopted_into_the_session_on_first_write()
        {
            // 旧布局 LoopApps/<应用>：会话第一次碰同名应用时迁进 LoopApps/<会话>/<应用>，内容原样保留
            string legacy = Path.Combine(LoopAppPaths.Root(_workspace), "oldapp");
            Directory.CreateDirectory(Path.Combine(legacy, "runtime"));
            File.WriteAllText(Path.Combine(legacy, "index.html"), "<html></html>");
            File.WriteAllText(Path.Combine(legacy, "app.js"), "// 旧界面");

            string dir = LoopAppPaths.Create(_workspace, "sessC", "oldapp", _skill, "旧", out _);

            Assert.Equal(LoopAppPaths.For(_workspace, "sessC", "oldapp"), dir);
            Assert.False(Directory.Exists(legacy));
            Assert.Equal("// 旧界面", File.ReadAllText(Path.Combine(dir, "app.js")));
            Assert.Single(LoopAppPaths.List(_workspace, "sessC"));
        }

        [Fact]
        public void Worker_scope_allows_loopapps_but_still_hides_the_rest_of_openloop()
        {
            var scope = new WorkspaceScope(_workspace, allowed: WorkerScopeRules.Allowed);

            Assert.True(scope.TryResolve(".openloop/tmp/LoopApps/demo/app.js", out _, out _));
            Assert.False(scope.TryResolve(".openloop/loop/findings.jsonl", out _, out _));
            Assert.False(scope.TryResolve(".openloop/eval/tasks/x.json", out _, out _));
        }

        [Fact]
        public void FindSkill_requires_both_the_skill_file_and_the_runtime()
        {
            Assert.Equal(Path.GetFullPath(_skill), LoopAppPaths.FindSkill(_workspace, _skills));

            // 只有 SKILL.md、没有 references/runtime：create 会失败，不该被当成可用技能
            string bareRoot = Path.Combine(Path.GetTempPath(), "openui-bare-" + Guid.NewGuid().ToString("N"));
            string bare = Path.Combine(bareRoot, "openui");
            Directory.CreateDirectory(bare);
            try
            {
                File.WriteAllText(Path.Combine(bare, "SKILL.md"), "# openui");
                Assert.Null(LoopAppPaths.FindSkill(_workspace, bareRoot));
            }
            finally
            {
                try { Directory.Delete(bareRoot, true); } catch { }
            }
        }

        [Fact]
        public void SyncSkill_refreshes_a_stale_copy_without_deleting_extra_files()
        {
            // 迭代发布要把仓库里的技能资产盖到部署态：只覆盖同名文件，用户自己加的文件留着
            string target = Path.Combine(Path.GetTempPath(), "openui-global-" + Guid.NewGuid().ToString("N"));
            string installed = Path.Combine(target, "openui");
            Directory.CreateDirectory(Path.Combine(installed, "references", "runtime"));
            File.WriteAllText(Path.Combine(installed, "SKILL.md"), "旧版");
            File.WriteAllText(Path.Combine(installed, "references", "runtime", "openui.css"), "旧样式");
            File.WriteAllText(Path.Combine(installed, "notes.md"), "用户自己的笔记");
            try
            {
                int copied = LoopAppPaths.SyncSkill(_skill, target, out string error);

                Assert.Null(error);
                Assert.Equal(3, copied);
                Assert.Equal("# openui", File.ReadAllText(Path.Combine(installed, "SKILL.md")));
                Assert.Equal("/* runtime */", File.ReadAllText(Path.Combine(installed, "references", "runtime", "openui.css")));
                Assert.Equal("用户自己的笔记", File.ReadAllText(Path.Combine(installed, "notes.md")));
            }
            finally
            {
                try { Directory.Delete(target, true); } catch { }
            }
        }

        [Fact]
        public void Tool_is_only_exposed_when_the_skill_is_installed()
        {
            // 没装技能时连工具名都不该出现，免得模型对着必然失败的工具反复试
            Assert.Empty(WorkerScopeRules.LoopApp(_workspace, "sess0001", Path.Combine(_skills, "missing")));
        }
    }
}
