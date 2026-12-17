# 设计：OpenBot —— Bot 启动模式（通用 Bot Harness）

> 状态：设计稿 v2（2026-12-08，已按用户 9 条拍板重写）；**主体已实现**（P1–P13 大多落地，见 §9 验收表与各节的「已落地」注记）。2026-12-12 按现有源码逐节核对事实性断言：与实现不符处就地改为现状并标注代码位置；设计期口吻保留的段落已明确标为「计划/未实现/未核实」，冲突处以代码为准。
> 相关：`CHARTER.md` §1/§5、`docs/DESIGN-DUAL-PROCESS.md`、`docs/DESIGN-TCF.md`。

## 0. 拍板记录与审阅结论

### 0.1 已拍板（2026-12-08）

| # | 决定 | 对方案的影响 |
|---|---|---|
| Q1 | 读写分离 + `Ledger` 跨进程锁，**两件都做** | §4.2 的核心；A 不再向 I 要激活集 |
| Q2 | 加工作区级 `settings.json`；没有就用全局，**只读不改** | §4.4；顺带修掉跨壳污染 |
| Q3 | 共用 A 可行；普通壳能看见 Bot 会话，用 **Bot 图标**区分（Worker / Loop / Bot 第三种会话类型） | §1.3、§5.2、§6.1 |
| Q4 | 允许「设置」窗口，作为工作区 `settings.json` 的对接 UI | §5.4 |
| Q5 | **Puppet 默认启动**（调试与监控基础设施），端口范围扩容以支持 swarm 级 Bot | §2.6 |
| Q6 | `ReportHost` 保留；存在上报对象时**直接上报给接收方**，不落本地 | §6.3（含一处必须修的缺陷） |
| Q7 | 托盘状态点 + 首次隐藏气泡，任务完成可弹气泡 | §2.7 |
| Q8 | 「重扫技能」三处触发：启动 / 手动 / 可选每 N 轮 | §4.2 |
| Q9 | **v4**：只硬拦「同工作区第二个 Bot」与跨机器残留租约；**Bot 与正式壳允许同时运行、同时改配置**（正确性由 A+B 保证，确定性靠记录 + 提示） | §7 |

### 0.2 用户原方案里 5 处必须修正的地方

| # | 原表述 | 问题 | 处理 |
|---|---|---|---|
| 1 | 「只拉起 A，不拉 I」 | A 每轮向 I 要**激活集**，拿不到就按全部关闭（`WorkerSessionHost.cs:1108`、`LoopService.cs:175-190`）→ Bot 的 `.openloop` 配置不生效 | 读写分离（§4.2） |
| 2 | 「Bot 是独立进程实例」 | A 是共享资源（`runtime/a.json` + 单端口 + 按端口命名的 Mutex） | Bot 性 = 会话级 `mode=bot` + 壳级 BotMode（§1.2） |
| 3 | 「A 已启动就不再拉起」 | `Supervisor.StopAll` 会停掉 Adopt 来的 A（`Supervisor.cs:202-247`）；A 的 `ParentWatch` 盯父壳 pid（`ParentWatch.cs:12`），父壳一死就自杀 | 归属 + 在场壳清单 + parent 迁移（§2.5） |
| 4 | 「可以记录 findings」 | A 每轮把 RunRecord 投进 `.openloop/spool/` 等 I 收（`RunSpool.cs`）；Bot 无 I → 永久堆积 | BotMode 下 A 本地入账（§3.5） |
| 5 | 「不显示迭代和演进按钮」 | Harness 页把「直配编辑」与「演进/回滚」混在一页（`HarnessView.cs:132-148`） | Bot 形态只留直配（§5.5） |

---

## 1. 定性：Bot 是什么

- **Bot** = 执行固定任务的 Agent 实例：单会话 Worker 壳 + 一份工作区 Harness。
- **OpenBot（Bot 模式）** = OpenLoop 的启动形态之一：`OpenLoop.exe -BotMode`（WinForms）／
  `OpenLoop -BotMode --headless`（无头）。
- 能力上是 Agent 的**真子集**：提示词、工具协议、reasoner、审批、trace、自愈全部复用；
  Bot 只做减配——减会话、减工具、减命令、减界面、**不拉 I**。

### 1.1 三种会话类型

| 类型 | 跑在 | 图标 | 能派生别的会话 | 能读别的会话 | 产物落点 |
|---|---|---|---|---|---|
| **Worker** | A | 状态点（`UiIcons.DotShape`） | ✔（/new /fork /btw /complain） | ✔（ReadSession） | 本工作区账本 + findings |
| **Loop** | I | 同心圆（`UiIcons.Loop`） | ✔ | ✔ | OpenLoop 工作区 findings/triage/dispatch |
| **Bot** | A | **机器人（`UiIcons.Bot`，新增）** | ✘ | ✘ | 本工作区 findings + trace；OpenLoop 自身问题上报宿主 |

### 1.2 Bot 性与 A 的关系（关键）

A 是**进程共享**的资源（`runtime/a.json` + 一个 bus 端口 + 按端口命名的 Mutex，`HeadlessHost.cs:23`）。
所以「Bot 性」不能挂在 A 进程上，而是两层：

- **会话带 `mode`**：`WorkerSessionHost.Create` 增加 `mode`（`worker` | `bot`），落进会话状态与快照。
  运行管线据此裁工具与提示词（§3），会话列表据此打 Bot 图标（§5.2）。
- **壳带 `bot`**：Bot 壳只显示「工作区匹配 + `mode=bot`」的会话，且只允许一个。

只有会话标记没有壳 → 没有托盘与减配界面；只有壳没有会话标记 → 共用 A 时模型分不清。

### 1.3 与旁路（/btw）、协作的区别

| | Bot 会话 | 旁路会话 | 协作会话 |
|---|---|---|---|
| 谁建 | Bot 壳启动时自建 | 用户 `/btw` | 主控 `CollabStart` |
| 归属 | 独立进程 + 独立壳 | 同一壳的另一个标签 | 同一壳、同一 A |
| 工作区 | 启动路径（只防同工作区第二个 Bot，§7.1） | 同源会话 | 同主控 |
| 与 OpenLoop 的关系 | **产物输出**（findings 交人工/上报宿主） | 只读检视 | 分工干活 |

---

## 2. 进程与启动

### 2.1 启动参数

```
OpenLoop.exe -BotMode [--name <实例名>] [--workspace <路径>] [--bind <A 的 endpoint>] [--headless]
OpenLoop.exe -BotMode --a-path <A.exe 路径>          # 显式指定 A（缺省按 backends/ 与 versions/ 解析）
```

- `-BotMode` / `--bot` / `--bot-mode` 三种写法都认，大小写不敏感（`BotShell.cs:22-26`；无头壳 `OpenLoop.Shell/Program.cs:102-106` 同口径）。
- **解析位置**：`OpenLoop.App/Program.cs` 在 `ShellUpdate.IsRequested/IsRestartRequested` 分支**之后**
  （helper 分支必须先返回，`Program.cs:22-32`）、在 `--init` 分支之后、在正式壳单实例 Mutex **之前**
  （Bot 用自己独立的单实例键，见 §2.2；`Program.cs:34-51`）。
- `--workspace` 缺省 = `Directory.GetCurrentDirectory()`；只受「同工作区第二个 Bot」约束（§7.1）。
- `--name` 缺省 = 工作区文件夹名；用于窗口标题、托盘提示、Puppet 实例名。
- `--a-path` 缺省解析顺序：`--a-path` → 环境变量 `OPENLOOP_A_PATH` → 版本当前 A → exe 目录 `backends/` 与并排（`BotShell.cs:51-73`）。`--bind` 不是壳参数：A 的 bus 端点固定 `127.0.0.1:19180`（`OpenLoop.A/Program.cs:34`）。

### 2.2 单实例键

| 进程 | Mutex 名 | 说明 |
|---|---|---|
| 正式壳 | `OpenLoop.Shell`（现状，`Program.cs:37`） | 全局唯一 |
| Bot 壳 | `OpenLoop.Bot.<工作区路径短哈希>` | 同一工作区一个 Bot；不同工作区可并存 |

另有**工作区级租约** `<workspace>/.openloop/owner.json`（§7.1）：它不阻止进程启动，而是决定
「谁有权当这个工作区的 harness 宿主」。两者分工：Mutex 防同工作区两个 Bot；租约防 Bot 与正式壳同时当宿主。
| A | `OpenLoop.Bus.a.<bind>`（现状，`HeadlessHost.cs:23`） | 按端口唯一，天然实现「A 已起就复用」 |

Bot 壳的键用工作区路径而非 `--name`：用户可能给两个工作区起同名 Bot，而同一工作区两个 Bot 必然是配置冲突。

### 2.3 拉起 A：先认领，再拉起，拉起失败就退让

```
Bot 壳启动
  ├─ 读 runtime/a.json
  │    ├─ 活着 且 bus 探活通过 → Adopt（记「非自己拉起」）
  │    └─ 否则 RemoveStale
  ├─ 自拉起：Supervisor.Ensure(A, exe)          // 带 --parent <本壳 pid> --version-dir <A 目录>
  │    ├─ 15 秒内 runtime/a.json 出现且 pid 匹配 → 成功
  │    └─ 自拉起的 A 短命退出（第二个 A 撞 Mutex，退出码 1）
  │         → 重读 runtime/a.json：活着且探活通过 = 别人刚拉起来了，改 Adopt
  │         → 否则报错（托盘气泡 + 日志），按 Supervisor 退避重试
  └─ 探活 /api/capabilities → worker=true 才算就绪
```

`Supervisor.SpawnCore` 已有「先探活已有实例则接管」（`Supervisor.cs:308-325`），补的只是
「自己 spawn 的进程短命退出 = 退让信号」这一条。

### 2.4 为什么只拉 A，不拉 I

1. **I 的端口是全机单实例，Bot 抢不到**：I 固定 `127.0.0.1:19181`（`OpenLoop.I/Program.cs:41`）；
   正式壳在跑 I 时 Bot 的 I 起不来（`BusHost.cs:90-96` 端口被占即判失败），反过来亦然。
   绕开只能给每个 Bot 分端口，等于每个 Bot 一个 I 进程。
2. **I 启动就干 Bot 不该干的事**：`RefreshAutoIterateAsync` 读 git 提交数（`OpenLoop.I/Program.cs:19`）、
   `EnvironmentGuide.Warmup()` 探源码与环境（`:34`）。
3. **I 自带演进/迭代/自动演进/自动核验**（`LoopService.StartEvolve`、`IterationService`、
   `TryAutoEvolve`、`TryAutoVerify`），Bot 里不该存在。

**I 缺席后谁补位**：激活集写者换成 **Bot 壳**（§4.2 写者表）；运行证据由 A 本地入账（§3.5）。
要完整能力就直接跑正式 OpenLoop——Bot 模式定位是「成品执行器」，不是「精简版 OpenLoop」。

### 2.5 A 的归属与生命周期（多壳共存必须改）

现状（单壳）没问题，正式壳 + N 个 Bot 会出事：

- `Supervisor.StopAll()` 遍历 `_children`（含 **Adopt** 来的）发 shutdown（`Supervisor.cs:202-247`）
  → Bot 退出会把正式壳的 A 掐掉。
- A 的 `ParentWatch` 盯 `--parent` 的 pid（`ParentWatch.cs:12`）→ 拉起 A 的壳退出，A 1 秒后自杀。

**改法**（`OpenLoop.Shell.Common`）：

1. `Supervisor` 记归属：`_owned`（自己 Spawn）/ `_adopted`（认领）。`StopAll()` 只停 `_owned`；
   `_adopted` 只解除监护（不 kill、不 shutdown）。
