# OpenLoop 架构总览

> 本文描述**当前实现**的模块划分、数据流与各子系统怎么接，供动手改代码前看结构。
> 以代码为准：结构与代码不一致时改本文，不要反过来迁就文档。
> 关系：**本文 = 全局架构总览**；`docs/DESIGN-*.md` = 单题设计取舍；`docs/PLAN-*.md` = 里程碑与进度；
> `docs/CONFORMANCE.md` = 语言中性契约；`charter.md` = 不可推断的架构与流程约束。
> 引用方向单向：本文与 PLAN 指向 DESIGN 与 CONFORMANCE，反向不引。历史验收记录在 PLAN 里，本文不复述。
> 子系统索引见文末 §22：每个子系统的入口类/文件与对应设计文档。

---

## 1. 系统形状

OpenLoop 是**一个壳拉起两个 agent 进程**的自演进设施：

- **壳**（`OpenLoop.App` WinForms / `OpenLoop.Shell` 跨平台 CLI）：唯一的进程编排者——拉起与监督 A/I、版本 stage / 重启 / 回滚、以及界面。Bot 壳（`-BotMode`）是同一份壳的另一种启动形态，只拉 A、单会话。
- **Worker（A）**：面向用户干活的 agent 进程——会话、工具、审批、流式输出、trace，同时提供 Web 界面与 `/api/*`。
- **Loop（I）**：OpenLoop 自己的 Worker——开发维护源码、编排二进制迭代、观察真实使用来演进工作区 Harness。

角色权限边界与不可推断的约束在 `charter.md` §1/§2；本文只讲「这些角色在代码里长什么样、怎么接起来」。

---

## 2. 仓库与项目布局

实际解决方案（`OpenLoop.slnx`）：

```
src/
  OpenLoop.Core/            net10.0，仅 BCL：agent 循环、工具、护栏、账本、skills、trace、安全
  OpenLoop.Service/         编排层：Worker/Loop 宿主、Web/API、版本、存储、插件、Bus
  OpenLoop.App/             WinForms 壳（含 WebView2 侧栏、TargetPane、LoopApp）
  OpenLoop.Shell/           跨平台 CLI 壳
  OpenLoop.Shell.Common/    壳共用层（Supervisor 等）
  OpenLoop.A/               Worker 可执行文件
  OpenLoop.I/               Loop 可执行文件
  OpenLoop.Assets/          可迭代资产库：wwwroot / openui / tcf（各有 csproj 与版本号）
tests/
  OpenLoop.Core.Tests / OpenLoop.Service.Tests / OpenLoop.App.Tests
```

组件仓库与源码根同级，走 `ProjectReference`：`../ChatFlow`、`../PuppetCore`、`../FastColoredTextBox`；
版本与来源登记在 `components.json`。安装布局由启动同步克隆到 `<安装根>/src/`，两种布局等效，路径由 `SourceSync` 解析。

**依赖方向**

```
A / I ──▶ Service ──▶ Core
             │        └─▶ Puppet.Core
App / Shell ─┴─▶ Shell.Common ─▶ Service
App ─▶ ChatFlow ─▶ Vax-FCTB
```

约束：`Core` 不引用 WinForms、不依赖 UI；`ChatFlow` 不引用 `Core`，只做对话控件。
版本图（PuppetCore → Service → {shellcommon, a, i}、Core → Service、ChatFlow → shell、三资产节点）与指纹级联见 `docs/DESIGN-VERSIONING.md`。

---

## 3. 数据流：一轮任务

```
用户输入（壳 / Web / API）
 → 宿主开一轮：TraceWriter 开 .openloop/traces/T-<时间>-<随机>/
 → ToolRegistry 按角色装配工具（Core 通用 + 角色 extra）
 → SystemPromptBuilder 生成 system（模板 + 规则 + AGENTS.md + appendix）
 → AgentLoop.RunAsync → AgentStateMachine 反复 StepAsync → Apply
      OnStep / OnToolStart → 壳侧 ChatTurn（工具行、思考区、状态）
      流式 delta          → ChatFlow.UpdateStreamingMessage（250ms 合并重建）
 → 收敛 / 预算耗尽 / 用户停止 / 护栏停机
 → 落 run.json / messages.jsonl / steps.jsonl / final.md；run 证据进账本
```

**状态机管线**（`AgentPipeline`）：工具执行 → 进度护栏 → 步数预算 → 回答护栏 → 软停止 → 上下文压缩 → 推理。
停机语义：`BudgetExhausted` / `StoppedByUser` / `StoppedByGuard`，宿主映射为 `budget` / `stopped` / `ok`——
护栏停机不再记成 `ok`。`AgentLoop.RunAsync` 只是便捷驱动，`CreateState/CreateContext/CreateMachine` + `StepAsync/Apply`
可逐步驱动，宿主能把 `Messages`/`Pending*` 落盘后续跑。

审批：探索护栏达阈值返回 `Yielded`，`ConfirmContinue` 存在时由驱动方询问后继续，否则交回调用方。

---

