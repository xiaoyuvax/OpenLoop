# 决策记录：可迭代资产的归属、版本管理与依赖拓扑

> 状态：**已拍板（2026-12-05），尚未实现**。全部拍板结论见 §5（资产归属）与 §5.2/§7.1（F-9907765e 全量合并）；本文只记录已确认的事实、设计共识、取舍与风险；不包含任何已落盘的代码改动。
> 目标读者：拍板者与后续实现者。本文各处的 `路径:行号` 是本轮调查时的现状，实现前需复核是否已漂移。
> 关联：`docs/PLAN-VERSION-MANAGEMENT.md`（版本图）、`docs/DESIGN-OPENUI.md`、`docs/DESIGN-TCF.md`。

## 1. 背景：为什么要重新调整

可迭代资产（Web 壳 `wwwroot`、openui 技能、TCF 预览 runtime）当前把**内容指纹常数**放在 I 源码里（`src/OpenLoop.I/WebShellAssets.cs:20`、`OpenUiAssets.cs:21`、`TcfAssets.cs:14`），由 `OpenLoop.I.csproj:1` 的 `InitialTargets` + 内联任务 `VerifyAssetTask`（`OpenLoop.I.csproj:30-73`）守住"改资产必须同步改 Hash，否则编译失败"。

当时这么放的理由写在源码注释里，例如 `OpenUiAssets.cs:9`「放 I 而不是壳，是因为 Web 壳跨平台部署没有 WinForms 壳」、`WebShellAssets.cs:6-9`、`TcfAssets.cs:6-8`。

**这个前提是错的**：跨平台部署时确实存在壳进程——`src/OpenLoop.Shell/Program.cs` 是非 Windows 的控制台壳，它与 WinForms 壳（`OpenLoop.App`）共用 `OpenLoop.Service`（`Supervisor`、`ShellUpdate`、`LoopAppPaths`、`TcfPaths` 等）。因此"挂 I 才能让没壳的平台收到更新"不成立。

此外，把资产指纹挂在 I 上违背边界：I 是 agent 运行时，资产是壳/前端侧的东西；后端小改与前端资产版本互相污染。目标是把三者改造成**独立版本节点**，与壳/后端形成清晰的依赖拓扑，由 dotnet 版本图做依赖检查。

## 2. 现状事实（调查证据，均未改动）

### 2.1 壳不宿主 Web UI，也不依赖 wwwroot / openui 的程序集

| 事实 | 证据 |
|---|---|
| 壳发布时主动剔除 wwwroot，注释"壳不宿主 Web 界面（A/I 各用自己 backends\wwwroot）" | `src/OpenLoop.App/OpenLoop.App.csproj:48-55`（`DropShellWwwRoot` target） |
| wwwroot 随引用方 A/I 复制到各自输出目录 | `src/OpenLoop.Service/OpenLoop.Service.csproj:21-24`；`AppPaths.WwwRoot` 默认 exe 同目录（`AppPaths.cs:34-41`，可用 `OPENLOOP_WWWROOT` 覆盖） |
| Web UI 与业务 API 宿主在 A/I 的 bus 上，不在壳 | `src/OpenLoop.A/Program.cs:27-44`（`WebUiHandler` / `WebPuppet` / `WorkerApiHandler`），`WebUiHandler.cs:9`「A 与 I 各宿主一份」 |
| 非 Windows 壳只把浏览器地址指向 A 的 bus | `src/OpenLoop.Shell/Program.cs:42-44` |
| openui 技能是运行时按路径查找，不是编译引用 | `LoopAppPaths.FindSkill`（`LoopAppPaths.cs:91-110`）按环境变量 / 工作区 / `%APPDATA%\skills\openui` 找 `SKILL.md` + runtime |
| openui 的 LoopApp 工具 A、I 双侧都注册 | `WorkerSessionService.cs:219` + `WorkerScopeRules.cs:23-27`；`LoopSessionHost.Run.cs:709-710`，注释"与 Worker 同一份工具" |
| openui / TCF 资产由迭代末尾同步到 `%APPDATA%` | `IterationRunner.cs:453-466`（Service 层，两壳共用） |
| TCF 预览页消费端只在 WinForms 壳（`TargetPreviewView` UserControl + WebView2），但资产发布不区分平台 | `TargetPreviewView.cs:9-17,62-63`；`TcfPaths.cs:1-44`；`IterationRunner.cs:461-466` |

