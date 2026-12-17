# 阴阳双进程架构 · 设计

> 状态：**已实现**。本文只记设计——为什么拆、拆成什么样、各子系统怎么接、以及取舍与被否方案。
> 逐里程碑的实施记录与实测验收已删除（历史在 git 里）；当前结构见 `docs/ARCHITECTURE.md`，版本规则见 `docs/DESIGN-VERSIONING.md`。
> 与设计的实施偏差记在 §3 末尾。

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

**为什么不上 SignalR**：现有引擎（Puppet.Core 自持的 `Buffer` 响应式 HTTP 引擎）只有 `Buffer` 响应，没有 WebSocket/SSE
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

> 后续设计（已落盘，未换版验证）：Web 宿主与全部设置写迁到壳、所有壳侧写统一经 `SettingsMan`（字段级+跨进程锁+严格重读），见 `docs/DESIGN-WEB-SHELL.md` 与 `docs/DESIGN-SETTINGS.md`。`settings.json` 的唯一写入口现为 `SettingsMan`（壳/设置界面与壳内 Web 端点经补丁写）；下表其余行的写者归属不变。

| 状态 | 唯一写者 | 说明 |
|---|---|---|
| `.openloop/ledger.jsonl`、`defs/`、`eval/` | I | A 不再 `Ledger.Open(...).AppendRun` |
| `.openloop/traces/<T-id>/` | 各自 | trace id 唯一，互不覆盖 |
| `.openloop/spool/*.json` | A 写、I 删 | Worker 运行证据的投递箱；A 跑完 `POST /api/loop/spool/drain`，I 每次演进开始前也 drain 一次，按 run id 幂等 |
| `chats/`（worker） | A | 路径不变 |
| `chats/`（loop） | I | 路径不变，kind 仍为 `loop` |
| `settings.json` | 壳（设置界面与壳内 Web 端点）；全部经 `SettingsMan` 补丁写入 | 字段级更新、跨进程锁、严格重读；Bot 写工作区覆盖层 |
| `bus.key`、`puppet.key`、`web-password.txt` | 首次创建者 | 原子创建，读到即用 |
| `versions/`、`current.json`、`runtime/update*` | **壳** | A/I 只读自己的 `--version-dir` 与提交请求 |
| git 快照 `refs/openloop/<ts>` | 各自 | 引用只增不改，天然无冲突 |

读取激活集：A 每次运行前 `GET /api/loop/activation?workspace=` 拿当前 `AgentPolicy` 与规则文本；
拿不到（I 未起）按现有语义回退（全部关闭 + 提示），不阻塞 Worker。

---

## 6. Web 界面

> 现状（已换版验证，2026-12-17）：Web 宿主迁到壳进程，WinForms 壳与无头壳共用 `WebShellHost`，A/I 不再宿主 Web/设置写，只剩壳宿主；见 `docs/DESIGN-WEB-SHELL.md`。下面「两个宿主」描述的是迁移前已落地的旧实现，已被取代。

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

## 10. 明确不做

- 不实现 Cordis、不追求 dsh 插件 100% 兼容；
- 不引入 SignalR（先量再决定；要升级先走 SSE）；
- 不做 WebSocket/SSE 实时流（轮询够了）；
- 不做跨机器部署/多用户（只保留 loopback + 口令文件的单机远程访问）；
- 不在本轮做 Loop 的「取源码 → 构建 → 发布」（只留 stage/restart）；
- 不做壳的热更新；
- 不新增 NuGet 依赖（HTTP 用现有 `Puppet.Core.Web`）。

---

## 11. 风险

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

## 12. 已拍板（2026-11-01）

1. **名称**：`OpenLoop.A.exe` / `OpenLoop.I.exe` / `OpenLoop.exe`（Windows）/ `OpenLoop`（Linux 壳）。
2. **壳是界面客户端 + 监督者**，不跑 agent；WinForms 从 A 进程移出，A/I 变成纯无头、跨平台。
3. **dsh 兼容只做到「provider/tool 插件 + 一次桥接 spike」**；不实现 Cordis。
4. **Web 用原生 JS、无构建**，A 与 I 共用 `src/OpenLoop.Service/wwwroot/` 这一套静态界面。
5. **批准改写 `CHARTER.md` §12**：把「Worker 与 Loop 同进程时，二进制只能整体替换」改为
   「双进程各自可替换、协议号对齐」；charter 版本 +1，四条不变量与原 §12 的其余规则不动。

实施从 M0 开始；M0 不改任何现有行为。

---

## 13. 外部服务依赖（契约与实测）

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

