# 设计：Web 宿主迁到壳进程（立项）

> 状态：**设计，P1–P4 已落盘并换版验证，P5 已落盘（未换版验证）**（P2 设置写归壳、P3 `wwwroot` 随壳发布、P4 移除 A/I Web 宿主与回退、P5 壳入口与文档同步）。日期：2026-12-17。
> 关联：`docs/DESIGN-DUAL-PROCESS.md`（§6 现状：一套 wwwroot 两个宿主）、`docs/DESIGN-BOT-MODE.md`、`docs/DESIGN-ASSET-OWNERSHIP.md`（§2.1 壳不宿主 Web UI 的旧结论）、`docs/DESIGN-SETTINGS.md`（配置单写入口）、`docs/ARCHITECTURE.md` §13、`charter.md` §1。
> 原则：壳归壳、A/I 归 agent；WinForms 壳与无头壳是同一份壳实现的两种形态，能力可互相替换，差异只在有无界面。

## 1. 问题

现状（2026-12-17 读码）：

| 角色 | 是否起 HTTP / 宿主 Web | 证据 |
|---|---|---|
| WinForms 壳（`OpenLoop.App`） | 只起 Puppet（9090+），不起 Web | `PuppetHost.cs:80-150`；`PuppetHost.IsFree`；无 `WebUiHandler` 引用 |
| 控制台壳（`OpenLoop.Shell`，跨平台） | 不起 HTTP；把浏览器 URL 指向 A | `OpenLoop.Shell/Program.cs:56-68`（打印 `infoA.Bus`）、`:142-209`（Bot 模式只起 A） |
| A（`OpenLoop.A`） | BusHost `19180` 挂 `WebUiHandler` + `WebPuppet` + `SettingsApiHandler` + Worker API + Loop 反代 | `OpenLoop.A/Program.cs:33-39`；`Host/HeadlessStartup.cs:30,52,55-61` |
| I（`OpenLoop.I`） | BusHost `19181` 同样挂 Web + 设置 + Loop API | `OpenLoop.I/Program.cs:68-73`；同一份 `HeadlessStartup` |

由此产生的问题：

1. **角色错位**：Web 页面属于「壳」（界面、配置入口、进程编排），却由 A/I 宿主；所有设置写（`/api/settings`、`/api/image-profile`、模型/上下文副作用）落在 A/I 进程里（写点清单见 `DESIGN-SETTINGS.md` §1）。方向是壳归壳、A/I 归 agent，这与定位冲突。
2. **Bot 配置越界**：`SettingsApiHandler.Save` 无 Bot 判定（`SettingsApiHandler.cs:189-326`，`:324 settings.Save()`）；Bot 的 Web 设置页会写全局 `%APPDATA%\OpenLoop\settings.json`，违反「Bot 不写全局、只写工作区覆盖层」（`MainForm.cs:6070-6080`、`SessionView.cs:2604-2612` 的 WinForms 路径是对的）。
3. **两套壳不对称**：WinForms 壳提供不了 Web 界面；无头壳只能靠 A 提供界面。用户要启用 Web UI 时 WinForms 壳在跑，却还要另起无头壳/依赖 A 的页面。
4. **Puppet 清单跨壳**：`WebPuppet.ShellCredential` 找不到父壳的 B 面发现文件时回落 `found[0]`（`WebPuppet.cs:183-216`）；Bot 壳不起 Puppet（`BotShell.cs:185-187` 只登记空端点），Bot 的 Web 页会显示别的壳的 action 清单。
5. **安全面与版本面**：A/I 端口同时挂业务 API、Web 页面和设置写；`wwwroot` 随 A/I 发布（`VersionGraph.cs:55-59`），壳发布主动剔除 `wwwroot`（`OpenLoop.App.csproj:54-61`），Web 换版绑在后端而非壳。

## 2. 目标与非目标

**目标**

