# `/init` 工作区初始化设计

> 状态：**设计稿（2026-12-12），未实现**。本文定命令形态、初始化内容、技术栈探测与复用点；实现时以本文为准，代码落点写在每节末尾。
> 关联：`docs/DESIGN-AGENTS-LAYERED.md`（AGENTS.md / AGENTS.2.md 分层）、`docs/CONFORMANCE.md` §2（约定文件名规范）、`docs/DESIGN-BOT-MODE.md` §12.3（Bot 体检）。

## 1. 目标

一条命令把一个目录变成「OpenLoop 能好好干活的工作区」：**补缺失，不覆盖已有**。核心是初始化 `AGENTS.md`（并把 `AGENTS.2.md` 的使用与管理规则写进去），顺带补齐 `.openloop/` 骨架、激活集、`.gitignore` 与技术栈信息。

**幂等**：可反复执行，只补缺的部分。

## 2. 命令形态

会话命令与 CLI 共用同一套语法和同一份实现（`/bot-init` 与 `--bot-init` 已是这种对称的先例，见 `SessionView.cs:1691-1695`、`Program.cs:34-40`）。

| 用途 | 会话命令 | CLI |
|---|---|---|
| 初始化工作区 | `/init` | `--init`（兼容 `-init`） |
| 初始化 bot | `/init bot` | `--init bot` |
| 便携包形态（仅 bot） | — | `--init bot --portable` |
| 允许覆盖已有文件 | `/init --force` | `--init --force` |

**语法取舍**：`--init bot` 是「谓词 + 宾语」，不用 `--init --bot`（两个平级谓词，语义不准）也不用 `--init-bot`（复合词，无法扩展）。解析时先找 `--init`/`-init`，再看紧随其后的 token 是否命中已知宾语（`bot`）；未知宾语报错而不是静默忽略。

**兼容**：`--bot-init` 保留为 `--init bot` 的别名。`BotLauncher` 生成的 `start-bot.*` 里已经写死了 `-BotMode --bot-init`（`BotLauncher.cs:30,52`），用户目录里已有这类脚本，删别名会让它们失效。

**实现落点**：`Service/Shell/WorkspaceInit.cs`（新增，`/init` 本体）；`/init bot` 直接调 `BotInit.Run(workspace, portable, output)`（`BotInit.cs:73`），不写第二份。入口三处各自只做解析转发——`SessionView.TryRunCommand`（壳内会话命令）、`Program.cs:34-46`（WinForms 壳 CLI）、`OpenLoop.Shell/Program.cs:102-125`（跨平台壳）。

## 3. 初始化内容

### 3.1 必做（缺了功能不正常）

1. **`AGENTS.md`**：不存在才生成。内容 = 通用原则骨架 + 本文件（AGENTS.2.md）的使用与管理规则 + 探测到的工作区信息（见 §4）。模板要写清「以后新增约定按什么判据分流」，否则分层规则在新工作区里不生效。
2. **`AGENTS.2.md`**：不存在才生成空骨架（文件头说明 + `§1` 空章）。**必须与 AGENTS.md 同时初始化**——只建一个会让规则悬空。
3. **`.openloop/` 骨架**：`prompts/`、`traces/`、`eval/tasks`、`eval/runs`、`eval/candidates`、`loop/dispatch`、`tmp/`。预建是为了避免各模块各自「确保存在」、各写一份。
4. **账本与激活集**：`ledger.jsonl` + `defs/v1.json`，用 `FeatureCatalog.SeedFeatures()` / `SeedActivation()`（`Store/FeatureCatalog.cs:93,300`）。不初始化就没有激活集，护栏全关。

### 3.2 建议做（能跑但体验差）

5. **`.gitignore`**：缺失则生成，含 `.openloop/`、`logs/`、`bin/`、`obj/`；已存在则只追加缺的条目（不重排、不删用户内容）。
6. **工作区级设置**（`WorkspaceSettings`）：只写必要默认（模型、强度），**不复制全局密钥**——密钥只走全局配置，工作区覆盖层不存密钥。
7. **技能目录**：建 `.openloop/skills/` 并跑一次首次扫描登记；不装任何技能。

### 3.3 明确不做

- 不初始化 findings / triage（演进产物，空着才对）。
- 不建 `versions/`（安装级，不是工作区级）。
- 不自动装技能、不自动改全局配置、不建 trace 历史。

## 4. 技术栈探测

**复用**：`EnvironmentGuide.ProbeAsync`（`src/OpenLoop.Service/Source/EnvironmentGuide.cs:59`）已给出 `EnvironmentFacts`（`GitAvailable` / `DotnetAvailable` / `SourcePresent` / `SourceState` 等，带 5 分钟缓存），直接取用，不另写环境探测。