## 4. 工具与护栏

**工具装配**（`ToolRegistry`）：`Workspace()` 给 Worker、`Loop()` 给 Loop，各自 = 通用集 + 角色 extra。

| 工具 | 只读 | 说明 |
|---|---|---|
| `ReadFile` / `ListDir` / `Grep` | 是 | 工作区读取、列目录、搜索 |
| `WriteFile` / `EditFile` | 否 | 写文件与按区段编辑 |
| `Shell` | 否 | `argv` 数组、不经 shell，带审批与命令策略 |
| `WebFetch` | 是 | 按设置模式提供，只读网页正文 |
| `ReadSkill` / `RunSkillScript` | 只读 / 否 | 有激活技能时追加，脚本需审批 |

按角色追加（`WorkerSessionService.cs:229-247` / `LoopSessionHost.Run.cs:837-862`）：两侧共有 `Puppet`、协作
（`CollabStart`/`CollabMonitor`/`ReadSession`，Bot 会话不给）、`LoopApp`、`AskUser`（锚在本会话最后一轮）、
`ImageGenerate`/`ImageEdit`、`ImageRow`、插件工具与 MCP 工具；Worker 另有 `RecordFinding`/`RecordRegression`/
`ReportHost`/`ManageSkill`（本工作区技能库），
Loop 另有 `ReadEvidence`/`MarkFinding`/`SelfHealSources`/`ManageSkill`（可管全局技能库）。
（生图工具实现在 `Media/ImageTools.cs`；壳内 Loop 的 `ReadSession` 换成读壳内存的 `SessionMemoryTool`。）

**护栏**（`AgentPolicy`，从工作区激活集加载）：重复调用、探索/停滞、失败复焦、步数检查点、谎报/承诺、
参数自愈、格式重试、连接重试、免费额度、静默自愈等，见 `src/OpenLoop.Core/Agent/AgentPolicy.cs`。
**未出现在激活集里的护栏默认关闭**——这就是「收窄」。

**工具挂钩**（全局安装的 hooks 扩展，`hook.<id>` 特征激活后接入）：常驻子进程，每次工具调用前发 `before`、后发 `after`，可换参数 / 拒绝 /
换回填文本。契约 `IToolHook`（Core），实现 `ProcessToolHook`（Service），插入点 `AgentSteps.ExecuteWithHooksAsync`
——**唯一**执行入口，串行与并行批次、参数自动修复重试都走它。挂钩只能收紧：工具名只读、换过的参数照样进
`WorkspaceScope` 与审批、换过的文本照样过 `ToolText.Clip`、`Pending`/附件原样保留；异常或超时一律放行，
崩一次重起、再崩摘掉。Worker 与 Loop 开轮都按激活集装载（`WorkerSessionService` / `LoopSessionHost.Run`），没激活的不接（见 `AGENTS.2.md` §6）。

---

## 5. 存储与证据

`.openloop/` 是跨实现交换证据的基础，数据契约见 `docs/CONFORMANCE.md` §4：

```
<workspace>/.openloop/
  ledger.jsonl        版本、采纳、裁决的追加记录
  defs/vN.json        每次激活快照（特征引用 + 该版阈值覆盖）
  traces/T-*/         每次运行：run.json / messages.jsonl / steps.jsonl / final.md
  loop/findings.jsonl 尚未处置的观察（F- 普通 / V- 回归核验 / S- 安全审查）
  loop/triage.jsonl   分诊与处置状态（追加式，按 id 取最后一条）
  loop/dispatch/      源码类 findings 的派单批次
  loop/harness.json   Harness 生效方式（direct / eval）
  eval/tasks|runs|candidates
  prompts/system.md   工作区系统提示词模板
  tmp/                临时产物（gitignore）
```

`.openloop/` 与 `%APPDATA%\OpenLoop` 的状态文件**不进源码仓库**（`.gitignore` 忽略整个 `.openloop/`）；它们的版本保护另走一份独立的本地 git 历史（gitdir 在 `%LOCALAPPDATA%\OpenLoop\state-git`，只收索引/账本/配置白名单，不收会话正文与 trace），见 `docs/DESIGN-STATE-HISTORY.md`（P1–P4 已落盘，待换版验证）。

`trace.run.json` 的 `systemPrompt.sha256/chars` 记系统提示指纹（不落原文），`binary` 记运行版本——
用于区分「提示词变了」还是「二进制变了」。`AgentRunResult.Guards` 记各护栏命中次数，写入 `run.json` 的 `guards`
字段，只用于评估，不参与决策。

---

## 6. 会话与进程

**会话类型**：Worker（跑在 A）、Loop（跑在 I）、Bot（跑在 A，`mode=bot`，Worker 的真子集）。

**会话状态归属**：会话表、轮次循环、快照投影都在 A/I 的宿主里（`WorkerSessionHost` / `LoopSessionHost`），
壳只做轮询视图。索引下沉到 `ChatHistory`，壳每 3 秒同步 A 的会话，网页/API 建的会话也会出现在壳里。