1. 壳进程提供 Web 宿主：静态 `wwwroot` + `/api/*` 路由；WinForms 正式壳、WinForms Bot 壳、无头控制台壳（含 Bot 无头）共用同一份实现，差异只在宿主形态与能力位。
2. 浏览器只认壳的一个端口、一套鉴权（`bus.key`）。会话/演进等业务 API 由壳反向代理到 A/I；**所有 `settings.json` 与工作区覆盖层的写入由壳处理**（接口见 `DESIGN-SETTINGS.md`）。
3. WinForms 壳在场时，由它直接提供 Web 后台，无需另起无头壳（同一台机器正式壳已有单实例 Mutex，`Program.cs:70`）。
4. Bot 形态：无头/Bot 壳起 A + 壳 Web；设置只进 `<workspace>/.openloop/settings.json` 覆盖层。
5. 每个壳独立的 Web 端点；多壳共存不互相覆盖发现信息（按 pid 精确取，同 `shells.json` 的 Puppet 端点口径）。

**非目标**

- 不把 A/I 的会话引擎、工具执行搬进壳；壳仍只做编排、呈现与代理。
- 不做远程/跨机访问（仍 loopback）。
- 不改 Puppet A/B 面协议。
- 不把 A/I 的业务 API（`/api/sessions/*`、`/api/loop/*` 的演进操作）搬进壳；壳只代理。

## 3. 决策与理由

### 3.1 独立 Web 端口，复用 `PuppetWebServer`

- 不把 Web 挂到 Puppet 端口：两者 key 不同（`bus.key` vs `puppet.key`）、端口池与暴露面不同，混在一起会扩大攻击面并让 `limit.puppet_ports` 与 Web 端口耦合。
- 新增端口池：从 `9190` 起（上限/数量可按 `limit.web_ports` 走，默认 100，与 `PuppetHost.PortCount` 同形）。壳在池里取空端口，启动失败记日志降级（不影响界面与监管）。
- 复用 `Puppet.Core.Web.PuppetWebServer`（壳已在用，避免引入新 HTTP 栈）；壳进程内起独立实例。
- 发现：
  - `%APPDATA%\OpenLoop\runtime\web.endpoint`：默认壳的 `host:port`（与 `puppet.endpoint` 同形，多壳时最后写者覆盖，只用于「打开默认 Web」）；
  - `runtime/shells.json` 的 `Entry` 增 `WebEndpoint` 字段：按 pid 精确路由多壳（正式壳 + Bot 壳）。

### 3.2 路由表（壳内）

| 路径 | 壳内处理 | 去向 |
|---|---|---|
| `/`、静态资源 | `WebUiHandler`（`wwwroot`） | — |
| `/api/capabilities` | 壳聚合：`worker`（A 在线）、`loop`（I 在线）、`workspace`、`bot/botWorkspace/botName`、`browserIdle` | — |
| `/api/settings*` | `SettingsApiHandler`（本地执行，走 `SettingsStore`） | — |
| `/api/puppet/*` | `WebPuppet`（页面状态/截图/清单：本壳 Puppet hub；无 Puppet 的壳返回空清单） | — |
| `/api/image-profile`、模型选择（记 `RecentModels`）、上下文上限（`ModelProps`）、`/api/loop/auto`（`AutoEvolve`） | **壳先落 Settings**，再转发动作 | 对应 A 或 I |
| `/api/sessions*`、`/api/models`、`/api/loopapps*` | 代理（加 `X-OpenLoop-Key`，透传方法/query/body/Content-Type） | A（`RuntimeInfo` 发现的 19180） |
| `/api/loop/*`（除上列设置副作用） | 代理 | I（19181） |
| 其余 `/api/*` | 404 JSON | — |

要点：

- **鉴权**：浏览器 → 壳用 `BusAuth.IsAuthorized(req, busKey, allowCookie: true)`（同一套 `openloop_key` Cookie，沿用 `WebShellHost` 内 `BusAuth`）；壳 → A/I 显式加 `X-OpenLoop-Key` 头（`ApiProxyHandler.cs`），**不透传 Cookie**。
- **代理实现**：通用 `ApiProxyHandler(key, prefix, targetResolver)`（`Web/ApiProxyHandler.cs`）；P4 已删除 A 的 `LoopProxyHandler`，`/api/loop/*` 只由壳代理。
- **副作用归壳**：上述设置副作用端点由壳截获并先走 `SettingsMan` 写入（详见 `DESIGN-SETTINGS.md` §4/§5），再转发；A/I 的对应 handler 在稳态下线，过渡期仅在「无活壳 Web」时保留。
- A/I 未就绪时返回 503 JSON（与已删除的 `LoopProxyHandler` 同结构，现由 `ApiProxyHandler` 产生），不假装成功。