**技术栈**只做极轻的文件存在判断，看工作区根一层 + 一层子目录（不做全树扫描，避免命中 `node_modules` 里的假信号）：

| 信号文件 | 判定 |
|---|---|
| `*.slnx` / `*.sln` + `*.csproj` | .NET / C# |
| `package.json` | Node.js（有 `vite.config.*` 记 Vite；读 `scripts` 取命令） |
| `pyproject.toml` / `requirements.txt` / `setup.py` | Python（`[tool.poetry]` 记 Poetry） |
| `Cargo.toml` | Rust |
| `go.mod` | Go |
| `pom.xml` / `build.gradle*` | Java / Kotlin |
| `CMakeLists.txt` / `Makefile` | C / C++ |
| `Dockerfile` / `docker-compose.yml` | 容器化（叠加标记，不作主判据） |

规则：
- 多信号并存时**全部列出**（monorepo 常见），不强行选一个。
- 探测不到写「未识别技术栈」，让 agent 自己补，**不乱猜**。
- 只在 `/init` 时跑一次，结果落进 AGENTS.md；**不做每轮探测**。

产出写进 `AGENTS.md` 的固定小节（可手工改，/init 重跑不覆盖已有该节）：

```markdown
## 项目环境（/init 生成，可手工改）
- 技术栈：.NET 10 / C#（OpenLoop.slnx）
- 构建：dotnet build OpenLoop.slnx
- 测试：dotnet test tests/OpenLoop.Core.Tests
- 环境：git 可用 / dotnet 可用
```

## 5. AGENTS.md 模板要点

`/init` 生成的 `AGENTS.md` 必须包含这几块（顺序固定，便于人读）：

1. 项目定位（一句话，技术栈探测结果填入）
2. **分层规则**：本文只写原则；细节写进 `AGENTS.2.md` 并留 `§N` 指针；同一次改动两边一起完成。判据写全：「这个会话不知道它就一定做错吗？」
3. `AGENTS.2.md` 的**使用方式**：怎么按章节号检索（`ReadFile(path="AGENTS.2.md", pattern="§7")`）、`§N` 是序号可重排但引用必须同步改、一条一行。
4. 构建与测试命令（按技术栈取模板，不认识则留空待填）
5. 指向 `charter.md` / `docs/CONFORMANCE.md` / `docs/IMPLEMENTATION.md` 的指针

## 6. 覆盖与备份

- 默认**只补缺失**：文件存在就跳过，输出「已存在，跳过」。
- `--force` 才覆盖；覆盖前把原文件写成 `<名>.bak`（同目录），输出备份路径。
- 目录类（`.openloop/*`）永远只补不删。

## 7. 验收

- 空目录跑 `/init` → 生成 `AGENTS.md`、`AGENTS.2.md`、`.openloop/` 七个子目录、`ledger.jsonl` + `defs/v1.json`、`.gitignore`；退出码 0。
- 再跑一次 → 全部「已存在，跳过」，文件内容与 mtime 不变（幂等）。
- 已有 `AGENTS.md` 跑 `/init` → 不覆盖；`/init --force` → 覆盖并留下 `.bak`。
- `.NET` 仓库里跑 → `AGENTS.md` 的「项目环境」段识别出 .NET 与构建/测试命令；空目录跑 → 写「未识别技术栈」。
- `--init bot` → 行为等同 `--bot-init`（体检可写/租约/安装根/启动脚本）；`--bot-init` 别名仍可用。
- `/init` 在 Loop 会话里 → 明确拒绝（只对 Worker 会话有效，与 `/bot-init` 同一口径 `LoopView.cs:1824-1828`）。

## 8. 待做清单

1. 新增 `src/OpenLoop.Service/Shell/WorkspaceInit.cs`：`IsRequested` / `ParseVerb` / `Run(workspace, force, output)`。
2. 新增 `src/OpenLoop.Service/Source/TechStackDetector.cs`：上表信号 → 标签 + 构建/测试命令模板，纯函数、可单测。
3. `Program.cs` 与 `OpenLoop.Shell/Program.cs` 的 CLI 分支：`--init` / `-init` 解析，`--init bot` 转发 `BotInit.Run`，`--bot-init` 别名。
4. `SessionView` 命令表加 `/init`（`SessionView.cs:1394-1405`）、`TryRunCommand` 分支、`IsCommand` 白名单（`SessionView.cs:2774`）；`LoopView` 加拒绝分支。
5. `BotInit.IsRequested` 改为兼容 `--init bot` 的解析，保留 `--bot-init` 别名。
6. 单测：幂等、强制覆盖 + 备份、技术栈识别、`--init bot` 与 `--bot-init` 等价、Loop 会话拒绝。
