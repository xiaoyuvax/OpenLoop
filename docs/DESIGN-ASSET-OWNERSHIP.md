# 决策记录：可迭代资产的归属、版本管理与依赖拓扑

> 状态：**已拍板（2026-12-05），核心资产拆分已落地**（截至 2026-12-12 复核）。拍板结论见 §5（资产归属）与 §5.2/§7.1（F-9907765e 全量合并）：三资产库、`OpenLoop.Shell.Common`、版本图节点、I 侧手写 Hash 门禁的移除、壳/A 双队列合并均已实现；少数细化项（§3.1 中 `ShellUpdate`/`ShellHandoff`/`LoopAppPaths`/`TcfPaths` 是否迁入 Shell.Common）未按原分工落地，见 §3.1 的现状说明。本文记录事实、设计共识、取舍与风险；与代码冲突处以代码为准。
> 目标读者：拍板者、后续实现者与现状复核者。本文各处的 `路径:行号` 均为 2026-12-12 复核时的现状。
> 关联：`docs/DESIGN-WEB-SHELL.md`（Web 宿主迁到壳）、`docs/DESIGN-VERSIONING.md`、`docs/DESIGN-OPENUI.md`、`docs/DESIGN-TCF.md`、`docs/ARCHITECTURE.md`。

## 0. 2026-12-17 决策变更：Web 宿主迁到壳

`docs/DESIGN-WEB-SHELL.md` §3.4 改变 §2.1 的旧结论：Web 宿主（静态 `wwwroot`、`/api/*` 路由、设置写）迁到壳进程，`wwwroot` 随壳发布。P2/P3 已换版验证，P4 已落盘（未换版验证）：

- `OpenLoop.App.csproj` 的 `DropShellWwwRoot` 已删除，Shell 发布产物含 `wwwroot/`；`AppPaths.WwwRoot` 仍是 exe 同目录 `wwwroot/`。`wwwroot` 库引用由 Service 移到两壳（`OpenLoop.App.csproj`、`OpenLoop.Shell.csproj`），A/I 不再带副本。
- 版本图 `wwwroot` upstream 收敛为 `[shell]`（`VersionGraph.cs:57-61`，节点排到 shell 之后）：改 wwwroot 只强制壳升版，不再牵动 A/I。
- 壳内 Web 宿主与设置写已落地（`Web/WebShellHost.cs`、`Config/SettingsMan.cs`）；A/I 的 `WebUiHandler`/`SettingsApiHandler`/Web 回退与 `LoopProxyHandler` 已移除（保留 `WebPuppet` 本体供 `/agent/*`，业务 API 不再认 cookie）。

## 1. 背景：为什么要重新调整

可迭代资产（Web 壳 `wwwroot`、openui 技能、TCF 预览 runtime）**拆分前**把内容指纹常数放在 I 源码里（`src/OpenLoop.I/WebShellAssets.cs`、`OpenUiAssets.cs`、`TcfAssets.cs`），由 `OpenLoop.I.csproj` 的 `InitialTargets` + 内联任务 `VerifyAssetTask` 守住"改资产必须同步改 Hash，否则编译失败"。这三个文件与 `VerifyAssetTask` 门禁**现已删除**（见 §2.3；旧的三个路径只在 `IterationRunner.cs:360-362` 的删除白名单里留痕）。

当时这么放的理由写在源码注释里，例如 `OpenUiAssets.cs`「放 I 而不是壳，是因为 Web 壳跨平台部署没有 WinForms 壳」。

**这个前提是错的**：跨平台部署时确实存在壳进程——`src/OpenLoop.Shell/Program.cs` 是非 Windows 的控制台壳，它与 WinForms 壳（`OpenLoop.App`）共用 `OpenLoop.Service`（`ShellUpdate`、`ShellHandoff` 等在 Service，`Supervisor` 在 `OpenLoop.Shell.Common`；`LoopAppPaths`/`TcfPaths` 则随各自资产库落地，见 §2.3）。因此"挂 I 才能让没壳的平台收到更新"不成立。