### 3.3 三种壳形态共用一份宿主

| 壳形态 | 拉起 | Web 宿主 | capabilities | 设置落点 |
|---|---|---|---|---|
| WinForms 正式壳 | A + I | 有（`WebShellHost`，与 `PuppetHost` 并列启动） | `worker:true, loop:true` | 全局 `settings.json` |
| WinForms Bot 壳 | 只 A（`BotShell.cs:155-166`） | 有（同一 `WebShellHost`） | `worker:true, loop:false, bot:true` | 工作区覆盖层 |
| 控制台壳（正式） | A + I（`OpenLoop.Shell/Program.cs:56-59`） | 有（同一 `WebShellHost`，无 WinForms 依赖） | 同正式 | 全局 |
| 控制台壳 `-BotMode` | 只 A（`Shell/Program.cs:142-209`） | 有（同一 `WebShellHost`） | `bot:true` | 工作区覆盖层 |

「无头壳 = WinForms 壳的无界面子集」体现在：两者都用 `WebShellHost`，只是 WinForms 壳多一个主窗体与 Puppet 的 WinForms 实例，控制台壳只是打印 URL 与等退出信号；进程监管都在 `Supervisor`。

### 3.4 静态资产归属（决策变更）

- 旧结论（`DESIGN-ASSET-OWNERSHIP.md` §2.1）是「壳不宿主 Web UI，wwwroot 随 A/I」；本立项**改变该决策**：Web 宿主在壳，`wwwroot` 必须随壳发布。
- 实施：删除 `OpenLoop.App.csproj:54-61` 的 `DropShellWwwRoot`；`OpenLoop.Shell` 发布同带；`AppPaths.WwwRoot` 语义不变（exe 同目录 `wwwroot/`）。
- 版本图：`wwwroot` 的上游从 `[a,i]` 改为 `[shell]`（`VersionGraph.cs:55-59`）。**过渡期**（A/I 还保留 Web 回退）用双上游 `[shell, a, i]`，等 A/I 移除 Web 宿主后再收敛为 `[shell]`，否则过渡期改 wwwroot 不会强制壳升版。
- 同步更新 `DESIGN-ASSET-OWNERSHIP.md` 的 §2.1/§4 结论与 `IterationRunner` 资产/发布步骤。

### 3.5 壳切换与多壳发现

- 换壳交接（`ShellHandoff`）：旧壳退出、新壳启动期间 Web 不可用（秒级），新壳重新取端口写 `web.endpoint` 与 `shells.json`。旧壳退出前 `ShellRegistry.Unregister()` 摘自己那条（已有）。
- 正式壳单实例（`Program.cs:70`）；控制台壳目前没有单实例 Mutex——同一机器可开多个控制台壳，由端口池错开并按 pid 区分，文档写明，不新增假设。
- `web.endpoint` 只有一份，会被多壳覆盖（同 `puppet.endpoint` 已知问题）；精确取用一律读 `shells.json` 按 pid，不依赖单文件。

### 3.6 过渡与兼容（旧二进制组合，P4 已结束过渡）

发布顺序是「先发布壳产物（不重启）→ 换 A → A 换 I → 壳自我重启」（`charter.md` 迭代顺序、`IterationRunner`）。P3 换版后壳已自带 Web 宿主与 `wwwroot`；P4 已落盘移除 A/I 的 `WebUiHandler` / `SettingsApiHandler` / Web 回退与 `wwwroot` 副本（保留 `WebPuppet` 本体供 `/agent/*`，A/I 业务 API 不再认 `openloop_key` Cookie）。P4 换版前运行的旧 A/I 仍按旧实现提供回退；换版后的新 A/I 端口只保留 bus 与业务 API。

## 4. 接口与数据契约

- `runtime/web.endpoint`：`host:port`。
- `runtime/shells.json` `Entry` 增 `WebEndpoint`（空 = 该壳不提供 Web）。
- `WebShellHost`（`OpenLoop.Service/Web/WebShellHost.cs`，无 WinForms 依赖）：`Start()`、`Stop()`、`Endpoint`、`bool Handle(WebRequest)`；构造参数含 `WebShellMode`（Formal / Bot + workspace/name）。
- capabilities 字段沿用现有：`worker/loop/workspace/bot/botWorkspace/botName/browserIdle`（`WorkerApiHandler.cs:41-52`），由壳按本进程形态与 A/I 存活聚合。