2. 新增 `runtime/shells.json`（在场壳清单）：`{pid, kind: shell|bot, workspace, name, endpoint, puppetEndpoint, at}`；
   壳启动写自己那条，退出删掉，30 分钟未刷新的按死条目清理（与 `SessionBoard` 的过期口径一致）。
3. A/I 的 `ParentWatch` successor 回调改成：**从 `shells.json` 找一个活着且不是自己的壳**，
   找到就改守护它（沿用 `ShellHandoff.NextShellPid` 的写法，`ShellHandoff.cs:38-51`）。
4. Bot 不主动停 A：只有「`shells.json` 里没有别的活壳」且「A 是自己 owned」时才走正常 shutdown。

> 一句话：**A 归第一个拉起它的壳所有，但可改守护任意在场壳；退出时不主动杀 A，除非没有别的壳。**

### 2.6 Puppet（已拍板：默认启动，端口扩容）

Puppet 是调试与监控基础设施，Bot 默认启（`--no-puppet` 才关）。为支持 swarm 级 Bot：

1. **端口扩容**：`PuppetHost.Ports` 从硬编码 10 个（`PuppetHost.cs:22`）改为
   `9090..9090+N`（N 取账本 `limit.puppet_ports`，默认 100），仍按顺序找第一个空闲；
   `OPENLOOP_PUPPET_ENDPOINT` 覆盖逻辑不变。全部占用时告警并降级（不阻断启动）。
2. **多实例寻址**：PuppetCore 的 B 面发现文件本来就是 `<app>.<pid>.json`
   （`AppAgentStores.cs:87-107`），多 Bot 不冲突。但两处"找壳"的逻辑要改：
   - `PuppetBridge.SaveShellEndpoint` 只写一份 `%APPDATA%\OpenLoop\puppet.endpoint`
     （`PuppetBridge.cs:22-56`），多壳时最后写的赢。改为**同时**把 endpoint 写进 `shells.json`
     自己那条，A/I 按 `--parent` 的 pid 精确取自己那个壳的 endpoint。
   - `WebPuppet.ShellCredential` 枚举 `OpenLoop.*.json` 取第一个活的 pid（`WebPuppet.cs:190-206`），
     多壳时可能连错。改为按 pid 精确匹配（A 知道自己的 parent pid）。

   > 实现（已落地）：`ShellRegistry.Register/Heartbeat` 里带 `puppetEndpoint`，两个壳各自周期心跳；
   > `PuppetBridge.ShellEndpoint` 按「自己（壳）或父壳 pid → `puppet.endpoint`（且必须属于活壳）→
   > `ShellRegistry.LiveEndpoint()` → 文件里那份」取；`PublishShellEndpoint` 按壳种类让位
   > （正式壳可接管 Bot 壳留下的，Bot 壳不抢活壳的），`ClearShellEndpoint` 只在文件里仍是自己的端点时才删，
   > `HandOverShellEndpoint` 在别人把文件让空时把活壳的端点补回去——**退出时不删别人的、也不留空文件**。
   > 早先的坑：Bot 壳退出走 `PuppetHost.Stop → SaveShellEndpoint(null)` 直接把正式壳的发现文件删了，
   > 于是正式壳还在、9090 还在听、key 还能用，但 `puppet.endpoint` 消失，所有 `target=shell` 全部报「壳未运行」。
3. **实例名**：正式壳 `MainForm` 不变；Bot 壳用 `Bot-<name>`（`PuppetHost.InstanceName` 改为可配），
   避免多个 `MainForm` 互相遮蔽。
   （已落地：`PuppetHost.Start` 按 `BotMode`/`BotName` 定实例名；`ShellRegistry.InstanceName` 是同一套规则，
   `PuppetBridge.ShellInstance` 按父壳 pid / 端点解析当前壳，`PuppetTool` 省略 instance 时自动填这个名，
   旧写法 `MainForm` 也映射到当前壳。）
4. **ProductName** 区分：`OpenLoop` / `OpenLoop Bot <name>`，便于 agent 侧识别。
   （已落地：`PuppetHost.ProductName` 由启动参数决定，注入 `UseAppAgentWithUiText`。）

### 2.7 托盘与退出（两种形态共享，已拍板 Q7）

新增 `TrayIcon`（`src/OpenLoop.App/TrayIcon.cs`）：

- `NotifyIcon` + 复用 `OpenLoop.App.app.ico`（`OpenLoop.App.csproj:20` 已嵌入）。
- 菜单：`显示主窗口` / `新建会话`（仅正式壳）/ `重扫技能`（仅 Bot）/ `打开工作区目录` / `日志目录` / 分隔 / `退出`。
- 双击图标 = 显示并激活（`Show(); WindowState = Normal; Activate()`）。
- **状态点**：空闲 / 运行中 / 失败，复用 `SessionView` 已有状态事件，挂在 `_workerSync` 的 3 秒节拍上
  （`MainForm.cs:27`），不新开定时器。
- **气泡**：首次隐藏提示一次「已缩到托盘，右键退出」；任务完成时 `ShowBalloonTip`（仅 Windows 有效，失败忽略）。

关闭行为（改 `MainForm.OnFormClosing`，`MainForm.cs:1850`）：

| 触发 | 行为 |
|---|---|
| 顶栏 X / Alt+F4 / 任务栏关闭（`CloseReason.UserClosing`） | `e.Cancel = true; Hide();` + 首次气泡 |
| 菜单「退出」/ 托盘「退出」 | 置 `_exitRequested = true`，走原二次确认 → 真正关闭 |
| 迭代/主题切换的 `Application.Exit()`（`ApplicationExitCall`） | 不拦（否则自动重启被卡住） |

退出时 `NotifyIcon.Dispose()`（`OnFormClosing` 与 `ApplicationExit` 两处），否则托盘留幽灵图标。

---

## 3. 会话级裁剪

### 3.1 工具

`WorkerSessionService.RunAsync` 按 request 字段拼工具表（`WorkerSessionService.cs:211-237`）：

| 工具组 | Worker | Bot | 实现 |
|---|---|---|---|
| 文件/Shell/搜索/网页等内置 | ✔ | ✔ | 不变 |
| `CollabStart/CollabMonitor/ReadSession` | 设置开关 | ✘ | `request.Collab = null`、`request.SessionReader = null`（`:217-219` 就是开关，传 null 连工具名都不出现） |
| `RecordFinding` / `RecordRegression` | ✔ | ✔ | `projectScoped: true`，写本工作区 `.openloop/loop/findings.jsonl` |
| `MarkFinding` | ✔ | ✘ | 回写处置状态属于演进设施，Bot 不处置（`:229`） |
| `ReportHost` | ✔ | ✔（改造后，§6.3） | 上报给宿主，不落本地 |
| `ManageSkill` | ✔ | ✔ | 装/卸本工作区技能，纯文件操作（`:234`） |
| `ProposeTask` / `ReadEvidence` | ✘ | ✘ | 只在 Loop 工具表（`ToolRegistry.cs:74-79`），Worker 侧本来就没有 |
| LoopApp / Puppet / 生图 / 后台命令 | ✔ | ✔ | 与桌面壳能力一致 |

### 3.2 斜杠命令

命令表与分发都在壳侧（`SessionView.cs:1276-1292` 列表、`:1480-1608` 分发）。Bot 壳用**同一份 SessionView**，
只换命令集（`SessionView.BotMode` 开关）：

| 命令 | Bot | 说明 |
|---|---|---|
| `/btw` `/complain` `/fork` `/new` `/report` | ✘ | 会拉起别的会话或 Loop |
| `/sysprompt` `/agentsmd` `/tcf` | ✔ | 改本工作区 harness，是 Bot 的配置手段 |
| `/help` | ✔ | 按命令集生成 |

`CommandPopup` 候选同源。**不要**在 Bot 壳里复制一份 SessionView。

### 3.3 提示词

Bot 会话的系统提示词 = 现有 Worker 提示词 + 一段 Bot 角色附录（复用 `appendix` 通道，
`WorkerSessionService.cs:287-293`）。新增 `src/OpenLoop.Service/Worker/BotRolePrompt.cs`（与 `LoopRolePrompt` 并列）：

```
## Bot 模式（Bot 角色附录，定义在 BotRolePrompt.cs）
- 你在 Bot 模式：本工作区就是你的全部世界，任务固定，没有其他会话可以查看或派生。
- 没有迭代/演进能力，不要拉源码仓库、不要尝试改进 OpenLoop 自身。
- 本工作区项目的问题用 RecordFinding 记进 .openloop/loop/findings.jsonl：那是产物，不是待办。
- 涉及 OpenLoop 自身（提示词/技能/规则/阈值/护栏/源码）的问题用 ReportHost 上报给宿主。
- 不提供 /new /fork /btw /complain；需要继续对话就在本会话里继续。
```

### 3.4 工作区权限

- 与普通 Worker 会话**完全一致**：`WorkspaceScope(workspace)`，越界要审批；
  `FullAccess` / `AllowOutsideWorkspace` / 工作区级豁免照旧（`WorkerSessionService.cs:163-169`）。
  「默认不开工作区外权限」= 现状默认值，无需新逻辑。
- Bot 不写 `%APPDATA%\OpenLoop`（除读 settings）、不写别的工作区——由 `WorkspaceScope` 保证。

### 3.5 运行证据与 findings 落点

A 每轮把 RunRecord 投进 `.openloop/spool/` 等 I 收（`RunSpool.cs`）；Bot 工作区没有 I，永不清理。

- Bot 会话收尾时 A **直接本地入账**：`Ledger.Open(workspace).AppendRun(record)`（`WorkerSessionService.cs:394-402`，判据 `SessionModes.IsBot(request.Mode)`）；失败降级为写 spool 文件 + 日志（`RunSpool.Write`，`:400`）。**「下次启动由 Bot 壳补 `DrainSpoolLocal`」那一步没有实现**——源码里没有 `DrainSpoolLocal`，失败时 spool 文件留着等后续处理。
- trace 目录（`.openloop/traces/<T-id>/`，`TraceWriter.cs:69`）不变，是「产物」的主要载体。

---

## 4. Harness 与设置生效

### 4.1 三类对象的归属（现状，无需新代码）

| 对象 | 全局 | 工作区 | 生效点 |
|---|---|---|---|
| Prompt 模板 | 内置 / `%APPDATA%\OpenLoop\prompts` | `.openloop/prompts/system.md` | `PromptCatalog.ActiveTemplate(workspace)` |
| `AGENTS.md` | `%APPDATA%\OpenLoop\AGENTS.md`（在前） | `<workspace>/AGENTS.md`（追加） | `AgentsInstructions.Load` |
| Skill | `%APPDATA%\OpenLoop\skills` | `.openloop/skills`（覆盖同名） | `SkillCatalog.Load` + 激活集 |
| Rule / Limit / Guard | — | `.openloop` 账本激活集 | `FeatureCatalog.RulesFrom/PolicyFrom` |
| Hook / Mcp | `%APPDATA%\OpenLoop\hooks|mcp`（安装） | `.openloop` 激活集（启用） | `ExtensionCatalog.Load` |

### 4.2 激活集：读本地，写单点（已拍板 Q1）

现状：A 每轮 `_loop.GetActivationAsync(workspace)`（`WorkerSessionHost.cs:1108`），失败就
「本轮按全部关闭运行」（`WorkerSessionService.cs:193-194`）。原因是「账本写要单点」这条约束
**外溢到了读路径**：`LoopService.LoadActivation`（`LoopService.cs:175-190`）不是纯读，
它做 `EnsureInitialized` + `SkillCatalog.Sync`（命中新技能会 `Activate`，`SkillCatalog.cs:227`）。

**A｜读写分离**：A 只读，永不写。

| | 谁 | 做什么 |
|---|---|---|
| 读（每轮） | A 本地 | `Ledger.Open(ws).Current` + `Features()` + `SkillCatalog.Load`，**纯读** |
| 写（低频） | 每工作区一个 | `EnsureInitialized` / `Sync` / `Activate` |

