# OpenLoop

[English](README.md) | 简体中文

**一个在干活儿的过程中自我提升的 Harness。**

OpenLoop 把「干活」与「改进自己」拆成两个角色：**Worker（A，外用）** 面向用户完成真实任务；**Loop（I，内省）** 是 OpenLoop 自己的 Worker——开发、除虫、维护它的源码并编排二进制迭代，同时用真实使用中发现的问题和证据迭代自身源码或演进工作区 Harness 参数。两者是独立进程，由**壳**统一拉起、监督与换版。

名字里的「Open」指环不闭合：世界（和用户）始终是环的一部分——「Loop」指迭代和演进，其判断来自真实使用，而不是一套封闭的自评。

OpenLoop 的目的不是直接指向迭代出一套完美的通用 harness，而是允许用户在使用过程中迭代出一套适合自己的 harness。

![OpenLoop 主界面：左栏会话与文件、中间对话、右侧详情栏（这里是 TCF 目标面板在协同编辑 README）](docs/snapshots/主界面-会话-目标面板-详情栏.png)

### 核心特色

- **源码自维护**：初次启动会按依赖自动拉取自身组件的源码库，所以你不用克隆仓库——只需下载可执行文件包，它会自动搞定（源码会安置到安装路径下）。
- **问题自搜集**：内建一套 harness 架构，允许在运行中要求 Agent 记账遇到的各种问题——遗留任务、运行问题、harness 问题、改进意见、核验需求、安全问题等等；不仅供用户自身项目的开发迭代过程利用，还可供 OpenLoop 自身迭代作为改进和演化依据。
- **迭代自编译**：用户触发或自动启动编译迭代，在使用中不断更新体验和功能，最后产出的是按用户要求改造的一套 Harness（目前编译器是 dotnet，换成其他编译器也可行）。
- **问题自内查**：Puppet 组件允许以反射方式在运行时从源码内部自查所有细节，尤其是界面问题，无需用户动手——你一边用 OpenLoop 跟 agent 聊天，另一边 agent 自己就能在后台检查自身功能的问题；涉及界面时有可能自动打开某个窗口「看一眼」、测试「点击」某个控件，最关键的是完全不动用户的鼠标！

## 现状

### 角色

| 角色 | 可执行文件 | 职责 |
|---|---|---|
| 壳 | `OpenLoop.exe`（WinForms）／`OpenLoop.Shell`（跨平台 CLI） | 唯一的进程编排者：拉起 A/I、展示界面、宿主 Web 界面（静态 `wwwroot`、`/api/*` 代理与设置写）、执行 stage / 重启 / 回滚 |
| Worker（A） | `OpenLoop.A` | 会话、工具调用、审批、流式输出、trace；提供业务 API（`/api/*`）与 Puppet 通道（`/agent/*`） |
| Loop（I） | `OpenLoop.I` | OpenLoop 自己的 Worker：开发/维护源码（Core/Service、A、I、壳、可迭代组件）、编排二进制迭代；按项目观察、读证据、记录发现、生成 Harness 候选版本、演进工作区 Harness 参数（`/api/loop/*`） |
| Puppet | `Puppet.Core`（内嵌组件） | A/I/壳各自带一个 Puppet 服务：agent 可探测对端进程状态、调用操作面（B 面具名 Action）；界面调试不靠 UI 自动化 |

- 桌面壳与 Web 壳功能对齐：Web 界面由**壳**进程宿主（`WebShellHost`，独立 loopback 端口 `9190+`，`http://<endpoint>/?key=...`，端点写 `runtime/web.endpoint`），会话与演进 API 由壳反向代理到 A/I；桌面壳右侧栏内嵌 WebView2，主菜单可「在浏览器打开」或复制地址。
- Loop 的写权限：配置目录（`%APPDATA%\OpenLoop`，`versions/` 除外）、源码工作树（部署态是 `<安装根>/src/` 下的克隆，开发态是仓库与同级组件）、安装根下的配置与文档、本会话工作区的 `.openloop/tmp`；二进制（`backends/`、`versions/`）只读。读权限到 OpenLoop 安装/配置路径与本会话来源会话的工作区。
- Loop 可以改自己的源码；I 的二进制由 A 代换（I 不能重启自己，也不替换运行中的壳）。