此外，把资产指纹挂在 I 上违背边界：I 是 agent 运行时，资产是壳/前端侧的东西；后端小改与前端资产版本互相污染。因此把三者改造成**独立版本节点**，与壳/后端形成清晰的依赖拓扑，由 dotnet 版本图做依赖检查（现已实现，见 §2.3）。

## 2. 事实与证据

### 2.1 壳宿主 Web UI，wwwroot 随壳发布（2026-12-17 决策变更，P2–P4）

原 2026-12-12 结论（「壳不宿主 Web UI，wwwroot 随 A/I」）已被 `docs/DESIGN-WEB-SHELL.md` §3.4 取代；下表保留旧证据作历史，现状见 §0。P4 已移除 A/I 的 Web 宿主、设置 handler 与 `wwwroot` 副本（落盘，待换版验证）。

旧现状（2026-12-12 复核，用于理解迁移前证据）：

下表是拆分决策时的调查证据；行号已按 2026-12-12 现状复核（结论今天仍成立）。
| 事实 | 证据 |
|---|---|
| 壳发布时主动剔除 wwwroot，注释"壳不宿主 Web 界面（A/I 各用自己 backends\wwwroot）" | `src/OpenLoop.App/OpenLoop.App.csproj:54-61`（`DropShellWwwRoot` target） |
| wwwroot 随引用方 A/I 复制到各自输出目录 | `src/OpenLoop.Service/OpenLoop.Service.csproj:16`（引用 `OpenLoop.Assets.WwwRoot`）；`AppPaths.WwwRoot` 默认 exe 同目录（`src/OpenLoop.Service/Runtime/AppPaths.cs:41-50`，可用 `OPENLOOP_WWWROOT` 覆盖） |
| Web UI 与业务 API 宿主在 A/I 的 bus 上，不在壳 | `src/OpenLoop.A/Program.cs:34-40` 经 `startup.UseCommon` 注册；`WebUiHandler`/`WebPuppet` 在 `src/OpenLoop.Service/Host/HeadlessStartup.cs:30-31,55`，`WorkerApiHandler` 在 `src/OpenLoop.A/Program.cs:39`；`WebUiHandler.cs:9`「A 与 I 各宿主一份」 |
| 非 Windows 壳只把浏览器地址指向 A 的 bus | `src/OpenLoop.Shell/Program.cs:46-49` |
| openui 技能是运行时按路径查找，不是编译引用 | `LoopAppPaths.FindSkill`（`src/OpenLoop.Assets/openui/LoopAppPaths.cs:91`）按环境变量 / 工作区 / `%APPDATA%\skills\openui` 找 `SKILL.md` + runtime |
| openui 的 LoopApp 工具 A、I 双侧都注册 | `WorkerSessionService.cs:231` + `WorkerScopeRules.cs:24`；`LoopSessionHost.Run.cs:806-807`，注释"与 Worker 同一份工具" |
| openui / TCF 资产由迭代末尾同步到 `%APPDATA%` | `IterationRunner.cs:515-530`（Service 层，两壳共用） |
| TCF 预览页消费端只在 WinForms 壳（`TargetPreviewView` UserControl + WebView2），但资产发布不区分平台 | `TargetPreviewView.cs:9-14,63`；`src/OpenLoop.Assets/tcf/TcfPaths.cs:1-44`；`IterationRunner.cs:524-530` |

结论：**壳对 wwwroot / openui 既无编译期程序集依赖，也无运行时资产依赖；壳对 TCF 有资产消费关系（仅 WinForms 消费端），资产本身两平台都发布。** 注意壳如今确实 `ProjectReference` 到 `OpenLoop.Service`（后者传递引用了三个资产库，`OpenLoop.Service.csproj:16-18`），这是构建顺序上的传递引用，不等于壳"宿主"这些资产的界面或程序集——`DropShellWwwRoot` 仍把 wwwroot 从壳的发布产物里剔除。

### 2.2 版本图机制要点（现状）