- 抽 `LocalActivation.Read(workspace)`（只读）与 `LocalActivation.Sync(workspace)`（写），
  `LoopService.LoadActivation` 改成「先 Sync 再读」，A 改调 `Read`。

**B｜真锁**：`Ledger` 写入加跨进程锁（`LedgerFileLock` 现成，`Findings.cs:45-80`），
`_gate`（`Ledger.cs:30`）由实例字段改静态；`Activate` 在锁内「重读 `Current` → +1 → 写」，
撞版本重试而不是抛（`Ledger.cs:307-308` 现在直接抛）。

**做完 A+B，写者按工作区各一个**：

| 工作区 | 写者 | 时机 |
|---|---|---|
| 正式壳（OpenLoop 自身 + 用户项目工作区） | I | 演进采纳 / 回滚 / 规则登记 / 技能启停 + `DrainSpool` 里补 `Sync` |
| Bot 工作区 | **Bot 壳** | 启动一次、手动「重扫技能」、可选每 N 轮（`limit.bot_skill_sync`，默认 0） |

**为什么保留 I 做写者**：演进、回滚、规则登记、技能启停、挂钩/MCP 清单变化本来就全在 I 里
（`LoopService.cs`、`Gate.cs:148`、`ExtensionCatalog.cs:260`），让它顺带写激活集不需要任何新机制；
不让 I 写就得引入第三个常驻写进程。代价是 I 成了「所有工作区激活集的统一写入器」，
而 I 最常被换版——读写分离后这个代价消失（A 不再等 I）。

**为什么不在 A 里建写队列**：队列只在进程内串行，而 I 也要写（演进采纳等），A 的队列管不到 I；
跨进程要串行就得一把跨进程锁——既然如此，「I 是唯一写者」就是把进程边界当成了那把锁。
而让 A 拥有写权、I 反调 A，会把演进卡在 A 的忙闲与生命周期上，更糟。

**「技能发现即启用」的延迟不牺牲**：正式壳里 A 每轮收尾仍调 `_loop.DrainSpoolAsync`
（`WorkerSessionHost.cs:1139`），把 `Sync` 挂进 `DrainSpool` 即保住「下一条消息就能用」。
Bot 里是启动时 + 手动 + 可选周期。

### 4.3 为什么 A 不做写者（即使 B 之后技术上可行）

让 A 只读，写入者按工作区恰好一个，「谁写」这个问题不会再回来；A 也不必为账本写失败准备
重试/降级路径。若将来「发现即启用」的延迟成为问题，A 本地 `Sync` 已安全（B 保证），可作为备选打开。

### 4.4 设置的作用域（已拍板 Q2）

> 现状核对（2026-12-17）：本节是目标设计，当前实现未完全符合——Bot 设置页仍以全局 `_settings` 为底后 `Capture()` 写覆盖层（会重置其它覆盖项）、`SettingsApiHandler` 无 Bot 判定直接写全局、Bot 设置窗内 `DecisionEngine` 也会写全局。统一写入口与作用域的修复设计见 `docs/DESIGN-SETTINGS.md` §1.2/§4.5（未实现）。

现状：`AppSettings` 只有全局一份（`%APPDATA%\OpenLoop\settings.json`，`AppSettings.cs:351-365`），
模型/提供商/`FullAccess`/`AllowOutsideWorkspace` 都没有工作区级覆盖。后果：**Bot 里换模型会写回全局
`Model`**（`SessionView.cs:2044-2048` → `Persist` → `settings.Save()`，`SessionView.cs:2117-2129`），
等于改掉正式 OpenLoop 的默认模型。

**改法（Q2 = 方案 a，无工作区层则回退全局且只读）**：

1. 新增 `<workspace>/.openloop/settings.json`（`WorkspaceSettings`），**只允许覆盖运行参数**：
   模型 / Effort / 生图模型 / `OnlyFreeModels` / 工具类开关 / `FullAccess` / `AllowOutsideWorkspace`。
   **密钥与提供商清单不进工作区层**（密钥仍只在全局，避免密钥散落到项目目录）。
2. 读取顺序：全局 → 工作区层逐字段覆盖。`AppSettings.For(workspace)` 返回合并视图；
   `AppSettings.Load()` 保留为「全局」入口，不破坏既有调用。
3. 写入：`SessionView.Persist` / `LoopView.Persist` / 设置窗口按「当前会话工作区」决定写哪一份——
   Bot 壳恒写工作区层；正式壳里对「普通会话」保持写全局（现状不变），只有该工作区存在工作区层时才写它。
4. **没有工作区层时只读不改**：Bot 壳启动时若 `<workspace>/.openloop/settings.json` 不存在，
   就**不创建**，模型等运行参数从全局读、UI 上禁用「会写回」的入口（换模型只影响本会话，
   不落盘到全局）。要持久化就由用户显式点「为此工作区保存设置」——这正是 Q4 的设置窗口。

### 4.5 怎么配置一个 Bot

1. 用**普通 OpenLoop** 在目标目录建 Worker 会话，用现有入口配置 harness（技能、Rule/Limit/Guard、
   `/sysprompt`、`/agentsmd`、`AGENTS.md`），直配模式（`HarnessMode=direct`）下改完即生效。
2. 需要独立模型/权限时，在 Bot 里用设置窗口保存 `.openloop/settings.json`（Q4）。
3. 启动：`OpenLoop.exe -BotMode --name <名字>`（工作目录即工作区）；或把 `OpenLoop.exe` + `backends/`
   拷进工作区直接运行。Bot 用自己 exe 所在目录推 A 的路径（`backends/OpenLoop.A.exe`），
   也可 `--a-path` 指回原安装目录的 A（共用同一个 A，省一份内存）。

---

## 5. 界面

### 5.1 Bot 壳（WinForms）＝ 单会话窗口

复用 `MainForm.FloatTabWindow(page)`（`MainForm.cs:3401-3452`）把 `SessionView` 搬进独立 `Form`、
关窗搬回（`DockFloatingBack`，`:3455`）。**不新建窗体类型**，给 `MainForm` 一个 `BotMode` 形态：

- 启动时不建 Tab 区/总览页，建好会话页后 `FloatTabWindow(session.Page)` → 单窗口 + 会话页。
- 顶栏只留：会话标题 / 模型选择 / 设置 / 托盘 / X（= 隐藏）。
- 菜单（`BuildMainMenu`，`MainForm.cs:4340`）删：新建会话、会话列表、Loop、「改进此页」；
  加：`打开工作区目录`、`重扫技能`、`复制会话 ID`。主题/语言保留（纯本地偏好）。
- 去掉的入口：迭代窗口（`IterationForm`）、Harness 页的演进/回滚/评测、记忆账本窗口
  （`LedgerForm` 会按工作区起处理/评测会话 → 需要 I）、Loop 页。

**启动流程**（`App/BotShell.cs`）：

1. 解析参数、定工作区、拿单实例 Mutex；
2. 过「同工作区第二个 Bot」检查（§7.1，拿不到就拒绝启动，说明持有者是谁）；
3. 起/认领 A（§2.3）；
4. **新建一个 `mode=bot` 会话**（每次启动都是新会话，见下），首轮带上「Bot 自述」宿主提示；
5. `FloatTabWindow` + `Application.Run(form)`；托盘起来后启动租约心跳（30 秒）。

**每次启动一个新会话**（已拍板）：Bot 的一次启动 = 一次运行 = 一个会话。会话在
`<workspace>/.openloop/chats/` 里累积（§13.3），与「进程重启后回到刚才那个会话」不是一回事——
这正是 Bot 与 Worker 的语义差异：

| | Worker 会话 | Bot 会话 |
|---|---|---|
| 生命周期 | 用户显式建，跨重启保留、可继续 | **一次启动一个**，进程退出即"这一轮跑完了" |
| 重启后的行为 | 回到原来那个会话 | **开新的**，旧的在历史里可查 |
| 为什么 | 对话是工作过程 | 运行记录是产物，按次分档才好对比「这次和上次差在哪」 |

于是 `.openloop/bot.json` **不再登记 sessionId**，只存 Bot 自身的配置与元信息：

```json
{ "name": "日报", "createdAt": "...", "lastSessionId": "A-xxxx", "launchCount": 7 }
```

`lastSessionId` 只用于「上次那个会话」的快捷入口，不是绑定关系。

#### 为什么必须这样（不只是偏好，是设计上的必然）

三条理由，任何一条都足以否掉「重启回到原会话」：

1. **上下文会涨到无法处理**。Bot 是长时间连续运行的东西（托盘常驻、一次跑几小时甚至几天）。
   回到原会话意味着把整段历史重新灌进模型——再好的压缩也追不上无限增长，最终必然撞上下文上限、
   压缩一次接一次、成本线性上升而效果下降。
2. **重启意味着中间断了多久不知道，服务端 KV cache 早凉了**。回到原会话要付**全量 prefill** 的代价
   （几十万 token 从头算一遍），而开新会话只付系统提示词 + 首轮的 prefill。对一个要长期跑的执行器，
   这是数量级的差别。
3. **重启本身是一种清理**。用户部署 Bot 时可以把「重启」当作显式的上下文归零手段；
   想保留的那部分（配置、技能、findings）在 `.openloop` 里，不在对话里。

**所以设计上把它写死：Bot 进程启动 = 新会话，不提供"继续上次会话"的开关。**
（想接着上次的活干，用「历史」看上一轮结论，然后在新会话里说一句要干什么——这是有意的摩擦，
防止把无限历史当成默认行为。）

### 5.2 重启作为最终自愈手段（必须写进设计）

Bot 是无人值守的，出问题时没有人按停止键。**重启是最后一道自愈**，语义是「把这一轮判死、重开干净的」。

**触发条件**（Bot 壳检测，与 A 侧的静默自愈分工）：

| 现象 | 判据（Bot 壳侧） | 动作 |
|---|---|---|
| **长时间无响应** | 会话 `State=running` 但既无 `LastSignalAt` 也无 `LastNoticeAt` 超过 `guard.bot_stall`（默认 30 分钟） | 先软停（`StopSession`），失败再重启 |
| **发呆 / 空转** | 连续 N 轮（默认 3）`Steps=0` 且正文为空、无工具调用 | 重启 |
| **循环** | 同一工具 + 同样参数在 M 步内重复超过 `guard.repeat`（沿用账本现有阈值） | 重启 |
| **崩溃** | 壳进程异常退出（A 仍在） | 由托盘/启动器重新拉起（不是自愈，是恢复） |
| **连续失败** | 连续 K 轮 `Outcome=error`（默认 3） | 重启，并在新会话首轮提示「上次连续失败 N 次」 |

**与既有静默自愈的关系**（不重复造机制）：

- A 侧的 `SweepSilence`（15 秒节拍，`guard.silence_recover`）先干活：断连接、插「继续」宿主提示、
  软打断收尾。这是**轮内**自愈，不换会话。
- Bot 壳的自愈是**进程级**兜底：A 侧那套没能把它救回来（超过 `guard.bot_stall`），才重启。
- 重启不重启 A（A 是共享的，别的会话在用）；只重启 Bot 壳进程。

**重启后的行为**：

1. 旧会话保留在 `.openloop/chats/`（是证据，不是垃圾），在新会话首轮插一条宿主提示
   「上次会话因 <原因> 被重启，可在此查看历史」；
2. 新会话照常带「Bot 自述」；
3. `bot.json` 的 `launchCount` +1，连续自愈次数记 `guard.bot_restart_max`（默认 3）——
   超过就**停止自愈**并在托盘标红（反复重启说明配置本身有问题，重启救不回来）；
4. 自愈次数在用户发消息后清零（与静默自愈同一口径，`session.SilenceRecoveries` 的做法）。