### 架构特色

- **双后台协作**：一个后台给用户干活（外用，Worker A），一个后台管内部迭代（内省，Loop I），互不干扰。
- **双前端界面**：一个 WinForms 壳（Windows 系统），一个 Web 壳（适用其他系统）；两套界面功能对齐、共用同一份实现。Linux 等非 Windows 系统上壳以无头 CLI 形态启动，界面在浏览器里打开（Web 界面），双后端（A/I）照常运行。

### 其他功能特色

1. **Target Centric Facility（TCF），目标中心化设施**：允许用户跟 Agent 协同修订同一个文件或文件包，编辑过程逐点可见，边改边审核（目标面板模式，见下）。
2. **LoopApp**：允许 agent 在必要时快速生成轻量级 Web 应用来跟用户交互（表单、看板、向导等）。
3. **多 Agent 协作**：OpenLoop 不提供子 agent，但允许同一工作区的多个平级会话互相协作——按文件/模块分组分工、可互读轮次与工具步骤、留言板私信协商；跨范围改动先协商，冲突上报主控裁决。
4. **关系视图**：用树状视图了解不同 agent 会话的继承关系（/fork、/complain 等衍生会话），迅速定位某个会话。
5. **平铺视图**：一眼看多个 agent 正在聊什么、各自做到哪一步，不用切过去。
6. **Puppet 聊天室**：agent 告诉别人自己在干什么，还有私聊；可以求助、警告、协商甚至道歉。
7. **用户侧命令**：`/complain` 用来抱怨 OpenLoop 的问题，让 agent（Loop 侧）解决；`/report` 立即记账一条问题，以后让 agent 集中处理。
8. **Read 类系列工具全面优化**：骨架 + 缓存 + 精简 + 去重，帮你节省 token，可以看统计。
9. **Bot 模式**：允许独立进程运行配置好的 OpenBot 来处理特定任务（无头形态，只起 A 不起 I，工作区=启动路径，界面在浏览器里）。
10. **「改进此页」按钮**：点击后可以点选任意控件，启动一个会话，告诉你对选中控件的相关功能（不局限于 UI）的任意改进想法——从可见的 UI 入手描述，即可直观实现对 OpenLoop 的雕刻式改进。
11. **完全可操作的 Agent 应用**：OpenLoop 是完全可被 agent 操作的应用程序——其他 agent 可以利用其暴露的 Puppet 接口来检查 OpenLoop 内部绝大部分状态或调用所有暴露的 Actions，详情请阅读 `https://github.com/xiaoyuvax/PuppetCore`。在对话窗口输入 `/puppet` 可见可用的主界面 Actions。
12. **内建 Opencode / dsh 连接性**：如果你的系统安装了 Opencode v2 或 dsh，那么 OpenLoop 就可以利用 Opencode 或 dsh 的模型；利用自有的插件机制，还可以轻松接入外部的服务商或本地模型代理。

### 界面示例

以下均为实际使用截图：

![平铺视图：一眼看清多个会话各自在做什么、做到哪一步](docs/snapshots/平铺视图2.png)

![关系视图：按 /fork、/complain 等衍生关系快速定位某个会话](docs/snapshots/关系视图3.png)

![Puppet 聊天室：会话之间互通进展、求助、警告与协商](docs/snapshots/会话间agent的协作沟通.png)

### 能做什么