- 版本节点定义在 `src/OpenLoop.Service/Source/VersionGraph.cs:34-67`：内置节点为 `core/service/shellcommon/a/i/wwwroot/openui/tcf/shell`（比设计期多了 `shellcommon` + 三资产）；`shell` 的版本文件是 `ShellVersion.props`，源码目录按平台在 `OpenLoop.App` / `OpenLoop.Shell` 间切换（`VersionGraph.cs:37,65-66`）；外部组件从 `components.json` 读，靠 `Consumers` 推导上游（`VersionGraph.cs:72-81`）。三资产的节点声明见 `VersionGraph.cs:55-64`。
- 节点指纹 = 内容（git tree hash，按 `SourceDir`）+ 构建配置 + 包闭包 + 上游版本/指纹（`VersionGraph.cs:138-177,181-187`），上游变化自动级联（`IterationRunner.cs` 的 `Decide`，`versions[node.Id]` 在 `:222` 落定）。
- 迭代计划依赖节点顺序：下游节点的 `versions[up]` 必须已就位（`IterationRunner.cs:140-145` 只对 A/I 重启次序做了显式处理；版本节点顺序由 `Nodes()` 列表次序与 `Upstream` 保证）。
- 资产目录与三个 csproj、三资产库 csproj 和 `Shell.Common` csproj 都列在"非本轮计划写入"放行白名单里（`IterationRunner.cs:350-388`，原" I 计划内改动"白名单已演进为这张全局白名单）：`src\OpenLoop.I\*Assets.cs` 三条（`:360-362`）是迁移期删除放行，三资产 csproj 在 `:364-366`，三个资产目录前缀在 `:370-372`；资产同步发布步骤在 `IterationRunner.cs:515-530`。
- `OpenLoop.App.csproj:33-38` 在 Debug 下以 `ReferenceOutputAssembly=false` 引用 A/I（仅为把产物拷进 `backends/`），Release 发布不含 A/I。资产库本身只引用 `OpenLoop.Core`（三个 `OpenLoop.Assets.*.csproj:15`），不引用 A/I，因此不会污染壳发布产物。

### 2.3 拆分已落地（2026-12-12 复核）