**参数全部进账本**（可演进）：`guard.bot_stall`、`guard.bot_restart_max`、`guard.bot_idle_rounds`。
默认值保守（30 分钟 / 3 次 / 3 轮），Bot 这种无人值守场景宁可等久一点也不要误杀正在跑长任务。

### 5.3 第三种会话类型的视觉（已拍板 Q3）

- 新增 `UiIcons.Bot`（机器人轮廓，与 `DotShape`/`Loop` 形状不同）；**没有独立的 `UiStyle.Bot` 配色**——Bot 沿用状态色 `StateInk(state, isSideWork)`（`SessionVisuals.cs:74,108`），只换图标形状，不改配色。
- `SessionVisuals.ShapeOf`（`SessionVisuals.cs:71-79`）的分支是 `Session s when s.IsBot => (UiIcons.Bot, StateInk(s.State, s.IsSideWork))`（`:74`）；冷会话入口 `Icon(...)` 用 `isBot` 决定 Bot 形（`SessionVisuals.cs:108`）。
- 三处共用（Tab 页图标 / 平铺方块 / 表格会话列）自动跟随，因为它们都走 `SessionVisuals`。
- 会话标题沿用现有风格（`Session.ComposeTitle`），**不加文字前缀**：Bot 与 Worker / Loop 只靠机器人图标区分，标题仍是「工作区名 · 内容简述」。
- 会话列表的「Bot」筛选：代码里未找到明确的 Bot 筛选控件（设计意图见 §6.2），此项**未在源码中核实**，按「保留设计意图、实现待核」看待。

### 5.4 Bot 无头版（`--headless`）

复用 `wwwroot`，新增单会话页：

- `GET /api/capabilities`（`WorkerApiHandler.cs:41-52`）在原有字段上增加 `bot`、`botWorkspace`、`botName` 三个字段；**没有 `botSession` 字段**——Bot 壳起 A 时传 `--bot-workspace <路径> --bot-name <name>`（`BotShell.cs:157-159`），A 记进 `BotRuntime` 内存供返回（`BotRuntime.cs:30-40`）。
- `app.js` 按 `caps.bot` 分支：用 `caps.botWorkspace` 在会话表里找到对应会话作单会话展示（`app.js:4191-4207`），隐藏项目/会话列表、新建会话、Loop 页、Harness 演进按钮、Ledger 入口；主区只渲染当前会话；顶部显示 Bot 名字 + 工作区 + 模型（`app.js:4454-4529`）。
- 不做这个分支也能用（普通多会话界面），只是「单会话」的意图丢失。
- **无头形态由跨平台壳承担**：`OpenLoop.Shell/Program.cs:25-26` 的 `RunBotHeadless`（`:112-180`）只起 A、不起 I，工作区取 CWD 或 `--workspace`，同样拿租约、同样传 `--bot-workspace`/`--bot-name`，打印 `http://<A>/?key=<key>` 后等退出信号。WinForms 壳（`OpenLoop.App`）本身**没有 `--headless` 参数**，它是带托盘/单窗口的形态。

### 5.5 设置窗口（已拍板 Q4）

> 现状核对（2026-12-17）：Bot 设置窗实际仍显示全局字段且可能写全局（见 `docs/DESIGN-SETTINGS.md` §1.2 H2）；以下为设计目标，修复随 SettingsMan 迁移。

Bot 壳保留设置窗口，作为工作区 `settings.json` 的对接 UI：

- **可编辑**：模型 / Effort / 生图模型 / 只看免费 / 工具开关 / 工作区权限（`FullAccess`、`AllowOutsideWorkspace`）。
- **只读展示**：提供商与密钥（来自全局；要改去正式 OpenLoop）。
- **隐藏**：协作、自动演进、自动迭代、自动核验、项目列表——这些与 I 相关或对 Bot 无意义。
- 保存写入 `<workspace>/.openloop/settings.json`（§4.4），首次保存时创建该文件。

### 5.6 Harness 页（Bot 形态）

`HarnessView` 已按 `HarnessMode` 分「直配 / 评测」两态（`HarnessView.cs:132-148`）。Bot 形态：

- 只显示直配部分：编辑 `AGENTS.md`、系统提示词模板、技能启停、Rule/Limit/Guard 编辑入口；
- 隐藏：演进、回滚、考核题、记忆账本入口（都需要 I 或演进设施）；
- 「Harness 配置」窗体（`WorkspaceHarnessForm`）保留——纯文件编辑。

---

## 6. 与 OpenLoop 的互操作

### 6.1 共用 A 的挑战（已拍板 Q3：允许，用 Bot 图标区分）

**结论先说：共用 A 在技术上可行**，因为 A 的会话表本来就支持多工作区、多会话（`WorkerSessionHost`
按 id 管会话，`ChatHistory` 按 workspace 分目录）。普通壳看见 Bot 的会话不算问题——那是同一个 A 里
的正常会话，只是 `mode=bot`。挑战不在「能不能」，在下面 6 处「两个壳同时在用同一个 A」的边界：

| # | 挑战 | 具体表现 | 处理 |
|---|---|---|---|
| 1 | **A 的生命周期被两个壳共同持有** | `Supervisor.StopAll` 会停 Adopt 来的 A（`Supervisor.cs:202-247`）；A 的 `ParentWatch` 只认一个父 pid（`ParentWatch.cs:12`） | §2.5 归属 + `shells.json` + parent 迁移 |
| 2 | **A 忙闲是全局的** | `/bus/restart` 忙时 409（`BusHandler.cs:155`）；A 换版要停掉所有壳在用的会话 | 换版只在正式壳发起；Bot 不发起迭代，天然不触发 |
| 3 | **配置读取变成两套来源** | 普通壳读全局 settings，Bot 读「全局+工作区层」；同一 A 的两个会话看到不同模型 | §4.4 合并视图按会话工作区算，A 侧 `WorkerSessionHost` 已经按会话存 model/effort，无冲突 |
| 4 | **Puppet 多实例寻址** | `puppet.endpoint` 只有一份、`ShellCredential` 取第一个活 pid（`WebPuppet.cs:190-206`） | §2.6 按 pid 精确匹配 + `shells.json` |
| 5 | **留言板/协作可见性** | 同一 A 的会话共享留言板；Bot 不该参与协作 | Bot 会话 `Collab = null`、`SessionReader = null`（§3.1），工具层面就不存在 |
| 6 | **会话被普通壳误操作** | 普通壳能删/改名 Bot 的会话 | Bot 会话在普通壳里只读（不提供删除/改名入口），删除要走 Bot 壳或先关 Bot |

另外一条**不是挑战而是事实**：A 重启后所有会话从 `chats/` 恢复，两个壳都各自重连，不需要协调。

### 6.2 Bot 会话在普通壳里的呈现

- 快照带 `mode`，`SessionVisuals` 给 Bot 图标（§5.2）；
- 会话列表可按「Bot」筛选；
- **只读**：不提供删除/改名/派生（避免误删别人在用的会话），打开只看看；
- 普通壳的「转给 Loop」对 Bot 会话禁用（那是把上下文交给 Loop，属于跨角色操作）。

### 6.3 `ReportHost`：上报给谁、什么时候不落本地（已拍板 Q6，已实现）

**现在的行为（已落地）**：`ReportHostTool`（`ReportHostTool.cs:64-126`）是三级投递，构造时收到三个落点参数——宿主工作区 `LoopScope.SourceRoot`、共享投递箱 `AppPaths.HostInboxDir`、本工作区（`WorkerSessionService.cs:449-452`）：

1. **宿主工作区真实存在** → 直接写它的 `.openloop/loop/findings.jsonl`（正式壳里的 Worker 会话，原状）；
2. **宿主不在场**（Bot 成品部署，`<安装根>/src/openloop` 通常不存在）→ 写共享投递箱 `%APPDATA%\OpenLoop\host-inbox\<id>.json`（`AppPaths.cs:39`），正式 OpenLoop 启动时 `LoopService.DrainHostInbox`（`LoopService.cs:256`）并入自己的账本；
3. **投递箱也写不了** → 退回本工作区 findings，工具结果里明说「未上报，仅记本地」。

> 早期设计曾打算「首选投给在场宿主，走专用 `POST /api/host/report`」并先扫 `shells.json` 找正式壳；**该 HTTP 上报通道没有实现**，`shells.json` 也不参与 `ReportHost`。实际交付的是上面的「直写宿主 / 共享投递箱 / 本地兜底」三级文件投递——同样做到 Bot 不在安装目录凭空造 `src/openloop/.openloop`，只是不经进程间 HTTP。此条记为「方案与落地不同」，以代码为准。

**于是 Bot 的 findings 分工变成**：

- **本工作区项目的问题** → `RecordFinding` → 本地 `.openloop/loop/findings.jsonl`（产物，用户拿去处理）；
- **OpenLoop 自身的问题** → `ReportHost` → 投给正式 OpenLoop（有人处理），**不落本地**；
- 两者都不在 Bot 本地产生 triage / dispatch（Bot 不演进）。

这也简化了用户原本的流程：「Bot 的 findings 交给人去让 OpenLoop 分析」只在「本工作区项目问题」这条
路径上还需要人；OpenLoop 自身的问题自动就到了该去的地方。

### 6.4 Bot 与迭代

Bot 的二进制是**成品**：`OpenLoop.exe` + `backends/`。Bot 不拉源码、不参与版本图、不显示迭代入口。
升级 Bot = 换掉那两份文件。Bot 启动**不**校验源码版本（`EnvironmentGuide` 只对 OpenLoop 自身工作区提示）。

---

## 7. 刚性护栏：同一工作区只能有一个 Bot（已拍板 Q9 / v4：降级为 (c) 折中）

### 7.0 三版判据的演进（为什么现在是现在这样）

| 版本 | 判据 | 问题 |
|---|---|---|
| v2 | `Projects` 登记过 / 有非 Bot 会话 → 拒绝 | 与「配置期在同一工作区开正式会话」的流程直接冲突，Bot 永远起不来 |
| v3 | 工作区租约（`owner.json`）→ Bot 与正式壳互斥 | 正确性靠 A+B 就够了，租约在此之上又加了硬摩擦，把「改完立刻验证」的回路拉长 |
| **v4（当前）** | **只硬拦「同一工作区第二个 Bot」与「跨机器残留租约」；Bot 与正式壳允许同时运行** | — |

**v4 的依据**：并发写 harness 的**正确性**由 A+B 保证（读写分离 + 跨进程锁 + 撞版本重试，§4.2）。
剩下的只是「行为确定性」——Bot 跑的时候配置可能被改。这条对「改完立刻在 Bot 里验证」的调试回路
是**成本**而不是收益，所以降级为提示（§7.4）。

### 7.1 租约（v4：只防 Bot 撞 Bot）

每个工作区自带一份归属记录 `<workspace>/.openloop/owner.json`：

```json
{ "kind": "bot", "pid": 12345, "name": "OpenBot-日报", "machine": "DESKTOP-ABC", "since": "...", "heartbeat": "..." }
```

- `machine` = `Environment.MachineName`：跨机器搬迁时据此判断「这份租约不是本机留下的」。
- **只有 Bot 写它**（`kind=bot`）；正式壳不参与租约，也不因它改变行为（v4 关键变化）。
- **心跳**：Bot 每 30 秒刷新 `heartbeat`；正常退出时删除该文件。
- **有效**：`pid` 仍存活 **且** `heartbeat` 在 5 分钟内 **且** `machine` 等于本机。
  否则视为陈旧租约，可被接管。

**判定（Bot 启动时）**：

| `owner.json` 状态 | Bot 的动作 |
|---|---|
| 不存在 | 获取租约（写 `kind=bot`），正常启动 |
| 存在但 pid 已死 / 心跳过期 / `machine` 不是本机 | 接管（覆盖为自己），正常启动 |
| 存在、有效、`kind=bot` | **拒绝**：同一工作区已有 Bot 在跑（浪费资源，无必要） |
| 存在、有效、`kind=shell`（旧版本留下的） | 接管（v4 起正式壳不再持租约，旧记录一律视为残留） |

