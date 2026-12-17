# OpenLoop 章程（charter）

> 只记不可推断的架构与流程约束。实现细节见 `docs/DESIGN-DUAL-PROCESS.md`，
> 版本管理见 `docs/DESIGN-VERSIONING.md`。
> 改动本文件等于改 agent 行为，保持短、可执行。

## 1. 角色

- **壳（shell）**：进程编排者（不止一个）。正式壳拉起并监督 Worker（A）与 Loop（I），负责版本 stage / 重启 / 回滚；**Bot 壳**（`-BotMode`）是同一份壳程序的另一种启动形态，只拉 A、不拉 I、单会话，见 §1 的「Bot 形态」。多个壳共存时 A 可能先被别人拉起（先认领、再拉起，拉起失败就退让），A 归第一个拉起它的壳所有、可改守护任意在场壳，退出时不主动杀 A，除非没有别的壳。
- **Worker（A，外用）**：面向用户工作——会话、工具、审批、trace。
- **Loop（I，内省）**：OpenLoop 自己的 Worker——它的用户是 OpenLoop 本身。负责 Core/Service、A、I、壳与可迭代组件的开发、除虫、维护，并编排二进制迭代；同时观察 A 与壳的工作状态、用户的判定，演进工作区 Harness 参数。
- Loop 的工区覆盖**部署态**（安装根：`src/` 下的源码克隆、`backends/`、`versions/`）与**开发态**（源码仓库与同级组件），两种布局等效，路径一律由 `SourceSync` 解析。
- Loop 可以改自己的源码；I 的二进制换版由 A 在收到交接单后执行（I 不能换自己，也不能在运行中替换壳）。
- **共享优先于对称复制**：A 与 I（agent 侧）、壳侧的 Worker 与 Loop 视图，凡不涉及角色本质差异的逻辑一律共用同一份实现——服务侧收敛到同一宿主与运行管线（如 `WorkerSessionService.RunAsync`），壳侧收敛到同一视图基类（`RemoteSessionView`），Web 壳与 WinForms 壳对齐同一功能；角色差异只通过回调 / 角色件注入（权限边界、系统提示词、工具面、会话 id 前缀等），不为对称而各写一份。对齐审计见 `docs/AUDIT-PARITY.md`。
- **演进**是「非即时集中分析」：findings 与运行证据先攒着，到点（或用户触发）才集中分诊一次，把每条观察判成 **harness / source / unknown**，再分派——harness 类出激活集候选并过 Gate，source 类写派单给源码修复，unknown 留到下一批。**迭代**才换二进制。两条线互不触发。
- **Harness = 工作区级的七类可演进对象**：**Prompt**（系统提示词模板 + `AGENTS.md`）、**Skill**、**Rule**、**Limit**、**Guard**、**Hook**、**Mcp**（Limit/Guard 含自愈：连接重试、免费额度恢复、退化输出、参数修复等）。全部按工作区生效，同一份二进制在不同工作区可以是不同形态；Hook 与 Mcp 例外——它们**全局安装、只按工作区启用**（`%APPDATA%\OpenLoop\hooks\<id>`、`mcp\<id>`），没有「工作区的版本」。右侧栏 **Harness 页**是入口：看/改这些对象、看考核题、触发演进与回滚。
- **TargetCentricSession（目标中心会话）**：会话可以绑定一个「唯一编辑目标」。目标类型：系统提示词模板、`AGENTS.md`、任意工作区内的文本文件、整个文件夹（树形管理器），以及 svg / html / glTF 三类非文本目标（左栏「预览 / 源码」两页）。左栏呈现目标原文，用户通过聊天告诉模型怎么改，模型负责组织并落盘；用户不直接改文本，编辑只在内存、用户点保存才落盘。入口 `/sysprompt`、`/agentsmd`、`/tcf <路径>`。
- **TargetCentricFacility（TCF）**：左栏编辑器这类「面向用户的文本多轮可视化编辑交互工具」的统称与扩展架构——性质类似内建 Tool 但不常设（内建于壳、特定任务才启用；**系统提示词只常驻「它存在、干什么用、要用户 `/tcf` 授权」这一句概念，具体动作清单与 `sessionId` 不进提示词与常设工具表，只在面板打开后经由用户消息注入**）；agent 经 Puppet A/B 面的专用属性与 Action 操作编辑器本体（按区段读写/替换/插入/撤回/保存），编辑只在壳内存、实时可见，用户确认前不落盘，关闭=隐藏且有未保存内容时通知 agent 询问用户。一次性可视化交互建议走 openui 技能（LoopApp）；TCF 未启用时 LoopApp 也可承担多轮雕塑性任务，启用 TCF 后才由它接管。设计见 `docs/DESIGN-TCF.md`。