| 拍板项 | 现状 | 证据 |
|---|---|---|
| 三资产库独立 | 已建 `src/OpenLoop.Assets/{wwwroot,openui,tcf}`，各自 csproj 带独立 `<Version>`（0.1.23 / 0.1.23 / 0.1.2） | `OpenLoop.Assets.WwwRoot.csproj:9-10`、`OpenLoop.Assets.OpenUi.csproj:9-10`、`OpenLoop.Assets.Tcf.csproj:9-10` |
| 资产物理搬入 + 随引用方复制 | 每个库用 `<None Update="**\*" CopyToOutputDirectory="PreserveNewest" Link="<dir>\...">` 把内容拷到输出目录的 `wwwroot/`、`openui/`、`tcf/`；Service 引用三库，A/I 经 Service 传递拿到资产 | 三个 csproj 的 `:18-22`；`OpenLoop.Service.csproj:16-18` |
| 内容嵌入方式 | **非 `EmbeddedResource`**：资产以普通内容文件随构建/发布复制（与原文"嵌入"措辞不同），由版本图 git tree 指纹覆盖内容变化 | 三个 csproj 的 `<None Update>`；`VersionGraph.cs:181-187` |
| I 侧手写 Hash 门禁 | 已删除：`VerifyAssetTask`/`InitialTargets` 全仓无引用，`OpenLoop.I.csproj` 只剩 Service 引用，三个 `*Assets.cs` 文件已不存在 | `src/OpenLoop.I/OpenLoop.I.csproj:1-21`；全仓 Grep `VerifyAssetTask` 无命中（仅 `IterationRunner.cs:360-362` 的删除白名单留痕） |
| 入口/路径类随资产库落地 | `LoopAppPaths` 在 `OpenLoop.Assets/openui`，`TcfPaths` 在 `OpenLoop.Assets/tcf`（**未按原分工迁入 Shell.Common**，见 §3.1） | `src/OpenLoop.Assets/openui/LoopAppPaths.cs:11`、`src/OpenLoop.Assets/tcf/TcfPaths.cs:8` |
| 壳共享层 | `OpenLoop.Shell.Common` 已建（独立 csproj、`Version=0.1.23`），但只含 `Supervisor.cs`；`ShellUpdate`/`ShellHandoff` 仍在 `OpenLoop.Service/Shell/`，两壳都引用 Shell.Common | `OpenLoop.Shell.Common.csproj:8-17`；`OpenLoop.Shell.Common/Supervisor.cs:15`；`src/OpenLoop.Service/Shell/ShellUpdate.cs:25`、`ShellHandoff.cs:13`；`OpenLoop.App.csproj:31`、`OpenLoop.Shell.csproj:17` |
| 版本图拓扑 | `wwwroot` 过渡期 upstream=`[shell,a,i]`（P4 后 `[shell]`）；`openui` upstream=`[a,i]`，`tcf` 无 upstream，`shell` 依赖 `service`+`shellcommon` | `VersionGraph.cs:49-67` |
| 发布到运行时落位 | openui → `%APPDATA%` 技能库（`LoopAppPaths.SyncSkill`），tcf → `%APPDATA%\OpenLoop\tcf\runtime`（`TcfPaths.SyncRuntime`），wwwroot → 壳发布目录（P3；过渡期 A/I 仍随 Service 副本） | `IterationRunner.cs:515-530`；`AppPaths.cs:16,41-50` |
| README / components.json | README 仓库布局**尚未补** `OpenLoop.Assets` / `OpenLoop.Shell.Common` 两行（仍是设计期 8 项）；`components.json` 只登记外部组件 PuppetCore/ChatFlow/FastColoredTextBox，资产库是仓库内置版本节点、不进该清单（与版本图设计一致） | `README.md:50-64`；`components.json:5-50`；`VersionGraph.cs:33-67` |
## 3. 设计共识与落地状态（2026-12-05 拍板，2026-12-12 复核）

1. 提取 `OpenLoop.Shell.Common`：两个壳共享、A/I 不引用的独立层。**部分落地**：壳共享层已建、两壳都引用它，但其中只有 `Supervisor`；`ShellUpdate`/`ShellHandoff` 仍在 `OpenLoop.Service/Shell/`，`LoopAppPaths`/`TcfPaths` 随各自资产库落地；资产版本管理由版本图（`OpenLoop.Service/Source/VersionGraph.cs`）统一承担，不在 Shell.Common。两壳经 `ProjectReference` + `InternalsVisibleTo` 使用 Service 与 Shell.Common（§2.3）。
2. wwwroot / openui / TCF **分成三个独立版本节点库**，各自独立升版；删掉三个手写 Hash 常数 + `I.csproj` 的 `VerifyAssetTask` 门禁，改由版本图的 git tree 指纹自动覆盖资产内容变化。**已实现**（§2.3）。
3. 三个资产目录**物理搬进各自库项目的 `SourceDir`**，指纹自动覆盖；所有引用路径随之调整。**已实现**（§2.3）。
4. 依赖拓扑见 §4：`wwwroot` upstream=`[shell]`（P4 收敛），`openui` upstream=`[a,i]`，`tcf` 无 upstream；壳自身不引用 openui/wwwroot 库的程序集。**拓扑已实现**（`VersionGraph.cs:51-64`）；"tcf 归 Shell.Common"未照字面落地——tcf 库是独立版本节点，`TcfPaths` 在库内而非 Shell.Common。
5. 接口的 js↔后端字符串契约靠**单测**（前端 API 路径提取 vs 后端路由表比对）+ **Loop 核查（交由 Puppet 核查，不需人工）** 强化，不由 dotnet 编译检查。**部分落地**：后端路由有单测（`tests/OpenLoop.Service.Tests/{WorkerApiHandler,BusHandler,PeerNoticeApi,LoopApiHandler}Tests.cs`），队列合并契约有 `QueueMergeContractTests.cs`；但未找到"提取 `wwwroot/app.js` 的 API 路径与后端路由表比对"的专门单测，此条按设计意图保留、未验证的部分不宣称已实现。