**正式壳：不判租约、不写租约、不因租约拒绝任何操作**（v4）。
它照旧在该工作区开会话、改配置、跑演进——与 Bot 并发是允许的。

### 7.2 为什么不硬拦「Bot + 正式壳」

- **正确性已由 A+B 保证**：两个写者同时 `Activate` 时，锁内「重读 `Current` → +1 → 写」+
  撞版本重试，结果是**合并**而不是覆盖（详见 §7.3）。不会丢改动、不会撞版本号、不会写坏文件。
- **会话文件本来就是分开的**：`ChatHistory.PathFor` 按「工作区 + 会话 id」取哈希（`ChatHistory.cs:180-184`），
  Bot 会话与配置会话是两个文件，不存在互相覆盖。Bot 会话还改存到工作区（§13.3），更彻底。
- **剩下的风险是「脏 trace」**：Bot 跑到一半配置变了，这一轮的产出对应的是哪版配置说不清。
  但这一点用**记录**就能解决（§7.4 把 `activationVersion` 记进 run 记录与 trace），
  不必禁止并发。

### 7.3 「同时改」的结果：合并，不是最后落笔

这一点要说准，否则会误以为有数据风险：

```
配置会话改 AGENTS.md  → Sync → Activate(refs = current.Features 换掉 prompt 引用) → v6
Bot 壳重扫技能       → Sync → Activate(refs = current.Features 换掉 skill 引用) → v7
```

两次 `Activate` 的入参都是「**当前**激活集 + 我的那一处改动」（`SkillCatalog.cs:201-227`、
`PromptCatalog.cs:193-210` 都是这个形状）。B 的锁把「读 current → 算 refs → 写 vN」整段串起来，
于是 v7 建在 v6 之上——**两处改动都在**。

真正会丢改动的形状是「拿旧快照覆盖整份」，现在没有这种写入口。所以：
**同一工作区多写者 = 逐次合并的版本链**，不是覆盖。代价只有两点：
① 版本号跳得快（每次改动 +1，本来也这样）；② 某个写者可能拿着略旧的 `current` 算 refs
（窗口极小，且锁内会重读，所以实际不会）。

### 7.4 降级后的提示（替代硬拦）

- Bot 每轮把 `activationVersion` 记进 run 记录与 trace（字段已有：`session.ActivationVersion`，
  `WorkerSessionHost.cs:937`）；`trace.Finish` 里带上，事后能查「这轮跑的是哪版」。
- Bot 壳检测到「本轮开始时的 `activationVersion` 与上一轮不同」时，在会话里插一条宿主提示
  （`noticeKind=host`，界面淡黄底）：「本工作区的 harness 刚被改动（v5 → v6），本轮的配置可能与之前不同」。
- 正式壳在 Harness 页显示「本工作区有 Bot 在跑（pid N）」的徽标，提醒「改动会立即作用于它」。
  这是提示，不阻止保存。
- 跨机器：`machine` 不同的租约一律视为残留（§7.1），因为两台机器的 pid 空间不共享，
  真同时写会坏账本（没有共享文件系统锁）。**这一条仍然是硬拦**。
| 其它 | 正常，并把租约写成 `kind=shell`（自己） |

这样两条护栏对称：谁先占谁管，另一个被明确拒绝，不是提示、不是确认。

### 7.2 为什么不再看 `Projects` / `chats/index.json`

- `Projects`（`AppSettings.cs:268`）只是「用过的目录」记录，配置 Bot 时必然被写入；
- `chats/index.json` 里的非 Bot 会话正是「配置期」的产物，是流程的一部分而非冲突。

两者都是**历史痕迹**，与「此刻是否有并发写者」无关。真正的判据只有租约一条。

### 7.4 v3 的「不能同时起」已被 v4 撤销（保留记录）

v3 曾要求「配置会话与 Bot 不能同时起」，理由是「行为确定性」。v4 撤销了这条：

- **正确性**由 A+B 保证（§7.3 的合并语义），不需要靠禁止并发来保证；
- **确定性**改用「记录 + 提示」实现（`activationVersion` 进 run 记录与 trace、版本变化时插宿主提示），
  比禁止并发的代价小得多；
- 你要的调试回路（改配置 → 立刻在 Bot 里验证）只有在允许并发时才顺畅。

所以现在：**Bot 与正式壳可以同时运行、同时改配置**。同工作区多 Bot 仍然禁止（§7.1）。

### 7.5 只读与并发都不再受限（v4）

正式壳在 Bot 持租约时照旧可以：

- 打开该工作区的 Bot 会话看历史（Bot 会话存 `.openloop/chats/`，见 §13.3）；
- 看 `.openloop/loop/findings.jsonl`、`traces/`、`ledger.jsonl`、`defs/`（纯读）；
- 在 Harness 页改配置、跑演进、新建会话——**不拦，只提示**（§7.4 的宿主提示）。

`WorkspaceLease.CanWriteHarness` 这个闸门**取消**：v4 不需要它。
需要保留的只有两处：Bot 启动时的「同工作区第二个 Bot」检查，以及跨机器租约残留检查。

### 7.6 快照版配置（仍不做，但现在更有理由不做）

如果将来真出现「Bot 必须固定在某一版配置上跑」的需求（例如对外交付的 Bot 要可复现），
快照版是唯一干净的做法：Bot 启动时把 `.openloop` 复制成 `.openloop/bot-snapshot/<ts>/`，
整个生命周期只读它。代价是调试回路变长。

**当前不做**：v4 已经允许并发 + 记录版本，可复现性靠 trace 里的 `activationVersion` 追溯即可。

### 7.7 拒绝时的行为（只剩两种情况）

1. **同工作区已有有效 Bot 租约** → 不启动界面，日志写明持有者 pid / 名字 / 心跳时间，退出码非 0；
2. **跨机器租约** → 视为残留，直接接管（不拒绝），但日志记一条「接管了 <machine> 留下的租约」。

`--headless` 同上。不提供 `--force-workspace`：同机同工作区要开第二个 Bot，先把第一个退掉。

---

## 8. 明确不做

- 不做「Bot 专用 Agent 角色」：不加新 reasoner、不加新工具协议。
- 不做 Bot 的演进/迭代/评测：没有 I，就没有这三件事（连按钮都不出现）。
- 不做 Bot 间的协作：`Collab`/`SessionReader` 传 null，工具层就不存在。
- 不做 Bot 的 `/new /fork /btw /complain /report`（§3.2）。
- 不做「Bot 自动启动」：托盘常驻 ≠ 开机自启。
- 不改 A 的 bus 协议号（Bot 与正式壳共用同一份 A，协议必须一致）。
- 不给 §7.1 的「同工作区第二个 Bot」检查开绕过开关（先把第一个退掉）。

---

## 9. 实现顺序与验收