- **让 Agent 干活**：多会话并行（关标签不停止）、流式正文与思考区、排队/立即插入、`/btw` 只读旁路、`/fork` 复制上下文、`/new` 新会话；模型与推理强度可选，上下文占比、成本、步数随时可见，完整 trace 可回溯；需要你拍板时用调查卡（AskUser）提问。
- **让 Agent 自己变强**：运行中随手记账（findings），攒够后集中分诊成 harness / 源码两类；Harness 页管理七类可演进对象——Prompt（系统提示词 + AGENTS.md）、Skill、Rule、Limit、Guard、Hook、MCP；演进以候选版本（`v<major>.<minor>`）走真实任务评测（沙箱 B 面对比），评估报告按候选聚合，用户可任选采纳，开启 AutoEvolve 时达标自动采纳；`/report` 立即记账、`/complain` 抱怨 OpenLoop 自身问题。
- **协同编辑与交互**：TCF 目标面板让你和 Agent 边改边审同一个文件；LoopApp 让 Agent 随手生成轻量 Web 界面来交互；多 Agent 协作按文件分组分工、互读进展、留言板私信协商、冲突报主控裁决；关系视图找会话、平铺视图总览全局、Puppet 聊天室互通有无。
- **工具与连接**：内置读写、搜索、执行等工具；证据通道（ReadEvidence / RecordFinding / RecordRegression / MarkFinding）；技能（内置 + 项目级）；只读 WebFetch；Puppet 从内部自查界面与功能，全程不动你的鼠标；模型接入 opencode、dsh 或任意 OpenAI 兼容端点。
- **省 token 与自愈**：Read 类工具骨架 + 缓存 + 精简 + 去重，并有统计可看；护栏自动兜底——重复调用检测、探索预算、上下文压缩、敏感操作审批，连接失败重试、免费额度耗尽换节点、退化输出丢弃重试。

### 迭代与版本

- 两条线并行：**演进**是「非即时集中分析」——findings 与运行证据先攒着，到点集中分诊一次，判成 harness / source / unknown；harness 类生成候选版本（单线、多段版本号 `major.minor`），以用户真实任务做评测（沙箱 B 面对比，评估报告按候选聚合），用户采纳或达标自动采纳；source 类写成派单交给下一次源码修复，unknown 留到下一批。**迭代**才换可执行物（Worker `OpenLoop.A`、Loop `OpenLoop.I`、壳 `OpenLoop.App`）。两条线互不触发。
- A 与 I 不同时换（A 先换，再由 A 更新 I）；两侧协议号必须对齐；Harness 参数与二进制分开存档。
- 版本图：`PuppetCore → Service → {Shell.Common, A, I}`、`Core → Service`、`{Service, Shell.Common} → 壳`、`ChatFlow → 壳`、`wwwroot → 壳`、`openui → {A, I}`、`tcf`（无上游）；上游变了下游必须升，沿依赖边级联。
- 迭代入口：壳里的「迭代」按钮（Loop 会话详情页 / Web 的 Harness 页）→ 先出计划（谁升版、现版本 → 目标版本、变更摘要）→ 用户确认 → 全量编译 → 发布壳产物 → 换 A → A 更新 I → 壳交接重启（界面短暂退出）。
- 失败可回退：按整条链的快照回退；构建不通过就停在源码树、保留改动，不产生半成品版本。
- 换版前会检查是否还有在跑的会话（Worker / Loop / 旁路），有则先询问。
- 版本目录：`%APPDATA%\OpenLoop\versions\<role>\<ver>-<sha8>`；旧版本按角色保留有限份数（A/I 留当前 + 上一版，壳另留回退备份）。

## 环境要求

- Windows 10/11（桌面壳）；跨平台壳可用于其它平台
- .NET 10 SDK
- 开发布局需要同级检出（均以 `ProjectReference` 引用）：
  - `../ChatFlow/ChatFlow/ChatFlow.csproj`
  - `../PuppetCore/Puppet.Core/Puppet.Core.csproj`
  - `../PuppetCore/Puppet.Core.WinForms/Puppet.Core.WinForms.csproj`
  - `../FastColoredTextBox/FastColoredTextBox/FastColoredTextBox.csproj`（可选：缺检出时 ChatFlow 回退 NuGet 包 `Vax-FCTB`）
