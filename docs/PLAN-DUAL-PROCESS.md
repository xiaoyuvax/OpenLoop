# 阴阳双进程架构 · 实施方案

> 状态：**M0–M5 已实施；M0–M3 在本机 Windows 验证，M4 已在 WSL2 Ubuntu-22.04 实机验收；M5 的 dsh 桥未做**。
> 目标：把「同进程的 Worker + Loop」拆成两个独立二进制，使两者可以各自被对方替换、重启后立即生效。
> 逐里程碑的实测记录见 §14；与本节计划的偏差见 §3 末尾「实施偏差」。
> 现状基线见 `docs/IMPLEMENTATION.md`（M1–M3 已完成，Puppet 已接入）。

---

## 1. 目标与不变的部分

**要解决的只有一个问题：二进制不能在运行时更新。** 现在 Worker 与 Loop 同进程，只能整体替换；
拆成两个进程后，谁演进谁，就由对方提交新版本、由壳拉起新进程。

对用户不变：

- WinForms 界面布局、会话/标签/队列的操作逻辑不变；
- `.openloop/`（账本、defs、eval、traces）路径与格式不变；旧工作区可直接打开；
- `%APPDATA%\OpenLoop\settings.json`、`chats\`、`AGENTS.md`、技能目录位置不变；
- Puppet 调试通道不变（壳保留；A/I 按需开启）。

变的只有：多两个后台进程、两套 Web 界面、一个更新/重启通道。

---

## 2. 三个可执行文件

| 文件 | 角色 | 形态 | 拥有 |
|---|---|---|---|
| **`OpenLoop.exe`**（Windows）<br>**`OpenLoop`**（Linux） | **壳 + 监督者** | Windows：WinForms 客户端；Linux：控制台启动器（无界面，打印地址） | 进程监管（拉起/监控/重启 A、I）、界面、更新回滚 |
| **`OpenLoop.A.exe`** | **阳 A**：Worker 主导 | 无界面 server（跨平台） | 交互式 Worker 会话、worker 对话历史、worker trace、审批与调查的待办 |
| **`OpenLoop.I.exe`** | **阴 I**：Loop 主导 | 无界面 server（跨平台） | Loop 会话、账本、门禁与考核、候选/回滚、loop 对话历史 |

要点：

- **壳不跑 agent。** 它只做三件事：拉起 A 与 I、显示界面（WinForms 或浏览器）、执行 A/I 请求的重启。
  Windows 壳与 Linux 壳共用同一套监督逻辑（`Service/Shell`），各自 exe 只有几十行入口。
- A/I 都是无头进程，**同一份代码在 Windows 与 Linux 上一样**；WinForms 是壳的专属程序集，
  A/I 不引用 WinForms、AntdUI、ChatFlow。
- 界面不再直连 agent：`SessionView` / `LoopView` 改为总线客户端（§8），因此
  **换 A 时界面不重启**，换 I 时 loop 面板短暂失联后自动重连。
- 进程生命周期：A/I 由壳以 `--parent <pid>` 拉起；壳退出（或崩溃）后它们 2 秒内自退，
  Windows 另挂 Job Object（KILL_ON_JOB_CLOSE）。壳是唯一 spawner，避免两边互相拉起形成环。
- 开发/排障可 `OpenLoop.A.exe --standalone` 直接起（无监管、无热更新）。

**端口（默认）**

| | bus + web | Puppet |
|---|---|---|
| 壳 | 无 HTTP（纯客户端） | `9090+`（现有 `MainForm`，保留） |
| A | `127.0.0.1:19180` | 默认启用（进程内 `WebPuppet`，挂在 bus 端口的 `/agent/*`） |
| I | `127.0.0.1:19181` | 默认启用（同上） |

---

## 3. 程序集布局

```
src/
  OpenLoop.Core/        已有：agent 循环、工具、store、trace、安全（仅 BCL，不动）
  OpenLoop.Service/     新：跨平台共享层
      Config/           AppSettings、路径解析（XDG / %APPDATA%）、密钥保护（DPAPI→0600 回退）
      Models/           ModelCatalog、OpenCodeHub、OpenRouterCatalog、Provider*、Reasoners
      Worker/           WorkerSessionService（原 SessionView 的运行管线）
      Loop/             LoopService（原 LoopView + OnEvolve/OnRollback）
      Bus/              BusServer、BusClient、DTO、协议版本
      Web/              WebHost（静态资源 + /api/*）、口令文件鉴权
      Shell/            Supervisor（spawn/监控/重启/回滚）、UpdateRequest 读写
      Plugins/          插件清单、stdio 宿主、Hook / MCP（§9）
  OpenLoop.Assets/      可迭代资产库：wwwroot / openui / tcf（各有 csproj 与版本号）
  OpenLoop.Shell.Common/ 壳共用层（Supervisor 等）
  OpenLoop.A/           新：net10.0 控制台 exe → OpenLoop.A[.exe]
  OpenLoop.I/           新：net10.0 控制台 exe → OpenLoop.I[.exe]
  OpenLoop.Shell/       新：net10.0 控制台 exe → OpenLoop（Linux 壳）
  OpenLoop.Win/         新：net10.0-windows WinExe → OpenLoop.exe（Windows 壳，原 OpenLoop.App 改造）
```

依赖方向：`A/I/Shell/Win → Service → Core`；`Win` 是唯一引用 WinForms/AntdUI/ChatFlow 的项目。
静态界面在独立资产库 `src/OpenLoop.Assets/wwwroot`，作为版本节点随 A/I 发布（A 与 I 的版本目录里各带一份
**内容相同**的副本，改界面只改一处）。

**实施偏差（2026-11-01 起，以代码为准；后续已追平的部分见下）**

- 界面程序集沿用 `src/OpenLoop.App`（未新建 `OpenLoop.Win`），它就是 Windows 壳；
- `Plugins/` **已实现**（`ExtensionStore` / `ExtensionCatalog` / `PluginCatalog` / `PluginHost` / `McpClient` / `ProcessToolHook`），插件与 MCP 已接入；
- A/I 的 Puppet **已实现且默认启用**（`HeadlessStartup` 无条件启动 `WebPuppet`），不再需要 `--puppet` 开关；
- 没有 `--standalone` 开关：不给 `--parent` 即为独立启动；绑定参数是 `--bind`，不是 `--web`；
- 子进程守护是 1 秒轮询（`ParentWatch`），未挂 Job Object；
- 对外绑定与 `web-password.txt`（Basic 口令）未实现，只绑 `127.0.0.1`、用 `?key=` 换 Cookie。
- **静态界面已迁到独立资产库**：`src/OpenLoop.Assets/wwwroot`（不再是 `Service/wwwroot`），作为可迭代版本节点随 A/I 发布。

---

## 4. 进程间通道

**选择：HTTP + JSON（loopback），不引入命名管道/消息总线。** 理由：房屋内已有 Kestrel 封装
（`Puppet.Core.Web.PuppetWebServer`，ChanTool 已用它承载产品 Web 界面），零新依赖；
可被浏览器、`zcurl`、测试脚本直接调试；跨平台一致。

鉴权：`%APPDATA%\OpenLoop\bus.key`（或 `~/.config/openloop/bus.key`），首次以 `FileMode.CreateNew`
原子生成，读到即用；请求头 `X-OpenLoop-Key`。浏览器走 `?key=` 换 HttpOnly Cookie；
默认只绑 `127.0.0.1`，对外需显式 `--web 0.0.0.0:19180` 且放口令文件（沿用 ChanTool 的
`web-password.txt` + Basic 口令模式）。

发现：`runtime/a.json` / `runtime/i.json`，内容 `{role,pid,bus,web,version,protocol,startedAt}`，
启动成功后原子写、退出时删除。壳靠它判断在跑与否，不靠端口探测。

| 端点 | 方向 | 说明 |
|---|---|---|
| `GET /bus/health` | 双方 | 角色、pid、版本、协议号、忙闲 |
| `POST /bus/hello` | 双方 | 启动/重连时登记对端 |
| `POST /bus/stage` | 更新方→被更新方 | `{version, dir, sha256}`：只校验并登记，不落地 |
| `POST /bus/restart` | 更新方→被更新方 | `{version, reason, force}` → 202 / 409(busy)；被更新方登记退出 |
| `POST /bus/shutdown` | 壳→A/I | 正常退出（不带新版本） |

业务 API 形态两边一致，`since=revision` 增量拉取，前端 500ms 轮询（不做 SSE，与 ChanTool 同套路；
若对话观感不可接受再升级，属局部改动）：

**为什么不上 SignalR**：现有引擎（Wima.Web）只有 `Buffer` 响应，没有 WebSocket/SSE
（已核对 dll，无相关符号），要上就得先把产品 Web 换成 ASP.NET Core；而界面本来每 250ms 才把流式增量
合并成一次渲染（ChatFlow `UpdateStreamingMessage`），250–500ms 轮询在回环上没有可感知差异，
事件量也只有单用户、每工具步一条。**若日后真要推**：先换 ASP.NET Core + SSE（单向、浏览器原生、
壳用 `HttpClient` 读流，零客户端依赖），仍不够再考虑 SignalR（要加
`Microsoft.AspNetCore.SignalR.Client` 包和双向协议）。

```
GET  /api/capabilities                  { worker: true|false, loop: true|false }
GET  /api/sessions                      [{id,title,workspace,state,revision}]
POST /api/sessions                      {workspace, model}
GET  /api/sessions/{id}?since=N         {turns[], tools[], pending[], approvals[], state, revision}
POST /api/sessions/{id}/messages        {text, tag}
POST /api/sessions/{id}/stop
POST /api/sessions/{id}/approval        {id, allow}        # 审批回传（§8）
# loop 侧另加（只在 I 实现，A 反代）
POST /api/loop/sessions/{id}/evolve | /rollback | /answer
GET  /api/loop/ledger?workspace=...
```

---

## 5. 状态归属与单写者

| 状态 | 唯一写者 | 说明 |
|---|---|---|
| `.openloop/ledger.jsonl`、`defs/`、`eval/` | I | A 不再 `Ledger.Open(...).AppendRun` |
| `.openloop/traces/<T-id>/` | 各自 | trace id 唯一，互不覆盖 |
| `.openloop/spool/*.json` | A 写、I 删 | Worker 运行证据的投递箱；A 跑完 `POST /api/loop/spool/drain`，I 每次演进开始前也 drain 一次，按 run id 幂等 |
| `chats/`（worker） | A | 路径不变 |
| `chats/`（loop） | I | 路径不变，kind 仍为 `loop` |
| `settings.json` | 壳（设置界面）；I 仅无头模式写 loop 级字段 | 原子写、最后写入者胜；使用时读盘 |
| `bus.key`、`puppet.key`、`web-password.txt` | 首次创建者 | 原子创建，读到即用 |
| `versions/`、`current.json`、`runtime/update*` | **壳** | A/I 只读自己的 `--version-dir` 与提交请求 |
| git 快照 `refs/openloop/<ts>` | 各自 | 引用只增不改，天然无冲突 |

读取激活集：A 每次运行前 `GET /api/loop/activation?workspace=` 拿当前 `AgentPolicy` 与规则文本；
拿不到（I 未起）按现有语义回退（全部关闭 + 提示），不阻塞 Worker。

---

## 6. Web 界面

**一套 `wwwroot`，两个宿主。** 界面构成基本相同，差异只在能力位，不做两份前端：

- `wwwroot/index.html` 单页，左栏会话列表 / 主区对话 / 右侧 loop 面板，与 WinForms 布局同构；
- `GET /api/capabilities` 决定显示哪些面板：A 返回 `{worker:true, loop:true}`，I 返回 `{worker:false, loop:true}`；
- 同一份 `app.js` 按能力位隐藏不可用面板与入口；**不按角色分叉资源**；
- A 的 `/api/loop/*` 反代给 I（30 行），浏览器只需认一个端口、一套鉴权；
- I 不实现 worker 路径（404，不是隐藏面板那么简单）；
- 原生 JavaScript，无打包器：`wwwroot/` 直接是发布产物（`PreserveNewest` 复制），改完刷新即生效。

---

## 7. 更新与互相重启

### 7.1 目录

```
%APPDATA%\OpenLoop\versions\
  a\<version+sha8>\        OpenLoop.A.exe + 依赖 + wwwroot/
  i\<version+sha8>\        OpenLoop.I.exe + 依赖 + wwwroot/
  shell\<version+sha8>\    OpenLoop.exe / OpenLoop（只手工更新）
  current.json             { a: {...}, i: {...}, shell: {...} } 原子写
runtime\update-log.jsonl   每次更新结果（append-only）
```

运行中的 exe 永远在自己的版本目录；新版本先解到**另一目录**，不碰被锁文件。

### 7.2 流程（壳是唯一 spawner）

1. 更新方（如 I，Loop 演进完 Worker）把新产物放进 `versions/a/<ver>/`，算 sha256；
2. `POST /bus/stage` 让 A 校验（协议号、清单、可执行）→ 只登记；
3. `POST /bus/restart`：A 若在跑任务返回 409，界面提示用户；`force` 才停；
4. A 写 `runtime/update-a.json`（版本、目录、请求方、时间）后退出；
5. 壳发现 A 退出，读该文件，以 `--version-dir <新目录> --parent <壳pid>` 拉起新 A，等 `hello`（10 秒）；
6. 成功 → `current.json` 落新版本、删请求文件、删旧目录（保留最近 2 个）；
   失败 → 拉回旧版本、记 `rollback`、两边界面显示原因。

对称：A 更新 I 走同一流程（`runtime/update-i.json`）。

三条防呆：

- 协议号不等 → 拒绝 stage，提示「两边一起更新」；
- 同一角色 10 分钟内重启超过 2 次 → 停止自动更新并记账（崩溃循环保护）；
- 同时只允许一个更新在飞：壳持有 `updating` 标记，第二个请求排队。

### 7.3 考核要考的是**被演进的那个二进制**

现在 `Gate` 在 I 内用 `AgentTaskRunner` 跑 Worker。一旦 A 与 I 版本分叉，这就考错了对象。
因此 A 加一个一次性入口：

```
OpenLoop.A.exe --eval-run <spec.json> --out <dir>    # 跑一题、出 final.md / run.json，退出码表结果
```

`AgentTaskRunner` 增加「进程内 / 子进程」两种执行器，默认进程内；`settings.EvalInWorkerProcess=false`
或检测到 A 版本 ≠ I 版本时走子进程。工作目录、种子、判据都不变。

### 7.4 壳自身

壳不做热更新（它是薄客户端 + 监督者，改动频率低）。需要换壳时先退出壳，A/I 随父进程退出，
手工替换后重开。这条写进文档，不假装支持。

---

## 8. 从现有代码剥离什么

| 现在 | 去处 | 规模 |
|---|---|---|
| `AppSettings`、`ModelCatalog`、`OpenCodeHub`、`OpenRouterCatalog`、`Provider*`、`Reasoners` | `Service/Config`、`Service/Models`（去 `AntdUI`/`WinForms` 依赖） | 中；DPAPI 加 Unix 回退 |
| `SessionView.SendTask`（约 961–1280 行）+ 命令/队列/流式回调 | `Service/Worker/WorkerSessionService` | **最大单块** |
| `SessionView` 的运行期状态（`ChatTurnBook`、状态栏、按钮使能） | 改由 A 的 API 提供；界面只做渲染与订阅 | 大：界面从直连改为客户端 |
| `SessionView.OnEvolve/OnRollback`（约 1548–1690） | `Service/Loop/LoopService`（在 I） | 中 |
| `LoopView` 的对话/流式/反馈队列 | `Service/Loop/LoopService` + 总线会话 | 中 |
| 审批 `ApprovalGate.Ask`（`SessionView:1987`、`LoopView:566`） | 运行中挂起为 `pendingApproval`，界面回传 `allow/deny`；无界面在 60s 后按拒绝处理（等同现有「无审批通道即失败」） | 中，跨进程语义新增 |
| 调查/问答（`SurveyStore`） | 保持文件态（`.openloop`），API 附带查询接口 | 小 |
| `PuppetHost` | 壳保留（`MainForm`）；A/I 改为 `--puppet` 可选，实例名 `A` / `I` | 小 |
| `ChatStore` | 不动，两个进程各读各的 kind | 小 |
| `Program.cs` | 拆成四个入口（A/I/Shell/Win） | 小 |

`ChatFlowControl` 的渲染与样式保持不变：A 的会话事件（delta / tool / status / final）映射回
`ChatTurnBook`，不改控件。验收时以「界面像素与今天一致」为准（Puppet 截图对照）。

---

## 9. 插件模型（一切皆插件）

**不移植 Cordis。** 目标是让「加能力」不用改宿主，而不是让循环本身可替换。

- 插件形态：目录 + `plugin.json`（id、version、`entry {command,args}`、
  `contributions {tools[], providers[], commands[]}`、`permissions {network,shell,workspace}`）；
- 宿主：stdio JSON-RPC 子进程（复用 `ProcessReasoner` 的约定：stdin 收请求、stdout 出结果）；
- 隔离：插件崩溃只摘掉它的贡献，最多自动重启一次；无插件时全部内置能力照常；
- 内置能力仍编译在 Core 里，只把**注册表**改成贡献式——不把现有工具重写成插件（纯搬运，无收益）。

**与 dsh 的兼容，分三层说清楚**：

1. **可直接复用**：dsh 插件若提供 OpenAI 兼容端点（如本机 `dsh-our-free-model` 的独立服务），
   OpenLoop 按「provider 插件」接入，零代码；
2. **可桥接**：`openloop-dsh-bridge`（可选、需 Node ≥22）用 `@deepseek-ai/cordis` 加载插件，
   把它注册的 `ctx.llm` / `ctx.tools` / `ctx.commands` 通过同一 stdio 协议转给 OpenLoop；
   只桥这几类，先用一个真实插件验证再决定是否扩大；
3. **不支持**：session 事件表、agent loop 拦截、浏览器客户端插件（React）。这些要求实现
   Cordis 的时空组合语义，成本无限；写进文档，不假装支持。

---

## 10. 里程碑与验收

| # | 内容 | 验收 |
|---|---|---|
| **M0** | 骨架：`Service`（bus、发现、密钥、监督）；A/I/Shell 三个入口；握手、父进程守护。**配置/模型抽取移到 M1** | 壳拉起 A+I；杀壳后 A/I 自退；A/I 互认；现有构建与测试全绿 |
| **M1** | 状态通道：`WorkerSessionService`、`LoopService`；界面改为总线客户端（含审批回传）；账本单写者 + spool | Puppet 回归：WinForms 全流程行为与今天一致；`.openloop` 产物逐字段一致；A 重启后界面可重连 |
| **M2** | Web：静态 SPA、A 全量 + 反代、I 仅 loop、口令文件 | 浏览器在 A 端口跑完一次 worker 任务并看到 loop；在 I 端口只能 loop；进程重启后页面自动恢复 |
| **M3** | 更新：版本目录、stage/restart、壳回滚、防抖、忙时拒绝、`--eval-run` | 四个脚本：换 A 成功 / 换 A 失败自动回滚 / 换 I 成功 / 更新中账本与会话不丢 |
| **M4** | 跨平台：`linux-x64` 发布、XDG 路径、密钥回退、无界面壳 | Linux 上 `OpenLoop` 拉起 A+I，浏览器完成一次任务与一轮 loop（模型调用前先征得用户同意） |
| **M5** | 插件：清单 + stdio 宿主 + 注册表贡献化；dsh 桥 spike | 示例插件提供 1 个 tool 与 1 个 provider；插件崩溃宿主不倒；spike 结论写进文档 |

顺序不可换：M0 之前不改任何行为，M1 之后才有资格谈「两个进程」。

---

## 11. 明确不做

- 不实现 Cordis、不追求 dsh 插件 100% 兼容；
- 不引入 SignalR（先量再决定；要升级先走 SSE）；
- 不做 WebSocket/SSE 实时流（轮询够了）；
- 不做跨机器部署/多用户（只保留 loopback + 口令文件的单机远程访问）；
- 不在本轮做 Loop 的「取源码 → 构建 → 发布」（只留 stage/restart）；
- 不做壳的热更新；
- 不新增 NuGet 依赖（HTTP 用现有 `Puppet.Core.Web`）。

---

## 12. 风险

| 风险 | 处理 |
|---|---|
| `SessionView` 从直连改为客户端，行为回归面大 | 先做 M1 的接口与事件，再逐按钮切换；每步用 Puppet 走真实路径回归，不写测试专用挂钩；渲染不动 |
| 轮询导致流式观感变差 | 500ms 起步；先量再决定是否给会话加长轮询，不预先上 SSE |
| 审批跨进程后语义变化（超时/失联） | 60s 无回传按拒绝处理，与现在「无审批通道即失败」一致；`pendingApproval` 留在会话状态里可重放 |
| 换 A 时有任务在跑 | `409 busy` + 界面确认；`force` 终止任务并记账 |
| 壳崩溃带走 A/I | 这是设计：孤儿进程比丢任务更难排查；`--standalone` 供排障 |
| 更新失败后版本目录残留 | 只保留最近 2 个；占用中的目录下轮再删 |
| 双通道同时操作同一会话 | 会话级串行：同一 session 同时只允许一个运行，第二个请求排队 |
| 密钥跨平台 | DPAPI 仅 Windows；Unix 落 0600 文件并提示 |
| 账本丢失 | A 只投 spool，I 幂等 drain；I 被换前先 drain 一次 |
| Linux 上 `Puppet.Core.Web` 未实测 | M4 前先 `dotnet publish -r linux-x64` 冒烟；不行就换 `HttpListener`（同进程内的薄封装，接口不变） |

---

## 13. 已拍板（2026-11-01）

1. **名称**：`OpenLoop.A.exe` / `OpenLoop.I.exe` / `OpenLoop.exe`（Windows）/ `OpenLoop`（Linux 壳）。
2. **壳是界面客户端 + 监督者**，不跑 agent；WinForms 从 A 进程移出，A/I 变成纯无头、跨平台。
3. **dsh 兼容只做到「provider/tool 插件 + 一次桥接 spike」**；不实现 Cordis。
4. **Web 用原生 JS、无构建**，A 与 I 共用 `src/OpenLoop.Service/wwwroot/` 这一套静态界面。
5. **批准改写 `CHARTER.md` §12**：把「Worker 与 Loop 同进程时，二进制只能整体替换」改为
   「双进程各自可替换、协议号对齐」；charter 版本 +1，四条不变量与原 §12 的其余规则不动。

实施从 M0 开始；M0 不改任何现有行为。

---

## 14. 进度（已验证）

**2026-11-01 · M0 骨架（Windows / Debug）**

已落地：

- `src/OpenLoop.Service`：`BusHost` / `BusClient` / `BusHandler`（health、status、hello、shutdown）、
  发现文件 `runtime/{a,i}.json`、`bus.key` 原子创建、`ParentWatch`、`RestartGuard`、`Supervisor`、`HeadlessHost`；
- `src/OpenLoop.A`（19180）、`src/OpenLoop.I`（19181）、`src/OpenLoop.Shell`（`OpenLoop.exe`）；
- `tests/OpenLoop.Service.Tests`；`OpenLoop.slnx` 已收录新项目。

验证结果：

- `dotnet build OpenLoop.slnx`：0 警告 0 错误；
- `dotnet test tests\OpenLoop.Service.Tests`：10/10 通过；
- 壳拉起 A+I，`/bus/health` 分别返回 `a` / `i`，A 的 `/bus/status` 看到 `peer=i`；
- 错误 key 访问 `/bus/health` 返回 404；
- `Stop-Process -Force` 杀壳后 3 秒内 A/I 全部退出，`runtime/a.json`、`runtime/i.json` 被清理。

未做（按计划）：

- `OpenLoop.Win`（WinForms 壳）与 `OpenLoop.App` 的迁移 → M1；
- `AppSettings` / 模型 / `Reasoners` 抽取 → M1；
- `wwwroot` 与 `/api/*` → M2；
- `stage` / `restart`、版本目录、回滚 → M3；
- Job Object（当前只有 1s 轮询守护）；
- A/I 的 Puppet 接入（`--puppet`）；
- ~~`CHARTER.md` §12 改写尚未落笔~~ → 2026-11-03 已落笔：charter 4，§12「成对更替」改为双进程各自可替换、协议号对齐。

现有 `OpenLoop.App` 未改动，仍是今天的行为；M0 只是把两个后台进程与壳立起来。

**2026-11-01 · M1 第一步（共享层抽取，Windows / Debug）**

已落地：

- `AppSettings` / `ProviderConfig` / `ProviderPresets` → `OpenLoop.Service.Config`；
- `ModelInfo` / `ModelCatalog` / `ProviderCatalog` / `OpenRouterCatalog` / `OpenCodeHub` / `Reasoners`
  / `OpenCodeTools` → `OpenLoop.Service.Models`；
- `AppLog` → `OpenLoop.Service.Logging`；`OpenLoop.App` 通过全局 using 继续用原名引用；
- Unix 上 DPAPI 不可用时改存 `plain:` 前缀并按 0600 收紧设置文件
  （`shortcut: 等接入系统 keyring 再换`）。

验证：`dotnet build OpenLoop.slnx` 0 错误；`OpenLoop.Core.Tests` 181 通过 / 1 跳过；
`OpenLoop.Service.Tests` 10 通过；启动 `OpenLoop.exe` 后 Puppet `registry` 在 9090 返回 200（界面可启动）。

真实任务回归（`openrouter/free`，Puppet 驱动）：会话 `b47a671a` 从 `Running` 到 `Done`，
工作区 `%TEMP%\opencode\m1-smoke` 生成 `hello.txt` 内容 `ok`；trace
`T-20261101-095847-7c1472` 四件齐全（`outcome=ok`、`steps=3`、`cost=0`、`malformedRetries=2` 已由护栏恢复），
账本追加 `R-4338106d…` 的 run 证据。

下一步：`WorkerSessionService`（把 `SessionView.SendTask` 的运行管线抽到 Service，界面改为订阅事件），
之后才是 A 的 `/api/sessions` 与 WinForms 客户端化。

**2026-11-01 · M1 第二步（运行管线 + 会话宿主 + A 的 API，Windows / Debug）**

已落地：

- `WorkerSessionService`：账本/策略 → 工具与审批 → trace → `AgentLoop` → 账本证据；
  界面相关的格式化、流式显示、通知仍留在调用方（通过 `WorkerRunRequest` 的回调）。
  `SessionView.SendTask` 改为调用它，成功后由 `Started` 回调建立 turn，行为与之前一致。
- `WorkerSessionHost`：会话、队列、运行状态、`Paused/Resume`、历史拼接；
  可注入 runner 以便测试（4 个用例：完成、排队、停止/恢复、历史）。
- `WorkerApiHandler`（A）：`/api/capabilities`、`/api/sessions`（增/查/发/停/恢复/改模型），
  与 `/bus/*` 共用 `bus.key`。
- `BusHost.Use(...)` 支持挂接业务端点。

验证：

- `dotnet build OpenLoop.slnx` 0 错误；
- `OpenLoop.Service.Tests` 14 通过；
- WinForms 真实任务（`openrouter/free`）：`e6f1210f` 从 `Running` 到 `Done`，`hello.txt=ok`，
  trace `T-20261101-110313-0fcda3` 四件齐全；
- **A 进程单独**（无界面）用 zcurl 走 HTTP：`e05ee761` `running → done`，`hello.txt=ok`，
  trace `T-20261101-110618-e6a1fd` 四件齐全，`/bus/shutdown` 正常退出。

未做：WinForms 改为通过 HTTP 访问 A（仍在进程内直连）；Loop 服务与 I 的 API；账本单写者 + spool。

**2026-11-01 · M1 第三步（WinForms 变成 A 的客户端，Windows / Debug）**

已落地：

- `WorkerApiClient`：`/api/sessions` 的 HTTP 客户端（共用 `bus.key`，地址优先取 `runtime/a.json`，其次 19180）；
  `POST /api/sessions` 接受界面给的会话 id，A 端会话与 `chats/` 文件名保持一致；
- `SessionView.SendTask` 改为：确保 A 上有会话（没有就带 id 建，A 从 `chats/` 读回历史）→ 发消息 → 每 250ms
  拉一次快照（正文/思考/工具行/步数/trace/def）并按轮次映射到本地对话；停止按钮改成 `POST .../stop`，
  轮询上限由 `_cts` 控制；
- 审批跨进程：快照里带 `prompts`（`kind` + `category`），界面弹原有 `ApprovalGate`，答案回 `POST .../approval`
  （0 拒绝 / 1 一次 / 2 同类后续都允许，选 2 时界面把 `AllowOutsideWorkspace` / `AllowSensitiveActions` 写回设置）；
- 每轮把 `Checkpoint`（git 快照 id）随快照带回，界面「撤回对话」仍能恢复文件（`FileUndoLog` 在 A 进程内存里，
  跨进程后只剩快照恢复）；
- `OpenLoop.App` 的入口改用 `Supervisor` 拉起 A（`bin/worker/OpenLoop.A.exe`，A 带自己那份依赖，
  不与界面程序集互相覆盖），退出时 `StopAll`；`--parent` 守护仍生效。

验证：

- `dotnet build OpenLoop.slnx` 0 错误；
- `OpenLoop.Service.Tests` 20 通过（新增 API 形状/审批回传用例）；`OpenLoop.Core.Tests` 181 通过 / 1 跳过；
  `ChatFlow.Tests` 65 通过；`FastColoredTextBox.Tests` 87 通过；
- 真实任务回归（`openrouter/free`，Puppet 驱动界面）：`a690e20c` → `Done`，`hello.txt=ok`，
  trace `T-20261101-122324-f4fc99` 四件齐全；同时用 `GET /api/sessions/{id}` 直连 A 确认
  `state=done turns=1 trace=…`（`2d994e4d` / `T-20261101-122612-97ad06`），即状态确实在 A；
- 停止路径：长任务跑到 4KB 正文时点停止，界面 `idle`、会话 `Interrupted`，A 侧
  `state=interrupted outcome=stopped`（会话 `6ee51cbd`）；
- 多轮上下文：同一会话连发两条，A 侧 `state=done turns=2`，第二条直接答 `ok`
  （读过第一轮写的 `hello.txt`），会话 `555e67b7`、标题自动生成；
- 重负载：`openrouter/free` 流式到 6.8KB 正文期间，Puppet 每次 `get` 44–66ms、进程内存稳定 206MB、
  `Responding=True`，停止后回到 `idle`（会话 `6ee51cbd` 之后的 `m1-load` 轮）。

未做 / 已知：

- 审批弹框的端到端点击未自动化（要真人点；Puppet 不点模态框），只有宿主层与 API 层用例；
- `WorkerApiClient` 在构造时解析一次地址，A 若换端口需重建客户端；
- 界面与 A 都会写同一份 `chats/<hash>.json`（内容一致，最后写入者生效），等账本单写者落地后一并收口；
- `SessionView` 的 `/btw` 侧任务仍走进程内服务；
- `MainForm` 的会话列表/新建仍只用本地 `chats/`，A 端会话在首次发送时按 id 懒创建。

**2026-11-01 · M1 第四步（Loop 的写操作搬到 I，Windows / Debug）**

已落地：

- `LoopService`（I）：演进（账本 → `LoopAgent` 提案 → 三层 `Gate` → 采纳/保留）、回滚、登记规则；
  演进按工作区单实例，后台跑、状态可查、可停；
- `LoopApiHandler`（I）：`POST /api/loop/evolve`（202 + 状态）、`GET /api/loop/evolve?workspace=…`、
  `POST /api/loop/evolve/stop`、`POST /api/loop/rollback`、`POST /api/loop/rule`、`GET /api/capabilities`
  （`{worker:false, loop:true}`）；
- `LoopApiClient`（界面）：地址优先取 `runtime/i.json`，其次 19181；
- 界面 `OnEvolve` / `OnRollback` / `OnAddRule` 改为调 I，进度按 `phase`（准备/构思/评审）本地化后显示；
  按钮逻辑不再自己碰账本；
- 界面入口用 `Supervisor` 同时拉起 A 与 I（`bin/worker/` 下各自带依赖），退出时一起收摊；
  `MainForm.StartEvolve()` 作为 A 面驱动入口（与既有 `Send`/`SetModel` 同一套约定）。

验证：

- `dotnet build OpenLoop.slnx` 0 错误；`OpenLoop.Service.Tests` 26 通过（新增 LoopService/LoopApi 用例）；
- 启动界面后 `runtime/{a,i}.json` 都在，子进程为 `OpenLoop.A` + `OpenLoop.I`；杀界面后 3 秒内全部退出（0 残留）；
- I 直连：`/api/capabilities` → `{"worker":false,"loop":true}`；`POST /api/loop/evolve`（空工作区）→
  `running/preparing` → `error`，错误为「没有考核题：先放进 …/eval/tasks」（未调用模型）；
  `POST /api/loop/rollback`（只有 v1）→ 400「没有更早的版本」；
- 界面路径：`MainForm.StartEvolve()` → `LoopApiClient` → I，状态栏走完「准备中 → 演进失败」并弹提示，
  即客户端 + 轮询 + 相位映射都通；
- 演进成功路径（免费模型 `openrouter/free`，工作区 `%TEMP%\opencode\m1-evolve` 预置 1 道考核题）：
  I → `LoopAgent` 提案 → 三层 `Gate` → `state=done adopted=false`，报告
  `.openloop/eval/reports/r-20261101-124522-d635/report.md`：结论「保留 v1」、
  理由「符合性未通过：可回指（还没有任何运行证据）」，即提案与门禁在 I 里跑通；
- 回归：真实任务（`openrouter/free`）`7e124b1d` → `Done`、`hello.txt=ok`，
  trace `T-20261101-124325-8b1f02` 四件齐全。

未做 / 已知：

- A/B 逐题评估（`AgentTaskRunner` 真跑题）没跑到：现场账本没有运行证据，门禁在「符合性」就保留 v1；
  补一条证据后重试时 OpenRouter 免费额度当日用尽（429 `free-models-per-day`），留待额度恢复后补跑；
- `LoopView`、`SettingsForm`、`SideWorkView` 仍在自己进程里 `Ledger.Open(...).EnsureInitialized()`
  （幂等初始化 + 只读查询），尚未全部走 I；`/btw` 侧任务也会写 `AppendRun`，单写者还没收口；
- 界面回滚按钮的确认框是模态，未自动化点击（I 的接口已用 zcurl 验证）。

**2026-11-01 · M1 第五步（账本单写者）**

已落地：

- 账本只有 I 写：A 每轮运行前 `GET /api/loop/activation?workspace=` 拿激活集 + 特征表 + 启用技能
  （`LoopService.LoadActivation`，内部做 `EnsureInitialized` 与技能发现即启用），拿不到就按「全部关闭」跑，
  不再 `Ledger.Open(...).AppendRun` / `SkillCatalog.Sync`；
- 运行证据走投递箱：A 把 `RunRecord` 原子写到 `.openloop/spool/<run id>.json`（`RunSpool`），
  跑完 `POST /api/loop/spool/drain` 让 I 入账；I 侧按 run id 幂等，并在每次演进开始前再 drain 一次
  （补上 I 停机期间积压的）；
- 技能启用/停用、技能激活集读取改走 I：`POST /api/loop/skills`、`GET /api/loop/activation`；
  界面侧 `SessionView` / `LoopView` / `SettingsForm` 不再写账本（只读查询保留在本地）；
- `LoopApiClient` 失败时按 `runtime/i.json` 重新发现一次地址（I 重启换端口不用重建客户端）。

验证：

- `dotnet build OpenLoop.slnx` 0 错误；`OpenLoop.Service.Tests` 35 通过
  （新增 activation / spool 幂等 / Web UI 用例）；
- A + I 独立进程（`bin/worker/`）：发一条消息（模型 429 失败）后，A 侧 `activationVersion=1 / featureCount=12`，
  spool 文件被 I 抽走，账本多出一条 `kind:"run"`（`R-f8289185…`，`activationVersion=1`）；
  再投一次同 id 不重复记账；
- 上一轮中断遗留的 `activationVersion=0` 记录（I 未就绪时写的）也在下一次运行后自动补进账本。

未做 / 已知：

- `/btw` 侧任务仍在壳进程内跑 agent，且尚未改成走 spool（当前它不写 `AppendRun`，所以没有冲突）；
- 审批弹框、回滚确认框仍是模态，未自动化点击。

**2026-11-01 · M2（一套 wwwroot + 浏览器界面 + A 反代 I）**

已落地：

- `src/OpenLoop.Service/wwwroot/`：`index.html` + `app.js` + `style.css`，原生 JS 无构建；
  左会话列表 / 中对话 / 右 loop 面板，与 WinForms 同构；
- `WebUiHandler`：静态文件 + `?key=` 换 HttpOnly Cookie（`SameSite=Strict`），
  路径逃逸与缺失文件 404；`/api/*`、`/bus/*` 不归它管；
- 鉴权：`BusAuth.IsAuthorized(..., allowCookie)`，`/api/*` 认 Cookie（浏览器没法加请求头），
  `/bus/*` 只认 `X-OpenLoop-Key`；
- `LoopProxyHandler`（只在 A）：`/api/loop/*` 原样转给 I（方法、query、body、状态码、Content-Type），
  I 没起回 503「Loop 未就绪」；浏览器只认一个端口、一套鉴权；
- 能力位：A `{worker:true, loop:true}`（A 反代 loop），I `{worker:false, loop:true}`；
  I 不实现 `/api/sessions`（404，不是藏面板）；前端按能力位隐藏会话/对话面板，I 上是单列 loop 面板；
- `wwwroot` 挂在 `Service` 上（`PreserveNewest`），随 A/I 复制到各自输出目录（`bin/worker/wwwroot/`），
  改界面只改一处。

验证：

- `dotnet build OpenLoop.slnx` 0 错误；`OpenLoop.Service.Tests` 35 通过；
- zcurl：`GET /?key=…` → index.html；无 key → 401 文案；`GET /app.js`（仅 Cookie）→ JS；
  A `/api/capabilities` → `{"worker":true,"loop":true}`；A `/api/loop/activation`（反代）→ I 的账本投影；
  无 key 访问反代 → 404；I `/api/sessions` → 404；
- 浏览器（应用内 Chromium，`http://127.0.0.1:19180/?key=…`）：无 console 错误，
  新建会话 → 发消息 → 轮次渲染（`say hi` 收到模型回复，`run=done · ok · 0 步 · v1`），
  会话列表状态随快照更新；填工作目录后账本行显示 `v1 · 12 特征 · 3 规则`；
- 浏览器打开 I（`http://127.0.0.1:19181/?key=…`）：角色位 `I · 阴（Loop）`，会话/对话面板隐藏，
  单列 loop 面板，无 console 错误；
- 进程重启后页面恢复：杀掉 A 再起新的 A，页面下一次 404 轮询按同一个 id 重建会话
  （A 从 `chats/` 读回历史），状态栏显示「已重连 c83ef3ab」、历史 1 轮完整回来。

未做 / 已知：

- 本机自动化窗口不可见，`browser.click` / `screenshot` 报 `UnknownVizError`，
  点击与截图没走到（改用 DOM 级驱动同一批事件处理器；元素 `elementFromPoint` 命中正常）；
- 对外绑定（`--web 0.0.0.0`）与 `web-password.txt` + Basic 口令未实现：现在只绑 `127.0.0.1`，
  浏览器用 `?key=` 换 Cookie；
- 浏览器界面还没有模型下拉（手填模型名）、没有设置页、没有 trace/report 入口，属后续工作；
- 审批弹窗在浏览器里用页面内提示条（不是模态框），与 WinForms 的 `ApprovalGate` 视觉不同。

**2026-11-01 · M3（版本目录 / stage-restart / 壳回滚 / `--eval-run`）**

已落地：

- 版本目录（`VersionStore`）：`versions/<role>/<version>-<sha8>/` 各带一份完整产物，
  `current.json` 记每个角色当前跑哪份（只有壳写），剪枝保留最近 2 份，
  `runtime/update-log.jsonl` 一行一次结果（ok / rollback / skipped）；
- 被更新方（`BusHandler`）：`POST /bus/stage` 只校验并登记（协议号、目录、可执行文件、sha256），
  `POST /bus/restart` 忙回 409（`force` 才停），不忙就写 `runtime/update-<role>.json` 交接单再退出；
  忙闲来源：A = 有会话在跑，I = 有演进在跑；
- 壳（`Supervisor`）：子进程退出时先看有没有交接单——有就拉起新目录、10 秒内报到才算成功
  （记 `current.json`、清交接单、剪旧目录），起不来就退回原来的可执行文件并记 rollback；
  同一角色 10 分钟内更新超过 2 次直接跳过（记账 `skipped`）；更新期间屏蔽该角色的 Exited 重入；
- A/I 启动参数加 `--version-dir`，写进 `runtime/<role>.json` 的 `dir`，对端据此定位可执行文件；
- 子进程 stdout/stderr 落 `logs/<role>.log`（只收 Wima 未落盘的裸行），壳自己的监督日志走 `logs\shell\OpenLoop_*.log`（GUI 壳没有控制台）；
- 坏包不交给操作系统执行：`Spawn` 先验 PE/ELF/shebang 头，不是可执行文件直接判失败走回滚
  （踩过：`Process.Start` 打开非 PE 文件在本机会卡住不返回）；
- `OpenLoop.A.exe --eval-run <spec.json> --out <dir>`：spec 带 workspace/model/激活集/题目，
  A 自己跑题、写 `final.md` + `run.json`，退出码 0=通过 / 1=没通过 / 2=出错；
  `LoopService` 在 A 与 I 版本不一致时改走 `ProcessTaskRunner`（子进程跑），一致时仍在进程内。

验证（四个脚本在 `%TEMP%\opencode\m3-*.ps1`，逐条 PASS）：

- 换 A 成功：stage 202 → restart 202 → A 换到 `versions/a/9.9.1-…`（pid 变、`dir` 变）、交接单清掉、
  `current.json.a` 指向新目录、`/bus/health` 正常、日志 `result":"ok"`；
- 换 A 失败自动回滚：把包里的 `OpenLoop.A.exe` 换成非可执行内容 → 壳 1 秒内判死、退回原目录、
  记 `result":"rollback"`、`current.json` 不指向坏包、A 恢复健康；
- 换 I 成功：同 A，`current.json.i` 指向 `versions/i/9.9.3-…`，`/api/capabilities` 仍 `{worker:false,loop:true}`；
- 更新不丢状态：先造一条会话（`keep0001`，1 轮，模型 429 但已落 `chats/`），换 A 后
  新 A 的 `/api/sessions` 是空的、带同一 id 重建后 `turns=1`，`ledger.jsonl` 与 `chats/*.json` 的 sha256 分毫未变；
- 构建 0 错误；`OpenLoop.Service.Tests` 45 通过（新增 `BusUpdateTests`、`VersionStoreTests`）；
  `OpenLoop.Core.Tests` 181 通过 / 1 跳过。

未做 / 已知：

- `--eval-run` 只验证到「解析 spec → 起 agent → 模型失败退出码 2」，通过路径（0/1）要等免费额度恢复；
- A/I 版本相等时 Gate 仍走进程内 `AgentTaskRunner`，`ProcessTaskRunner` 只在版本分叉时启用，
  这条分支没有免费模型可完整跑一轮；
- 更新只做了「手工 stage + restart」，Loop 演进完自动把新产物 stage 给对方的闭环还没接；
- 崩溃循环保护（重启防抖）沿用 M0 的 `RestartGuard`（3 次/1 分钟），没在这次脚本里打出来。

**2026-11-01 · M4（linux-x64 产物 / XDG / 密钥回退 / 无界面壳）**

已落地：

- `scripts/publish-linux.ps1`（**已删除**，见 `docs/PLAN-VERSION-MANAGEMENT.md` §11.1）：一条命令产出 `artifacts/linux-x64/`，布局与 Windows 一致——
  `OpenLoop`（壳）+ `worker/OpenLoop.A` + `worker/OpenLoop.I` + 各自 `wwwroot/`，全部 self-contained；
- 无界面壳（`OpenLoop.Shell`）：默认先找 `<壳目录>/worker/OpenLoop.A`、`worker/OpenLoop.I`，再找同目录；
  启动后打印浏览器入口 `http://127.0.0.1:19180/?key=<bus.key>`（`?key=` 换 HttpOnly Cookie）；
  Ctrl+C 之外再注册 `SIGTERM`（systemd / 容器里能正常收摊）；
- 密钥回退（Unix 无 DPAPI）：`AppSettings.Protect/Unprotect` 先判平台，非 Windows 直接落 `plain:` 前缀，
  `Save` 时把 `settings.json` 收成 0600；`bus.key` 也以 0600 创建；
- XDG：`AppPaths` / `AppSettings` / `ChatHistory` 统一用 `SpecialFolder.ApplicationData`，
  Linux 上即 `$XDG_CONFIG_HOME/OpenLoop`（缺省 `~/.config/OpenLoop`），与 Windows 的 `%APPDATA%\OpenLoop` 同构。

验证：

- `dotnet publish ... -r linux-x64 --self-contained true` 对 A / I / 壳三者都成功，产物是 ELF（`7F 45 4C 46`），
  `worker/wwwroot/index.html` 存在；修掉平台判空后发布不再报 `CA1416`；
- 用 Windows 版壳做同布局回归（`%TEMP%\opencode\m4-shell-test.ps1`）：默认 `worker/` 命中、
  A+I 各就绪、打印带 key 的 URL、`/api/capabilities` = `{"worker":true,"loop":true}`、页面含 `<title>`、
  杀壳后 4 秒内 A/I 与壳全部退出（残留 0）；
- `OpenLoop.Service.Tests` 47 通过（新增 `SettingsKeyTests`：`plain:` 前缀在任意平台都能解、垃圾值解成空）；
  `OpenLoop.Core.Tests` 181 通过 / 1 跳过；`dotnet build OpenLoop.slnx` 0 错误、无 `CA1416`。

未做 / 已知：

- **Linux 实机没跑起来**：本机 WSL2 Ubuntu-22.04 无法启动（`HCS_E_HYPERV_NOT_INSTALLED`，虚拟化未启用），
  也没有 Docker，所以验收里的「Linux 上完成一次任务与一轮 loop」尚未执行；产物与壳路径只做了 Windows 等价回归；
  （2026-11-03 已补跑，见下面「M4 实机验收」）
- 从 Windows 拷到 Linux 后要给三个 apphost 补执行位：`chmod +x OpenLoop worker/OpenLoop.A worker/OpenLoop.I`；
- 设置文件不能跨平台直接搬：Windows 写的 `KeyProtected` 是 DPAPI 密文，Linux 解不开（解成空），
  要在 Linux 上重填密钥，或改用 `OPENROUTER_API_KEY` 等环境变量；反向（Linux `plain:` → Windows）可以读；
- 只出 `linux-x64`，没有 arm64；A/I 目前依赖集相同，所以共用一个 `worker/`；
  将来若分叉，应改成 `worker/a/` 与 `worker/i/` 两套目录；
- `Puppet.Core.Web` 在 Linux 上只用 Kestrel 的托管实现，运行期尚未实测（发布阶段已带全 Kestrel 依赖）。

**2026-11-03 · M4 实机验收（WSL2 Ubuntu-22.04）**

环境：WSL2 Ubuntu-22.04（Linux 6.18 x64），把 `artifacts/linux-x64/` 整个拷到 `/root/openloop-test`，
对三个 apphost `chmod +x`，密钥经 `OPENROUTER_API_KEY` 环境变量注入。

实测：

- `./OpenLoop` 起壳，`~/.config/OpenLoop/runtime/{a,i}.json` 数秒内就绪（a=19180、i=19181），`bus.key` 为 0600；
- `/api/capabilities`：A = `{"worker":true,"loop":true}`，I = `{"worker":false,"loop":true}`；两边共用一份 `wwwroot`，页面 `<title>OpenLoop</title>`；
- Windows 浏览器经 WSL localhost 转发打开 `http://127.0.0.1:19180/?key=…`：新建会话（`/root/uiwork`）→ 发「创建 ui-note.txt」
  → `done · ok · 1 步 · v1`，`WriteFile` 工具行正常渲染，文件内容 `hello-from-linux-ui`（19 字节）；
- Loop 面板选 `/root/olwork`（含 `calc-file` 考核题）→ 演进：`proposing → evaluating → done`，基线 1/1、候选 1/1、平局保留旧版；
  `.openloop/eval/runs/` 两轮都落 `calc.txt=42`，报告 `binary = 1.0.0+0a9fb14…`，即 Gate 起的是 `worker/OpenLoop.A --eval-run`，不是同进程；
- SIGTERM 杀壳后 A/I 都正常退出（残留 0）。

顺带修：`LoopAgent.BuildPacket` 的输出样例只给了 `{"enabled":true}`，免费模型于是给 `limit.steps`/`limit.tool_result`/`compress.at`
也塞 `enabled`，被 `CandidateValidator` 判非法、整轮作废；样例后补一句参数表（guard 用 `enabled`/`max`，limit 只用 `value`，规则不带 params）。

本次未做：只验证 NAT + localhost 转发，未测 mirrored 网络模式。

**2026-11-03 · 采纳分支验收（同一 WSL2 环境）**

目的：`proposing → evaluating → done` 只证明「拒绝」这条；「候选优于基线 → 采纳 v2 → Worker 下一轮用 v2」这一半没跑过。

搭法：新工作区 `/root/adoptwork`，`defs/v1.json` 用完整默认集但把 `limit.steps` 压到 1；
考核题 `token-copy` 要求「先 ReadFile 读 `secret.txt` 的随机令牌，再 WriteFile 写到 `token.txt`」——
1 步跑不完，8 步可以。

实测（两轮演进，第二轮采纳）：

- 第一轮：基线 0/1、候选 0/1（免费模型那一跑没落笔）→ 平局保留 v1；
- 第二轮：基线 0/1、候选 1/1 → `adopted=true`，`.openloop/defs/v2.json` 出现（`version=2, by=loop`），
  账本落 `verdict: adopted, base=v1, result=v2`；
- 采纳当次证据 `run.json`：`version=2, passed=true, steps=2, outcome=ok, binary=1.0.0+5ee2d49…`；
- 同工作区再开一个 Worker 会话：`activationVersion=v2`，两笔工具调用 `ReadFile → WriteFile`，
  `token.txt` 与 `secret.txt` 逐字节相同——说明采纳后的激活集真的被 A 读到了。

说明：免费模型自己不会把 `limit.steps` 抬上去（多轮都提「加规则/加护栏」），所以这一轮用
`settings.json → loopCommand`（本项目既有的「构思端换外部进程」开关）指向一个固定输出候选的脚本，
让 Gate 的采纳逻辑能在真实模型、真实二进制下被验证；验证完已删掉该设置与脚本。
不这么做就得等一个会自己调阈值的模型，属于模型运气，不是代码路径。

同轮修掉两个真实缺陷：

- `LoopAgent.Normalize`：模型给 `limit.*` 塞 `enabled` 时，`true` 视为冗余去掉、`false` 当停用，
  不再让整轮候选被校验打回（三次实测里每次都栽在这个字段上）；
- `AgentTaskRunner`：单题模型调用抛异常（空 body / 429 / 截断 JSON）不再带走整轮演进，
  记成「调用失败」的未通过题目，原因写进该题 `run.json`；取消仍然照常向上抛。

**2026-11-03 · 更新通道验收（同上环境）**

`/bus/stage` + `/bus/restart` + 壳的换版/回滚/防抖此前只有代码，没走过一次。用现有产物复制成
`/root/upd/a-v2`（同版本、不同目录）当「新版本」，坏包用 `#!/bin/sh exit 1` 冒充。

实测：

- 正常换版：`stage {dir:/root/upd/a-v2,version:v2}` → `restart` 返回 202 → A 退出、壳拉起新目录，
  `runtime/a.json` 的 pid 从 367 变 405、`dir=/root/upd/a-v2`，`versions/current.json` 记 v2，
  `runtime/update-log.jsonl` 落 `result: "ok"`，`/api/capabilities` 照常；
- 回滚：stage 坏包 → restart → 壳 10 秒内等不到报到，`update-log.jsonl` 落 `result: "rollback"`,
  退回 v2（新 pid 130、目录仍是 `/root/upd/a-v2`），`current.json` 不动；
- 防抖：10 分钟内第三次更新被拦，`result: "skipped"`、detail `too many updates`，并照旧重启上一版；
- 参数校验：没 stage 就 restart → 409 `nothing staged`；sha256 不匹配 / 目录里没有 `OpenLoop.A` /
  协议号不一致 → 409；错 key 打 `/bus/stage` → 404。

顺带修：**Linux 壳启动时不认 `versions/current.json`**（Windows 壳先查 `store.Exe(role)`，Linux 壳只找
`worker/`），所以更新过一次、壳重启就退回随包版本。现在两条壳都按「命令行/环境变量 → current.json → worker/」
的顺序取 exe；实测换到 `a-v2` 后整壳重启仍从 `a-v2` 起来，删掉 `current.json` 又回到 `worker/`。

本次未做：「新版本」是同版本复制体，没有真正不同版本的构建产物；Windows 侧同链路未复测；
`VersionStore.Prune`（每个角色只留两份）没在真实目录结构下验证过。

**2026-11-03 · 事件驱动自动演进（同上环境）**

此前 Loop 只有点「演进」或 `POST /api/loop/evolve` 才会跑，「事件驱动、可自主启动」一直没落地。

已落地：

- `AppSettings`：`autoEvolve`（默认**关**）、`autoEvolveRuns`（新证据条数，默认 5）、
  `autoEvolveCooldownMinutes`（默认 60）、`autoEvolvePerDay`（每工作区每天上限，默认 3）；
- 触发点：A 每轮跑完把记录投进 `.openloop/spool/`，I 的 `/api/loop/spool/drain` 收到新记录后调
  `LoopService.TryAutoEvolve`（不是定时器，靠真实证据触发）；
- 判据是纯函数 `AutoEvolve.ShouldStart`（开关 / 新证据 / 冷却 / 每日上限），冷却与配额记在
  `<工作区>/.openloop/loop/auto.json`（`day`、`count`、`at`、`runs`）；
- 护栏：同一工作区演进在跑就不启动、没有默认模型不启动、没有考核题不启动、并发 drain 用集合去重。

实测：

- `settings.json` 开 `autoEvolve`、`runs=1`、`cooldown=60`：跑一轮 Worker（auto1）后**没有发任何 POST**，
  `/api/loop/evolve` 自己变成 `running / proposing`，`auto.json` 落 `{count:1, runs:6}`；
  这一轮最后 `error: 模型接口返回 429`（免费额度到顶）——触发链是对的，模型调用没成功；
- 再跑一轮（auto2）：I 日志 `自动演进暂缓：冷却中，11:06 后再试`，`auto.json` 不变；
- 换到没有考核题的工作区（`/root/uiwork`）：日志 `自动演进跳过：没有考核题`，Loop 仍是 `idle`；
- `AutoEvolveTests` 5 条覆盖开关、证据不足、冷却、跨日重置、上限为 0。

未做 / 已知：

- 「事件驱动、可自主启动」只覆盖**演进**：**观察轮**仍由人工发起（用户消息、`/complain`、转交、Puppet），
  DrainSpool 收到新 run 不会自己开观察会话；要后台观察得另加触发（见 `AGENTS.md`「定位」一节）；
- 没跑出一次**成功**的自动轮（撞 429），成功轮的证据仍来自手动触发那几次；
- 自动轮用 `settings.model` 的默认模型，没有「只许免费档」的硬限制；WinForms 也还没有开关，
  要开就编辑 `settings.json`（默认关就是怕不打招呼地花钱）。

**2026-11-03 · 自动演进进界面**

开关此前只能手改 `settings.json`，现在两个界面都能改、能看到：

- `/api/loop/evolve?workspace=` 的返回多了 `autoEnabled` + `autoHint`（「今日 0/3 轮 · 每攒 5 条新证据触发 · 冷却 60 分钟」）；
- 新增 `POST /api/loop/auto {workspace, enabled}`：只改开关，阈值/冷却/上限仍留在 `settings.json`；
- Web 的 Loop 面板：`自动演进` 复选框 + 一行状态；勾选即调上面的接口，失败回滚勾选并提示；
- WinForms 设置页「普通」多一行 `自动演进` 开关（含一句 hint），`SettingsForm.Result` 会带上
  `AutoEvolveRuns/CooldownMinutes/PerDay` 原值——不然从设置页保存一次会把阈值重置成默认。

实测：WSL 页面点勾 → `settings.json` 落 `AutoEvolve: true`，状态行变 `今日 0/3 轮 · 每攒 5 条新证据触发 · 冷却 60 分钟`；
再点一次 → `AutoEvolve: false`、状态行清空；`settings.json` 仍为 0600。
WinForms 那一行只做了编译验证（`dotnet build` 通过），设置对话框没有实际打开看过，250% DPI 下的排版待肉眼确认。

**2026-11-03 · Windows 更新通道验收（补齐 Linux 那次的缺口）**

环境：`src/OpenLoop.App/bin/Debug/net10.0-windows/OpenLoop.exe` 起 WinForms 壳（自带 A+I），
`%APPDATA%\OpenLoop\versions\a\` 先放 `old1/old2/old3` 三个假目录再放一份真实的 `v2`（33 个文件）。

实测：

- 换版：stage `versions\a\v2` → restart 202 → A 从 pid 26572 换到 21100、`dir=...\versions\a\v2`，
  `current.json` 记 v2，`runtime\update-log.jsonl` 落 `ok`，`/api/capabilities` 正常；
- **Prune**：换版成功后 `versions\a` 只剩 `v2` 与最新的 `old1`——`old2/old3` 被删，
  即「当前版本 + 最新一份旧版」（`keep=2`）符合预期；
- 回滚：把 `versions\a\bad\OpenLoop.A.exe` 写成一个文本文件再 stage/restart，壳判
  「不是可执行文件」→ 退回 v2（新 pid 14152），`current.json` 不动，日志落 `rollback`；
- 持久化：关掉整个壳再启动，A 仍从 `versions\a\v2` 起（Windows 壳本来就查 `current.json`）；
  删掉 `versions` 目录再启动，回到随包 `worker\`；
- 收摊后无残留进程。

本次未做：只动了 A（没验 I 的换版）；10 分钟防抖这次没在 Windows 重跑（Linux 已验）；
Linux 侧的 `Prune` 没在真实目录结构下验过（那次换版目录在 `versions` 之外，不参与清理）。

**2026-11-03 · UI 停止/回滚回归（WSL 页面）**

免费额度当天用尽（`free-models-per-day`，50 次/天，429），为了能真的「点到运行中的东西」，
临时用了一个本地慢速 OpenAI 兼容桩（`127.0.0.1:18777`，睡 15 秒再回包），把
`settings.json` 的 provider 指过去、模型名 `stub-model`；验完桩和设置都已删除，环境回到默认。

实测：

- **回滚**：Loop 面板填 `/root/adoptwork` → 点「回滚上一版」→ 弹 confirm「回滚到上一版？会写成新版本，旧版本文件不动。」→
  确认后提示「已回滚，当前 v3」，账本 `v3`（`by=user`、`note=手动回滚到 v1`），
  verdict `rolled-back, base=v2, result=v3`，`defs/v3.json` 的特征集与 v1 完全一致；
- **Worker 停止**：新建 `stub-model` 会话发一句 → 第 3 秒状态 `running · 0 步 · v1`，点「停止」
  → 0.5 秒内变 `interrupted · stopped · 0 步 · v1`；
- **演进停止**：`/root/adoptwork` + `stub-model` 点「演进」→ 第 3 秒 `running · proposing · 题目 1`，
  点「停止」→ `stopped · finished · 已停止`（约 1.5 秒），没有卡在 running；
- 收摊后桩进程、`settings.json`、A/I、壳全部退净。

本次未做：WinForms 端没重复这三步（两套界面共用同一批 HTTP 接口，但按钮是各自绑的）；
成功的自动轮当次验不了，改走 opencode 免费模型后补验，见下条。

**2026-11-03 · 成功的自动演进轮（改用 opencode 免费模型）**

OpenRouter 免费额度当天用尽，改走 opencode 内置免费模型 `opencode/deepseek-v4.1-flash-free@opencode`
（`OpenCodeHub` 走本机 `service.json` 的 `/api/model`，不需要 OpenRouter key）。

第一次跑失败并暴露一个真实缺陷：A/I 是无人刷新模型目录的进程，只有 WinForms 壳会周期性
`OpenCodeHub.RefreshAsync()`，壳直接 `Start-Process` 起来时 A 的 `_byId` 是空的，
`opencode/*` 被当成普通模型名，网关回 `400 ... is not a valid model ID`。
修法：`Reasoners.Create` 在解析 `opencode/*` 前调一次 `OpenCodeHub.EnsureFresh()`，
失败后 30 秒内不重试（避免每次调用都等超时）。

修好后实测（工作区 `<TEMP>\ol-auto-win`，`limit.steps=1`，`token-copy` 任务，`AutoEvolve=true`）：

- Worker 手工会话照旧 `budget` 收尾（1 步用尽），其证据 spool 被 I 抽干时自动开轮，
  **没有 POST `/api/loop/evolve`**；`auto.json` 记 `day=2026-11-03 count=1 runs=2`；
- 基线 v1 `passed=False steps=1 outcome=budget`，候选 v2 `passed=True steps=6 outcome=ok`；
- 裁决 `adopted, base=v1, result=v2, judge=task-set, cost=0`，
  `defs/v2.json` 由 `by=loop` 写定，`limit.steps` 从 1 放宽到 6，特征仍是 12 条；
- 换到此工作区的新 Worker 会话 `activationVersion=2`、`steps=3`、`outcome=ok`，
  `token.txt` 与 `secret.txt` 逐字节相同。

本次未做：`AutoEvolve` 的每日上限/冷却这次刻意设成 `perDay=10, cooldown=0` 让首轮能立刻跑，
没在「冷却中 / 当日已满」这两个分支上再实测（Linux 那次验过）；
跑完已把 `settings.json` 从备份复原（`model=openrouter/free, autoEvolve=false`），A/I/壳退净。

**2026-11-03 · Windows 上验 I 的换版**

此前更新通道只在 Windows 验过 A。I 是账本与 `defs/` 的唯一写者，换版要杀掉它再起，是唯一「失败会毁数据」的未验点。

实测（先拿 `/ol-auto-win` 的 `ledger.jsonl` 做指纹）：

- stage `versions\i\v2`（33 个文件）→ restart：I 从 pid 25884 换到 5420、`dir=...\versions\i\v2`，
  `update-log` 落 `ok`，换完 `/api/loop/evolve` 正常返回；**账本 sha256 与行数不变（16 行）**；
- 坏包（`OpenLoop.I.exe` 写成文本）→ restart：15 秒内退回 v2（新 pid 11528），
  `update-log` 落 `rollback / did not report within 10s`，I 仍可用；
- 整个壳重启后 I 仍从 `versions\i\v2` 起（`current.json` 生效），A 仍在随包 `worker\`；
- 同一进程内第 3 次更新触发 10 分钟防抖：日志 `skipped / too many updates`，退回上一份可执行文件——
  与设计一致。

顺带修一个真缺陷：`/bus/stage` 不传 `version` 时 `current.json` 里写空串。改成默认取目录名，
重新构建后再 stage 一个不带版本号的 `staging-1` → `current.json` 记 `staging-1`。

本次未做：I 正在跑演进时换版会被 409 拒（`busy`），这条没单独造场景点一次；`--force` 路径未验。

**2026-11-03 · 设置页布局（250% DPI 几何探针）**

设置页是模态框，Puppet 的 invoke 会被它挡住，所以临时加了个探针属性（量完已删）在真实 DPI 下报尺寸：

- `form=2006x1239 dpi=240`，「通用」页 7 个固定行各 110 px，底注行剩 **254 px**；
- 底注标签 `1902x231`，8.5pt 文字一行约 1120 px 宽 → 不需要折行，254 px 的行高有富余；
- 新增的「自动演进」行 y=697、提示文字高 38 px，没有挤压底注。

结论：250% 下不会被挤出窗口。未做：没人眼看过这个对话框（探针是唯一证据，已随代码删除）。

**2026-11-03 · 自动演进的冷却 / 当日上限（Windows）**

不用模型、不花额度：造一条假 spool 记录再 `POST /api/loop/spool/drain`，让 `DrainSpool` 走到 `TryAutoEvolve`。

- 冷却（`count=1 < perDay=3`，`at=now`，`cooldown=60`）→ `自动演进暂缓：冷却中，12:28 后再试`；
- 当日已满（`count=3`）→ `自动演进暂缓：今天已自动演进 3 轮（上限 3）`；
- 两种情况下 `/api/loop/evolve` 都是 `idle`、只有 `v1.json`、`eval/runs` 为空，
  且 `autoEnabled=true`——不是「开关没开」造成的假阴性。

本次未做：没验「证据条数不足（`证据还差 n/m`）」这一条；测完已复原 `settings.json`。

**2026-11-02 · M5（插件清单 / stdio 宿主 / 贡献注册 / dsh spike）**

已落地：

- 清单：`plugin.json` 带 `id`、`entry {command,args,timeoutMs}`、
  `contributions {tools[], providers[]}`、`permissions`（声明式，不强制）；
- 发现：`<工作区>/.openloop/plugins/<id>/` 与 `%APPDATA%\OpenLoop\plugins\<id>\`
  （Linux 同目录规则），工作区同名优先，清单无效的目录跳过并记日志；
- 宿主（`PluginHost`）：一个插件一个子进程，stdin/stdout 一行 JSON，
  `method=tool.call`，应答 `result {ok,data,error}` 或 JSON-RPC `error`；
  stderr 转日志；超时（`entry.timeoutMs`，默认 60s）杀进程；
- 崩溃隔离：失败后**不重放本次调用**（工具可能有副作用），只丢弃进程，
  下一次调用重新拉起；整个宿主生命周期最多重启一次，再失败就标死，
  后续调用直接返回失败，代理循环与其他插件照常；
- 工具注入：Worker 每次运行前加载工作区 + 全局插件，把贡献的工具接到
  `ToolRegistry.Workspace` 的 `extra`；运行结束 Dispose 收摊；
- 提供商注入：`Reasoners.Create` 先查插件里声明的模型（`models[]`），
  命中就用该 `baseUrl` + `keyEnv` 环境变量，走现成的 OpenAI 兼容通道，零代码；
- 示例：`samples/plugins/echo/`（Node，1 个 `Echo` 工具 + 1 个 OpenAI 兼容 provider 占位，
  含安装说明与协议）；`__crash__` / `__sleep__` 两个特殊输入用于演练崩溃与超时。

验证（`OpenLoop.Service.Tests` 62 通过，新增 14 条）：

- 清单：空目录、工作区/全局发现、同名工作区优先、无效清单跳过、提供商大小写不敏感；
- 宿主：正常回包、`ok=false`、非 JSON 回包、崩溃后下一次换新进程、两次失败标死、
  用户取消不被吞；重启**不重放**同一次调用；
- 真进程：`samples/plugins/echo` 经 Node 跑通 `hi → hi`；`__crash__` 失败后下一次
  `alive → alive`（进程已换）；`timeoutMs=300` 时 `__sleep__` 约 0.3s 返回失败；
- 提供商真链路：本机回环假 OpenAI 端点 + 清单 provider → `Reasoners.Create`
  → `CompleteAsync` 得到 `pong`，请求体带 `stub-model`、`Authorization: Bearer sk-test`；
- `dotnet build OpenLoop.slnx` 0 错误；`Core.Tests` 181 通过 / 1 跳过。

dsh spike 结论（实测）：

- `dsh-our-free-model` standalone 可无界面启动：
  `node packages/standalone/cli.mjs --port 18999 --data-dir <临时目录>`，
  启动日志打印 `API: http://127.0.0.1:18999/v1`，并把 `forwardKey` 写进
  `<data-dir>/settings.json`；
- `/v1/models` 不带 Bearer 返回 401，带 `Authorization: Bearer <forwardKey>`
  返回 OpenAI 形状的模型列表（含 `context_window`），说明「provider 贡献指向本机
  OpenAI 兼容网关」这条路成立，零代码；
- `/v1/chat/completions`（`big-pickle`，短提示）返回 `RATE_LIMIT`
  「Free usage limit reached」，与 OpenRouter 免费额度是同一堵墙：真实补全未验到；
- Cordis 的 `ctx.llm` / `ctx.tools` 动态注册**没做桥接**：当前清单是静态贡献，
  只有 `tool.call` 一个方法；要桥接需要新增握手（如 `tools.list`）和 Node 桥进程，
  收益不足以在本轮做。结论：优先「OpenAI 端点即 provider」，tool 桥留到有真实插件需求时。

未做 / 已知：

- 插件工具只进 Worker 运行；Loop 构思与 Gate 考核仍只用内置工具（避免新插件影响判分）；
- 插件模型的 id 不进模型下拉，只在按 id 解析时生效；要出现在下拉里得再接到 `ModelCatalog`；
- `permissions` 只是声明，插件是本机进程，没有沙箱/资源限额；只应安装可信插件；
- 插件进程的生命周期是「一次 Worker 运行」，跨轮次不保温；需要常驻时再改成按工作区缓存；
- 现在的超时是整次调用 60s 上限，长任务插件需要自己把工作拆成多次调用。

**2026-11-03 · dsh 免费模型插件 + MCP 客户端**

插件清单多了两种贡献，都不用改 OpenLoop 代码：

- provider：`keyFile`（`~` / `%VAR%` 展开）与 `modelsUrl`（带 Bearer 拉 `/v1/models` 的 `data[].id`，
  5 分钟缓存）；只有 provider、没有工具贡献的清单可以不写 `entry.command`；
- `mcp: {url, keyEnv|keyFile, timeoutMs}`：Streamable HTTP 的 MCP 客户端，
  Worker 每次运行前 `initialize` + `tools/list` 动态注册，调用走 `tools/call`，取 `content[].text`；
  服务端不可达只是「没有这些工具」，不打断会话。

实测（`dsh web` 自带网关于 `127.0.0.1:8326`，密钥 `~/.dsh/openai-gateway/api-key`，`/v1/models` 37 个 id）：

- A：`our-free-model/inclusionai/ling-3.1-flash-1019-free` 一轮 1 步 `WriteFile`，落盘内容正确；
- I：演进轮用 `our-free-model/openrouter/free` 跑通（`base 0/1 cand 0/1`，判「平局」保留旧版）：
  路由通，两个任务本身没做出来是模型质量问题，不是链路问题；
- Puppet `/mcp`（ChanTool）：48 个工具（5 个固定 `puppet_*` + 43 个按公开方法合成），
  Agent 真实调用 `puppet_registry` / `puppet_get` / `puppet_describe`，多轮正常；
- dsh 网关把上游 429 塞进 **HTTP 200 的 SSE 帧**（`choices: []` + `error`），过去被当成「空回答 + ok」，
  现在抛 `模型返回错误：…`（`ReasonerTests.Stream_error_frame_in_200_is_reported_not_swallowed`）。

未做：stdio 型 MCP；MCP 工具只读性未知，一律按可写处理。

**2026-11-03 · 壳能看到 A 直接建的会话（B+）**

问题：网页 / API / 别的 agent 直接在 A 上开的会话，壳里既没有行也看不到历史——
`chats\index.json` 只有壳写，A 只写对话文件；`/api/sessions` 又只列 A 的内存。

已落地：

- 索引下沉到 `ChatHistory.Index/Touch/Forget`（与旧 `ChatStore` 同一文件形状，旧索引直接可用）；
  A 每轮落盘后 `Touch`，壳的 `ChatStore` 改为同一份实现；
- `GET /api/sessions?summary=1`：轻量列表（带状态、不带轮次正文），给壳高频轮询；
- `DELETE /api/sessions/{id}`：壳删会话时让 A 一起忘（正在跑的先取消），否则下一拍同步又把行拾回来；
- 壳每 3 秒同步一次：索引里的新会话补成行，A 的会话补成行并更新状态；
  打开着的页面用 `SessionView.SyncFromWorker` 把快照并进界面（复用 `ApplySnapshot`）；
  打开一条会话时先对一次 A；A 重启后忘掉的会话不再挂「运行中」，降为 idle（历史仍在）。

实测（Windows，壳 + A + I）：

- 只经 A 的 API 建 `shellsync3` 并发一轮（1 步 `WriteFile`）：壳 3 秒内出现该行、状态 `running`，
  跑完转 `done`；摘要列表 `turns=[]`；
- 重启壳：只经 API 建的 `shellsync1` 从索引恢复成行（`Idle` + 历史）；
- 壳侧删除（Puppet 驱动 `MainForm.DeleteSessions`）：行、`chats\index.json` 项、A 的内存会话同时消失，
  下一拍同步不复活。

**2026-11-03 · 长会话压测（20+ 轮、压缩、取消、trace）**

三轮真实模型 + 一轮本地假网关。每轮一个独立文件的读写，`compress.at=0.35`（阈值约 11.5k token），
取消测试在每轮的第 10 轮插入：发一个长任务、6 秒后 `stop`。

- 真模型第一轮（`ol-long3`，20 轮 `WriteFile`，at=0.8）：13/20 轮写出文件；第 4–8、11–13 轮被
  `repeatCallStops` 停掉（模型反复写同一个文件，护栏按设计生效，不是缺陷）；第 14–20 轮每轮 180 秒
  零输出，靠脚本 `stop` 才结束。21 个 trace 全部有合法 `run.json`，spool 空，ledger 33 行，
  ctx 1796→22272，**压缩 0 次**（没到 0.8×32768）。
- 真模型第二轮（`ol-long4`，`ReadFile` 每轮换文件）：第 1–5 轮正常；第 6 轮卡 327 秒——卡在
  「连接建立了但一直不回响应头」，首包超时被当成瞬时错误无限重发；第 7 轮起上游直接回
  `模型返回错误：Sign up for free to continue…`（当日免费额度耗尽）。
- 压缩轮（`ol-compress`）：ctx 3900→6831→11737→12036，第 4 次跨过阈值后 `guards.compressions=1`；
  下一轮 ctx 从 12036 **回落到 10283**，压缩链路（触发/摘要/替换消息）成立。
- 假网关轮（`ol-stub4`，确定性端点，修复后）：13 个 run 里 10 轮各 1 次工具调用全部成功，取消测试
  `interrupted/stopped`，13/13 有合法 `run.json`，无缺失；每轮压缩 1 次（at=0.35）不再重试。

压测里发现并修掉的两类真问题：

- **无限重发**：`StreamIdleTimeout`（90 秒无新数据）与首包超时都改成计入「连续停滞」计数，
  连续 3 次就判这一轮失败（`模型连续 N 次正文停滞…`），不再让界面永远停在运行中；
- **无限压缩**：最近几条消息本身就超过阈值时，压缩只能把中间换「摘要的摘要」、token 不下降，
  状态机每圈重入压缩、每圈打一次模型（实测 2500 次/秒，A 进程空转、会话永远 running）。
  现在压缩前后比一次估算 token，没变小就不替换、交给推理继续。

限制：当日两条免费通道都返回 `Free usage limit reached`，所以最后一轮用的是本地假端点——
它证明流程/压缩/取消/落盘，不证明模型质量。配额恢复后按同一脚本复跑真模型 20 轮即可补齐。

**2026-11-03 晚 · 真模型 20 轮复跑，暴露两个上下文问题**

配额部分恢复后（`kilo-auto/free`、`openrouter/free` 可用；`opencode/*` 报 `AUTHORIZATION_REQUIRED`，
纯 `nemotron/glm/deepseek` 免费版仍 `Free usage limit reached`）用 `kilo-auto/free` 跑了 20 轮：

- 轮次：20/20 `done/ok`，**全程 0 次停滞**，取消测试 `interrupted/stopped`，之后继续跑完；
  21/21 `run.json` 合法、spool 空、ledger 33 行；
- 但 **0 次工具调用**：模型全程自言自语，自称「指令要求不要调用工具」——聚合链这次路由到的上游
  不遵守文本工具协议（同一个 id 上午那轮是 13/20 正常的，路由随机）；
- 压缩触发 20 次，ctx 仍从 12834 涨到 59543。

查下去是两个真 bug，都已修：

- **system 提示词一轮叠一份**：`BuildHistory` 直接复用上一轮的 transcript，而 transcript 里带着
  当轮插入的 system；下一轮又插一份 → 第 8 轮时历史里已有 9 份 system（9×2744 字符），
  白吃约 5k token。现在拼历史时丢掉 transcript 里的 system，只留当前这一份。
  实测同一条轨迹：单次请求的估算 token 从 18706 降到 **8416**，9 个 run 的压缩次数从 11 降到 1。
- **尾部按条数留、不按 token**：最近 6 条若都是 6KB 的工具结果，尾部自己就 9k token，压缩换掉中间
  也降不到阈值以下。现在尾部按 token 预算留（`KeepRecentTokens` 8000，窗口小则 `ContextLimit/4`），
  至少留最后一条，边界仍不拆 tool-call/tool-result。

顺带补了 trace 观测：`requests.jsonl` 每次真正调用模型写一行（`{at, tokens, messages[]}`），
能看出压缩后实际发出去的是什么；`messages.jsonl` 保持「对话两端」不变。

**2026-11-03 夜 · EAC 授权后复跑：20 轮真模型全过**

用户在 dsh web 里完成 GitHub 授权（`~/.dsh/our-free-model/eac-user.json`：`login=xiaoyuvax`）后，
`AUTHORIZATION_REQUIRED` 消失，但大多数模型仍被拦：

| 模型 | 补全 | 一轮工具探针 |
|---|---|---|
| `our-free-model/minimaxai/minimax-m3.1-flash` | ✅ | **2/2 次正常调 ReadFile** |
| `our-free-model/stepfun-ai/step-5-preview` | ✅ | 0/2（只说话不动手） |
| `our-free-model/cohere/north-mini-code:free` | ✅ | 0/2（只说话不动手） |
| `our-free-model/z-ai/glm-5.3-flash`、`deepseek-ai/deepseek-v4.1-flash` | ❌ 45 秒无响应 | — |
| `opencode/*`、纯 `*-free`（nemotron / glm / deepseek） | ❌ `Free usage limit reached` | — |

> 2026-11-04 起，dsh 网关这组 provider 的模型 id 前缀改成 `ofm-dsh/`（网关 `/v1/models` 自己带 `our-free-model/`，
> 所以完整 id 是 `ofm-dsh/our-free-model/<model>`）；上表是历史记录，仍按当时的 `our-free-model/...` 写。

用 `minimaxai/minimax-m3.1-flash` 跑同一份 20 轮脚本（每轮读一个 100 行文件、第 10 轮插取消测试）：
- 20/20 轮 `done/ok`，**每轮恰好 1 次工具调用**（合计 20 步），全程 0 次停滞；
- 取消测试 `interrupted/stopped`，之后继续跑完；21/21 `run.json` 合法，spool 空；
- ctx 1682→4143，**每轮只涨 128**（本轮修复前是每轮 +3200）；压缩 0 次——上下文根本没到阈值，
  这才是应有的样子。

结论：长会话验收（工具调用贯穿、取消、落盘、trace）在真模型上成立；剩下的是模型供给问题，
不是链路问题。

## 15. 外部服务依赖（契约与实测）

四类东西平行依赖，各有自己的握手；能不能被 OpenLoop 托管，决定它是「资产」还是「关卡」。

| 依赖 | 谁启动 | 握手 | 鉴权 | 提供 | 缺了怎样 |
|---|---|---|---|---|---|
| **A / I**（随壳打包） | 壳 `Supervisor` | `runtime/{a,i}.json`（pid/bus/protocol/dir） | `bus.key` → `X-OpenLoop-Key` | 会话、工具、进化 | 壳重启；起不来自报错 |
| **OpenCode** | 用户外部装/起 | `~/.local/state/opencode/service.json`（url/password/pid/version） | Basic 密码，`/api/info` 探活 | 模型 | `Absent/Unreachable`，不影响别家模型 |
| **DSH** | 用户外部起 | ❌ 无握手文件（见下） | ACP：无；web：launch token→cookie→内存 peer | 插件（模型/工具）、agent | 对应能力不可用 |
| **服务型插件**（如 OFM standalone） | 宿主按清单拉起 | 子进程 stdout 打印的 URL + 自己的 key 文件 | provider key | 模型（OpenAI 兼容） | 进程起不来就没有这组模型 |

**DSH 的两个面（2026-11-03 实测）**

- **web `:3080`**：launch token 是 32 字节随机、只存在进程内存，**只有 `console.log('dsh web: …?token=…')` 这一条暴露路径**；不落盘、不进环境（`DSH_WEB_URL` 是干净 origin）、没有返回它的 API。`GET /?token=` 换 v1 cookie（只够拿页面），`GET /connect?token=` 才建 **内存 peer** 并换 v2 cookie；v2 cookie 的 `id` 必须在宿主 `peers` 表里，重启即失效。所以外部伪造 cookie 无用，**要么粘贴一次 URL，要么由宿主代管 dsh 读 stdout**。
- **ACP `dsh --profile acp`**：JSON-RPC over stdio，**不需要 token**（stdio 即信任边界）。实测 `initialize` → `session/new` 返回 `configOptions`，其中 `model` select 列出 dsh llm 注册表里的全部模型（装插件后 37 个，含 `our-free-model/*` 与 EAC 的 `minimaxai/...`）；`session/set_config_option` 选模型、`session/prompt` 跑一轮。
  - **流式是整段的**：9.3 秒的短答和 46.8 秒的 200 字回答都只有 1 个 `agent_message_chunk`（另加 1 个 `agent_thought_chunk`、6 个 `config_option_update`、1 个 `usage_update`）。协议支持分片，是这一版 ACP 桥按「消息完成时发整条」实现。
  - **EAC 封存只在 profile 名为 `web` / `web-desktop` / `desktop` / `tauri` 时解锁**；用别的名字（如 `acptest`）模型列表只有 27 个、没有 EAC。
  - **插件是按 profile 加载的**：`dsh plugin --profile <p> add <pkg>` 才会进该 profile 的 `bundles`；web profile 里有的插件，acp profile 默认没有。

**profile 就是插件配置面（OpenLoop 可接管）**

- `profiles/<name>/package.json`：`dependencies`（装了什么）+ `dsh.profile.bundles`（组装哪些 bundle，顺序有意义）；
- `profiles/<name>/cordis.yml`：组装后的入口列表（默认空数组，由 bundle 层拼出来）；
- `profiles/<name>/cordis.patch.yml`：**用户/宿主可编辑的补丁层**，条目支持 `id` 定位、`config` 覆盖、`disabled: true`、insert 列表（`!!js` 表达式允许）；
- `dsh --profile <p> --dump-config` 打组装结果、`--dump-config-schema` 打 JSON Schema（含 `disabled: boolean|!!js`），可以拿来做校验/生成。
- 结论：让 OpenLoop 管理某个 profile，就能做插件的**启用/禁用/参数覆盖**，不需要 web UI、不需要 token。

**服务型插件（OFM 为例）不需要 dsh**

`node packages/standalone/cli.mjs --port 0 --no-refresh --data-dir <dir>` 实测输出：

```
our-free-model-standalone 2.5.4
管理页面（10 分钟内一次性登录）：http://127.0.0.1:30181/#login=<token>
API：http://127.0.0.1:30181/v1
API Key 保存在：…\settings.json
```

`GET /v1/models` 返回 9 个模型（新 data-dir；EAC 需在它自己的 data-dir 里另做一次 GitHub 授权），`/` 是它自己的管理页。所以：**只要跑这个子进程，OpenLoop 就能把 OFM 当普通 OpenAI 兼容 provider 用，完全不需要 dsh**；dsh 只在「要 dsh 的 agent/ACP」「要看 dsh 托管的插件页」时才需要。

**服务型插件的启动不能放在界面路径上（2026-11-04 修）**

`ProviderGroups()` / `Models()` 会在「打开会话页、点开模型下拉」时被调用；它们原来直接走
`LocalServices.BaseUrl()` —— 那是在调用方线程上起子进程并 `Wait(timeoutMs)` 等 stdout 握手，
默认 15s、OFM 示例配 20s，等于**界面僵住这么久**。现在拆成两条路：

- 真要用它（`TryProvider` → 发一轮对话）才允许阻塞等握手；
- 列清单/填下拉只问 `LocalServices.Known()`（本进程已起、或 `runtime/plugin-<id>.json` 里进程还活着），
  没起就 `Warm()` 丢到后台起（同插件只起一份，失败 30s 内不重试），这一轮先不列它的模型。

代价：服务首次启动的那 ~1 秒里，插件分组不出现在下拉里，再开一次页面/下拉就有了。
单测 `PluginServiceWarmTests`：假服务 800ms 后才打印地址，`ProviderGroups()` 必须在 500ms 内返回且不含它，
之后轮询能列出 `fakesvc/m1`。

**本轮测试产物**：`~/.dsh/profiles/` 下的 `acptest`、`web-desktop`、`acp` 三个实验 profile 已删除（`acp` 会在下次 `dsh --profile acp` 时自动重建；要用 EAC 就复制成 `web-desktop`）。测试脚本留在 `%TEMP%\opencode\acp-*.mjs`。

**2026-11-04 · `dsh-acp` 作为 provider（已落地）**

`dsh` 的 ACP 会话现在能当一个模型用：模型 id 形如 `dsh/<provider>/<model>`
（例：`dsh/our-free-model/kilo-auto/free`），选中后 OpenLoop 把这次要说的话压成一条 prompt
交给 `dsh --profile <p>`，dsh 自己的 agent 用它的工具干活，结果按 `session/update` 回来。

- 设置：`DshCommand`（默认 `dsh`，Windows 下会自动把 npm 的 `.cmd` 垫片交给 `cmd.exe /c`）、
  `DshProfile`（默认 `acp`）；模型清单来自 `session/new` 的 `configOptions`，
  缓存到 `runtime/dsh-models.json`，界面先读缓存、后台再刷（拉起 dsh 太慢，不能卡 UI）。
- 权限：`session/request_permission` 按 OpenLoop 的 `FullAccess` 回答（允许→`allow_*`，否则 `reject_*`）；
  客户端声明空能力，所以代理不会反过来调 fs/terminal。
- 取消：`ct` 取消时发 `session/cancel` 通知。
- 体验：整段到达（不是打字机）；工具与状态属于 dsh，OpenLoop 的 trace 只记到「这一轮交给 dsh」。
- **作为一等的 provider**（2026-11-04）：`DshAcpHub.UiProvider()` 在「命令能解析到实际文件（`Installed`）+ 缓存里有本 profile 的模型」时
  返回 `{ Name = "dsh", Kind = "dsh", Models = 缓存 }`；会话页、Loop 页、新建会话页三处下拉都从同一份
  `ProviderList.All(settings)` 取（设置里的 provider + OpenCode + 插件贡献 + dsh），模型目录（`ModelChoices.Build`）也并进 dsh，
  所以「全部提供商」里能直接搜到。清单没探测过时它把 `Warm()` 丢后台，这一轮先不出现。
  只开「免费」筛选时只列 id 带 `free` 的（`stepfun-ai/step-5-preview`、`minimaxai/...` 要关掉筛选才看得到）。
- 插件贡献的 provider（`ofm/`、`ofm-dsh/`）走同一份清单：装上且启用对应插件就会出现，没装就自然没有（目前全局插件只有
  `dsh-free`、`puppet-mcp`；`ofm-standalone` 只作为示例放在 `samples/plugins/`）。
- 实测（2026-11-04）：`dsh web --no-open --port 0` 起来后网关 8326 在听，清单里出现
  `ofm-dsh -> 31`（`ofm-dsh/our-free-model/beam-free` 等）；把 `samples/plugins/ofm-standalone` 装到
  `%APPDATA%\OpenLoop\plugins\ofm\`（`service.args` 改成 OFM 仓库 `packages/standalone/cli.mjs` 绝对路径）后，
  清单里出现 `OFM -> 9`（`ofm/mimo-v2.6-flash-free` 等）。两组都要等后台探测：`ProviderGroups()` 前几次返回空、
  几秒后才有；界面靠 `PluginRefill`（8 拍 × 1s，条件含 `DshAcpHub.Warming`）补上。
- 踩到的坑：OFM standalone 的数据目录里残留 `service.lock` 时（上一个实例被强杀），新实例会拒绝启动
  （`数据目录已有服务运行…请先退出已有服务`）→ 该 provider 一直不出现在清单里。删掉那个 `service.lock` 再开即可。
- 发送前的那道「必须在设置里填接口地址」的检查对 `dsh/...` 放行：它走 ACP，没有 HTTP 接口地址。
- 发送前的那道「必须在设置里填接口地址」的检查对 `dsh/...` 放行：它走 ACP，没有 HTTP 接口地址。
- 前置：目标 profile 必须包含 `@deepseek-ai/dsh-acp-app` 和你想用的插件
  （`dsh plugin --profile <p> add <pkg>`）；要 EAC 模型，profile 名得是 `web`/`web-desktop`/`desktop`/`tauri`。

**为什么 EAC 只认这串 profile 名（2026-11-04 查证）**：不是 ACP 的要求，是 `dsh-our-free-model`
自己的宿主判定 `detectSealedHost({ env, execPath, argv, profileName })`：
`web`/`web-desktop` → `web` 版宿主，`desktop`/`tauri` → 桌面版宿主，其余一律 `null`（不开放 sealed 车道），
另有一条 AIO 分支要求 `DSH_HOME` 含 `com.deepseek.dsh.desktop.aio` + `resources/node/node.exe` + argv 带 `web-desktop`。
登录态在 `DSH_HOME` 的 vault 里，与 profile 名无关——所以「复制一份 acp 成 web-desktop」就能拿到 EAC，
不需要重新登录，也不需要换额度。反过来，`--profile acp` 下看不到 EAC 是插件故意收紧，不是链路坏了。
（`DshProfile` 默认仍是 `acp`；要用 EAC 就在设置里改成 `web-desktop` 并准备好同名 profile。）

实测：`dsh/our-free-model/kilo-auto/free` 一轮 5 秒拿到回答（`dsh` 真进程、真模型）；
假代理单测覆盖模型解析、流式拼装、权限拒绝。Core 195 通过 / 1 跳过，Service 82 通过。

**2026-11-04 · `DshTask`：把任务交给 dsh（与 `OpenCodeTask` 对称，已落地）**

模型位上的 `dsh/...` 是「整轮换掉 OpenLoop 的 agent」；`DshTask` 是「自己的 agent 还在，把一件子任务外包给 dsh」。
两者共用同一个 `DshAcpHost`，但任务走**新会话**（`session/new` → 设模型 → `session/prompt` → `session/close`），
不污染模型那条按工作区缓存的长会话；dsh 不支持 `session/close` 就忽略，进程随宿主退出。

- 权限按会话分流：`AcpClient.OnPermission` 按 `sessionId` 查本会话策略。任务会话把每次
  `session/request_permission` 转成 `ApprovalRequest`（路径在工作区外 → `OutsideWorkspace`，否则 `SensitiveAction`），
  用户拒绝即中止任务；模型那条路仍是 `FullAccess` 策略。
- 两个工具的描述互相指路：要 dsh 的插件生态/EAC 免费模型用 `DshTask`，要 OpenCode 的会话/agent 用 `OpenCodeTask`，
  简单问答两者都别用。
- 与 `OpenCodeTask` 一样，执行前给工作区打快照（`Snapshots.Create(workspace, "dsh")`），证据行带 `snapshot <id>`。
- ACP 权限应答统一优先选「一次性」选项（`allow_once`/`reject_once`），避免替用户拍板时顺手把 `allow_always` 授出去。
- 暴露条件（`OpenCodeTools.For` / `DshTools.For`）：
  - OpenCode：端点 `IsReady` 才给（`OpenCodeHub.UiProvider != null`）；
  - dsh：只读 `runtime/dsh-models.json` 缓存，缓存为空（没装 / 没探测成功）就不给——起 dsh 探测要几秒，
    不能在建工具表时同步等；
  - 两条链路各有一个 `QuotaGate`，撞上额度类错误（`402` / `quota` / `usage limit` / `insufficient` / `credits` / `额度` / `余额`）
    后 10 分钟内不暴露该工具，避免 agent 反复硬撞。失败来源：任务工具自己的异常 + A 一轮执行失败
    （`QuotaGate.NoteFor(model, message)`，按这一轮的模型分流，不连坐另一条链路）。

实测（Windows，真 dsh）：

- `DshTools.For(AppSettings.Load(), …)` → `1` 个工具 `DshTask`（profile `web-desktop`，缓存 32 个模型）。
- 真任务：`dsh/our-free-model/stepfun-ai/step-5-preview` → 12.5 秒返回 `ok`（新会话、设模型、prompt、close 全走通）。
- `beam-free` / `flint-40b-free` / `deepseek-v4.1-flash-free` → 5 秒内抛 `Free usage limit reached`
  （上游免费额度用尽，不是链路问题；这条错误文本会被闸门识别并冷却）。
- 单测 `ToolExposureTests`：额度类文本关门、无关错误不关门、未探测过的 profile 不给 `DshTask`。Service 92 通过，Core 195 通过 / 1 跳过。

`shortcut:` 闸门按链路不分模型——一个免费模型限额会把整条 dsh 任务工具一起藏 10 分钟；
等真的频繁撞限额、且同链路里还有别的可用模型时再拆成按模型计。

**同一处对齐：`opencode/<m>` 的会话权限改走 OpenLoop 的 `ApprovalGate`（2026-11-04）**

原来 `OpenCodeReasoner` 把 OpenCode 会话里的权限请求**一律拒绝**（理由：工具由 OpenLoop 执行）。
但 OpenCode 自己仍会为内部动作（读文件、跑命令）要权限，一律拒绝会让它撞墙或空转，
而且拒绝策略和它「工具在 OpenLoop 手里」的分工并不冲突。

现在的分界按「工具在谁手里」定：

| 用法 | 工具在谁手里 | 会话权限 |
|---|---|---|
| `opencode/<m>@<p>`（模型位） | OpenLoop | 转 `ApprovalGate`（`OpenCodePermissions` 判工作区内外）；**没有审批通道时仍一律拒绝** |
| `OpenCodeTask`（任务位） | OpenCode | `ask` 模式逐次转发（once/always） |
| `dsh/<p>/<m>`（模型位） | dsh | `FullAccess` 二元（没有逐次通道） |
| `DshTask`（任务位） | dsh | 逐次转发（仅 once/deny） |

- `Reasoners.Create(..., approve)` 把审批通道传给 `OpenCodeReasoner`；A（`WorkerSessionService`）、I（`LoopView`）、
  侧线（`SideWorkView`）都传自己的 `approve`，标题生成 / 评审基线 / 规则助手这些没有 UI 通道的路径传 `null`（保持拒绝）。
- 会话一轮结束即删，所以模型位的允许只能是 `once`；OpenCode 若在一轮里连续要多次权限，非 `FullAccess` 下会逐个弹。
- 未实机验证：本机免费额度打满（`Free usage limit reached`），这条只过了编译与现有单测，
  真模型下「权限弹窗 → 允许后它继续动手」还没有跑过。

顺手修掉一个真 bug：**插件工具的超时从来没生效**——`ReadLineAsync(ct)` 在重定向管道上不响应取消，
插件睡多久就等多久（`EchoPluginTests` 的 300ms 超时测试一直靠「比 5 秒短」侥幸通过）。
现在改用 `ReadLineAsync().WaitAsync(timeout, ct)`，并要求测试先热身，别把 node 启动时间算进超时。

**2026-11-04 · 会话索引丢行（已修）**

现象：`chats\index.json` 从 52 条掉到 10 / 5 条，A 里明明有会话（`acp1`），壳重启后看不见。

原因：壳和 A 都往同一份索引里写，而每次写是「读整张表 → 改一条 → 写回」：
锁是 `static lock`（只管本进程），临时文件又都叫 `index.json.tmp`——两个进程各写各的 tmp，
后 `File.Move` 的赢，另一方刚登记的条目连文件一起被顶掉。对话文件本身没丢，丢的是「id + 工作区 + 标题」这行。

修法：

- 读改写整段放进**命名互斥量** `OpenLoop.chats.index`（跨进程）；拿到后写 `index.json.<pid>.<guid>.tmp` 再替换，
  失败也顺手删掉自己的 tmp（不再共用同一个 `.tmp`）。命名锁不可用时退回进程内锁并记警告，不阻断写入。
- **每轮只由 A 登记**：`ChatStore.Save` 不再顺手 `Touch`；壳只在改名、以及「A 不知道的会话」
  （关窗时被淘汰的侧线对话）落盘时才写。索引读的时候仍按「对话文件是否存在」过滤，脏行不显示。

实测：3 个会话并发各跑一轮，索引 34 → 37 条一条不丢、`*.tmp` 无残留；重启后 37 → 37，
壳恢复出这 3 个会话（`MainForm.SessionCount=3`）。单测 `ChatIndexTests`：40 个并发 Touch 不丢条目；
另起一个 PowerShell 子进程持有同名互斥量，此时 `Touch` 必须等（证明锁真跨进程，不是 `static lock`）。
Service 84 通过，Core 195 通过 / 1 跳过。

**2026-11-04 · 章程 + 源码同步 + Loop 的读写边界（已落地一部分）**

`charter.md`（仓库根）记下角色、权限边界、源码同步与迭代归属。落地情况：

- `SourceSync`（`src/OpenLoop.Service/Source/`）：源码放**安装根**下 `<安装根>/src/{openloop,PuppetCore,ChatFlow}`
  （`OPENLOOP_HOME` 可覆盖），不再放用户配置目录——源码可见性必须跟二进制一致，否则多用户系统会跨用户竞争。
  开发环境下当前目录是 OpenLoop 仓库时直接用当前目录，不复制一份。
  同步只 `clone --depth 1` / `fetch`，**不 reset**（工作树里有 Loop 的改动）；版本从远端读
  `git show FETCH_HEAD:src/OpenLoop.A/OpenLoop.A.csproj`，运行版本取 `versions/current.json` 或 worker 目录里 A 的版本。
  PuppetCore 没有 csproj 版本号（版本来自 NuGet/标签），只报提交号。
- 启动时壳执行一次检查（`MainForm.CheckSourcesAsync`）：源码新→提示可以迭代，源码旧→提示「保持现状 / 以当前二进制为参考自愈补源码」两条路。
  环境缺口（缺 git、源码过旧、源码拉不下来、仓库只有本地副本）另由 `EnvironmentGuide` 统一判定并写进系统提示词与会话开场宿主提示，见 `AGENTS.md`「环境自足」。
  实测（Puppet `/agent/logs`）：`源码同步：UpToDate source=0.1.0 running=0.1.0`、`PuppetCore 同步：UpToDate source=23f8b01`。
- Loop 工具边界（`LoopScope` + `ToolRegistry.Loop(read, write, …)`）：读与 Worker 同宽（任意路径、克隆仓库、查配置），
  写只允许配置目录（`%APPDATA%\OpenLoop`）与安装路径（源码 + 二进制）；越界写直接拒绝，不走审批。
  （2026-11-22 修订：读边界收窄为安装/配置路径与来源会话的工作区；写放开安装根的配置与文档与本会话的
  `.openloop/tmp`，二进制 `backends/`、`versions/` 改为只读——见 `CHARTER.md` §2 与 `LoopScope`。）
- 项目列表底部固定项 `[Loop]`：列出全部项目的 Loop 会话（`%APPDATA%\OpenLoop\loops.json` 索引，
  对话正文仍是 `工作区|loop` 文件）；点一行 → 打开对应项目的 Loop 页签。实测 `MainForm.OpenLoop` 后索引写入了当前项目。
- 单测 `SourceSyncTests`：版本比较、csproj/带后缀版本解析、Loop 读放行/写拒绝。Service 100 通过，Core 195 通过 / 1 跳过。
- Puppet 检查面（`MainForm` 暴露，供 agent 自测）：`OverviewMenu` / `OverviewSelection` / `OverviewRows` /
  `SelectLoopOverview` / `LoopWorkspaces` / `LoopTabs` / `Providers` / `ModelsOf(provider)` / `LoopScopeProbe(path)`。
  实测 22 项全过：`[Loop]` 在项目列表末尾、选中后列出全部 Loop 会话、打开两个项目的 Loop 生成两个页签、
  provider 清单 `OpenRouter,TeamRouter,OpenCode,ofm-dsh,OFM,dsh`（dsh 32 / OFM 9 / ofm-dsh 31 个模型）、
  Loop 边界 `配置读+写 / 源码读+写 / C:\Windows 读+写拒绝`、启动日志里源码与 PuppetCore 均已同步。
- 顺带发现一个环境坑：应用被强杀后 OFM 子进程会成孤儿（`service.lock` 仍指向它、`plugin-ofm.json` 指向已死 pid），
  下次启动既复用不了也起不来，`OFM` provider 就消失。清掉 lock 与 handshake 再启动即可恢复；自动接管/清理还未做。

**2026-11-06 · 迭代轮次（编译 → 发布 → 登记 → 换版）**

`Iteration`（`src/OpenLoop.Service/Source/`）把章程 §4 的一轮做成可执行代码，**入口在壳、不在 Loop 的工具集里**：

| 步骤 | 做什么 | 失败时 |
|---|---|---|
| `BuildAsync` | 在源码根跑 `dotnet build OpenLoop.slnx -c Release` | 停在这里，不产半成品版本 |
| `PublishAsync(role)` | `dotnet publish src/OpenLoop.<R> -c Release` → 拷到 `versions/<role>/<版本>-<exe sha8>/` | 同上 |
| `StageAsync(role)` | `POST /bus/stage`（带 bus.key、协议号、sha256） | 停在 stage，不重启 |
| `RestartAsync(role)` | `POST /bus/restart`；忙时 409，不硬砸 | 留在 staged，稍后再来 |

- Loop 页签工具栏加了「迭代」按钮（在模型/强度选择右边）：跑整轮，成功后弹窗问要不要重启；
  选否就只登记。选是则 A 先换、I 后换（各隔 1.5 s），`versions/current.json` 由去旧进程侧写入。
- 换版动作只经壳（`MainForm.RunIterationAsync` / `ApplyStagedAsync`），Loop 会话既没有编译工具也没有重启工具，
  避免「Loop 改到自己头上来」。`charter.md` §4 的「不立即替换、按阶段批量」由此落到按钮上。
- Puppet 检查面：`StartIteration()` / `ApplyStaged()` / `IterationStatus` / `IterationSteps` / `LoopIterateEntry`。
- 实测（Puppet，21:01–21:02）：`build 0 错误` → `publish a versions\a\0.1.0-ef57c6e5`（sha `ef57c6e5…`）
  → `stage a 200` → `publish i versions\i\0.1.0-a8d71723` → `stage i 200` → `restart a/i 202`
  → `runtime\a.json`/`i.json` 的 `dir` 换成对应 versions 目录、pid 变化、`current.json` 双角色齐全，
  壳的 3 个会话未受影响。测完删掉 `current.json` 并重启，回到 Debug 的 `worker/` 双进程（开发态）。
- `IterationTests`：目录名 `版本-sha8` / 版本不可用回落 `adhoc` / 日志裁剪只留最后几行。Service **103** 通过，Core 195 通过 / 1 跳过。

**版本号查看**

三个部件各带自己的版本号，来源分别是：

| 部件 | 版本来源 | 位置 |
|---|---|---|
| 壳 | `src/OpenLoop.App/OpenLoop.App.csproj` 的 `<Version>`（本次补上，之前没有） | exe 的 `ProductVersion` |
| Worker（A） | `src/OpenLoop.A/OpenLoop.A.csproj` | 运行中读 `runtime/a.json` 的 `version`；没跑就退回 exe |
| Loop（I） | `src/OpenLoop.I/OpenLoop.I.csproj` | 运行中读 `runtime/i.json` 的 `version`；没跑就退回 exe |

主菜单（左上 ☰）新增「关于」，弹窗按行列出「壳 / Worker / Loop」的版本；同一份数据由
`MainForm.Versions`（Puppet）暴露，实测 `壳：0.1.0 | Worker：0.1.0 | Loop：0.1.0`。
`+sha` 这类构建后缀用 `SourceSync.ParseVersion` 去掉，避免同一版本显示成两个。

**2026-11-06 · 输入框可继续输入 + 两种插入时机的队列**

之前 Loop 页读到运行中就 `_txtInput.Enabled = false`，提交后没法再打字。现在两个会话页（Worker / Loop）
的输入框在运行中始终可编辑，提交的内容进队列，而不是被丢弃或硬塞给模型。

- 队列控件 `PendingQueueView` 在输入框正上方（Worker 页挂在聊天区底部，Loop 页挂在 `_upperSplit.Panel1` 底部），
  每行：`模式标记 + 文本 + 编辑 / 删除 / 立即`。空队列时不占位。
- 两种模式在 `PendingQueue`（`src/OpenLoop.Service/Pending/`）：
  - `AfterTurn`（默认）：当前这一轮跑完再发，`DrainQueue` 按入队顺序取；
  - `NextStep`：点「立即」切过去 —— 会话在**下一个 step 之前**收尾（进行中的工具不打断），
    收尾后队列优先发这一条。取队规则：先「立即」，再按顺序。
- 软停止：Worker 新增 `POST /api/sessions/{id}/interrupt`（`WorkerSessionHost.Interrupt` →
  `WorkerRunRequest.ShouldStop` → `AgentLoop` 的 `shouldStop`），与 `/stop`（硬取消）分开；
  Loop 页在进程内用 `_interrupt` 标记走同一个判断。
- 「编辑」把文本放回输入框，发送按钮变成「保存」（`SettingsSave`）；保存只改这一条，不发送。
  条目被删除时自动退出编辑态，按钮回到「发送」。
- 颜色：排队文本 `UiStyle.Muted`，切到「立即」后 `UiStyle.Accent` —— 都从主题取，三套配色自动跟随。
- `/complain` 投递也并进这个队列（原来是一个独立 `List<string>`），等本轮返回时再处理。
- Puppet 面：`EnqueuePending(text)` / `PendingCount` / `PendingSummary`（带 `[等本轮]`/`[立即]` 标记）/
  `RetractPending` / `RemovePending` / `ComposerSendText`。

实测（Puppet + `CaptureAction` 应用内截图）：入队两条 → `PendingCount=2`、摘要两条 `[等本轮]`；
「编辑」后 `ComposerText=first queued`、按钮变「保存」；删除后按钮回到「发送」、计数正确；
截图确认行渲染为「等本轮 second queued ⌷ 编辑 删除 立即」、文字为暗色。
`POST /api/sessions/{id}/interrupt` 在 A 上实测 200（revision +1）。
`PendingQueueTests` 5 条：默认模式、空文本忽略、双向切换、立即优先出队、暂停不出队。Service **108** 通过，Core 195 / 1 跳过。

未验证：真跑一轮时点「立即」的端到端效果（要花一次模型额度），以及运行中输入框的实际手感；
这两项只到代码路径和接口层。

**尚未落地**：

- 源码过旧时的**自愈模式**（用 Puppet 探测补齐源码）；
- 构建失败时的**自动回退**（目前失败就停在原地，`versions/current.json` 不动，等于没换）；
- 壳（`OpenLoop.exe`）自身的换版：现在只发 A/I，壳要换得重启壳进程，还没纳入这一轮；
- 迭代结果回写到 Loop 会话（现在是通知 + `update-log.jsonl`，没有自动生成待办条目）。


## 16. 待办（2026-11-03 记）

- ~~**长会话稳定性**~~（已跑，见 §14「长会话压测」）：20 轮真模型（`minimax-m3.1-flash`）全过，
  修掉「无限重发」「无限压缩」「system 一轮叠一份」「尾部按条数留」四个问题。
  **仍欠**：稳定的免费模型池——`opencode/*` 与纯 `*-free` 仍在限额，能用的是 EAC 侧的
  `minimax-m3.1-flash`（会调工具）、`stepfun-ai/step-5-preview`、`cohere/north-mini-code:free`（不调工具）。
- ~~**MCP 客户端**~~（已接上，含 stdio）：`mcp: {url, keyEnv|keyFile, timeoutMs}` 走 Streamable HTTP；
  `mcp: {command, args, timeoutMs}` 起本地 stdio 子进程（每行一条 JSON-RPC，id 对不上就跳过）。
  示例见 `samples/plugins/puppet-mcp/`，单测 `McpClientTests`。
- **更新通道的生产者**（**脚本已删除**：2026-11-11 起发布/换版由 I 的 `/api/loop/iteration` 执行，
  见 `docs/PLAN-VERSION-MANAGEMENT.md`；下面保留的是当时用 `scripts/publish-role.ps1` 的验证记录）：
  `scripts/publish-role.ps1` 把某个角色 `dotnet publish` 到
  `versions/<role>/<ver>-<sha8>/`，再 `POST /bus/stage`（加 `-Restart` 才 `POST /bus/restart`）。
  **2026-11-04 在 Windows 复验整链（role = a，Debug 实例）**：
  - 正常换版：`0.1.1` 发布 → stage `ok` → restart 返回 `accepted` → A 退出（code 0）→
    壳拉起 `versions/a/0.1.1-ef57c6e5/OpenLoop.A.exe`（新 pid）→ `current.json` 记 `a.dir` →
    `update-log` 写 `ok` → `/api/sessions` 200；
  - 回滚：把一个目录里的 exe 换成立刻退出的 PE（`whoami.exe` 改名），stage 通过、restart 接受，
    A 新进程起来后 10s 没报到 → `update-log` 写 `rollback`（`did not report within 10s`）→
    壳退回原 exe（`current.json` 不动）→ API 恢复 200；
  - 协议号不符（`protocol: 99`）→ 409 `协议号不一致，两边一起升级`。
  - 注意（历史）：PowerShell 执行策略会挡 `.\scripts\publish-role.ps1`（`PSSecurityException`），
    用 `powershell -ExecutionPolicy Bypass -File scripts\publish-role.ps1 …` 跑，不要改机器策略。
    该脚本已删除，现行入口是 I 的 `/api/loop/iteration`。
  - 注意：换版成功后 `current.json` 存在，之后重启都用 `versions/` 里的产物、不再用 `bin/worker`；
    开发期想回到 Debug 构建就删掉 `versions/current.json` 再重启壳。
  - 未验：`-Role i` 的同类链路；`Prune`（只留 2 份）没有制造第三个版本去观察。

**2026-11-06 · 迭代确认弹框 + 由 I 驱动、壳执行的自更新**

之前「迭代」按钮直接编译登记 A/I，然后 MessageBox 问要不要重启；壳（`OpenLoop.exe`）本身
还得用户手工编译替换。现在一整轮都从 Loop 会话发起、在弹框里确认并看进度。

- 确认框 `IterationForm`：表格列出 **Worker(A) / Loop(I) / 壳** 的「现版本 → 目标版本、动作、说明」
  （动作 = 升版 / 重编 / 不变），下面给 `git status` 文件数、diff 规模、最近提交；按钮「开始迭代 / 取消」。
- 顺序固定：`build` →（壳）`publish shell` → `publish a` → `stage a` → `restart a` →
  等 A **新 pid** 报到 → A 读交接单 `runtime/loop-update.json`，自己 `publish i` / `stage i` / `restart i`
  并等 I 新 pid 报到 → 写 `runtime/loop-update-result.json` → 壳收尾 → 3 秒后重启壳。
  A 与 I 不同时换；I 不能换自己，也不能在运行中替换壳。
- 壳自更新（`IterationRunner.LaunchRestarter` + 生成的临时 `.ps1`）：
  - 只覆盖新壳带的文件，**不再 `robocopy /MIR`**（避免删掉 `source/`、`worker/` 等不相关目录）；
    覆盖前把会被覆盖的旧文件备份到 `versions/shell/rollback-<时间>/`。
  - 新壳在 `OnFormLoad` 写 `runtime/shell-started.json`；脚本最多等 30 秒，没等到（或进程提前退出）
    就从备份还原、写 `runtime/iteration-shell-failed.txt`、再拉起旧壳。
  - 拉起参数 `--loop <工作区> --iteration`；新壳回到原来的 Loop 页（`Startup.Loop`），
    `ShowIterationReportOnStartup` 把报告弹出来，并在有失败标记时改成失败 + 写一步 `restart shell`。
  - 通过 `OPENLOOP_SOURCE` 把源码根带给新进程：重启后 cwd 变成安装目录，否则会对着安装目录里的
    旧克隆迭代（`SourceSync.SourceRoot` 新增该环境变量分支）。
- 失败回退：`IterationRunner.RolesToRollback` 比较迭代前 `current.json` 与当前登记，找出真正换过的
  A/I（旧目录还在），按 I → A 重新 `stage` 旧目录并 `restart`；报告里带 `RolledBack`。
- 报告文本 `ReportText` 同时用于进度框和重启后的结果窗口；`OK/FAIL` 逐步列出。
- 壳版本目录/回退备份会占空间：`PruneShell` 只留最近 3 个壳版本 + 2 份回退（默认参数）。
- 弹框注册为第二个 Puppet 实例 `IterationForm`，可直接读 `PlanText` / `LogText` / `StatusText` 并截图；
  它开着时其它调用要带 `?name=MainForm`（Puppet 多实例规则），关掉后恢复原样。
- 顺带：`dotnet`/`git` 子进程输出改按 UTF-8 解码（原来中文告警会变乱码）；bus `stage`/`restart`
  成功时只记状态码，报告不再塞整段 JSON。

实测（Puppet + 应用内 `CaptureAction`，本机 250% DPI）：
- 确认框渲染正确：`Worker(A)/Loop(I)/壳` 三行，版本列 0.1.0，动作为「重编 · …」，变更摘要可读。
- 完整一轮从点「开始迭代」到新壳弹报告约 40 秒：`build` → `publish shell` → `publish a` →
  `stage a 200` → `restart a 202` → `restart a pid=5292` → `update i … pid=31296 …` →
  `restart ok`（`iteration-restart.log`）→ 新壳 `SelectedTabText = "Loop · OpenLoop"`，
  报告 `成功（壳已重启）`。
- 回退脚本用假 exe（立刻退出）跑过一遍：旧 `OpenLoop.exe` 字节还原、`old.txt` 恢复 `OLD`、
  未被覆盖的 `keep.txt` 保留、失败标记与日志都写入（`RestartScript_rolls_back_when_new_shell_never_reports`）。
- 单测：`PendingQueueTests` 5 条、`IterationRunnerTests` 6 条（含脚本回退）；Service **113** 通过，
  Core 195 / 1 跳过。
- 升版范围不再「工作树一脏就三个都升」：按 `git status` 的路径映射，Core/Service → A+I+壳，
  `src/OpenLoop.A` / `.I` / `.App` 各管自己，`OpenLoop.slnx`/`props`/未知路径保守全升，
  文档、测试、脚本、样本不触发重编；重命名行两边都算，版本号变新时仍然全体升版。
  实测：只改 `src/OpenLoop.App` 时计划为「A 不变 / I 不变 / 壳 重编」。
- 未验：A/I 真失败时的自动回退（要制造「新 A/I 起不来」）；壳重启超过 30 秒的慢启动会被误判回退。
  回退链路本身已用 bus 实测：把 A 切到 `versions/a/probe-*` 副本再 stage 回原 `worker`，
  新 pid 报到且 `current.json.a.dir` 复原（`RolesToRollback` 的判定由单测覆盖）。

**2026-11-07 · 服务型插件启动失败后冷却**

- `LocalServices.BaseUrl` 起子进程时不再持有 `Gate`：`Known()` / 界面刷新不会被 stdout 握手堵满
  一个 `timeoutMs`（这是「列模型卡 1 秒多」的根因）。
- 启动失败后 1 分钟内不再重拉；插件自己的 `service.lock` 没释放时不再每秒刷
  `[ofm] 启动失败：数据目录已有服务在运行`。`Warm` 用独立的 `Warming` 集合去重，
  `AnyStarting` 同时看 `Warming` 与 `Starting`。
- `runtime/plugin-<id>.json` 指向的 pid 已死就删掉，不再当成「已有实例」。
- 未做：删插件自己的锁文件（锁在插件数据目录里，宿主不解析它的私有格式）；锁一直不放时仍需
  手工结束占锁进程。单测 `Failed_start_cools_down_instead_of_relaunching_on_every_call`；
  Service **116** 通过。