| 步 | 内容 | 涉及文件 | 验收 |
|---|---|---|---|
| 1 | **读写分离 + 真锁**：`LocalActivation.Read/Sync`、A 本地读、`Ledger` 跨进程锁与撞版本重试 | `Service/Loop/LocalActivation.cs`、`LoopService.cs`、`WorkerSessionHost.cs`、`Core/Store/Ledger.cs` | 停掉 I 后 A 的新一轮仍有技能/规则（日志无「按全部关闭」）；两个进程同时 `Activate` 不抛版本冲突，且两次改动都在（§7.3 合并语义） |
| 2 | **会话 `mode=bot`**：创建、快照、工具裁剪、提示词附录、本地入账、**会话存工作区** | `WorkerSessionHost.cs`、`WorkerSessionService.cs`、`BotRolePrompt.cs`、`Sessions/HostState.cs`、`Storage/ChatHistory.cs`（加 `root` 参数） | Bot 会话工具表里没有 `ReadSession`/`CollabStart`/`MarkFinding`；`.openloop/spool` 不堆积；Bot 会话写在 `.openloop/chats/`，`%APPDATA%\chats` 无新增 |
| 3 | **`ReportHost` 改造**：直写宿主 / 共享投递箱 / 本地兜底 | `Core/Tools/Builtin/ReportHostTool.cs`、`Core/Store/HostInbox.cs`、`Service/Source/LoopService.cs`、`Service/Runtime/AppPaths.cs` | Bot 里 `ReportHost` 不再往安装目录造 `src/openloop/.openloop`；宿主不在时 finding 进 `%APPDATA%\OpenLoop\host-inbox`，正式 OpenLoop 启动时并入账本 |
| 4 | **Bot 壳**：参数、Mutex、「同工作区第二个 Bot」检查、`--init bot`（含脚本生成与 `--portable`）、单会话窗口、菜单与命令裁剪 | `App/Program.cs`、`App/BotShell.cs`、`App/BotInit.cs`、`Service/BotLauncher.cs`、`App/MainForm.cs`、`App/SessionView.cs`、`Service/WorkspaceLease.cs` | `OpenLoop.exe -BotMode` 起来就是一个会话窗口（新会话）；`--bot-init` 幂等并生成对应平台脚本；`--portable` 拷入二进制；同工作区第二个 Bot 被拒绝 |
| 5 | **工作区 settings 层**：`AppSettings.For(workspace)`、写回分流、设置窗口对接 | `Config/AppSettings.cs`、`App/SessionView.cs`、`App/SettingsForm*.cs` | Bot 里换模型不改全局 `settings.json`；保存后 `.openloop/settings.json` 出现且重启仍生效 |
| 6 | **托盘**（两种形态共享） | `App/TrayIcon.cs`、`MainForm.OnFormClosing` | X 隐藏 + 双击恢复 + 托盘「退出」走二次确认；无残留图标 |
| 7 | **多壳共存**：归属、`shells.json`、parent 迁移、Puppet 多实例寻址与端口扩容 | `Shell.Common/Supervisor.cs`、`Runtime/ParentWatch.cs`、`Shell/ShellHandoff.cs`、`App/PuppetHost.cs`、`Service/Web/PuppetBridge.cs`、`Service/Web/WebPuppet.cs` | 正式壳 + Bot 同时开：关任一不影响另一个；两个 Puppet 各自可探活；端口扩容后第 11 个 Bot 仍能起 |
| 8 | **第三种会话视觉**：`UiIcons.Bot`、`SessionVisuals`、`SessionGrid` | `App/UiIcons.cs`、`App/SessionVisuals.cs`、`App/SessionGrid.cs`、`App/Session.cs` | 普通壳里 Bot 会话显示机器人图标（复用状态色，无独立 `UiStyle.Bot`）；列表筛选未在源码中明确核实（§5.3） |
| 9 | **无头 Bot + Web 单会话页** | `OpenLoop.Shell/Program.cs`（`RunBotHeadless`，非 `App/Program.cs`）、`Service/Web/WorkerApiHandler.cs`、`Service/Web/Worker/BotRuntime.cs`、`Assets/wwwroot/app.js` | `OpenLoop -BotMode`（跨平台壳）打印 URL，打开只有一个会话；`node --check app.js` 通过 |
| 9b | **TCF `BotSessions` 目标**：`Kind=botsessions` + `Editor=list`（非 `bottree`）、`/tcf bot` 命令（仅 Bot 会话）、列表与只读轮次 | `App/TargetPane.cs`、`App/TargetPane.BotSessions.cs`、`App/SessionView.cs`、`App/MainForm.Target.cs` | `/tcf bot` 左栏列出全部 Bot 会话（倒序），点开只读；agent 工具不参与（宿主读文件） |
| 10 | **Harness 页 Bot 形态** | `App/HarnessView.cs` | 看不到演进/回滚/考核题，直配编辑可用 |
| 12 | **Bot 自愈（重启）**：壳侧停滞/发呆/循环/连续失败检测 → 软停 → 重启（旧会话保留、新会话接手） | `App/BotShell.cs`、`Service/BotWatchdog.cs`（新）、`Config/AppSettings.cs`（或账本 `guard.bot_*`） | 让 Bot 进入假死（如断网让请求挂住）→ 超过 `guard.bot_stall` 后自动重启并开新会话；连续重启超过上限后托盘标红且不再重启 |
| 13 | **启动脚本生成 + `--portable`**：`--init bot` 按平台生成 `start-bot.cmd`/`.sh`、`--portable` 拷贝二进制 | `Service/BotLauncher.cs`（新，纯函数可单测）、`App/BotInit.cs` | `--init bot` 后工作区出现对应平台的脚本且可双击启动；`--portable` 后同目录有 `OpenLoop.exe`+`backends\` 且 `install-root.txt` 不写 |

构建验证：`dotnet build OpenLoop.slnx`（改前端后加 `node --check src\OpenLoop.Assets\wwwroot\app.js`）。
第 1-3 步只动 Service/Core（普通壳也受益）；第 4-13 步动壳。第 11 步依赖第 4 步（`BotInit` 与租约）；
第 13 步与第 4 步同批做（`--init bot` 就在那里）；第 12 步依赖第 4 步（壳侧才有看门狗）。

---

## 10. 风险与失败处理

| 风险 | 处理 |
|---|---|
| 两个 Bot 同时拉起 A，都以为自己是 owner | 第二个 A 撞 Mutex 退出 → 壳把「自拉起进程短命退出」当退让信号，重读 runtime 认领（§2.3） |
| Bot 退出掐死共用 A | 归属 + `shells.json` + parent 迁移（§2.5） |
| Bot 误与正式壳抢同一工作区 | v4 起**不拦**（§7.0）：两者可同时跑，正确性由 A+B 保证（§7.3）；只剩「同工作区第二个 Bot」被拒（§7.1） |
| 配置期与运行期混淆 | 两者是不同会话：配置会话是 Worker（`%APPDATA%`），Bot 会话每次启动新建（`.openloop/chats/`） |
| 搬迁后会话"消失" | §13.3 Bot 会话直接存 `.openloop/chats/`，跟着工作区走，无需导入 |
| 搬迁后密钥解不开 | §13.4 DPAPI 按用户加密，起来时提示填一次密钥；不给 Bot 做密钥随包走 |
| 跨机器同时用同一工作区 | §7.1 租约带 `machine`，别机的租约视为陈旧；§13.6 要求旧机先退出 |
| `ReportHost` 在成品部署里写到安装目录 | §6.3：改投宿主 / 共享投递箱，本地兜底 |
| A 不在（没装 A / 路径错） | Bot 壳明确报错并留在托盘（不静默空白），日志写 `logs\shell\`；提供 `--a-path` |
| 托盘图标残留 | `OnFormClosing` 与 `ApplicationExit` 两处都 Dispose |
| Bot 会话越积越多、找不到上次那次 | §14.3 TCF `BotSessions` 目标（`/tcf bot`，倒序、只读）；§14.4 也可用 Bot 工作区的 Worker 会话聚合 |
| Bot 长时间无响应 / 发呆 / 循环 | §5.2 壳侧看门狗：软停失败就重启（新会话接手），超过上限停止自愈并托盘标红 |
| Puppet 端口不够 | §2.6 扩容到 `limit.puppet_ports`（默认 100），全占则告警降级不阻断 |
| 工作区 settings 与全局不一致导致困惑 | 设置窗口显式标注「此项来自本工作区覆盖」/「此项来自全局（只读）」 |

## 11. 已定细节与仍待确认项

**已定**（用户拍板或按推荐值）：

1. `ReportHost` 采用「直写宿主工作区 / 共享投递箱 / 本地兜底」三级文件投递（**没有**专用 `POST /api/host/report`，见 §6.3）。
2. 技能 Sync：启动时由 A 本地读（`LocalActivation.Read`）生效；托盘「重扫技能」手动触发 `LocalActivation.Sync`（`MainForm.cs:2270-2278`）。**`limit.bot_skill_sync` 周期扫描未实现**，见 §11.1 注记。
3. Bot 会话标题只加图标，不加文字前缀。
4. `Projects` 里登记过的工作区**不再拦**（v4 撤销了 v2 的历史痕迹判据，见 §7.0）。
5. Bot 会话粒度：**每次启动一个新会话**（§5.1），旧的在 `.openloop/chats/` 累积。
6. 便携包形态支持（`OpenLoop.exe` + `backends/` 与工作区同目录），由用户手工拷入。

**仍待确认**：无（Q10 已定：入口 1 走 TCF `BotSessions`，入口 2 用 Bot 工作区的 Worker 会话聚合，见 §14）。

### 11.1 「`limit.bot_skill_sync`」是什么意思

技能是「发现即启用」的：`.openloop/skills/` 里出现一个新目录，下一次 `SkillCatalog.Sync` 就把它
登记成特征并并进激活集（`SkillCatalog.cs:192-230`）。正式壳里 `Sync` 挂在 A 每轮收尾的
`DrainSpool` 上（§4.2），所以「丢一个技能进目录，下一条消息就能用」。

**实现对照**：A 每轮读激活集已改成本地纯读 `LocalActivation.Read(request.Workspace)`（`WorkerSessionHost.cs:1188-1193`），不再问 I，I 不在也能带技能/规则跑。写侧 `LocalActivation.Sync`（`LoopService.cs:174-178`）由 I 在演进采纳/回滚/技能启停及 `DrainSpool` 时调用；Bot 工作区没有 I，Sync 由托盘「重扫技能」手动触发（`MainForm.cs:2270-2278`、`BotShell.cs` 传入的 `rescanSkills`）。

Bot 的 Sync 时机设计如下：

- 启动时读 —— 已实现（A 本地 `Read`）；
- 用户点「重扫技能」时写 —— 已实现（托盘菜单，`TrayIcon.cs:51-52`）；
- **运行中每 N 轮做一次**（`limit.bot_skill_sync`，`0` = 不做） —— **尚未实现**：源码里没有该账本键的读取点，Bot 运行期不会周期性 Sync。下面是设计意图，标作「计划」：
  - `0`（默认）= 不做周期扫描，只在启动与手动时 Sync。好处：Bot 运行期不碰账本，
    「写者只有 Bot 壳启动那一下」这件事最干净；坏处：往技能目录里丢新技能后，
    得点一次「重扫技能」或重启 Bot 才生效。
  - `>0` = 每跑完 N 轮就 Sync 一次（比如 10）。好处：丢进去就自动生效；
    坏处：Bot 运行期会周期性写账本，与「Bot 只读、写集中在启动」的模型相比多了一处写入时机。

两种都能用，差别只在「新技能多快生效」与「运行期是否写账本」。默认 0 是保守选择：
Bot 是产物性质的执行器，配置改动本来就该在启动前做完。

### 11.2 已废弃：`Projects` 的拦截（v2 遗留，v4 撤销）

v2 曾打算把「`Projects` 里登记过」当作「已被正式 OpenLoop 管理」而拒绝 Bot 启动。
v4 已撤销这条判据（§7.0）：`Projects` 只是「用过的目录」记录，与「此刻是否有并发写者」无关，
而配置 Bot 的流程必然写入它。**现在不再拦。**

原始解释保留在此备查：`settings.json` 的 `Projects` 是正式壳的「已使用项目」列表
（`AppSettings.cs:268`），用户只要在正式 OpenLoop 里用某个目录建过一次会话，它就会被记进
`Projects`，重启壳时摆回左侧项目栏。

---

## 12. Bot 的创建与初始化（2026-12-08 讨论后新增）

### 12.1 你的流程，与 v2 护栏的冲突

你要的流程是：

```
① 在目标目录开一个正式 OpenLoop 会话 → 配技能 / AGENTS.md / Rule / 试跑
② 启动 Bot 验证
③ 有问题 → 回到 ① 的会话继续改
```

这个流程里，**同一个工作区交替扮演两种身份**（配置期 = 正式壳的会话宿主，运行期 = Bot 的 harness 宿主）。
v2 的 §7 用「`Projects` 登记过 / 有非 Bot 会话」判「已被管理」，等于把这个流程堵死。
已改成**租约模型**（§7.1）：只看「此刻谁持有这个工作区的 harness 宿主权」，不看历史痕迹。
所以你的流程天然成立，**不需要为配置单独准备一个目录**。

### 12.2 创建流程：`--init bot` 一次做完（脚本 + 体检）

**`--init bot` 同时生成启动脚本**，两种形态二选一（已拍板）：

```
OpenLoop.exe -BotMode --init bot                 # 共享安装：生成脚本，指向安装根
OpenLoop.exe -BotMode --init bot --portable      # 便携包：把 OpenLoop.exe + backends\ 拷进工作区，再生成脚本
```

> 命名：`--init` 是谓词、`bot` 是宾语（`--init bot`），不用 `--init --bot`（两个平级谓词，语义不准）也不用复合词 `--init-bot`（无法扩展）。旧写法 `--bot-init` 已废弃、不再识别。

| 步 | 用户动作 | 系统行为 |
|---|---|---|
| **1 配置** | 正式 OpenLoop → 在目标目录建 Worker 会话，配 harness | 工作区出现 `.openloop/`（技能、prompts、ledger），进 `Projects`（无害，§7.2） |
| **2 初始化** | 跑一次 `--init bot`（带或不带 `--portable`） | 体检（§12.3）+ 写 `bot.json` 身份 + **生成该平台的启动脚本** |
| **3 启动** | 双击生成的脚本 | 起/认领 A → 建新 Bot 会话 → 开窗口 |

#### 启动脚本按平台生成（跨平台）

| 平台 | 文件名 | 内容要点 |
|---|---|---|
| Windows | `start-bot.cmd` | `%~dp0` 取自身目录；`start ""` 后台起；探测顺序见 §13.2 |
| Linux / macOS | `start-bot.sh` | `#!/bin/sh`、`cd "$(dirname "$0")"`、`exec`；`chmod +x` |

- **生成哪一个由 `--init bot` 所在平台决定**（`OperatingSystem.IsWindows()`），不做"一次生成全部"：
  另一平台的脚本在本机跑不了，放着只会误导。
- 生成规则写在 `Service/BotLauncher.cs`（纯函数：`(workspace, installRoot, portable) → (fileName, content)`），
  便于单测（`Core.Tests` 里断言内容含正确探测顺序与引号）。
- 脚本里**不写死绝对路径**（便携包优先 → `install-root.txt` → `OPENLOOP_HOME`），
  所以同一份脚本在共享安装与便携包两种形态下都能用（§13.2）。
- **已存在就不覆盖**：`start-bot.cmd/.sh` 存在时跳过并提示「已有脚本，要重写加 `--force-script`」——
  用户可能手工改过它。

#### 两种形态的区别

| | 共享安装（默认） | 便携包（`--portable`） |
|---|---|---|
| 二进制 | 留在安装目录，脚本指过去 | **拷进工作区**（`OpenLoop.exe` + `backends/`） |
| 工作区体积 | 小（只有 `.openloop/` + 脚本） | 大（+100~200 MB） |
| 换版 | 升级安装目录，所有 Bot 下次启动即新版 | 各自独立，要单独换 |
| 跨机器搬迁 | 新机器需装同版本 OpenLoop | **拷目录即走** |
| `install-root.txt` | 写（§13.2） | 不写（同目录有 exe，优先级更高） |

`--portable` 的实现注意：目标已有 `OpenLoop.exe` 时按版本比较，相同则跳过、不同则提示先删或加 `--force`；
拷贝期间 `OpenLoop.A.exe` 可能正被本机其他 Bot 占用 → 失败时明确报「先关掉用这份二进制的 Bot」，
不做静默降级。