- **三种会话类型**：**Worker**（跑在 A，面向用户干活，可派生/可互读）、**Loop**（跑在 I，OpenLoop 自己的 Worker，见 §5）、**Bot**（跑在 A，`mode=bot`）。Bot 是 Worker 的**真子集**：提示词、工具协议、reasoner、审批、trace、自愈全部复用，只做减配——减会话（单会话、每次启动新建、存工作区 `.openloop/chats`）、减工具（无 `CollabStart/CollabMonitor/ReadSession/MarkFinding`）、减命令（无 `/new /fork /btw /complain /report`）、减界面（无新会话、无托盘新建）、**不拉 I**。Bot 不参与演进/迭代/评测（没有 I 就没有这三件事）。
- **Bot 形态与租约**：`OpenLoop -BotMode`（WinForms 与跨平台壳同参数）。工作区租约 `<workspace>/.openloop/owner.json` 只硬拦一件事——**同一工作区第二个 Bot**（有效 = pid 存活 且 心跳 5 分钟内 且 `machine` 是本机；跨机器残留一律视为可接管）。**正式壳不参与租约**：Bot 与正式壳允许同时跑，配置并发写靠账本跨进程锁「逐次合并」，不靠互斥。Bot 身份登记在 `<workspace>/.openloop/bot.json`（不含 sessionId，每次启动是新会话）。设计见 `docs/DESIGN-BOT-MODE.md`。

## 2. 权限边界

Loop 的写权限**只限**：

1. OpenLoop 的配置目录（`%APPDATA%\OpenLoop`，`versions/` 除外）；
2. OpenLoop 的源码仓库工作树（`<安装>/src/openloop` 与同级组件仓库）——Loop 对它负完全管理责任，目标是可用性、可维护性、可迭代性；
3. 安装路径下的配置与文档（`<安装>` 根下的 json / md 等非二进制文件）；
4. 来源会话工作区里的临时目录（`.openloop/tmp`：附件、生图等产物）。

其它工作区默认不写（来源会话的源码也只读）；全局配置许可才放开。

二进制（`backends/`、`versions/`）只经迭代/换版流程产出与替换，Loop 的工具只读。

Loop 的**读**权限只限：

1. OpenLoop 的安装路径（源码、二进制、参与编译的组件仓库）与配置目录；
2. 本 Loop 会话**来源会话**的工作区——`/complain` 转发、Worker「转给 Loop」带过来的那个工作区。

其它项目的工作区不读；要看外部信息走 WebFetch。读用于查状态、读证据与读源码，绝不越界写。

**Bot 的权限与普通 Worker 会话完全一致**：同一个 `WorkspaceScope`（越界要审批，默认不开工作区外），不写 `%APPDATA%\OpenLoop`（除读设置）、不写别的工作区。它的产物落点只有两处：本工作区的 `loop/findings.jsonl`（`RecordFinding`，那是产物不是待办，Bot 不处置所以不给 `MarkFinding`）与 `.openloop/traces/`；涉及 OpenLoop 自身的问题走 `ReportHost` 投到全局宿主投递箱 `%APPDATA%\OpenLoop\host-inbox`（不往安装目录造 `.openloop`），由正式 OpenLoop 启动时 `DrainHostInbox` 并入自己的账本。

文件工具（ReadFile / ListDir / Grep / WriteFile / EditFile / ReadEvidence / ReadSkill 等）的边界在代码里逐路径判定（realpath 后比前缀），
模型绕不开；`.openloop` 默认受保护（证据只经 `ReadEvidence`，它自己禁掉 `eval`）。
Shell 多一层——`cwd` 必须在边界内，参数里的绝对路径一旦越界就按风险操作要求用户批准，
没有审批通道直接不执行；危险命令（删根、格式化、关机等）不经审批直接拒绝。

## 3. 源码同步（启动时）

启动后先确保源码在本地，并对比「源码版本」与「运行版本」：

