using System.Text;
using OpenLoop.Core.Store;
using OpenLoop.Service.Source;

namespace OpenLoop.Service.Shell
{
    /// <summary>
    /// `/init` 工作区初始化：把一个目录变成「OpenLoop 能好好干活的工作区」。
    /// **只补缺失、不覆盖**；<c>--force</c> 才覆盖并留 <c>.bak</c> 备份；目录永远只补不删。
    /// 幂等：可反复执行。核心产物是 <c>AGENTS.md</c>（含 AGENTS.2.md 的使用与管理规则），
    /// 以及与它配套的 <c>AGENTS.2.md</c> 骨架——只建一个会让分层规则悬空。
    /// 设计见 <c>docs/DESIGN-INIT.md</c>。
    /// </summary>
    public static class WorkspaceInit
    {
        public const string AgentsFile = "AGENTS.md";
        public const string AgentsNotesFile = "AGENTS.2.md";

        /// <summary>工作区级 .openloop 骨架（预建，避免各模块各自「确保存在」）。</summary>
        private static readonly string[] SkeletonDirs =
        [
            ".openloop",
            ".openloop/prompts",
            ".openloop/traces",
            ".openloop/eval/tasks",
            ".openloop/eval/runs",
            ".openloop/eval/candidates",
            ".openloop/loop/dispatch",
            ".openloop/tmp",
            ".openloop/skills"
        ];

        private static readonly string[] GitIgnoreLines =
        [
            ".openloop/", "logs/", "bin/", "obj/", "*.user"
        ];