结论：**壳对 wwwroot / openui 既无编译期程序集依赖，也无运行时资产依赖；壳对 TCF 有资产消费关系（仅 WinForms 消费端），资产本身两平台都发布。**

### 2.2 版本图机制要点

- 版本节点定义在 `src/OpenLoop.Service/Source/VersionGraph.cs:34-54`：`core/service/a/i/shell` 为内置节点，`shell` 的版本文件是 `ShellVersion.props`，源码目录按平台在 `OpenLoop.App` / `OpenLoop.Shell` 间切换；外部组件从 `components.json` 读，靠 `Consumers` 推导上游（`VersionGraph.cs:57-62`）。
- 节点指纹 = 内容（git tree hash）+ 构建配置 + 包闭包 + 上游版本/指纹（`VersionGraph.cs:125-166`），上游变化自动级联（`IterationRunner.cs:184-186`）。
- 迭代计划依赖节点顺序：下游节点的 `versions[up]` 必须已就位（`IterationRunner.cs:145`）。
- `IterationRunner.cs:301-322` 把三个资产目录与三个 I 侧指纹文件列为"I 的计划内改动"，`IterationRunner.cs:453-466` 是资产同步发布步骤。
- `OpenLoop.App.csproj:29-32` 在 Debug 下以 `ReferenceOutputAssembly=false` 引用 A/I（仅为把产物拷进 `backends/`），Release 发布不含 A/I。任何新建资产库若引用 A/I，须沿用这个模式，避免污染壳发布产物。
## 3. 已达成的设计共识（2026-12-05 已拍板）
1. 提取 `OpenLoop.Shell.Common`：两个壳共享、A/I 不引用的独立层；承载两壳专属部分（`Supervisor`、`ShellUpdate`、`ShellHandoff`、`LoopAppPaths`、`TcfPaths`）；三个资产的指纹/版本管理也在这一层。
2. wwwroot / openui / TCF **分成三个独立版本节点库**，各自独立升版；删掉三个手写 Hash 常数 + `I.csproj` 的 `VerifyAssetTask` 门禁，改由版本图的 git tree 指纹自动覆盖资产内容变化。
3. 三个资产目录**物理搬进各自库项目的 `SourceDir`**，指纹自动覆盖；所有引用路径随之调整。
4. 依赖拓扑见 §4：wwwroot/openui 的 upstream=`[a,i]` 且壳断开依赖（独立迭代，壳只用其资产、不依赖其程序集）；tcf 无 upstream、归 Shell.Common、两平台都发布。
5. 接口的 js↔后端字符串契约靠**单测**（前端 API 路径提取 vs 后端路由表比对）+ **Loop 核查（交由 Puppet 核查，不需人工）** 强化，不由 dotnet 编译检查。

## 4. 目标依赖拓扑

```
a, i  ←(upstream)—  wwwroot 资产库      壳不依赖 wwwroot 库（断开）
a, i  ←(upstream)—  openui 资产库       壳不依赖 openui 库（断开）
       (无 upstream)—tcf 资产库  ←(依赖)— 壳
```

| 资产库 | upstream | 谁依赖它 | 发布落位 | 资产变更触发 |
|---|---|---|---|---|
| wwwroot | `[a, i]` | A、I 使用资产；壳**不依赖** | A/I 的 `backends/wwwroot` | 库自身迭代时单独同步，不依赖壳升版 |
| openui | `[a, i]` | A、I 的 agent 使用技能；壳**不依赖** | `%APPDATA%\skills\openui` | 库自身迭代时单独同步，不依赖壳升版 |
| tcf | `[]` | 壳消费（当前仅 WinForms 消费端），两平台都发布 | `%APPDATA%\tcf\runtime` | 库自身迭代时单独同步 |