## 5. 实现要点

- 新增 `WebShellHost`：持 `PuppetWebServer` + `WebUiHandler` + `SettingsApiHandler` + `WebPuppet` + `ApiProxyHandler` + capabilities handler；端口从 `9190+` 池取。
- 壳侧启动点：`MainForm.Load` 中 `PuppetHost.Start(this)`（`MainForm.cs:2383`）之后并列 `WebShellHost.Start`；`BotShell.RunBot`；`OpenLoop.Shell.Program.Main` 两条路径（正式与 Bot）。
- 壳退出：`MainForm` 关闭（`PuppetHost.Stop` 同位）、`BotShell` finally、控制台壳 `ProcessExit`/SIGTERM 处 `Stop()` 并清 `web.endpoint`（仅清自己的）。
- `WebPuppet` 在壳内与 WinForms Puppet 共存：`PuppetUiActions.CaptureResolver` 是单槽（`Puppet.Core/AppAgent/PuppetUiActions.cs:154`），`WebPuppet.Start` 直接覆盖（`WebPuppet.cs:43-45`），会抹掉 `WinFormsPuppetUiActions` 设置的 resolver（`Puppet.Core.WinForms/WinFormsPuppetUiActions.cs:34`）。改为链式：`WebPuppet` 保存旧 resolver，自己不是目标实例时回退调用旧的（或改 PuppetCore 为多播；改组件需同轮升版，最小是应用侧包装）。
- `WebPuppet.ShellManifest()`：壳自己宿主 Web 时直接读本进程 Puppet hub（`PuppetBridge.LocalHub` 或壳的 AppAgentRuntime）；无 Puppet 的壳（Bot/控制台）返回空清单，**不再**按 pid 翻 B 面发现文件回落别的壳。
- `SettingsApiHandler` 迁到壳后：按壳形态注入 settings 作用域（全局 vs Bot 工作区覆盖层），见 `DESIGN-SETTINGS.md`。
- 静态资源：删 `DropShellWwwRoot`；确认控制台壳发布产物同样带 `wwwroot/`（实测）。
- 壳内「在浏览器打开」入口：WinForms 壳菜单/按钮用 `web.endpoint` + `?key=<bus.key>` 打开（key 不进日志；已有同款 `?key=` 换 Cookie 机制 `WebUiHandler.cs:36-48`）。

## 6. 可行性核查：漏洞与冲突（2026-12-17 读码实测）