### 3.1 未照原分工落地的细化项

原分工 §3.1/§5.1.2 要求把 `Supervisor`、`ShellUpdate`、`ShellHandoff`、`LoopAppPaths`、`TcfPaths` 与资产指纹/版本管理一并迁入 `OpenLoop.Shell.Common`。现状是：`Supervisor` 已迁入（`OpenLoop.Shell.Common/Supervisor.cs:15`），其余四项与指纹管理仍在原处（`OpenLoop.Service/Shell/`、各资产库、`VersionGraph.cs`）。功能链路正常（两壳都能用 `ShellUpdate`/`Supervisor`，`Program.cs:16-19,37`；发布同步在 Service 层，两壳共用），只是文件归属与设计文字不同。该差异不影响版本图拓扑与发布行为，按"代码为准"记录，不额外搬迁。

## 4. 依赖拓扑（P4 收敛，2026-12-17 更新）

节点声明（`VersionGraph.cs:51-64`）：`wwwroot` upstream=`[shell]`，`openui` upstream=`[a,i]`，`tcf` 空 upstream，`shell` 依赖 `service`+`shellcommon`。

```
shell         ←(upstream)—  wwwroot 资产库
a, i          ←(upstream)—  openui 资产库        壳自身不引用其程序集
       (无 upstream)—tcf 资产库  ←(依赖)— 壳
```

| 资产库 | upstream | 谁依赖它 | 发布落位 | 资产变更触发 |
|---|---|---|---|---|
| wwwroot | `[shell]` | 壳宿主 Web 界面 | 壳发布目录（`OpenLoop.App`/`OpenLoop.Shell` 引用） | 库自身迭代时单独同步；同时强制壳升版 |
| openui | `[a, i]` | A、I 的 agent 使用技能；壳**不依赖** | `%APPDATA%\skills\openui` | 库自身迭代时单独同步，不依赖壳升版 |
| tcf | `[]` | 壳消费（当前仅 WinForms 消费端），两平台都发布 | `%APPDATA%\OpenLoop\tcf\runtime`（`AppPaths.TcfRuntimeDir`） | 库自身迭代时单独同步 |

说明：
- `openui` 的 upstream 为 `[a,i]`，含义是"A/I 升版时该资产节点被标 polluted 并升版，需重新审视接口是否仍匹配"——这是**强制同步信号**，不是自动的契约验证。
- `wwwroot` 已收敛为 `[shell]`：壳持有前端资产，改 `wwwroot` 让壳升版，A/I 不再因资产改动被迫升版。
- tcf 无 upstream，后端改动不牵动它；它变则壳跟着升（壳消费它）。
- 三库全部独立迭代；发布步骤只在对应资产节点被标为更新时执行，与壳是否重启解耦。

## 5. 拍板结论（2026-12-05，落地状态见各条）

### 5.1 已拍板（均已落地，除注明外）

1. **分成两库**：wwwroot 与 openui 各成独立版本节点库（不合并），TCF 为第三库；三库独立升版。—— 已实现（§2.3）。
2. **`OpenLoop.Shell.Common` 边界**：把 Service 里两壳专属的部分（`Supervisor`、`ShellUpdate`、`ShellHandoff`、`LoopAppPaths`、`TcfPaths`）**一并按职责迁入**，连同三个资产的指纹/版本管理；A/I 不引用此层。—— **仅 `Supervisor` 迁入**，其余仍在 Service/资产库/版本图（§3.1）；A/I 不引用 Shell.Common 已满足。
3. **资产物理位置**：三个资产目录**物理搬进各自库项目**的 `SourceDir`，指纹自动覆盖，所有引用路径随之调整。—— 已实现（§2.3）。
4. **接口契约验证**：单测做"前端 API 路径提取 vs 后端路由表"比对；Loop 核查交由 **Puppet 核查（不需人工）**。—— 后端路由与队列契约单测已存在，前端 API 路径提取比对单测未找到（§3 第 5 条）；属未完全落地项。