说明：
- wwwroot / openui 的 upstream 为 `[a,i]`，含义是"A/I 升版时这两个资产节点被标 polluted 并升版，需重新审视接口是否仍匹配"——这是**强制同步信号**，不是自动的契约验证。
- tcf 无 upstream，后端改动不牵动它；它变则壳跟着升（壳消费它）。
- 三库全部独立迭代；发布步骤只在对应资产节点被标为更新时执行，与壳是否重启解耦。

## 5. 拍板结论（2026-12-05）

### 5.1 已拍板

1. **分成两库**：wwwroot 与 openui 各成独立版本节点库（不合并），TCF 为第三库；三库独立升版。
2. **`OpenLoop.Shell.Common` 边界**：把 Service 里两壳专属的部分（`Supervisor`、`ShellUpdate`、`ShellHandoff`、`LoopAppPaths`、`TcfPaths`）**一并按职责迁入**，连同三个资产的指纹/版本管理；A/I 不引用此层。
3. **资产物理位置**：三个资产目录**物理搬进各自库项目**的 `SourceDir`，指纹自动覆盖，所有引用路径随之调整。
4. **接口契约验证**：单测做"前端 API 路径提取 vs 后端路由表"比对；Loop 核查交由 **Puppet 核查（不需人工）**。

### 5.2 已拍板：F-9907765e（壳/A 双队列合并）——全量合并

用户已拍板：**全量合并壳/A 双队列、统一模型、同步 Worker/Loop/Web 三侧**，不取"只修表象"方案。详见 §7.1；该 finding 待实现后回写 done。
## 6. 风险与实施约束

1. **运行时落位不同步**：版本节点只保证发布时版本对，不保证资产到运行时位置。wwwroot 要铺到 A/I 的 `backends/wwwroot`（或把 `AppPaths.WwwRoot` 指向共享位置），openui/tcf 铺到 `%APPDATA%`。否则出现"库新、运行时读到旧资产"的错配。
2. **js 字符串契约编译期验不了**：dotnet ProjectReference 只给构建顺序与强制升版信号，验不出 `/api/sessions` 是否仍有效；靠 §3.5 的单测 + Puppet Loop 核查补，别把"加了依赖"当成"契约不会破"。
3. **Release 产物污染**：资产库若引用 A/I，必须 `ReferenceOutputAssembly=false`，否则壳/库的发布产物被 A/I 程序集污染。
4. **版本图节点顺序**：新节点排在各自 upstream 之后、shell 之前；`IterationRunner.cs:301-322` 的"I 计划内改动"白名单要随迁移调整，否则改资产目录会被判意外改动。
5. **迁移期一次性风险**：三个 Hash、三个 csproj 门禁、迭代白名单、发布同步逻辑要协同改，漏一处即构建失败或发错版本；当前工作树有其它会话在改壳文件，实施要避开并发窗口。
6. **TCF 消费端仅 WinForms**：资产两平台发布已定，但非 Win 环境暂无消费端；Web 壳将来若补 TCF 预览，应复用同一份 `%APPDATA%\tcf\runtime`。
## 7. 关联但独立的悬置项（本架构决策之外）

- **F-243606b1**（无壳时 A/I 互救）：用户决定**暂不动**，维持"壳是唯一 spawner"；已另记 F-dec6ac59。
- **F-f307117e**（ConnMan 同节点验证翻转）：用户决定 **drop**（属 ConnMan 外部仓库，与 OpenLoop 工作区无关），本工作区不再处理，账本已标 dropped。
- **F-9907765e**（壳/A 双队列合并）：用户拍板**全量合并、统一模型、同步 Worker/Loop/Web 三侧**，详见 §7.1；已另记 F-89a90110，待实现后回写 done。

### 7.1 F-9907765e 详细说明（用户已拍板：全量合并）