- **C1 Bot Web 写全局配置**：`SettingsApiHandler.Save`（`:189-326`，`:324`）无 Bot 判定。迁壳后必须按壳形态写「工作区覆盖层」而不是全局；否则迁移只是把越界写入从 A 搬到壳。已单列 finding。
- **C2 Puppet 清单跨壳**：`WebPuppet.ShellCredential`（`WebPuppet.cs:183-216`）在父壳无 B 面发现文件时回落 `found[0]`，Bot 的 A（`--parent` 是 Bot 壳，Bot 不起 Puppet）会取到正式壳的清单；迁壳后改本进程 hub/空清单。已单列 finding。
- **C3 CaptureResolver 单槽**：见 §5，窗口壳内两个 Puppet 实例（`MainForm` 与 `WebUi`）会互相覆盖截图能力；必须在 P1 一起做链式包装并测试。
- **C4 资产版本拓扑**：`wwwroot` 上游改 `shell` 前，过渡期须保留双上游 `[shell, a, i]`，否则 A/I 回退页的资产变更不触发壳升版；A/I 移除 Web 后再收敛。
- **C5 多壳发现文件**：`web.endpoint` 单文件语义与 `puppet.endpoint` 相同，不能做精确路由；精确路由只走 `shells.json` 的 `WebEndpoint`。
- **C6 控制台壳无 WinForms**：`PuppetHost` 属 `OpenLoop.App` 且依赖 `Puppet.Core.WinForms` / WinForms 控件（`PuppetHost.cs:5-6,107-110`）；`WebShellHost` 必须只依赖 `Service` + `Puppet.Core`（不含 WinForms），控制台壳的 `/api/puppet/actions` 返回空清单。
- **C7 鉴权边界**：壳 Web 用 `bus.key`；壳代理到 A/I 只加 `X-OpenLoop-Key`，不透传 Cookie；A/I 的 `BusAuth` 对 `allowCookie` 的调用点（`WorkerApiHandler`/`LoopApiHandler`）在移除 Web 宿主后应改为不认 Cookie。过渡期保持现状。
- **C8 `/api/image-profile` 双路径**：A 的 `WorkerApiHandler.cs:56-64` 与壳新增 handler 同路径；稳态下壳截获，A 侧仅在无活壳 Web 时响应（或迁壳后从 A 移除），避免同一动作两条写路径。
- **C9 LoopApiHandler 的其它写**：`mode/evolve/iteration/rule/rollback` 等写工作区/harness/二进制，不是设置配置，仍由 I 执行、壳只代理；只把 `AutoEvolve`（`/api/loop/auto`）、上下文上限（`LoopApiHandler.cs:648`）、`RecordRecent`（`:938`）这些设置项迁到壳。`LoopApiHandler.cs:241` 写 `AutoEvolve` 若保留在 I，也走 `SettingsStore.Update`（过渡期安全），稳态下线。
- **C10 `SettingsApiHandler` 的可移植性**：依赖 `OpenCodeHub`、`DshAcpHub`、`PluginCatalog`、`PluginStore`、`SkillCatalog`、`TokenSavingStats`、`LedgerCleanup` 与 `loop.SetSkillAsync`（`SettingsApiHandler.cs:4-12,445,484`）；均在 Service/Core，壳已引用 Service，`LoopApiClient` 壳已用（`LoopView.Remote.cs`）；无 WinForms 依赖，可在壳执行。
- **C11 代理缓冲语义**：`PuppetWebServer` 的 `WebRequest.Response.Buffer` 是整块 `byte[]`（`ApiProxyHandler.cs`），代理读完整响应再回写；大响应占内存，SSE/流式不支持。现有 Web 前端全是短轮询/JSON（`app.js` 轮询 + `fetch`），够用；`/api/sessions` 大表是摘要模式，可接受。列为已知限制。
- **C12 `wwwroot` 传递**：`OpenLoop.Assets.WwwRoot.csproj:18-22` 用 `CopyToOutputDirectory` 经 `OpenLoop.Service` 传递到壳的构建输出；壳发布产物目前被 `DropShellWwwRoot` 删掉（`OpenLoop.App.csproj:54-61`）。删除该 target 即可得到 `wwwroot/`；控制台壳的发布需实测产物含 `wwwroot/`。
- **C13 静态页里的 `?key=` 泄露面**：壳 Web 的 URL 带 `bus.key` 会进浏览器历史；沿用现有 Cookie 交换后，壳 UI 可用一次性的打开动作（`OpenShellBrowser` 这类 Puppet 动作）或由用户复制；文档注明不要贴日志。现状 A 同款（`WebUiHandler.cs:36-48`），不新增风险，只是迁移时保持。
- **C14 壳重启/交接窗口**：换壳时旧壳停 Web、新壳起新端口；期间页面 503/连接失败，前端短轮询会自动恢复；`web.endpoint` 更新后用户刷新即可。无历史会话丢失（会话在 A/I 内存/索引，不在壳）。
- **C15 Bot 无头壳的租约**：`RunBotHeadless` 取得 `WorkspaceLease`（`Shell/Program.cs:152-159`）；迁 Web 到壳后租约用途不变（仍拦第二个 Bot），不因壳新增 Web 宿主改变租约口径（`charter.md` §1）。

## 7. 落地顺序（每步可独立验证）