- 安装布局没有同级检出时，源码由启动时的同步流程克隆（见下节）

### 源码同步

- 开发布局直接编译同级检出，不往安装目录复制源码；组件仓库（`PuppetCore`、`ChatFlow`、`FastColoredTextBox`）已检出时只报提交号，不再联网。
- 安装布局会把仓库与 `components.json` 里的每个组件（`PuppetCore`、`ChatFlow`、`FastColoredTextBox`；UI 组件只编译 Windows 版）浅克隆到 `<安装根>/src/`（`src\openloop`、`src\PuppetCore`、`src\ChatFlow`、`src\FastColoredTextBox`）。
- 已存在的克隆只 `fetch --depth 1`，绝不 `reset` / `checkout` 覆盖工作树——Loop 改的就是那份源码。
- 参与迭代的组件清单在仓库根的 `components.json`（仓库地址、检出目录、程序集、版本号文件、谁引用它）；文件缺失或漏写内置项时回退内置的 `PuppetCore` / `ChatFlow`（官方地址）。加第三方 fork 只需加一条，并在 `consumers` 里写明引用它的项目。
- 组件 origin 与清单地址不一致说明已经换成 fork：推送走 fork，让 Loop 把 `components.json` 里该组件的 `url` 改成 fork 地址。
- 同步后比较源码版本与运行版本：源码更新 →「可以迭代」；上游（origin）更新 → 提示先更新源码，但不阻止继续用本地代码迭代。

## 构建与测试

```powershell
dotnet build OpenLoop.slnx
dotnet test tests\OpenLoop.Core.Tests
dotnet test tests\OpenLoop.Service.Tests
dotnet test tests\OpenLoop.App.Tests
```

对话控件 `ChatFlow` 的测试在同级仓库：`dotnet test ..\ChatFlow\ChatFlow.Tests`。

Debug 构建会把 A/I 的产物拷进壳输出目录的 `backends\`；Release/发布产物只含壳，`backends\` 由换版链路填充。

## 运行

```powershell
Stop-Process -Name OpenLoop -Force -ErrorAction SilentlyContinue
Start-Process src\OpenLoop.App\bin\Debug\net10.0-windows\OpenLoop.exe -WorkingDirectory <仓库根>
```

配置位于 `%APPDATA%\OpenLoop\settings.json`（`baseUrl`、`model`、加密密钥、工作目录、项目列表）。密钥留空时回退读取 `OPENROUTER_API_KEY` 或 `OPENAI_API_KEY`。运行态、trace、账本写入工作区的 `.openloop/`；二进制版本与 Puppet 地址/密钥在 `%APPDATA%\OpenLoop\`。

默认：`https://openrouter.ai/api/v1` + `openrouter/free`。

## 壳起不来怎么办

界面进不去时，在控制台（cmd / PowerShell）里跑一条恢复命令，再正常启动 OpenLoop。它们不建窗体、不启动 Supervisor，处理完就退出，结果同时写到 `%APPDATA%\OpenLoop\runtime\recovery-last.txt`。

```powershell
OpenLoop.exe --recover-rollback
OpenLoop.exe --recover-latest
```

- `--recover-rollback`：把 A/I 退回上一版本（壳不动）。
- `--recover-latest`：强制对齐官方最新源码（GitHub 优先、Gitee 兜底），再编译迭代一版；`--workspace <路径>` 指定工作目录。
- 两个开关互斥；已有壳在跑时都会被拒绝（退出码 2，先结束那个壳）。

## 文档