> `CHARTER.md:81` 说「运行态不生成、不调用脚本文件」，指的是**换版流程**（进程替换必须由可执行文件
> 自己的子命令完成，不靠脚本）。这里是**用户资产的启动脚本**，与「启动脚本让 OpenLoop 以 botmode
> 在该工作区路径启动」的原设想一致，不冲突。生成动作只在用户显式要求时发生，不是运行态自动生成。

### 12.3 `--init bot` 到底干什么（它不是「建会话」）

**先纠正一个误解**：既然每次启动都新建会话（§5.1），`--init bot` 就**不负责建会话**。
它做的是「让这个目录变成一个可运行的 Bot」的**一次性体检 + 落盘**，等价于：

> 「这个目录现在能当 Bot 跑吗？缺什么补什么，补完告诉我下次直接双击脚本就行。」

具体四件事，做完就退出（不开窗口）：

| # | 做什么 | 为什么必须单独一步（不能等首次启动时顺手做） |
|---|---|---|
| 1 | **体检**：工作区可写、`.openloop/` 可建、A 能拉起（探活后即停）、`owner.json` 的 `machine` 是否本机 | 这些失败要**现在**说清楚，而不是等用户双击脚本、窗口闪一下又消失 |
| 2 | **写安装根**：同目录无 `OpenLoop.exe` 时写 `.openloop/install-root.txt`（§13.2） | 启动脚本要靠它找壳；不写就只能靠 `OPENLOOP_HOME` 或便携包 |
| 3 | **登记 Bot 身份**：写 `.openloop/bot.json` 的 `name` / `createdAt` | 托盘提示、Puppet 实例名、窗口标题都要它 |
| 4 | **扫描配置**：列出可用技能、AGENTS.md 是否存在、模型能否用（密钥是否解不开） | 这正是「配置期」与「运行期」之间的检查点：配完了一测就知道有没有配错 |

**它不建会话、不改 harness、不动 findings**。所以：

- **幂等**：反复跑只体检 + 补缺，不产生副作用；
- **可以随时跑**：搬迁后、换机器后、配完 harness 后想验证一下，跑一次即可；
- **跳过也行**：不跑 `--init bot` 直接双击脚本，首次启动会自己做一遍体检并写 `install-root.txt`
  （区别只是失败信息落在日志/托盘气泡里，而不是控制台里看得见）。

> 一句话：`--init bot` = **安装检查（install check）**，不是初始化数据。
> 它属于 `/init` 命令族的 Bot 变体（`/init bot` 与 `--init bot` 同义），与工作区初始化 `/init` / `--init` 并列；设计见 `docs/DESIGN-INIT.md`。

### 12.3.1 为什么用子命令而不是脚本

`ShellUpdate.IsRequested(args)` 那套模式已经存在（`Program.cs:22-32`，helper 分支先返回），
加一个 `BotInit.Run(args)` 分支成本极低，且符合「需要初始化进程状态时由可执行文件自己的子命令完成」
的既有惯例。做成脚本反而要处理 PowerShell/cmd 两种壳、引号转义、退出码传播。

### 12.4 调试回路：改配置 → 重启 Bot

配置期与运行期是**两个进程、同一份 `.openloop`**。改完配置怎么让 Bot 看到？

| 改动 | Bot 何时生效 | 用户动作 |
|---|---|---|
| `AGENTS.md` / `prompts/system.md` | 下一轮（每轮重建系统提示词，`WorkerSessionService.cs:287-293`） | 无需重启 |
| 技能新增/停用 | 启动时 Sync（`limit.bot_skill_sync=0`，§11.1） | 托盘「重扫技能」或重启 Bot |
| Rule / Limit / Guard | 下一轮（A 每轮读账本，§4.2） | 无需重启 |
| 模型 / 权限 | 保存 `.openloop/settings.json` 后下一轮 | 无需重启 |
| 壳/二进制 | 下次启动 | 重启 Bot |

所以日常调参是「改完接着聊」；只有技能目录与二进制才需要重启。**不需要**为调试专门开一套机制。

### 12.5 配置期会话与 Bot 会话共存

- 配置期那个 Worker 会话留在 `chats/` 里，普通壳随时可以再打开继续改（这就是 ③ 的回路）。
- Bot 会话是另一个 id，`mode=bot`，普通壳里只读（§6.2）。
- 两者共享同一个 `.openloop`：账本、技能、prompts、findings 都是同一份——**这正是我们要的**，
  否则「配置期配的东西」和「运行期用的东西」会分叉。
- 租约**只防同工作区第二个 Bot**（v4，§7.1）：正式壳在 Bot 持租约时**仍可**在该工作区开会话、改配置、跑演进，不拦也不要求先停 Bot。并发写的正确性由账本跨进程锁 + 撞版本重试保证（§7.3）。

### 12.6 首次启动失败的常见原因（`--init bot` 就该拦住）

| 现象 | 原因 | 提示 |
|---|---|---|
| 起不来，日志说租约被占 | 该工作区已有**另一个 Bot** 在跑（v4 只有这一种占用，`WorkspaceLease.Acquire`）；正式壳持租约不算占用 | 显示持有者 pid 与名字 |
| 起不来，找不到 A | `install-root.txt` / `OPENLOOP_HOME` 指错，或 `backends/OpenLoop.A.exe` 缺失 | 显示探测过的路径，提示 `--a-path` 或重跑 `--init bot` |
| 起来了但模型不能用 | 全局 settings 没有密钥 | 指向设置窗口（Q4） |
| 技能没生效 | `.openloop/skills/<name>/SKILL.md` 不完整 | 列出解析失败原因（`SkillCatalog.Active` 的 problems） |
| 发现全在本地没上报 | 正式 OpenLoop 没在跑 | 说明「已记本地，正式 OpenLoop 启动后可处理」（§6.3） |
| 搬迁后会话是空的 | 工作区里的 `.openloop/chats/` 没拷过来 | 确认拷的是整个工作区（§13.5 第 2 步） |
| 搬迁后模型不能用 | DPAPI 密钥换机器解不开 | 指向设置窗口，提示「新环境需重新填一次 API 密钥」（§13.4） |

---

## 13. 搬迁（可移植性，已拍板：Bot 必须支持搬迁）

### 13.1 搬迁要跨过四道坎

「把这个 Bot 目录整个拷到另一台机器/另一个路径还能跑」需要四样东西都跟着走。
先说清现状——其中**两样本来就在工作区里，两样不在**：

| 内容 | 现在在哪 | 搬迁现状 |
|---|---|---|
| harness（`.openloop/skills`、`prompts/`、`ledger.jsonl`、`defs/`、`AGENTS.md`、`.openloop/settings.json`、`bot.json`） | **工作区内** | ✔ 天然跟着走 |
| 二进制 | 安装目录（`<InstallRoot>/OpenLoop.exe` + `backends/`） | ✘ 脚本里写死绝对路径就走不了 |
| **会话历史** | **`%APPDATA%\OpenLoop\chats\<工作区路径哈希>.json`**（`ChatHistory.cs:175-184`） | ✘ 既不在工作区，又按**完整路径**取哈希 → 换机器/换目录都找不到 |
| 密钥与全局设置（`settings.json` 的提供商与 DPAPI 密钥） | `%APPDATA%\OpenLoop\settings.json` | ✘ DPAPI 密文换机器/换用户必然解不开 |

下面按这四样分别处理。**目标**：搬完之后 Bot 起来就是原来那份配置（同一份 harness），对话历史在每次启动的新会话里累积，只有密钥需要用户重新填一次。

> 说明：§13.1 这张表是搬迁讨论期的**旧现状**盘点，当时设想 Bot 会话沿用 `%APPDATA%` 按完整路径哈希的落点。实际实现已改为 §13.3 的「Bot 会话直接存 `<workspace>/.openloop/chats/`」（`ChatHistory.BotRoot`，`ChatHistory.cs:189-192`），会话目录按工作区隔离、文件名只按会话 id 哈希（`ChatHistory.cs:194-197`），搬家不会让会话"消失"。下表保留原文仅供追溯，与实现冲突处**以 §13.3 为准**。

### 13.2 二进制：启动脚本不写死路径（改 §12.2）

启动脚本改成按顺序探测，第一条命中就用：

```bat
@echo off
setlocal
set "HERE=%~dp0"
set "LOOP="

rem 1) 便携包：壳就在 Bot 目录里（把 OpenLoop.exe + backends/ 一起拷进来的形态）
if exist "%HERE%OpenLoop.exe" set "LOOP=%HERE%OpenLoop.exe"

rem 2) 安装根记录：--init bot 生成，随工作区走；换机器后可能失效，失效就往下走
if not defined LOOP if exist "%HERE%.openloop\install-root.txt" (
  for /f "usebackq delims=" %%i in ("%HERE%.openloop\install-root.txt") do (
    if exist "%%i\OpenLoop.exe" set "LOOP=%%i\OpenLoop.exe"
  )
)

rem 3) 环境变量
if not defined LOOP if defined OPENLOOP_HOME set "LOOP=%OPENLOOP_HOME%\OpenLoop.exe"

if not defined LOOP (
  echo 找不到 OpenLoop.exe：把 OpenLoop.exe 与 backends\ 放进本目录，
  echo 或设置 OPENLOOP_HOME，或重跑一次 --init bot 生成 install-root.txt
  pause
  exit /b 1
)

start "" "%LOOP%" -BotMode --workspace "%HERE%."
```

- `.openloop/install-root.txt` 由 `--init bot` 写入（一行绝对路径），**只在工作区里**，不进 `%APPDATA%`。
  换机器后它指向的路径通常不存在，脚本的第 2 步自动跳过、落到第 3 步或提示重跑 init。
- **便携包形态（第 1 步）是真正的「搬到哪都能跑」**：`OpenLoop.exe` + `backends/` 与工作区同目录。
  代价是每个 Bot 多一份二进制（约 100-200 MB）。设计上两者都支持，由用户选：
  - 共享安装（默认，省空间，同一台机器上多个 Bot 共用一份二进制）；
  - 便携包（可搬迁，自包含）。
- `--init bot` 时若检测到 `%HERE%OpenLoop.exe` 存在，就**不写** `install-root.txt`（便携包优先）。

### 13.3 会话历史：Bot 会话直接存工作区（已拍板，取代镜像方案）

这是搬迁里最容易漏、也最致命的一条：`ChatHistory.PathFor` 用**工作区完整路径的 SHA256 前 16 位**
当文件名（`ChatHistory.cs:180-184`）。换目录或换机器 → 哈希变了 → 会话"消失"。

**改法：Bot 会话的落盘根改成工作区，Worker 会话不变。**

```
Worker / Loop 会话：%APPDATA%\OpenLoop\chats\<hash>.json          （现状，不动）
Bot 会话：        <workspace>\.openloop\chats\<hash>.json        （新）
                  <workspace>\.openloop\chats\index.json        （Bot 自己的索引）
```

- **实现**：`ChatHistory` 的 `PathFor / Read / Write / Touch / Delete / Exists / Index / Mutate`
  加一个可选 `root` 参数，默认 `%APPDATA%\OpenLoop\chats`（`ChatHistory.Dir`，`ChatHistory.cs:175`）。
  Bot 会话一律传 `<workspace>/.openloop/chats`。**改动是"加参数"，不是"改默认值"**，
  Worker / Loop / 记忆账本的既有路径零改动。
- **索引**：Bot 会话有自己的 `index.json`。因为 A 重启后是按 `ChatHistory.Index()` 恢复会话的
  （`WorkerSessionHost.cs:323-341`），Bot 会话不进全局索引，就必须进自己的索引，否则重启后"消失"。
  全局索引里**不登记** Bot 会话——正式壳的会话列表因此天然看不到它们（你已接受）。