| 情况 | 动作 |
|---|---|
| 源码版本 == 运行版本 | 无动作，记录状态 |
| 源码版本 **高于** 运行版本 | 记为「可迭代」，由壳提示/用户确认后**才**动：一轮迭代 = 全量构建 → 发布壳 → 换 A → A 更新 I → 壳自己重启。自动迭代另有门槛（≥3 个新提交、工作树干净、60 分钟冷却、未被用户跳过，`AutoIterate`），不是一有差异就换。 |
| 源码版本 **低于** 运行版本（源码过老） | 警告，三条路：保持现状（能跑，但据此迭代可能比运行版本旧）/ 用户提供最新源码 / 以当前二进制为参考**自愈补源码**（反编译 exe 补缺的部分，耗大量 token，需用户拍板）。只在迭代窗口与系统提示词里说明，不打断会话。 |

- 仓库地址**默认**为 `https://github.com/xiaoyuvax/OpenLoop.git`、`https://github.com/xiaoyuvax/PuppetCore.git` 与 `https://github.com/xiaoyuvax/ChatFlow.git`；可由仓库根 `components.json` 按组件覆盖（换 fork 只改该组件的 `url`），主仓库不在清单里时在顶层 `mirrors.openloop` 声明镜像。内置官方地址另有 Gitee 镜像兜底（`SourceSync.Backups`），用户 fork 没有镜像。
- **存放位置跟安装路径绑定**，不放在用户配置目录：

  | 内容 | 路径 |
  |---|---|
  | 安装根 | 可执行文件所在目录（可用环境变量 `OPENLOOP_HOME` 覆盖） |
  | OpenLoop 源码 | `<安装根>/src/openloop` |
  | PuppetCore 源码 | `<安装根>/src/PuppetCore` |
  | ChatFlow 源码 | `<安装根>/src/ChatFlow` |

  理由：源码的可见性必须与二进制一致——装在私有目录就都私有，装在公共目录就都公有。
  若源码放私有目录、二进制放公共目录，多用户系统上会出现跨用户竞争（谁能改源码、谁在跑哪份二进制说不清）。
  源码与二进制同根，版本比较才有意义：`<安装根>/src/openloop` 的版本号就是「下一次迭代要编译的那份」。
- **开发布局**（当前目录就是 OpenLoop 仓库）：组件用同级检出（`../PuppetCore`、`../ChatFlow`），Loop 的写入边界包含这两个同级仓库。**安装布局**没有同级检出，克隆落在 `<安装根>/src/`。两处都只在缺检出时克隆：PuppetCore 必须，ChatFlow 仅 Windows 版本（其它平台不参与编译）。
- 同步只 `fetch`，不 `reset/checkout` 覆盖 Loop 在工作树里的改动；开发检出按本地工作树判断源码版本，
  只有安装布局（`src/` 克隆）才以远端记录为准。
- `src/PuppetCore` 用来同步演进 Puppet 工具：Puppet 是 Loop 探查 A + 壳状态的主要通道，可按需修订。
- `src/ChatFlow` 同为可迭代组件（与 `openloop` 平级，壳在编译期按同级路径引用其源码）：对话渲染/交互归它，迭代后随 Windows 版 OpenLoop 一起编译。

## 4. 版本与换版