- [charter.md](charter.md) — 规范：角色、权限边界、版本与换版顺序
- [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) — 全局架构：模块、数据流、子系统索引
- [docs/DESIGN-DUAL-PROCESS.md](docs/DESIGN-DUAL-PROCESS.md) — 双进程设计：进程形状、通道、状态归属
- [docs/DESIGN-VERSIONING.md](docs/DESIGN-VERSIONING.md) — 版本图、指纹级联、迭代流程
- [docs/DESIGN-STATE-HISTORY.md](docs/DESIGN-STATE-HISTORY.md) — 设计：状态存档（账本与配置的独立本地 git 仓库）
- [docs/DESIGN-WEB-SHELL.md](docs/DESIGN-WEB-SHELL.md) — 设计：Web 宿主迁到壳进程（P1–P5 已实现并换版验证）
- [docs/DESIGN-SETTINGS.md](docs/DESIGN-SETTINGS.md) — 设计：SettingsMan 壳侧统一设置读写（已实现）
- [docs/DESIGN-HARNESS-EVOLUTION.md](docs/DESIGN-HARNESS-EVOLUTION.md) — 设计：Harness 演进（真实任务评测 · 候选版本线 · 多段版本号）
- [docs/DESIGN-TASK-SOURCING.md](docs/DESIGN-TASK-SOURCING.md) — 考核题从哪里来（Gate / 考核题部分已被上一篇取代）
- [docs/DESIGN-AGENTS-LAYERED.md](docs/DESIGN-AGENTS-LAYERED.md) — 分层约定文件（AGENTS.md / AGENTS.2.md）设计
- [docs/DESIGN-INIT.md](docs/DESIGN-INIT.md) — `/init` 工作区初始化设计（未实现）
- [docs/DESIGN-MEMORY.md](docs/DESIGN-MEMORY.md) — 会话记忆：findings 作索引层 + AGENTS 分层 + 用户驱动的整理会话
- [docs/CONFORMANCE.md](docs/CONFORMANCE.md) — 语言中立的契约与测试向量
- [docs/DESIGN-ASSET-OWNERSHIP.md](docs/DESIGN-ASSET-OWNERSHIP.md) — 决策记录：可迭代资产的归属、版本管理与依赖拓扑
- [docs/DESIGN-BOT-MODE.md](docs/DESIGN-BOT-MODE.md) — 设计：OpenBot —— Bot 启动模式（通用 Bot Harness）
- [docs/DESIGN-OPENUI.md](docs/DESIGN-OPENUI.md) — 设计：OpenUI —— agent 即时生成的 Web 界面（LoopApp）
- [docs/DESIGN-TCF.md](docs/DESIGN-TCF.md) — 设计：TCF —— TargetCentricFacility（左栏文本编辑器与目标工具架构）
- [docs/DESIGN-SIDEBAR-VIEW.md](docs/DESIGN-SIDEBAR-VIEW.md) — 设计：侧栏视图（会话页聚焦模式 + 左栏项目与会话浏览器）
- [docs/DESIGN-TOKEN-SAVING.md](docs/DESIGN-TOKEN-SAVING.md) — 设计：内建 Token 节省（骨架阅读 + 工具输出压缩）
- [docs/DESIGN-CHATFLOW-FLICKER.md](docs/DESIGN-CHATFLOW-FLICKER.md) — 设计：WinForms 闪白 / ChatFlow 闪烁排查存档
- [docs/AUDIT-PARITY.md](docs/AUDIT-PARITY.md) — A/I 与 WinForms/Web 双侧对齐审计
- [docs/WEB-PARITY.md](docs/WEB-PARITY.md) — Web 壳 × WinForms 壳 界面对齐清单
- [docs/TCF-SCULTA-FOR-3D-MODEL-CREATION.md](docs/TCF-SCULTA-FOR-3D-MODEL-CREATION.md) — TCF glTF 类型 3D 文件创作 —— 研究结论

## 许可证

[MIT](LICENSE)