- **写入方**：A 是共享进程，写哪个位置按**会话的 `mode`** 决定，不按进程。Bot 壳与正式壳都不需要
  知道对方的存在。
- **为什么这比镜像好**（这是采纳你的方案的理由）：
  1. 没有第二份副本，不存在"哪份是真的"；
  2. 搬迁是纯目录拷贝，不需要导入逻辑、不需要 `meta.json` 记录原路径；
  3. 配置会话本来就不该跟着 Bot 走——各在各的位置，语义更准；
  4. 少一套"镜像失败怎么办"的降级路径。
- **一个副作用（可接受）**：`.openloop` 受 `WorkspaceScope` 保护（agent 的文件工具写不进去，
  只有 `.openloop/tmp` 放行），所以 Bot 的对话文件 agent 自己读不到。这是对的——它是宿主资产，
  不是 agent 的工作文件。
- **不做截断**：会话文件大小与 `%APPDATA%` 那份一致（大会话几十 MB）。Bot 是"带着自己对话走"的产物，
  这是搬迁的必付成本，不做 `limit.bot_mirror` 之类的裁剪。

### 13.4 密钥与全局设置：不搬，起来时提示

- `settings.json` 里的密钥是 DPAPI 按「当前用户」加密的（`AppSettings` 的 `KeyProtected`），
  换机器/换用户必然解不开——**这是操作系统层的保证，不要试图绕过**。
- 所以搬迁后的首次启动，`--init bot` 与 Bot 壳都要检查「当前模型能不能用」：
  - 全局 `settings.json` 不存在 / 密钥解不开 / 没有可用提供商 → 弹出设置窗口（§5.4），
    文案明确「这是新环境，需要填一次 API 密钥」；
  - `.openloop/settings.json`（工作区层，§4.4）里只有模型名与权限开关，**不含密钥**，所以它会跟着走，
    用户只需补全局密钥。
- 不给 Bot 做"密钥随包走"：那等于把明文密钥放进工作区，违背既有的密钥纪律。

### 13.5 搬迁步骤（写进文档给用户看）

```
旧机器：
  1. 托盘退出 Bot（释放租约、flush 会话）
  2. 整个工作区目录拷走（含 .openloop\ 与 start-bot.cmd）
     —— Bot 的对话就在 .openloop\chats\ 里，跟着走；配置会话留在旧机器的 %APPDATA%，不带
新机器：
  3. 装好 OpenLoop（或把 OpenLoop.exe + backends\ 放进工作区 → 便携包形态）
  4. 跑一次 --init bot（校验 + 写 install-root.txt，便携包则跳过）
  5. 双击 start-bot.cmd
  6. 首次启动按提示填一次 API 密钥（§13.4）
  7. Bot 直接从 .openloop\chats\ 读回原来的对话（无需导入）
```

**验收判据**（可自动核验）：把工作区拷到另一个路径 → 启动 Bot → 会话标题与最后一轮内容与搬迁前一致；
`.openloop/loop/findings.jsonl` 条目数不变；`bot.json` 的 `name` / `launchCount` 不变（注意 `bot.json` 本就没有 `sessionId` 字段，只有 `lastSessionId` 快捷入口——见 §5.1）；
`%APPDATA%\OpenLoop\chats` 里没有新增该 Bot 的条目。

### 13.6 明确不做

- 不做「自动发现同网段的安装根」：跨机器只有文件拷贝，没有服务发现。
- 不做「密钥随工作区走」（§13.4）。
- 不做「把 `chats/` 整体迁进工作区」：只让 Bot 会话存工作区（§13.3），Worker/Loop 的全局路径不动。
- 不做「跨机器并发同一工作区」：两台机器没有共享文件系统锁，同时写会坏账本。
  搬迁的前提是**旧机器已退出**（§13.5 第 1 步）；`--init bot` 检查 `.openloop/owner.json` 的
  `machine` 字段给出提示，租约判定里别机租约视为残留可接管（§7.1）。

---

## 14. Bot 的会话在哪里看（历史与多会话，2026-12-08 新增）

### 14.1 前提：Bot 每次启动生成一个新会话

一次启动 = 一次运行 = 一个会话（§5.1）。所以 Bot 工作区里会有**多个** Bot 会话累积：

```
<workspace>\.openloop\chats\
  index.json               ← Bot 自己的索引（A 重启按它恢复）
  <hash-1>.json            ← 第 1 次启动的会话
  <hash-2>.json            ← 第 2 次启动
  ...
```

这带来一个必须回答的问题：**用户在哪里看这些历史？**

### 14.2 三个查看入口（已按修改意见定稿）

| # | 入口 | 载体 | 谁读文件 | 适合 |
|---|---|---|---|---|
| 1 | **`/tcf bot`（Bot 壳内，仅 Bot 模式可见）** | **TCF 新目标类型 `BotSessions`**，左栏展示 | **宿主的 TCF 设施**（不是 Bot 的 agent） | 日常：刚才那次跑得怎么样、和上次比 |
| 2 | **以 Bot 工作区为工作区的 Worker 会话** | 正式 OpenLoop 的会话总览 | A（正常会话路径） | 跨工作区全局回顾、横向对比几十次运行 |
| 3 | 文件系统 | `.openloop\chats\*.json` + `.openloop\traces\` | 外部工具 | 调试、脚本处理 |

### 14.3 入口 1：TCF 目标 `BotSessions`（已拍板：借用 TCF 架构）

**为什么走 TCF 而不是自己写一个列表页**：Bot 的历史是「宿主侧的只读资产」，
与 TCF 的定性完全一致——TCF 就是「内建于壳、概念常驻提示词而操作要用户 `/tcf` 授权、
由宿主设施操作」的文本/数据可视化设施（`docs/DESIGN-TCF.md` §1、§7）。复用它意味着：
左栏呈现、undock 成独立窗口、闲置回收、关闭=隐藏、保存状态图标——**全部现成**。

**规格**：

| 项 | 值 |
|---|---|
| `TargetSpec.Kind` | `botsessions`（已实现常量 `TargetPane.BotSessionsKind`，与 `FolderKind`/`FileKind` 并列，`TargetPane.cs:34`） |
| `TargetSpec.Editor` | **`list`**（`TargetPane.EditorList`，`TargetPane.cs:44`）——**不是** `bottree`。`BotSessionsSpec` 直接设 `Editor = EditorList`（`TargetPane.cs:224-237`） |
| 入口命令 | `/tcf bot`，**仅 Bot 会话可见**（`SessionView.IsBotSession` 且在命令表里 append，`SessionView.cs:1562-1570,2783-2793`）；`/tcf botsessions` 这个别名未实现 |
| 呈现 | 左栏一页：Bot 会话列表（不是树，是单列列表；仍走 `EditorTree` 那套 TreeView 容器，隐藏展开箭头） |
| 行内容 | `启动时间 · 轮数 · 状态 · 首条用户消息摘要`，按启动时间**倒序**（最近的在最上） |
| 交互 | 单击选中 → 右侧/下方显示该会话的轮次（复用 `ChatFlow` 只读渲染）；双击 = 在**独立窗口**里打开（undock） |
| 数据来源 | `<workspace>/.openloop/chats/index.json`（§13.3），**由壳读，不经 agent** |
| 只读 | 是。没有任何写动作、没有保存按钮；`TargetSpec.Persistent = false`、不参与 `SyncTarget` |

**关键点（你特别指出的）**：这个 target 是**宿主的 TCF 设施读的，不是 Bot 的 agent 读的**。
所以 §14.6 说的「`.openloop` 受 `WorkspaceScope` 保护、agent 读不到」在这里**不构成障碍**——
壳进程有完整文件权限，agent 的工具边界与它无关。这也是选 TCF 而不选「给 agent 一个读历史工具」的
第二个理由：**权限模型天然正确**。

**为什么只读而不是可编辑**：历史是证据。可编辑会引出「改了历史还算证据吗」的问题。
要清理就删文件（§14.7），不做原地编辑。

### 14.4 入口 2：以 Bot 工作区为工作区的 Worker 会话（已拍板）

**不是**「正式壳去扫 Bot 工作区的目录」，而是：**用户在正式 OpenLoop 里建一个工作区 = Bot 工作区的
Worker 会话**，Bot 的历史就在这个会话里聚合展示。

- 展示方式沿用会话总览的既有能力：**只用图标区别**（`UiIcons.Bot`，§5.3）、排序（按启动时间）、
  筛选（按 Bot/状态/时间范围）；
- 为什么这条路径成立：Bot 会话的 `index.json` 在工作区里（§13.3），而「以该工作区为工作区的
  Worker 会话」本来就有读该工作区 `.openloop` 的权限（宿主侧读，不经 agent 工具）；
- **这解决了 §14.4 原来的三选一**：不需要 (b) 跨目录扫、也不需要 (c) 派生索引文件。
  正式壳照旧只认自己的会话表，Bot 历史通过「用户主动建的那个 Worker 会话」进来。

**全文搜索**：评估结论——**可行，但分两步**。

| 步 | 范围 | 难度 |
|---|---|---|
| 一期 | 在 Bot 会话列表里按**标题/首条消息/状态/时间**筛选（元数据级，`index.json` 已够） | 低，纯列表过滤 |
| 二期 | 正文全文搜索（跨多个 `chats/<hash>.json`，每个几十 MB） | 中：要建一次倒排或至少逐文件流式扫描 + 结果高亮。建议**复用现有 `ReadSession` 的 `query` 能力**（`WorkerApiHandler.cs:248-253` 的 `GET /api/sessions/{id}/turns?query=...` → `WorkerSessionHost.ReadTurns` 已支持按轮窗口 + 全文检索），对每个 Bot 会话调一次、合并结果。不新建索引文件 |

**实现对照（2026-12-12）**：入口 2 的「Worker 会话聚合展示 Bot 历史」在源码里未找到专门实现（会话总览按工作区读的是全局索引，Bot 会话存自己的 `index.json`，见 §13.3）；本节的筛选/全文搜索均为**设计意图，尚未实现**。`turns?query` 底层能力已存在（`WorkerApiHandler.cs:248-253`），只是没有接到 Bot 历史聚合上。
一期先做，二期看实际使用频率再决定（不做倒排索引，避免为历史搜索维护一份派生数据）。

### 14.5 入口 3：文件系统

`.openloop/chats/<hash>.json` 是标准 `List<ChatEntry>`（与 `%APPDATA%` 那份同格式），
`.openloop/traces/<T-id>/` 是每轮的完整证据。外部工具/脚本可直接处理，无需 OpenLoop 参与。

### 14.6 权限模型（为什么 agent 读不到不是问题）

`.openloop` 受 `WorkspaceScope` 保护（只有 `.openloop/tmp` 放行），所以 **Bot 的 agent 工具
读不到自己的会话文件**。三个查看入口都不受影响，因为它们都由**宿主侧**读：

| 入口 | 读文件的是 | 受 agent 权限约束 |
|---|---|---|
| TCF `BotSessions`（§14.3） | 壳进程（`TargetPane`） | 否 |
| Worker 会话聚合（§14.4） | A 的宿主侧（`WorkerSessionHost` 读 index） | 否 |
| 文件系统 | 用户/外部工具 | 否 |

- 不给 Bot 加 `ReadOwnHistory` 工具：Bot 是执行器，自我回顾是 Loop 会话的事（§8）。

### 14.7 与「产物」定位的关系

Bot 会话历史的定位是**运行记录**，不是对话资产：

- 保留全部（不自动清理），因为「这次和上次差在哪」是评估 Bot 质量的主要依据；
- 删除 = 用户显式清理（整个 `.openloop/chats` 或按会话）；TCF 页面不提供删除按钮；
- 不参与 `findings` / `triage` / 演进——那些是另一条线（§6.3）；
- 重启自愈时旧会话不删（§5.2），它是「为什么重启」的证据。