**问题是什么。** 用户在壳里敲一条消息（停止/运行中插队/排队），先进壳自己的队列 `_queue`（`SessionView.cs:83,1799-1803`，落盘 `PendingStore`）；而 A 进程里还有另一条队列 `session.Pending`（`WorkerSessionHost.cs:35,111`，`EnqueueAuto` 在 `:209-230` 写入）。两条队列并存，靠壳轮询 A 的快照 `snapshot.Pending`（`WorkerSessionHost.cs:1733`）单向同步显示，但**不合并**。原 finding 的症状是：免费额度自愈从 A 侧直接发"继续"（`WorkerSessionHost.cs:1395` 走 `session.Pending`，不经壳），壳轮询发现前 `_running` 还是 false，用户输入被直接送进 A 队列、界面队列栏看不到——这个核心症状已由 `SyncFromWorker` 置 `_running` + `TrackExternalAsync` 跟随（`SessionView.cs:2684-2695,2484-2512`）修复。

**残留 shortcut。** `SessionView.cs:1436-1437` 的注释写明："壳自己的队列（_queue）和 Worker 的队列（snapshot.Pending）是两套，轮询还没发现『别人发起的轮』时提交的消息会落到 Worker 队列里看不到；要合并得让队列栏直接读 Pending。" 即残余风险只在**短竞态窗口**（外部刚发轮、壳轮询还没跟上时用户恰好输入）。

**为什么是"大改"。** 两套队列各有独立语义：壳侧 `_queue` 管 Immediate/AfterTurn、编辑/删除/撤回、附件、Paused、落盘恢复（`PendingQueue`）；A 侧 `session.Pending` 管 `PendingSend.Immediate/NoticeKind/Auto`、由 `TakeBatch`（`WorkerSessionHost.cs:1640-1646`）按"即时/宿主通知"分组发送、失败轮不续发（`WorkerSessionHost.cs:1150`）。合并要统一两套模型（尤其 NoticeKind/Auto/附件/暂停语义），并同步 Worker / Loop / Web 三侧队列视图与键位语义（`AGENTS.md` 约定两侧一致）——改动面大、回归成本高。

**能否只修表象。** 可以：不合并队列，只在竞态窗口把用户输入 mirror 进 `_queue` 显示，代价小、不动发送语义。

**用户拍板（2026-12-05）：全量合并。** 不取"只修表象"——要求**合并成一套队列、统一模型、并同步 Worker / Loop / Web 三侧**。实现要点：以 A 侧 `session.Pending`/`PendingSend` 为单一事实源（含 Immediate/NoticeKind/Auto/附件/暂停语义），壳队列栏直接读 `snapshot.Pending`（`WorkerSessionHost.cs:1733`）渲染，壳不再维护独立的 `_queue`/`PendingStore`；`SessionView.cs:1436-1437` 的 shortcut 注释随之删除。三侧队列视图、键位与暂停/打断语义按 `AGENTS.md` 约定逐项对齐，配套回归用例覆盖 Stop/软打断/立即/等本轮/失败轮不续发/附件/宿主提示等场景。该 finding 待实现后回写 done。

## 8. 验证方式（实现后）

- `dotnet build OpenLoop.slnx`：两壳 + A/I + `OpenLoop.Shell.Common` + 三资产库全绿；资产已物理搬进库项目，版本图指纹自动覆盖，不再有 I.csproj 的手写 Hash 门禁。
- 版本图计划（`PlanAsync` / `Decide`）：改单个资产只升该资产节点；改 A/I 牵动 wwwroot/openui；tcf 不被后端牵动；壳只被 tcf 牵动（wwwroot/openui 断开后）。
- 迭代端到端：分别只改一个资产，确认只对应该资产的发布落位更新、壳不因此重启（wwwroot/openui）或因 tcf 变更而重启；A/I 的 wwwroot 与全局技能库版本一致。
- 接口契约：单测比对通过 + Puppet Loop 核查记录在案。