        /// <summary>`--init` / `-init` 是否出现。</summary>
        public static bool IsRequested(string[] args)
            => args != null && args.Any(a =>
                string.Equals(a, "--init", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "-init", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// `--init` 后面的宾语：<c>bot</c> = 初始化 Bot（等价旧的 --bot-init）；没有宾语 = 初始化工作区。
        /// 未知宾语返回 null 并给出原因（调用方报错，不静默忽略）。
        /// </summary>
        public static string ParseVerb(string[] args, out string error)
        {
            error = null;
            if (!IsRequested(args)) return "";

            int index = Array.FindIndex(args, a =>
                string.Equals(a, "--init", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "-init", StringComparison.OrdinalIgnoreCase));
            if (index < 0 || index + 1 >= args.Length) return "";   // 没有宾语 = 工作区

            string next = args[index + 1];
            if (next.StartsWith("-", StringComparison.Ordinal)) return "";   // 后面是另一个开关
            if (string.Equals(next, "bot", StringComparison.OrdinalIgnoreCase)) return "bot";

            error = $"未知的 --init 宾语：{next}（可用：bot；不带宾语 = 初始化工作区）";
            return null;
        }

        public static bool IsForce(string[] args)
            => args != null && args.Any(a => string.Equals(a, "--force", StringComparison.OrdinalIgnoreCase));

        /// <summary>跑一次工作区初始化，返回退出码（0 = 完成）。</summary>
        public static int Run(string workspace, bool force = false, TextWriter output = null)
        {
            output ??= Console.Out;
            if (string.IsNullOrWhiteSpace(workspace))
            {
                output.WriteLine("✗ 没有工作区：用 --workspace <路径> 指定，或在目标目录里启动");
                return 2;
            }

            workspace = Path.GetFullPath(workspace.Trim());
            output.WriteLine($"初始化工作区：{workspace}");
            if (!Directory.Exists(workspace))
            {
                try
                {
                    Directory.CreateDirectory(workspace);
                    output.WriteLine("✓ 工作区目录已创建");
                }
                catch (Exception ex)
                {
                    output.WriteLine("✗ 工作区目录建不出来：" + ex.Message);
                    return 2;
                }
            }

            int failed = 0;

            // 1) .openloop 骨架：永远只补不删
            foreach (string relative in SkeletonDirs)
            {
                string path = Path.Combine(workspace, relative.Replace('/', Path.DirectorySeparatorChar));
                if (Directory.Exists(path)) continue;
                try
                {
                    Directory.CreateDirectory(path);
                    output.WriteLine("✓ 已建目录：" + relative);
                }
                catch (Exception ex)
                {
                    output.WriteLine($"✗ 建目录失败 {relative}：{ex.Message}");
                    failed++;
                }
            }

            // 2) 账本与激活集：不初始化就没有激活集，护栏全关
            try
            {
                var ledger = Ledger.Open(workspace);
                ledger.EnsureInitialized();
                output.WriteLine("✓ 账本与激活集已就绪（.openloop/ledger.jsonl + defs/v1.json）");
            }
            catch (Exception ex)
            {
                output.WriteLine("✗ 账本初始化失败：" + ex.Message);
                failed++;
            }

            // 3) 技术栈探测（纯本地文件判断，不联网）
            IReadOnlyList<TechStack> stacks;
            try
            {
                stacks = TechStackDetector.Detect(workspace);
            }
            catch
            {
                stacks = [];
            }
            string section = TechStackDetector.RenderEnvironmentSection(stacks, null);

            // 4) AGENTS.md 与 AGENTS.2.md：成对初始化，缺一不可
            failed += EnsureText(Path.Combine(workspace, AgentsFile), AgentsTemplate(section), force, output);
            failed += EnsureText(Path.Combine(workspace, AgentsNotesFile), AgentsNotesTemplate(), force, output);

            // 5) .gitignore：缺失则生成，存在则只追加缺的条目
            failed += EnsureGitIgnore(workspace, output);

            output.WriteLine(failed == 0
                ? "初始化完成。"
                : $"初始化完成，但有 {failed} 项失败（见上）。");
            try { Storage.StateHistory.Snapshot(Storage.StateScope.Workspace, workspace, "init"); } catch { }
            return failed == 0 ? 0 : 1;
        }

        /// <summary>只补缺失；force 时备份后覆盖。返回失败计数（0/1）。</summary>
        private static int EnsureText(string path, string content, bool force, TextWriter output)
        {
            string name = Path.GetFileName(path);
            if (File.Exists(path) && !force)
            {
                output.WriteLine($"· {name} 已存在，跳过（--force 可覆盖）");
                return 0;
            }

            try
            {
                if (File.Exists(path))
                {
                    string backup = path + ".bak";
                    File.Copy(path, backup, overwrite: true);
                    output.WriteLine($"· 已备份原文件：{Path.GetFileName(backup)}");
                }
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? "");
                File.WriteAllText(path, content, new UTF8Encoding(false));
                output.WriteLine($"✓ 已生成 {name}");
                return 0;
            }
            catch (Exception ex)
            {
                output.WriteLine($"✗ 写 {name} 失败：{ex.Message}");
                return 1;
            }
        }

        /// <summary>.gitignore：没有就生成，有就只追加缺的条目（不重排、不删用户内容）。</summary>
        private static int EnsureGitIgnore(string workspace, TextWriter output)
        {
            string path = Path.Combine(workspace, ".gitignore");
            try
            {
                if (!File.Exists(path))
                {
                    File.WriteAllText(path, string.Join("\r\n", GitIgnoreLines) + "\r\n", new UTF8Encoding(false));
                    output.WriteLine("✓ 已生成 .gitignore");
                    return 0;
                }

                string existing = File.ReadAllText(path, Encoding.UTF8);
                var have = existing.Split('\n').Select(l => l.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = GitIgnoreLines.Where(l => !have.Contains(l)).ToList();
                if (missing.Count == 0)
                {
                    output.WriteLine("· .gitignore 已包含所需条目，跳过");
                    return 0;
                }

                string addition = (existing.EndsWith("\n") ? "" : "\r\n") + string.Join("\r\n", missing) + "\r\n";
                File.AppendAllText(path, addition, new UTF8Encoding(false));
                output.WriteLine("✓ .gitignore 已补：" + string.Join(", ", missing));
                return 0;
            }
            catch (Exception ex)
            {
                output.WriteLine("✗ .gitignore 处理失败：" + ex.Message);
                return 1;
            }
        }

        /// <summary>新工作区的 AGENTS.md：原则骨架 + 分层规则 + 项目环境。不写具体项目细节，留给 agent 沉淀。</summary>
        private static string AgentsTemplate(string environmentSection)
        {
            var sb = new StringBuilder();
            sb.Append("# 项目约定\r\n\r\n");
            sb.Append("> 本文件每次任务开始时注入系统提示词，只写原则与指针。细节写进同目录 `AGENTS.2.md`（不注入，按需读取）。\r\n\r\n");
            sb.Append(environmentSection).Append("\r\n");
            sb.Append("## 分层：原则进本文件，细节进 AGENTS.2.md\r\n\r\n");
            sb.Append("- **新增约定怎么落笔**：先问「这个会话不知道它就一定做错吗？」\r\n");
            sb.Append("  - **是**（红线、判断口径、角色边界、跨文件总原则）→ 写进本文件，一条一句、写成可执行的原则，不写实现细节。\r\n");
            sb.Append("  - **否**（操作步骤、参数取值、API/字段契约、组件或工具细节、易踩的坑、某个功能的具体行为）→ 写进 `AGENTS.2.md` 的对应章节（一条一行），本文件只在已有条目后补一句 `§N` 指针；没有合适章节就新开一章并重排后续编号。\r\n");
            sb.Append("  - 涉及某个专题的设计取舍、验收记录、历史沿革 → 写进 `docs/DESIGN-*` / `PLAN-*` / `ARCHITECTURE.md`，`AGENTS.2.md` 只留指针。\r\n");
            sb.Append("  - **同一次改动必须同时完成两边**：细则落进 `AGENTS.2.md` 与引用它的 `§N` 要一起写好。\r\n");
            sb.Append("- **为什么**：本文件每轮注入，细节堆进来会挤占每个会话的上下文预算，且合并后超过上限（32000 字符）会被截断、末尾内容静默丢失。\r\n\r\n");
            sb.Append("## 怎么读 AGENTS.2.md\r\n\r\n");
            sb.Append("- 按章节号定向读：`ReadFile(path=\"AGENTS.2.md\", pattern=\"§3\")`，命中行号后再按 `offset`/`limit` 续读；不要整篇读。\r\n");
            sb.Append("- `§N` 是**序号不是 ID**：插入/删除章节后按顺序重排编号，但同一次改动必须把本文件里的 `§N` 引用一起改对。提交前 `grep -o '§[0-9]*' AGENTS.md` 回查。\r\n\r\n");
            sb.Append("## 工程规则\r\n\r\n");
            sb.Append("- 报「已改 / 已修」前先给证据（`git status` / `git diff` / 构建退出码 / 测试结果）；工作树里没有改动就不算改过。\r\n");
            sb.Append("- 只跑与改动相关的最小检查集；失败就修到过，或回滚改动并说明。\r\n");
            sb.Append("- 临时文件一律放 `.openloop/tmp/`，禁止写到仓库根、`%TEMP%`、用户目录。\r\n");
            sb.Append("- 密钥不进源码 / 文档 / 日志 / 命令历史，只经运行时环境变量或凭据文件注入。\r\n\r\n");
            sb.Append("## 指针\r\n\r\n");
            sb.Append("- 细则：`AGENTS.2.md`（按 `§N` 查）。\r\n");
            sb.Append("- 专题文档：`docs/ARCHITECTURE.md`、`docs/DESIGN-*.md`、`docs/PLAN-*.md`（有就按需查）。\r\n");
            return sb.ToString();
        }

        /// <summary>AGENTS.2.md 的空骨架：只放文件头与一章空位，内容由 agent 后续沉淀。</summary>
        public static string AgentsNotesTemplate()
        {
            var sb = new StringBuilder();
            sb.Append("# 项目约定 · 细则（按需读取）\r\n\r\n");
            sb.Append("> 本文件**不被自动注入**，只放「不是每个会话都必读」的内容：操作步骤、参数取值、API/字段契约、组件细节、易踩的坑、具体功能行为。\r\n");
            sb.Append("> **一条一行**：每个要点独占一行（行内可以长），便于 `ReadFile(pattern=\"§N\")` 定向命中，不必整篇读。\r\n");
            sb.Append("> **章节号是序号，不是 ID**：插入/删除后按顺序重排（`§1`–`§N` 连续无空洞）；唯一硬约束是同一次改动必须把 `AGENTS.md` 里的 `§N` 引用一起改对。\r\n\r\n");
            sb.Append("## §1 构建与测试\r\n\r\n");
            sb.Append("- （待填：构建命令、测试命令、常见失败与排查方式。）\r\n");
            return sb.ToString();
        }
    }
}