**壳内不跑 Agent**：Loop 的本地回落运行时已退役（见 `docs/AUDIT-PARITY.md`），I 不可达时发送明确报错、消息留队列。

**跨进程读会话**：`LoopSessionHost.ReadSession` 经 `WorkerSessionReader` 先读 A 的 `/api/sessions` 实时快照，
A 不在线或超时（10 秒）才退回 `chats/index.json` + 对话文件。

**进程与端口**：壳无 HTTP（纯客户端，Puppet 走 `9090+`）；A 在 `127.0.0.1:19180`、I 在 `127.0.0.1:19181`，
两者的 bus 端口同时挂 `/agent/*`（Puppet 默认启用，进程内 `WebPuppet`）。鉴权 `%APPDATA%\OpenLoop\bus.key`
或 `~/.config/openloop/bus.key`，请求头 `X-OpenLoop-Key`；浏览器走 `?key=` 换 HttpOnly Cookie。

**进程内 Puppet 与端口同路径**：`PuppetWebServer.ProcessWebRequest` 是唯一分发瀑布，`PuppetHub` 只是 typed 门面；
`target=self` 直调进程内 Hub，对端照常走端口——不存在第二套执行器。

---

## 7. 安全边界

跨平台、全部在 Core，不依赖 WinForms：

- **不经 shell**：`Shell` 只接受 `argv: string[]`；旧的 `command` 字符串直接报错。可执行文件与参数分开传递（`ProcessStartInfo.ArgumentList`）。
- **路径牢笼**：`WorkspaceScope` 先解析 symlink/junction（`ResolveLinkTarget`，最深已存在祖先 + 拼回尾部），再按平台比较大小写（Windows/macOS 忽略，Linux 敏感）。
- **环境白名单**：`ChildEnvironment` 只放行 PATH/TEMP/HOME/LANG 等，API Key 等敏感变量不进子进程。
- **命令策略**：`CommandPolicy` 分 Safe/Risky/Denied。Denied（`rm -rf /`、`format`、`shutdown`、`dd of=/dev/*`）直接拒绝；Risky（shell 解释器、`git reset --hard`、`git clean -f`、`git push`、包管理器安装、`rm/del`、`curl/wget`、`taskkill/reg/sc/net`）经 `Func<CommandRequest,bool>` 审批，无审批通道即失败。
- **快照**：任务开始前用临时索引 `git add -A` + `git write-tree` 记录整个工作树（已跟踪 + 未被 `.gitignore` 忽略的未跟踪文件），`refs/openloop/<时间戳>` 钉住 tree 对象，不触碰真实索引/工作区/分支；`Snapshots.Restore` 恢复内容并删除快照之后新建的文件（忽略文件不动），是显式回滚入口。
- **资源**：超时（1–600s，杀进程树）、工具结果截断（2000 行 / 51200 字节，见 `ToolText.ModelBytes` / `ModelLines`；`limit.tool_result` 按工作区调字节上限，Puppet 响应另有 `limit.puppet_result`）。

测试：`tests/OpenLoop.Core.Tests/SafetyTests.cs`、`SnapshotsTests.cs`。
未做（P1）：Linux 的 bubblewrap/Landlock、Windows 的低完整性令牌/AppContainer、出网限制、内存上限。

---

## 8. 明确不做

- 不引入需要完整 IDE 级沙箱的重型依赖；上面的 P1 清单仍未做。
- 不自造主题框架；自定义绘制控件与第三方 UI 包不引入，用 AntdUI 现成主题。
- VeniceMan 改造（M1.5）未做。
- 不做多 provider 抽象之外的特化：只对 OpenAI 兼容端点 + opencode / dsh 两类本地服务做发现。

---

## 9. 流式与压缩的两道闸

- **流式**：单次静默 90 秒（`StreamIdleTimeout`）重发；连续 3 次停滞（含首包无响应）判这一轮失败，
  避免界面永远停在「运行中」。上游把错误塞进 200 的 SSE 帧时按同一套计数，用尽后柔性收尾并保留已执行步骤。
- **压缩**：只有估算 token 真的下降才替换消息。尾部消息自己就超阈值时不再压缩，否则状态机会一直重入压缩、每圈打一次模型。

---

## 10. 配置与密钥

`%APPDATA%\OpenLoop\settings.json`：provider 列表（地址 / 密钥 / 模型）、默认模型、工作区、完全许可等。
密钥用 `ProtectedData.Protect(..., CurrentUser)`；键为空时回退环境变量 `OPENROUTER_API_KEY` / `OPENAI_API_KEY`。
工作区级覆盖在 `WorkspaceSettings`（只覆盖模型/强度/权限开关等运行参数，**不存密钥**）。

配置写入统一经 `SettingsMan`（字段级补丁 + 跨进程锁 + 严格重读，见 `docs/DESIGN-SETTINGS.md`）；壳、设置界面与壳内 Web 端点是其调用方。`AppSettings.Save()` / `WorkspaceSettings.Save()` 已无调用点，公开入口待 S4 清理。配置写者归属见 `docs/DESIGN-WEB-SHELL.md`。