| 阶段 | 内容 | 验证 |
|---|---|---|
| P1 | `WebShellHost` 只读代理：静态页 + capabilities + `/api/sessions*`、`/api/loop/*` 代理；设置写暂留 A/I；链式 `CaptureResolver` | 壳打印地址并起端口；浏览器打开能列会话/发消息；A 未起返回 503；WinForms Puppet 截图与 Web 页面截图并存 |
| P2（已实现，未换版验证） | 设置写归壳：`/api/settings*`、`/api/image-profile`、模型/上下文/auto 副作用由壳处理，A/I 仅无活壳 Web 时回退；Bot 作用域走覆盖层 | Bot Web 改设置只动 `.openloop/settings.json`；全局 settings mtime 不变；并发改不丢（`DESIGN-SETTINGS` 测试） |
| P3（已换版验证） | 资产与版本：删 `DropShellWwwRoot` → 壳发布带 `wwwroot/`；安装根实测有 `wwwroot`、`/?key=` 200 | 壳发布目录含 `wwwroot/` |
| P4（已换版验证） | 清理：A/I 移除 `WebUiHandler`/`SettingsApiHandler`/Web 回退与 `wwwroot` 引用（`WebPuppet` 保留为 `/agent/*` Puppet 本体，仅删 Web 门面）；`LoopProxyHandler` 删除、统一用 `ApiProxyHandler`；版本图 `wwwroot` upstream 收敛 `[shell]`；A/I 业务 API 不再认 `openloop_key` Cookie | A/I 端口不再响应 `/` 与 `/api/settings`；`/api/loop/*` 由壳代理 |
| P5（已落盘，待换版验证） | 壳入口体验：WinForms 主菜单「在浏览器打开」「复制 Web 地址」（`MainForm` 用 `web.endpoint` + `?key=<bus.key>`）、端口池占满时提示、文档同步（`ARCHITECTURE.md` §13、`DESIGN-DUAL-PROCESS.md` §6 注明现状被取代） | 人工打开 URL 可用；文档复核 |

## 8. 测试清单

1. 静态页与 capabilities：正式 / Bot / 控制台 / 控制台 Bot 四种形态字段正确。
2. 代理：A/I 未起 503；已起时 GET/POST/query/body/Content-Type 透传正确；Cookie 不透传；`X-OpenLoop-Key` 加上；路径前缀不串（`/api/sessions` 不误转 I）。
3. 设置副作用（已实现）：模型选择记 `RecentModels`；上下文上限写 `ModelProps`；生图档位写 `ImageProfile`；auto 开关写 `AutoEvolve`；在壳进程观测文件变化。`WebShellHostTests` 覆盖生图/上下文/auto。
4. 回退已移除（P4）：A/I 不再挂 Web UI 与设置 handler；`SettingsWrites` 的活壳跳过保留（壳内副作用仍优先）。壳退出/无 Web 时设置只由壳 UI 与直接 bus API 写。
5. Bot 作用域（已实现）：Bot 壳（含无头 Bot）保存设置只写工作区覆盖层；全局 `settings.json` 不变。Bot 壳不写 `AutoEvolve`/`RecentModels`，`WebShellHostTests` 覆盖。
6. Puppet 共存：壳内 `PuppetUiActions.CaptureResolver` 对 `MainForm`（WinForms 控件）与 `WebUi`（页面截图）都解析成功；Web 页 `/api/puppet/actions` 返回本壳清单，Bot/控制台返回空清单。
7. 多壳：正式壳 + Bot 壳同时在场，`shells.json` 两条 `WebEndpoint` 不同，各自页面可访问；`web.endpoint` 指向活壳。
8. 资产：壳 Release 发布目录含 `wwwroot/index.html`、`app.js`、`style.css`；控制台壳发布同。
9. 版本图（P4 后）：改 `wwwroot` 内容只触发 shell 升版，不再牵动 A/I。
10. 换壳窗口：shell 重启时 Web 端口变更、旧端点失效、新端点可用，页面短轮询恢复。
11. A/I bus 端口：`/` 与 `/api/settings` 应 404；`/agent/*` Puppet 仍可用；业务 API 只认 `X-OpenLoop-Key` 头（不再认 `openloop_key` Cookie）。

## 9. 已知限制

- 换壳窗口秒级不可用（不影响 A/I 会话）。
- 控制台壳无单实例锁（现状），多壳靠端口池隔离。
- 代理为缓冲式，不支持流式/SSE 与大响应分块。
- A/I 不再宿主 Web/设置/回退（P4 已落盘）；`WebPuppet` 本体保留在 A/I 提供 `/agent/*` Puppet 通道。
- 不做远程/跨机 Web；不改变 Puppet 协议。