- **每个版本节点自带一个版本声明文件**：内置节点用各自 csproj 的 `<Version>`，壳用 `ShellVersion.props`（Windows 的 `src/OpenLoop.App` 与非 Windows 的 `src/OpenLoop.Shell` 共用这一个号），外部组件用 `components.json` 登记的版本文件。只有以**源码方式参与编译**（ProjectReference）的组件才是版本节点；走包的不算（包版本已含在消费者指纹里）。
- **运行版本与声明版本是两回事，两边都参与判断**：现役号优先取**运行中二进制自报的版本**（A/I 报自己、壳读自己的 exe；库与外部组件没有二进制，退回声明号）；声明号代表「下一次要编的那份」。自动升版**会把新号写回声明文件**（`VersionBump.WriteVersion`），所以升完号源码是脏的。
- **指纹 = 源码树 + 构建配置 + 包闭包 + 上游**：`VersionGraph` 把节点源码目录的 git tree 条目、仓库根的构建配置（`Directory.Build.props` / `Directory.Build.targets` / `Directory.Packages.props` / `global.json` / `NuGet.config` / `OpenLoop.slnx`）、该目录解析后的包版本、上游各节点的 `id@版本#指纹` 一并取 SHA256。上游一变下游指纹必然变，**级联不需要另写规则**。
- **升版规则：** 指纹与上一轮记录不同，或声明号被人手工改过，就算污染 → 重编，目标号取 `VersionBump.NextVersion(声明号, 现役号)`：声明号更高就用声明号，否则在现役号上 **patch +1**。上一轮计划过、但还没发布成功的节点**沿用同一个号重试**，不往上跳。指纹基准是 `versions/state.json` 里「上一次整轮成功发布」的记录，不是提交历史。
- **冷启动（没有 state 基准）另有判据**：二进制自报号与声明号不一致、或上游这轮动过，就算污染；壳这一层再补一条源码内容判据（当前工作树 vs 上次发布时 `PinSource` 记下的 tree，`PublishedSourceChanged`）——只看声明号会漏掉「源码改了但没升号」。
- **依赖图（`VersionGraph.Nodes`）：** 外部组件（`components.json`）→ core → service → {shellcommon, a, i} → 三个资产节点（`wwwroot` 过渡期 upstream 是 `[shell, a, i]`、P4 后收敛 `[shell]`；`openui` 是 `[a, i]`；`tcf` 无上游）→ shell（upstream = service + shellcommon + 相关组件）。只用于打包、不参与编译的引用不算依赖。
- **不使用平台相关的文本脚本：** 运行态不生成、不调用脚本文件；需要替换进程时，由构件自己的可执行文件以子命令完成。（用户资产的启动脚本不在此列，见 `docs/DESIGN-BOT-MODE.md`：那是用户显式要求时生成的，不是运行态自动生成。）
- **构建前把工作树定格成 git tree 对象**（`Snapshots.Tree` → `PinSource` 写进版本目录的 `source-ref.txt`：`ref` / `commit` / `tree`），每个版本目录都能追到「哪份源码编出来的」。**不自动提交到分支**；`GitService.Commit` / `Push` 只在用户显式触发时跑（先推 origin，再按清单顺序推镜像；浅克隆先 `fetch --unshallow`）。
- 迭代只能由 I 发起（`IterationService`），壳只执行机械动作；用户先确认谁升版、现版本 → 目标版本、变更摘要。
- 顺序固定：**全量构建 → 发布壳产物（此步不重启）→ 换 A → A 启动后更新 I → 最后壳自己交接重启**。A 与 I 不同时换；I 不能换自己，I 也不重启壳（A 代换 I，壳发起交接 helper 自我重启，A/I 不随旧壳退出）。无窗口迭代只换 A/I、不换壳。
- **版本存档布局：** `versions/<role>/<版本+sha8>/` 每份产物一个目录；`versions/current.json` 记每个角色当前跑哪份（**只有壳写**）；`versions/previous.json` 记上一版（崩循环时回退用）；`versions/state.json` 是运行态版本基准（**只有 I 写**，整轮成功才 `Promote`）。
- **回退不是整链快照，是按角色退回上一版目录**：失败时 `IterationRunner.RollbackAsync` 用计划阶段记下的 `current.json` 快照，只退**确实换过**的角色（先 I 后 A），重新 `Stage` 旧目录并重启。壳不在这条链上——换壳前把安装目录整份备份，新壳在窗口期没进界面就还原备份并重起旧壳（`ShellUpdate`）。构建不通过就停在源码树，保留改动供下一轮修，不产生半成品版本。

## 5. Loop 会话