对话历史按工作目录分文件存 `%APPDATA%\OpenLoop\chats\`（不进工作区）。Puppet key 在 `%APPDATA%\OpenLoop\puppet.key`。

---

## 11. 更新与换版

发布与换版由 I 执行（`/api/loop/iteration` → `versions/<role>/<ver>-<contentSha8>` → stage），不再有发布脚本：
`POST /bus/stage`（只校验登记）+ `POST /bus/restart`（忙 409）+ 壳侧 `ApplyUpdate` / 回滚。
顺序固定：全量构建 → 发布壳产物 → 换 A → A 启动后更新 I → 最后壳交接重启。版本规则见 `docs/DESIGN-VERSIONING.md`。

### 11.1 命令行恢复（界面起不来时）

壳的命令行有两个恢复开关，走 `Service/Shell/RecoveryCli.cs`，在 `OpenLoop.App/Program.cs` 与
`OpenLoop.Shell/Program.cs` 的入口最前段（helpers 之后、窗体与单实例 Mutex 之前）分支返回——
**不建窗体、不进消息循环、不启动 Supervisor**，这正是「WinForms 起不来就够不到『关于』窗口」的出路：

| 参数 | 行为 |
| --- | --- |
| `--recover-rollback` | 按 `versions/previous.json` 把 A/I 退回上一版本：停掉在跑的实例 → 存档装回 `backends\` → 重新登记 → `VersionState.Forget`。没有任何可退的存档时退出码 1。 |
| `--recover-latest` | 先 `SourceSync.PullLatestAsync`（GitHub → Gitee 强制对齐官方源码），再编译、发布 A 与 I、装进 `backends\`、发布壳并交 `LaunchRestarter` 交接重启；壳起不来时仍可用旧壳。 |

两者共用：已有一个壳在跑（`OpenLoop.Shell` 互斥体被占）就拒绝（退出码 2，先结束那个壳）；
每个动作都写 `runtime\recovery-last.txt`（WinExe 从 cmd 启动时 `AttachConsole` 也打一份，否则什么都没输出）。

---

## 12. 模型与推理通道

- **接口**：`IReasoner`（`src/OpenLoop.Core/Reasoning/IReasoner.cs`）——一次补全返回正文、推理通道文本、usage、原生工具调用与历史消息；可选 `IStreamingReasoner`。
- **实现**：`OpenAiCompatibleReasoner`（通用 OpenAI 兼容 SSE）、`ProcessReasoner`（外部进程）、`DshAcpReasoner`（`Acp/`，dsh 本地服务）、`OpenCodeReasoner` + `OpenCodeClient`/`NativeBackground`（`OpenCode/`，opencode v2 本地服务，带 stall budget）。
- **选择**：`Service/Models/Reasoners.cs` 按模型 id 选通道——插件贡献 → `opencode/*` → 其余 OpenAI 兼容。
- **目录与 provider**：`ProviderCatalog` / `ModelCatalog` / `OpenRouterCatalog` / `OpenCodeHub` / `DshAcpHub`、`ModelKinds`（能力位）、`KnownContext`、`ProviderPresets`；`ProviderCatalog` 也会发现本机已装的 opencode / dsh。
- **其他**：`RetryBackoff` / `CallRate`（重连与限速，见 §9）；`Quote`/成本字段为 null 表示该通道不报价。

---

## 13. Bus、HTTP 端点与 Web 壳

A（`127.0.0.1:19180`）与 I（`127.0.0.1:19181`）各起一个 `BusHost`（`Service/Bus/`）：`BusHandler` 挂 `/bus/*`，业务处理器经 `BusHost.Use(...)` 串在同一个 `PuppetWebServer` 上。

| 端点 | 处理器 | 说明 |
|---|---|---|
| `/bus/health`、`/bus/status`、`/bus/hello`、`/bus/shutdown`、`/bus/stage`、`/bus/restart` | `BusHandler` | 握手、忙闲（`BusHost.Busy`，忙时 restart 409）、换版登记与重启 |
| `/api/sessions/*` 等 | `WorkerApiHandler`（仅 A） | 会话表、轮次、审批、附件、lineage、loopapps；只认 `X-OpenLoop-Key` 头 |
| `/api/loop/*` | `LoopApiHandler`（仅 I） | Loop 会话、harness、候选、迭代、演进；只认 `X-OpenLoop-Key` 头 |
| `/api/puppet/*` | `WebPuppet`（仅壳 Web） | HTTP 侧 Puppet 门面 |
| `/agent/*`、`/appagent/*` | `PuppetWebServer`（A/I/壳各自） | Puppet A 面（反射）/ B 面（具名 Action），见 `AGENTS.2.md` §3 |
| `WebShellHost`（壳进程） | `WebUiHandler` / `SettingsApiHandler` / `WebPuppet` / `ApiProxyHandler` | 静态 `wwwroot/`（`index.html` 回退）、`/api/capabilities`、`/api/settings*`、`/api/puppet/*`、设置副作用，其余 `/api/loop/*` 代理 I、其余 `/api/*` 代理 A（启动在 `9190+` 端口池，`runtime/web.endpoint`） |

- **鉴权**：`X-OpenLoop-Key` 头（`bus.key`）或浏览器 `?key=` 换 HttpOnly Cookie；`BusContract.Version` 协议号不等即拒 stage。壳 Web 认 `openloop_key` Cookie；A/I 业务 API 只认头（壳代理时显式加 `X-OpenLoop-Key`，不透传 Cookie）。
- **运行时定位**：`Runtime/RuntimeInfo.cs` 写 `runtime/<role>.json`（端口、版本目录）；`WorkerApiClient` / `LoopApiClient` 先读它再退回默认端口，`LoopApiClient` 在 I 重启换端口时会重解析。
- **Web 壳**：一套 `wwwroot`（`OpenLoop.Assets/wwwroot`），随壳发布，由壳进程以 `WebShellHost` 宿主；WinForms 正式壳、WinForms Bot 壳、无头控制台壳共用一份实现（Bot 写工作区覆盖层）。`/api/capabilities` 决定显示哪些面板；`app.js` 按能力位隐藏入口，不按角色分叉资源。
- **设置写**：统一走壳侧 `SettingsMan`（字段级补丁 + 跨进程锁 + 严格重读），`SettingsApiHandler` 与壳内设置副作用端点按壳形态选作用域（全局 vs Bot 工作区覆盖层），见 `docs/DESIGN-SETTINGS.md`。A/I 不再宿主 Web/设置 handler。
- **会话协作通道**：`PuppetBoard`（合并 @A/@I 两块板）、`SessionBoard`、`PeerInbox` / `PeerDelivery`（私信投递）、`BoardPrivacy`（按观看者摘掉别人的私信）。

---

## 14. OpenUI（LoopApp）——agent 即时生成的 Web 界面

- **工具**：`LoopApp(action, name?, title?, window?, closeKey?, js?, enabled?, markdown?)`，动作 `create / open / eval / reload / shot / drain / state / list / close / undock / dock / interact / table`（`Service/OpenUI/LoopAppTool.cs`）。`sessionId` 由构造时注入，不是模型参数。
- **产物**：`<workspace>/.openloop/tmp/LoopApps/<会话>/<slug>/`——`index.html`、`app.js`、`app.json`、`data.json`、`runtime/`（create 时从技能目录整目录复制）。
- **宿主抽象**：`ILoopAppHost` → 唯一实现 `ShellLoopAppHost`（经 `ShellPuppet.InvokeAsync` + `PuppetBridge.ShellInstance`）把动作发到壳的 `MainForm.LoopApp*For(sessionId, …)`（壳侧 `MainForm.OpenUi.cs`）；壳进程内（Loop 会话）走 `PuppetBridge.LocalHub` 直调，不经端口；页面渲染在壳的 WebView2（`BrowserView.OpenUi.cs`）。
- **回传**：页面 `ui.call("SessionSubmit", …)` → 会话队列（作为一条用户消息开下一轮）；`ui.emit(...)` 攒事件，agent 用 `drain` 取；`ui.submit` 提交后自动收起。
- **窗口**：`open` 后由壳按内容判定停靠或独立窗口（`LoopAppLayout`）；闲置超时自动销毁。
- **资产**：`src/OpenLoop.Assets/openui/`（技能正文 `SKILL.md` + `references/runtime` css/js/icons），路径类 `LoopAppPaths`，随 A/I 发布。

设计见 `docs/DESIGN-OPENUI.md`。

---

## 15. TCF（TargetCentricFacility）——目标编辑面

- **形态**：壳左栏的 `TargetPane`，对会话绑定的目标文件做多轮可视化编辑（文本 + svg/html/gltf 预览，非文本由 `OpenLoop.Assets/tcf` 的 `viewer.html/js/css` + three 渲染）。
- **授权**：用户执行 `/tcf <路径>`（或 `/sysprompt`、`/agentsmd`）打开面板后，宿主才把 `sessionId` 与动作清单拼进用户消息前；系统提示词只有一句概念（「有这能力、要用户打开面板才授权、别猜动作名」）。
- **操作通道**：Puppet `Target*` 动作（`target=shell` 给 Worker，`self` 给 Loop），按 `sessionId` 转发到面板；`TargetSpec` 定义 Kind 与路径解析（`Core/Agent/TargetPathResolver.cs`）。
- **保存语义**：面板内多步修改驻留内存，用户保存才落盘；未保存关闭由壳对话框处理。
- **关系**：与 LoopApp 是「可见性与启用时机」不同——TCF 是常驻目标编辑，LoopApp 是一次性交互页。

设计见 `docs/DESIGN-TCF.md`。

---

## 16. Bot 模式（OpenBot）

- **启动**：`OpenLoop -BotMode`（WinForms 与跨平台壳同参数）：同一份壳程序的启动形态，**只拉 A、不拉 I、单会话**；`BotShell` / `BotWatchdog`（App）、`BotLauncher` / `BotInit`（Service）。
- **运行时**：`Worker/` 下的 `BotRuntime.cs`、`BotRolePrompt.cs`（Bot 角色附录）；会话 `mode=bot`（`Sessions/SessionModes.cs`），复用 Worker 的宿主、提示词、工具协议、审批、trace 与自愈，只做减配：单会话（每次启动新建）、无 `CollabStart/CollabMonitor/ReadSession/MarkFinding`、无 `/new /fork /btw /complain /report`、无新会话与托盘新建。
- **工作区与落盘**：工作区 = 启动路径；会话历史存 `<workspace>/.openloop/chats`；`<workspace>/.openloop/owner.json` 租约防同工作区第二个 Bot（pid 存活 + 心跳 5 分钟 + 本机）；`bot.json` 登记身份。
- **界面**：浏览器打开 A 的单会话页（`--bot-workspace` 裁界面）；正式壳里也能看 Bot 会话。

设计见 `docs/DESIGN-BOT-MODE.md`。

---

## 17. Harness 演进（Loop 的产出）

- **七类对象**：prompt / skill / rule / limit / guard / hook / mcp（`Core/Store/HarnessObjects.cs`）；特征登记在账本（`Ledger`），激活集是 `defs/vN.json`（特征引用 + 阈值覆盖，`ActivationRecord`）；现役 = version 最大。id 永不复用，改内容即新 id。
- **两类生效方式**（`HarnessMode`，`loop/harness.json`）：`direct`（文件改了下个会话直接生效，如 `PromptCatalog.SyncAgents`）与 `eval`（改动进候选包 `.openloop/eval/candidates/pending/`，过 Gate 才 `CommitPending`）。
- **候选与 Gate**：`Core/Loop/Gate.cs` 三层门禁——构建/单测 → 符合性（`Conformance`）→ 同题同 seed 的 A/B（`ITaskRunner`）——**候选通过数严格大于基线才采纳**，平局判旧版；每次都写 `eval/reports/<id>/report.json|md`。`CandidateValidator`、`TaskSet`/`EvalTask`、`CandidateStore`。
- **考核题来源**：`TaskDrafts` + `ProposeTask`（Loop 只写 `loop/task-drafts/` 草稿，用户确认后才入 `eval/tasks/`）；`EvalRun`（`OpenLoop.A.exe --eval-run spec.json --out dir`）与 `ProcessTaskRunner` 按版本是否一致选择进程内/子进程跑；`RunEval` 工具在候选包上跑一侧。
- **循环驱动**：`LoopService`（`StartEvolve`/`StopEvolve`/`Rollback`/`AddRule`/`LoadActivation`/`SetSkill`/`DrainSpool`/`DrainHostInbox`）、`AutoEvolve` / `AutoIterate` / `AutoVerify`（自动只出候选包，评测与采纳仍由用户发起）、`LoopService.Candidate.cs`（候选生成与叠加）；`LoopAgent` 出候选。
- **证据与分诊**：`Findings`（F- 普通 / V- 回归核验 / S- 安全审查 / M- 记忆类）与 `FindingTriage`（追加式 triage，按 id 取最后一条）、`Reviews`、`Surveys`、`LedgerCleanup`、`FindingReports`；`RecordFinding` / `RecordRegression` / `MarkFinding` / `ReadEvidence` 工具；源码类 findings 写 `loop/dispatch/<batch>.md` 给下次 Loop 会话。
- **会话记忆（设计已立、部分落地）**：`DESIGN-MEMORY.md`——findings 作索引层（M-，`RecordFinding(memory=true, topic=…)`）、AGENTS 分层定稿、用户驱动的整理会话；`RecordFindingTool` 已有 `memory`/`topic` 参数。

设计见 `docs/DESIGN-VERSIONING.md`（版本与迭代）、`docs/DESIGN-TASK-SOURCING.md`（题目来源）、`docs/DESIGN-MEMORY.md`、`docs/DESIGN-AGENTS-LAYERED.md`。Harness 演进的新设计（真实任务评测、候选版本线、多段版本号，未实现）见 `docs/DESIGN-HARNESS-EVOLUTION.md`，它取代 `DESIGN-TASK-SOURCING.md` 的 Gate/考核题部分（旧 Gate 下线）。

---

## 18. 插件与扩展（Hook / MCP）

- **插件**（`Service/Plugins/`）：`PluginManifest` / `PluginCatalog` / `PluginStore` / `PluginHost`——`plugin.json` 声明 provider 与模型目录（`models`/`modelsUrl`，`LocalServices` 后台起本地服务），`PluginCatalog` 提供插件贡献的工具并转发调用（宿主不认识具体工具）。Worker 与 Loop 共用 `PluginCatalog.For(workspace, policy)`：工作区 `.openloop/plugins` 总在，全局 `%APPDATA%\OpenLoop\plugins` 是否接入由账本 `limit.global_plugins`（0/1，默认 1）决定。
- **Hook / MCP 扩展**：全局安装 `%APPDATA%\OpenLoop\hooks\<id>\hook.json` 与 `mcp\<id>\mcp.json`（`ExtensionStore` 读写，`ExtensionCatalog` 装载）；`ProcessToolHook`（常驻子进程，before/after 可换参数/拒绝/换文本，契约 `IToolHook`）、`McpClient`（stdio / Streamable HTTP）。
- **激活**：账本特征 `hook.<id>` / `mcp.<id>`，与 skill 同一套「在不在激活集」语义；装不等于用（`ExtensionCatalog.RegisterFeatures` / `Prune`）。没有激活的一个都不接。
- **插件页 / 挂钩页 / MCP 页**：设置页管安装（全局），Harness 配置窗口管本工作区启停。

细则见 `AGENTS.2.md` §6。

---

## 19. 技能、规则与条件提示词

- **技能**：`Core/Skills/SkillCatalog`、`SkillStore`、`BuiltinSkills`；扫描工作区 `.openloop/skills/<name>/SKILL.md`、`.opencode/skills`、全局技能库（`AppSettings.GlobalSkillsPath`）与用户级 `.agents/skills`（`AppSettings.AgentsSkillsPath`，由其他 agent 管理，只读可开关不可卸载），同名优先级 `.openloop > 全局 > .agents > .opencode`；激活集按特征前缀 `skill.`（`SkillCatalog.FeaturePrefix`，`SkillCatalog.Active` / `Sync` / `SetEnabled`）选；工具 `ReadSkill` / `RunSkillScript`（`RunSkillScript` 需审批）、`ManageSkill`（Worker 安装/卸载，Loop 可管全局）。
- **规则**：`LoopService.AddRule` / `rule` 特征，随激活集进激活；`RuleAssistant`（Core/Agent）辅助产出。
- **系统提示词装配**：`SystemPromptBuilder`（模板 + 规则 + `AgentsInstructions` 合并全局/项目 AGENTS.md + appendix）；appendix 条件注入——`ConditionalPrompts`（协作、问题记账等随开关）、`LayoutGuide`（布局与路径）、`EnvironmentGuide`（环境缺口）、`HostPrompt`；指纹 `SystemPromptBuilder.Fingerprint` 写入 `run.json`。
- **技能来源**：`src/OpenLoop.Assets/openui/SKILL.md`、内置技能（`BuiltinSkills`）、工作区 `.openloop/skills`。

---

## 20. 协作会话、留言板与跨进程读会话

- **协作**：`CollabTools`（`CollabStart` / `CollabMonitor` / `ReadSession`），`WorkerSessionHost.Collab.cs`、`LoopSessionHost.Collab.cs`；同工作区平级会话，发起方只监测协调。
- **留言板 / 私信**：`PuppetBoard`（合并 @A/@I 两块板）、`SessionBoard`、`BoardPrivacy`（私信只对双方可见）；`PeerInbox` / `PeerDelivery` 做定向投递。
- **跨进程读会话**：`LoopSessionHost.ReadSession` 经 `WorkerSessionReader` 先读 A 的 `/api/sessions` 实时快照，A 不在线或超时（10 秒）退回 `chats/index.json` + 对话文件（`WorkerApiSessionSource`）。
- **壳视图共享层**：`OpenLoop.App/RemoteSessionView.cs`、`RemoteAdapters.cs`；`LoopView.Remote.cs` 只留角色差异（见 `docs/AUDIT-PARITY.md`）。

---

## 21. 迭代（二进制换版）

- 入口在 I：`/api/loop/iteration`（`LoopApiClient` → `IterationService` / `IterationRunner`）出计划（`VersionGraph` + `VersionBump` + `SourceSync`）→ 构建 → 发布 → 对每角色 `Iteration.StageAsync`（`POST /bus/stage`）→ `Iteration.RestartAsync`（`POST /bus/restart`，忙 409）→ 壳 `ShellUpdate` / `ShellHandoff` 交接重启；失败 `IterationRunner.RollbackAsync` 退旧版。
- 顺序：全量构建 → 发布壳产物 → 换 A → A 启动后更新 I → 最后壳交接重启（壳自己不做热更新）；版本图与指纹级联见 `docs/DESIGN-VERSIONING.md`，组件登记见 `components.json`。
- 恢复开关见 §11.1。

---

## 22. 子系统索引

| 子系统 | 入口（类 / 文件） | 设计文档 |
|---|---|---|
| 无头宿主（A/I） | `Service/Host/HeadlessHost.cs`、`HeadlessStartup.cs` | `DESIGN-DUAL-PROCESS.md` |
| 壳与监督 | `OpenLoop.App/`、`OpenLoop.Shell/`、`Shell.Common/Supervisor.cs`、`Service/Shell/` | `DESIGN-DUAL-PROCESS.md` |
| Agent 循环 / 管线 | `Core/Agent/AgentLoop.cs`、`AgentPolicy.cs`、`StateMachine/AgentSteps.cs` | §3–§4 本文 |
| 系统提示词装配 | `Core/Agent/SystemPromptBuilder.cs`、`AgentsInstructions.cs`、`HostPrompt.cs` | `DESIGN-AGENTS-LAYERED.md` |
| 工具 | `Core/Tools/ToolRegistry.cs`、`Tools/Builtin/` | §4 本文 |
| 安全（牢笼/命令策略/快照） | `Core/Safety/`（`WorkspaceScope` 在 `Tools/`、`Snapshots.cs`） | §7 本文 |
| 存储与证据 | `Core/Store/`；`.openloop/` 布局 | `CONFORMANCE.md` §4 |
| Trace | `Core/Trace/TraceWriter.cs` | `CONFORMANCE.md` §4.3 |
| 会话与运行时（Worker） | `Service/Worker/WorkerSessionHost.cs`、`WorkerSessionService.cs`、`CollabTools.cs`、`Sessions/` | `DESIGN-DUAL-PROCESS.md` |
| 会话与运行时（Loop） | `Service/Loop/LoopSessionHost*.cs`、`WorkerSessionReader.cs` | `DESIGN-DUAL-PROCESS.md` |
| Harness 演进 / Gate | `Service/Loop/LoopService*.cs`、`Core/Loop/Gate.cs`、`Core/Store/HarnessObjects.cs`、`PromptCatalog.cs` | `DESIGN-VERSIONING.md`、`DESIGN-TASK-SOURCING.md` |
| 题目草稿 / 评测 | `Core/Store/TaskDrafts.cs`、`Core/Loop/AgentTaskRunner.cs`、`Service/Worker/EvalRun.cs`、`Service/Web/EvalTools.cs` | `DESIGN-TASK-SOURCING.md` |
| 记忆 | `Core/Store/Findings.cs`、`RecordFindingTool.cs` | `DESIGN-MEMORY.md` |
| 模型与推理 | `Service/Models/`、`Core/Reasoning/`、`Core/Acp/`、`Core/OpenCode/` | — |
| Bus / HTTP API / Web 壳 | `Service/Bus/`、`Service/Web/`、`OpenLoop.Assets/wwwroot/` | `DESIGN-DUAL-PROCESS.md` §6；迁壳设计 `DESIGN-WEB-SHELL.md`（P1–P5 已换版验证） |
| 设置读写 | `Service/Config/{SettingsMan,SettingsWrites,AppSettings,WorkspaceSettings}.cs` | `DESIGN-SETTINGS.md`（S1–S4 已落地并换版验证） |
| 插件 / Hook / MCP | `Service/Plugins/`、`Core/Tools/IToolHook.cs` | `AGENTS.2.md` §6 |
| 技能 | `Core/Skills/`、`Core/Tools/Builtin/ReadSkillTool.cs` | `DESIGN-OPENUI.md`（openui 技能） |
| OpenUI / LoopApp | `Service/OpenUI/`、`OpenLoop.App/MainForm.OpenUi.cs`、`BrowserView.OpenUi.cs`、`LoopAppView.cs`、`Assets/openui/` | `DESIGN-OPENUI.md` |
| TCF 目标面板 | `OpenLoop.App/TargetPane*.cs`、`TargetPreviewView.cs`、`Assets/tcf/`、`Core/Agent/TargetPathResolver.cs` | `DESIGN-TCF.md` |
| 侧栏视图 | `OpenLoop.App/MainForm.SidebarView.cs`、`SidebarExplorer*.cs`、`WorkspacePalette.cs` | `DESIGN-SIDEBAR-VIEW.md` |
| Bot 模式 | `Service/Shell/BotInit.cs`、`BotLauncher.cs`、`Service/Worker/BotRuntime.cs`、`BotRolePrompt.cs`、`App/BotShell.cs` | `DESIGN-BOT-MODE.md` |
| 协作 / 留言板 | `Service/Worker/CollabTools.cs`、`Service/Web/PuppetBoard.cs`、`PeerDelivery.cs`、`SessionBoard.cs` | `AGENTS.2.md` §4；聊天室 `DESIGN-PUPPET-CHAT.md`（已落地） |
| 迭代换版 / 版本图 | `Service/Source/IterationRunner.cs`、`VersionGraph.cs`、`VersionBump.cs`、`SourceSync.cs`、`Service/Shell/ShellUpdate.cs` | `DESIGN-VERSIONING.md` |
| 资产与版本节点 | `src/OpenLoop.Assets/{wwwroot,openui,tcf}`、`components.json` | `DESIGN-ASSET-OWNERSHIP.md` |
| 初始化 `/init` | `Service/Shell/WorkspaceInit.cs`、`BotInit.cs`、`Service/Source/TechStackDetector.cs` | `DESIGN-INIT.md` |
| Token 节省 | `Core/Tools/OutputCompressHook.cs`、`ToolOutputStore.cs`、`Core/Agent/TypeCompressor.cs` | `DESIGN-TOKEN-SAVING.md` |
| 双壳对齐 | `OpenLoop.App/RemoteSessionView.cs`、`RemoteAdapters.cs`、`app.js` | `AUDIT-PARITY.md` |