### 5.2 已拍板：F-9907765e（壳/A 双队列合并）——全量合并

用户已拍板：**全量合并壳/A 双队列、统一模型、同步 Worker/Loop/Web 三侧**，不取"只修表象"方案。详见 §7.1。**已按"方案 B"实现**（2026-12-12 复核）：A/I 侧 `Pending` 为唯一真相源，壳队列只做镜像（`SessionView.cs:96-101`、`LoopView.cs:464,691` 等），配套 `QueueMergeContractTests.cs`。
## 6. 风险与实施约束（落地后复核）

1. **运行时落位不同步**（风险仍在，链路已实现）：版本节点只保证发布时版本对，不保证资产到运行时位置。wwwroot 铺到壳发布目录，openui/tcf 铺到 `%APPDATA%`，发布步骤在 `IterationRunner.cs:515-530`。否则出现"库新、运行时读到旧资产"的错配。
2. **js 字符串契约编译期验不了**：dotnet ProjectReference 只给构建顺序与强制升版信号，验不出 `/api/sessions` 是否仍有效；靠 §3 第 5 条的单测 + Puppet Loop 核查补，别把"加了依赖"当成"契约不会破"。前端 API 路径提取比对单测未找到，此风险未被完全覆盖。
3. **Release 产物污染**：资产库若引用 A/I，必须 `ReferenceOutputAssembly=false`。现状三资产库只引用 Core（各 csproj:15），不引用 A/I；壳对 A/I 的 Debug 引用已带该标志（`OpenLoop.App.csproj:33-38`）。
4. **版本图节点顺序**（已处理）：新节点排在各自 upstream 之后、shell 之前（`VersionGraph.cs:49-66`）；"非本轮计划写入"放行白名单已随迁移调整（`IterationRunner.cs:350-388`），改资产目录不再被判意外改动。
5. **迁移期一次性风险**（已过）：三个 Hash、三个 csproj 门禁、迭代白名单、发布同步逻辑已协同改完；I 侧三个 `*Assets.cs` 已删除、`VerifyAssetTask` 已移除。并发窗口提示保留供历史参考。
6. **TCF 消费端仅 WinForms**：资产两平台发布已定（`IterationRunner.cs:524-530` 不区分平台），但非 Win 环境暂无消费端；Web 壳将来若补 TCF 预览，应复用同一份 `%APPDATA%` 下的 TCF runtime（`AppPaths.cs:16` 的 `TcfRuntimeDir`）。
## 7. 关联但独立的悬置项（本架构决策之外）

- **F-243606b1**（无壳时 A/I 互救）：用户决定**暂不动**，维持"壳是唯一 spawner"；已另记 F-dec6ac59。
- **F-f307117e**（ConnMan 同节点验证翻转）：用户决定 **drop**（属 ConnMan 外部仓库，与 OpenLoop 工作区无关），本工作区不再处理，账本已标 dropped。
- **F-9907765e**（壳/A 双队列合并）：用户拍板**全量合并、统一模型、同步 Worker/Loop/Web 三侧**，详见 §7.1；已另记 F-89a90110。**代码已实现（方案 B，见 §5.2/§7.1）；账本 done 回写由主会话收尾，本文不代替账本状态。**

### 7.1 F-9907765e 详细说明（用户已拍板：全量合并）

**问题是什么。** 用户在壳里敲一条消息（停止/运行中插队/排队），先进壳自己的队列 `_queue`（`SessionView.cs:83,1799-1803`，落盘 `PendingStore`）；而 A 进程里还有另一条队列 `session.Pending`（`WorkerSessionHost.cs:35,111`，`EnqueueAuto` 在 `:209-230` 写入）。两条队列并存，靠壳轮询 A 的快照 `snapshot.Pending`（`WorkerSessionHost.cs:1733`）单向同步显示，但**不合并**。原 finding 的症状是：免费额度自愈从 A 侧直接发"继续"（`WorkerSessionHost.cs:1395` 走 `session.Pending`，不经壳），壳轮询发现前 `_running` 还是 false，用户输入被直接送进 A 队列、界面队列栏看不到——这个核心症状已由 `SyncFromWorker` 置 `_running` + `TrackExternalAsync` 跟随（`SessionView.cs:2684-2695,2484-2512`）修复。