- Loop 会话属于 OpenLoop 自身，不按用户项目分：同一工作区（OpenLoop 源码工作树）下可以有多段 Loop 会话（id `I-<8位hex>`，会话板 `@I`），讨论的都是 OpenLoop 自身的改进；要看某个项目，就用 `/complain`、转交把那个项目带进来当只读来源。
- **Loop 会话的工作区恒为 OpenLoop 自身工作区**（`LoopScope.SessionWorkspace` = 源码工作树）：`/complain`、`/new`、`/fork`、转交、设置与 Harness 助手起的 Loop 会话都建在这里。衍生会话属于哪个工作区只看它自己的 `workspace`，**不从源会话推**——源会话的工作区只是**只读**的检视对象（写只写的它的 `.openloop/tmp`）。例外只有显式点名工作区的入口（记忆账本的评测会话按被评测工作区建）。
- `/complain` 起的 Loop 会话建在 OpenLoop 工作区，来源会话的工作区只读；Loop 只写 OpenLoop 自身工作区（全局配置许可除外），也只处理本会话工作区的 findings。
- 会话右侧栏的 **Harness 页**管理与该工作区相关的可演进对象：**七类** = **Prompt**（系统提示词模板 + `AGENTS.md`）、**Skill**、**Rule**、**Limit**、**Guard**、**Hook**（工具调用前后的挂钩程序）、**Mcp**（MCP 服务端）；另有考核题草稿与评估报告，可触发演进/回滚。Harness 配置窗体按 Skill / Rule / Limit / Guard / Hook / MCP 六页管理启停与参数（Prompt 走目标会话，不在该窗体里）。Hook 与 Mcp 是**全局安装、按工作区启用**（`%APPDATA%\OpenLoop\hooks\<id>`、`mcp\<id>`，装不等于用）。Worker 与 Loop 会话各挂一份，入口与文案一致。
- 会话里可以读证据、读源码、**写配置/源码/安装路径**；写路径之外一律按审批处理。
- 会话产出应落到账本/提案（`RecordFinding`、`RecordRegression`、`MarkFinding`、`ProposeTask`），而不只是留在对话里；findings 分三类、id 前缀区分：`F-` 普通（走 harness/source 分诊）、`V-` 回归核验项（`regression=true`：改动已落盘、要构建/换版/真实操作后才能观察，只进账本「人工核验 / Puppet 核验」两栏）、`S-` 安全审查项（`security=high|medium|low`：单列「安全审查」栏，不进分诊）。
- **findings 只记「还没处置、且能分派到某个对象」的观察**（source/target/object 三字段定性）；当场修好的问题写进回复或提交，不进 findings；有时效性的进度项（「测试/构建未做」「视觉核对未做」「二进制未替换等换版」）也不进——下次构建或换版即失效。用户可用 `/report [工作区名|host] [harness|prompt|skill|rule|limit|guard|code] <观察>` 直接投一条（默认记本工作区；工作区名重名时用父目录前缀区分，`host` = OpenLoop 工作区），只落账、不启动会话、不触发演进。
- 处置状态记在 `loop/triage.jsonl`（追加式，按 id 取最后一条），一次演进 = 一个批次（`B-<时间>`）。记录带**方向** `target`（harness / source / unknown / security，取最后一条带 target 的记录为准，落账自报的只是初判）与**回归核验结果** `verify`（manual / puppet / passed / failed，只对 `regression=true` 的条目有意义）；状态值 `open / triaged / dispatched / processing / done / dropped / verified`。
- 上下文从哪里来：`/complain` 只起 Loop 会话、不附上下文，Loop 用 `ReadSession` 自行读源会话轮次与工具步骤（会话已关闭则读记录文件）；`/debug` 已并入 `/complain`，没有单独入口。
- 改系统提示词模板与 `AGENTS.md` 走 **TargetCentricSession**：`/sysprompt`、`/agentsmd` 打开目标模式（`/agentsmd global` 改全局 `%APPDATA%\OpenLoop\AGENTS.md`，原 `/globalagents` 并入），左栏呈现、聊天驱动模型落盘，模板变更登记进账本（`kind=prompt`，内容哈希为版本）。
- 其它目标类型同一套机制：`/tcf <路径>` 打开工作区内的文件或文件夹（`docs/plan.md`、`plan.md`、`/docs/plan.md` 等价；空路径 = 本会话工作区文件夹，开树形管理器）；`.svg` / `.html` / `.gltf` / `.glb` 在左栏有「预览 / 源码」两页，glTF 按覆盖层 sidecar 雕塑、`.glb` 资产本身不改（见 `docs/DESIGN-TCF.md` §10）；文件夹目标走 `TargetFolderCreate / Delete / Rename / List`，直接落盘。
- Harness 有**两种生效方式**（`.openloop/loop/harness.json`，Harness 页一键切换）：
  - **用户直配**（默认）：Prompt / `AGENTS.md` 的改动下一个会话直接生效（登记即激活）。
  - **A/B 评测**：改动先暂存为候选包（`.openloop/eval/candidate/`：`meta.json`、`activation.json`、`result-baseline.json` / `result-candidate.json`），过同一套考核题且严格更好才激活并覆盖正式文件。**候选只有一份**，重复评测会覆盖；未采纳的继续改或丢弃。左栏标题带「（候选）」。