**残留 shortcut。** `SessionView.cs:1436-1437` 的注释写明："壳自己的队列（_queue）和 Worker 的队列（snapshot.Pending）是两套，轮询还没发现『别人发起的轮』时提交的消息会落到 Worker 队列里看不到；要合并得让队列栏直接读 Pending。" 即残余风险只在**短竞态窗口**（外部刚发轮、壳轮询还没跟上时用户恰好输入）。

**为什么是"大改"。** 两套队列各有独立语义：壳侧 `_queue` 管 Immediate/AfterTurn、编辑/删除/撤回、附件、Paused、落盘恢复（`PendingQueue`）；A 侧 `session.Pending` 管 `PendingSend.Immediate/NoticeKind/Auto`、由 `TakeBatch`（`WorkerSessionHost.cs:1640-1646`）按"即时/宿主通知"分组发送、失败轮不续发（`WorkerSessionHost.cs:1150`）。合并要统一两套模型（尤其 NoticeKind/Auto/附件/暂停语义），并同步 Worker / Loop / Web 三侧队列视图与键位语义（`AGENTS.md` 约定两侧一致）——改动面大、回归成本高。

**能否只修表象。** 可以：不合并队列，只在竞态窗口把用户输入 mirror 进 `_queue` 显示，代价小、不动发送语义。

**用户拍板（2026-12-05）：全量合并。** 不取"只修表象"——要求**合并成一套队列、统一模型、并同步 Worker / Loop / Web 三侧**。实现要点：以 A 侧 `session.Pending`/`PendingSend` 为单一事实源（含 Immediate/NoticeKind/Auto/附件/暂停语义），壳队列栏直接读 `snapshot.Pending`（`WorkerSessionHost.cs:1733`）渲染，壳不再维护独立的 `_queue`/`PendingStore`；`SessionView.cs:1436-1437` 的 shortcut 注释随之删除。三侧队列视图、键位与暂停/打断语义按 `AGENTS.md` 约定逐项对齐，配套回归用例覆盖 Stop/软打断/立即/等本轮/失败轮不续发/附件/宿主提示等场景。**落地现状（2026-12-12）：已按方案 B 实现**——壳侧 `_queue` 保留为纯显示镜像（`SessionView.cs:96-101`「A 的 Pending 是本会话排队项的唯一真相源；这一份 _queue 只做界面镜像，不再负责发送或打断」；`LoopView.cs:464,691,1846-1849` 的 I 侧镜像同款），原来的 `SessionView.cs:1436-1437` shortcut 注释已删除；契约回归见 `tests/OpenLoop.Service.Tests/QueueMergeContractTests.cs:9-14`。账本 done 回写属主会话收尾动作，本文不代替账本状态。

## 8. 验证方式（实现后，命令仍可复验）

- `dotnet build OpenLoop.slnx`：两壳 + A/I + `OpenLoop.Shell.Common` + 三资产库全绿；资产已物理搬进库项目，版本图指纹自动覆盖，不再有 I.csproj 的手写 Hash 门禁。
- 版本图计划（`PlanAsync` / `Decide`）：改单个资产只升该资产节点；改 A/I 牵动 openui、不再牵动 wwwroot；改 wwwroot 只牵动壳；tcf 不被后端牵动。
- 迭代端到端：分别只改一个资产，确认只对应该资产的发布落位更新、壳不因此重启（openui）或因 tcf 变更而重启；A/I 不再发布 `wwwroot`，全局技能库与壳 `wwwroot` 各自版本一致。
- 接口契约：单测比对通过 + Puppet Loop 核查记录在案。