# OpenLoop 开发约定

## 定位

- OpenLoop 是一个自演进 agent 设施：**Worker（前台）** 面向用户干活，**Loop（后台）** 是 OpenLoop 自己的 Worker——开发与维护它的源码、编排二进制迭代，并观察 Worker 与用户判定来演进工作区 Harness 参数。
- Worker 与 Loop 各自是独立进程（A / I，同一个壳拉起与收摊），活动周期不同：Worker 跟任务走，Loop 由事件驱动（**演进**由 DrainSpool 攒够新证据后自动启动、跑到结束条件；**观察/开发轮**仍由人工发起——用户消息、/complain、转交或 Puppet，无人触发时 Loop 不自己开观察轮）。
- Loop 的工区 = 部署态 + 开发态两种布局（等效）：具体路径以系统提示词「布局与路径」一节为准，本文件只记规则；源码有完全管理权，二进制只读（只经迭代/换版流程改）。
- **每次只迭代一个角色**：迭代 Worker 时 Loop 不变，反之亦然；两者二进制可以分别替换（`versions/<role>/`），但协议号必须对齐，替换只能走「登记 → 交接 → 重启 → 回滚」。
- **Worker 与 Loop 的 harness（agent 中性的控制逻辑）及壳 UI 的基本功能始终保持一致对齐**：只有角色/功能区分造成的合理差异可以例外；改一侧时同步检查另一侧。更具体地说，优先共用同一份实现而非对称复制：A/I 的服务逻辑收敛到同一 `SessionService`/宿主，壳侧 Worker/Loop 视图收敛到 `RemoteSessionView`，Web 壳与 WinForms 壳对齐同一功能；角色差异（权限、提示词、工具面、id 前缀等）用回调/角色件注入。章程级原则见 `charter.md` §1「共享优先于对称复制」，对齐现状与已允许的差异见 `docs/AUDIT-PARITY.md`。
- **Worker 与 Loop 的会话窗口按同一套界面操作体验实现**：输入框与排队队列（Enter/Ctrl+Enter/Shift+Enter 语义、「立即/等本轮」、编辑/删除、Stop 后暂停续发）、停止/打断、附件、模型选择、右侧预览等操作，两侧行为、提示文案与状态复位必须一致；允许的差异只有角色本身造成的部分——刻意的视觉识别设计，以及工具/能力范围（如 Loop 的迭代、仓库动作）不同。改一侧的交互语义时，另一侧同轮对齐（含 Web 壳同一功能的对应文案）。
  - 键位语义（两侧、含 Web 壳与提示文案同一套）：Enter=本步后发送（运行中软打断本轮，收尾后先发这一条）、Ctrl+Enter=本轮后发送、Shift+Enter=软换行。
  - 「立即/等本轮」必须可双向切换：切回「等本轮」、删除该条或进入编辑都要收回打断（A 侧发 `Interrupt(on:false)`，Loop 侧 `_interrupt` 跟随 `AnyImmediate`）；打断标记留在原地会让整批排队消息在步后提前发出。
  - 失败轮（`执行失败：…`、额度耗尽等错误中断）不续发队列：步后与轮后都不发，队列留在原地；等新的输入（用户发送，或自愈发的「继续」）激活会话后，才按原规则继续处理队列。
- **Web 壳（`src/OpenLoop.Service/wwwroot`）与 WinForms 壳（`src/OpenLoop.App`）同样要保持对齐**：同一功能在两侧都要有，Web 的布局与交互尽量按 WinForms 的布局（左项目/会话、中对话、右详情/预览、顶部状态与模型）还原，不要各写一套信息架构。
- **Harness 是工作区级的七类对象**：**Prompt**（系统提示词模板 + `AGENTS.md`）、**Skill**、**Rule**、**Limit**、**Guard**、**Hook**、**Mcp**；Limit/Guard 含自愈参数（连接重试、免费额度恢复、退化输出、参数修复）。激活集与二进制分开管理（`.openloop/` 存运行态），同一二进制在不同工作区可以是不同形态。
- **Hook / Mcp 是「全局安装、按工作区启用」的扩展**（与 Skill 的区别：技能可以有工作区副本，挂钩程序与 MCP 端点不存在「这个工作区的版本」）：
  - 安装层：`%APPDATA%\OpenLoop\hooks\<id>\hook.json`（`command` / `args` / `timeoutMs`）与 `%APPDATA%\OpenLoop\mcp\<id>\mcp.json`（`url` 或 `command`/`args`、`keyEnv`/`keyFile`、`timeoutMs`），各一份独立清单，**不写在 `plugin.json` 里**；读写走 `ExtensionStore`，运行时装载走 `ExtensionCatalog`（`src\OpenLoop.Service\Plugins\`）。根路径由 `AppPaths.HooksRoot` / `McpRoot` 给出（可用 `OPENLOOP_HOOKS_ROOT` / `OPENLOOP_MCP_ROOT` 覆盖）。
  - 激活层：账本特征 `hook.<id>` / `mcp.<id>`，与 skill 同一套「在不在激活集」语义。Worker（`WorkerSessionService`）与 Loop（`LoopSessionHost.Run`）开轮都按激活集装载，**没激活的一个都不接**；拿不到激活集时与其余 harness 同口径（全部关闭）。
  - 装不等于用：`ListObjects` 时按安装现状登记特征并清掉已卸载的引用（`RegisterFeatures` / `Prune`），但新装的不自动启用。
  - 界面：设置页「挂钩」「MCP」两页管安装（全局，无工作区副本）；Harness 配置窗口的「挂钩」「MCP」两页管本工作区启停，没有参数与恢复默认（参数在安装清单里）。
  - 旧 `plugin.json` 里的 `mcp` / `hooks` 段仍被读到（`ExtensionCatalog` 的只读兼容，按 url/command 去重），但 `PluginCatalog.IsPlugin` 不再把「只有 mcp/hooks」的清单算作插件：它们不出现在插件页，也不在插件目录起进程。
- **演进 = 非即时集中分析**：findings 与运行证据先攒着，到点集中分诊一次，判 `harness / source / unknown`；harness 类出激活集候选并过 Gate，source 类写 `loop/dispatch/<batch>.md` 派单，状态记 `loop/triage.jsonl`（追加式，按 id 取最后一条）。`/report` 只落账、不触发演进。
- **问题账本（`LedgerForm`）是演进的可视化流程设施**（Worker 壳的 Harness 页与 Worker 会话的「问题账本」按钮打开；账本只属于该工作区项目，不跨工作区）：findings 分 `源码 / Harness 方案 / 未分诊 / 安全审查` 四栏（未分诊在最前），每栏都有类型/状态/级别筛选与搜索框、全选与删除（删除 = 记为 `dropped` 并从列表隐去，`findings.jsonl` 原文保留），勾选支持 Shift 连选；顶部工具栏（提供商 / 模型 / 只看免费 / 推理强度）指定本窗口启动的处理与评测会话用哪个模型，不写回设置；可勾选、刷新、看统计。未分诊栏「启动分诊」对**勾选**的条目起一个同工作区可见的会话判方向（`MarkFinding` 带 `target` 回写，状态留 open；OpenLoop 自身工作区起 Loop 会话，其它工作区起 Worker 会话；Worker 提示词让 agent 直接读该工作区的 `.openloop/loop/findings.jsonl`，Loop 用 `ReadEvidence`）；**落账时自报的 target 只是初判**：`triage.jsonl` 里没有带 target 的记录就不算分诊过，条目留在未分诊栏、可被重新判方向。源码栏「启动处理会话」按工作区归属起会话：工作区 = OpenLoop 源码工作树（`LoopScope.SourceRoot`）时起 **Loop 会话**（Loop 才是 OpenLoop 自己的 Worker，源码有完全管理权、有证据通道），其它项目工作区起该工作区的 **Worker 会话**（提示词带 finding id，处理完用 `MarkFinding` 回写 done/dropped；账本是该工作区项目的内部设施，源码类 findings 指该项目的源码）；Harness 栏「启动评测」让 I 生成候选包（`CandidateStore`，**只有一份**，重复评测覆盖它），再起两个可见评测会话各调 `RunEval(baseline|candidate)`（`RunEval` 只在 I 上，评测对象仍是该工作区项目的 Harness），两侧都返回且候选严格更好才可采纳；「演进一轮」由用户采纳（激活版本 + 裁决 + 评估报告 + 本轮 findings 标 done）。自动演进只生成候选包，不自动评测/采纳。窗口只是流程设施，所有动作都能手工完成。
- **findings 只记「尚未处置、且能分派到某个对象」的观察**（当场修好的写进回复/提交；「测试未做」「视觉核对未做」「二进制未替换等换版」这类进度项不记 findings，用 `RecordRegression` 记入回归核验清单——问题账本的「人工核验 / Puppet 核验」两栏，等本项目下一轮构建/换版后处理）；用户入口是 `/report [<工作区名>|host] [harness|prompt|skill|rule|limit|guard|code] <观察>`：默认记本工作区，工作区名默认取文件夹名、重名时用父目录前缀区分（`old/veniceman`），`host` = 当前 OpenLoop 实例自己的工作区；WinForms 与 Web 共用 `FindingTriage.Report`。Worker 与 Loop 都只处理本工作区的 findings：Worker 用 `RecordFinding` 记本工作区项目的问题；涉及 OpenLoop（宿主 agent）自身的改进用 `ReportHost` 呈递给 OpenLoop 工作区（agent 渠道，与用户的 `/complain`、`/report host` 平行）；Loop 只写 OpenLoop 工作区（全局配置许可或来源会话 `.openloop/tmp` 除外）。各项目工作区的 Harness 配置与账本操作互相独立，只有 `/complain`（用户）与 `ReportHost`（agent）两条渠道从项目工作区指向 OpenLoop。
- **TargetCentricSession**：会话可绑定一个唯一编辑目标（系统提示词模板 `prompts/system.md` 与 `AGENTS.md`；以后可扩到 SVG/网页等）。实现是 `TargetPane` + `TargetSpec`（Kind/Title/Path/Actual），左栏呈现、文件 watcher 驱动刷新、可 undock 成独立窗体；用户用聊天让模型改、模型落盘，用户不直接改文本。加新目标类型 = 新 Kind + 呈现控件 + Bind，不改会话主流程。入口 `/sysprompt <要求>`、`/agentsmd <要求>`，Worker 与 Loop 窗口同一套语义，**默认只改本会话工作区**的 `.openloop/prompts/system.md` 与 `AGENTS.md`（工作区 system 模板替换内置默认；工作区 AGENTS.md 追加在全局约定之后），**不碰 OpenLoop 全局提示词/AGENTS.md**；`/agentsmd global <要求>` 才改全局 `%APPDATA%\OpenLoop\AGENTS.md`（原 `/globalagents` 命令并入这里）。带要求时先在本会话打开对应编辑器，再把要求作为普通消息发给本会话，由模型经 Target* 动作逐条改；编辑只在内存，用户点保存才落盘，可多轮修订（不再另起旁路会话）。不带要求只在本会话打开编辑器。系统提示词模板按内容哈希登记为账本 `kind=prompt` 特征，未登记的内容不采用。
- **会话衍生关系**：`/complain`、`/fork`、`/new`、转交、协作、目标编辑旁路创建的会话都经 `SessionLineage`（`%APPDATA%\OpenLoop\chats\lineage.json`）登记「衍生会话 → 源会话」一条边（Id / Role / Workspace / SourceId / SourceRole / SourceWorkspace / Purpose / Target），按衍生会话 id upsert；`Get`/`Find`/`Derived` 供回溯与复用。新增衍生关系只加 `Purpose` 常量，不改读写路径。
  - **`/new host`**：Worker 会话里的 `/new` 默认开同工作区的 Worker 会话；第一个词写 `host`（与 `/report host` 同一语义 = OpenLoop 自身工作区）时改为直接开一个新的 **Loop** 会话（`LoopScope.SessionWorkspace`，沿用来源会话模型与强度，按 `SessionLineage.New` 登记），剩余文本作首条消息；Loop 会话里的 `/new host` 同样消费掉 `host` 只当 `/new`。判据是 `SessionView.HostTarget`，两侧共用。
  - **`/fork` 不需要停止会话**：运行中也能分叉，正在跑的那一轮不在轮次清单里（内容还没收尾），复制的是它之前的轮次（`ChatFlowControl.ShowTurnPicker` 跳过 `Streaming`，`SessionView` / `LoopView` 两侧同口径）。不要让用户先停止再分叉，也不要为分叉去停会话。
  - **衍生会话的工作区看它自己的 `Workspace`，绝不从源会话推**：Loop 会话恒属 OpenLoop 自身工作区（`LoopScope.SessionWorkspace`），`/complain`、`/new`、`/fork`、转交、设置与 Harness 助手起的 Loop 会话都按它建；源会话的工作区只作只读来源记在 `SourceWorkspace`（唯一读它来决定读边界与 `.openloop/tmp` 写放行）。例外只有显式点名工作区的入口：问题账本的评测会话按被评测工作区建（`OpenLedgerSession(workspace, …)`）。
- **TargetCentricFacility（TCF）**：左栏编辑器这类工具的统称——面向用户的文本多轮可视化编辑交互，对同一数据做多轮雕塑性修改。性质类似内建 Tool 但**不常设**：内建于壳、只有壳支持才启用、不进提示词与常设工具表——**未启用时 agent 不知道它存在**；agent 的认知来自宿主临时插入的消息（文件路径 + 属性/接口指南）。agent 经 Puppet A/B 面的专用属性（长度/行数/脏标志/保存路径等）与 Action（区段读写、替换、插入、删除、尾部追加、撤回、保存）操作编辑器本体；编辑只在壳内存、实时可见，用户确认前不落盘；关闭=隐藏（内容驻留内存），有未保存内容时通知 agent 询问用户保存或放弃。保存路径放 tooltip，保存状态用图标+色彩复用保存按钮，工具栏按钮一律图标化（省多语种文案）。一次性可视化交互建议走 openui 技能（LoopApp）；TCF 未启用时 LoopApp 也可承担多轮雕塑性任务，启用 TCF 后才由它接管。设计见 `docs/DESIGN-TCF.md`。非文本目标（svg / html / gltf）用内嵌 WebView2 预览，编辑仍走文本缓冲；svg / html 已实现（`.svg` / `.html` 文件目标在左栏有「预览 / 源码」两页），glTF 与 three.js vendor 待补；面板 30 分钟无动作自动关闭并销毁 WebView2，有未保存改动时只标 `idleBlocked=dirty` 不销毁（方案与实现状态见该文档 §10、§10.11）。文件夹目标（`/tcf` 不带路径 = 本会话工作区）用树形管理器增删改、直接落盘，agent 走 `TargetFolder*` 动作（§11）。`/tcf <路径>` 不要求精确写法：`plan.md`、`docs/plan.md`、`/docs/plan.md` 等价，按 `TargetPathResolver` 解析；输入不存在时只回至多 3 条最接近的候选，不静默打开相近的另一项；工作区外要过越界审批。
- **Harness 两种生效方式**（`HarnessMode`，`loop/harness.json` 存 mode，Harness 页与 Web 同一颗切换按钮）：`direct` = 用户直配，Prompt / `AGENTS.md` 改了下个会话直接生效；`eval` = A/B 评测，改动先落候选包 `.openloop/eval/candidates/pending/`（编辑面换成候选文件，左栏标题带「（候选）」），演进时叠到候选激活集上过考核题，严格更好才 `CommitPending` 覆盖正式文件。候选未采纳前正式文件与当前激活集都不变。

## 构建与验证

- 构建：`dotnet build OpenLoop.slnx`
- Core 测试：`dotnet test tests\OpenLoop.Core.Tests`
- ChatFlow 测试：`dotnet test ..\ChatFlow\ChatFlow.Tests`（跨仓库引用）。同级组件在源码根上一级的 `..\<组件>`，不是 `D:\PUB\<组件>`；改了组件源码（`ProjectReference` 走源码）要一起编消费方（`src\OpenLoop.App`/`src\OpenLoop.Service`），只编组件不算验证接口。
- ChatFlow 多目标框架（net7~net10）：构建不要带 `-f`，否则 `net7.0` 的 `#if` 分支漏编。
- `dotnet build`/`dotnet test` 的 stdout 在中文 Windows 是本地码页（工具里看是乱码）：判成败只看退出码。
- Web 壳前端改完跑 `node --check src\OpenLoop.Service\wwwroot\app.js`。
- 无独立 lint；Release 编译即类型检查。
- 不要用 `dotnet build -t:Compile` 做语法检查（跳过资源生成，之后的增量构建会复用坏产物）；若用过必须 `dotnet build --no-incremental` 重建。
- 运行前先结束旧进程（`OpenLoop.exe` 文件锁）：`Stop-Process -Name OpenLoop -Force`
- 启动：`Start-Process <bin>\OpenLoop.exe -WorkingDirectory <repo根>`（默认工作区 = CWD）。Puppet 默认在 loopback 上启用，key 自动落盘，见下节。
- 启动 OpenLoop 后确认 `D:\PUB\ConnMan\connman.exe` 已在跑（VPN 节点自动切换靠它，免费额度自愈也依赖它）：没有就 `Start-Process 'D:\PUB\ConnMan\connman.exe'`。

### WSL2 / Linux 版发布与测评（frontier-harness-eval 在 WSL 里跑）

- **用途**：Linux 版（A/I/壳）在 WSL2 Ubuntu-22.04 里编译与运行，供 frontier-harness-eval 这类只有 Linux CLI 的评测工具用。实测链路 2026-12-06 跑通。
- **环境**：WSL2 Ubuntu-22.04；SDK 在 `/root/.dotnet`（dotnet 10.0.404，不在 PATH，用 `export PATH=/root/.dotnet:$PATH`）；git 2.34.1；源码工作树在 `~/olsrc/src/openloop`（从 Windows `/mnt/d/PUB/OpenLoop` tar 拷入，含未提交改动），组件在 `~/olsrc/src/{PuppetCore,ChatFlow,FastColoredTextBox}`。
- **构建发布**（在 WSL 原生盘做，绕开 /mnt/d DrvFs 慢 I/O；脚本在仓库 `scripts/build-linux.sh`，拷到 WSL 后重跑即 `sh ~/olsrc/build-linux.sh`）：
  ```sh
  sh ~/olsrc/build-linux.sh
  ```
  脚本内容：`dotnet publish src/OpenLoop.Shell|A|I` 各 `-r linux-x64 --self-contained true -o ~/olsrc/dist/{shell,backends}`，再组装 `~/olsrc/run/`（壳在根、A/I 在 `backends/`）+ `chmod +x`。**注意**：PuppetCore 的 NuGet.config 里有 Windows 本地源 `D:\PUB\Nuget Packages`，WSL 里 restore 报 NU1801 是预期，必须带 `-p:RestoreIgnoreFailedSources=true`。
- **启动**：
  ```sh
  cd ~/olsrc/run && export OPENROUTER_API_KEY=$(cat ~/.config/OpenLoop/openrouter.key)
  nohup ./OpenLoop > ~/olsrc/run/shell.out 2>&1 &
  ```
  壳从 `backends/` 拉起 A（127.0.0.1:19180）/ I（127.0.0.1:19181），打印 `界面 http://127.0.0.1:19180/?key=<bus.key>`。密钥存 `~/.config/OpenLoop/{bus.key,openrouter.key,puppet.key}`（0600），`OPENROUTER_API_KEY` 环境变量注入。
- **验证就绪**：
  ```sh
  K=$(cat ~/.config/OpenLoop/bus.key)
  curl -s -H "X-OpenLoop-Key: $K" http://127.0.0.1:19180/api/capabilities   # {"worker":true,"loop":true,...}
  curl -s -H "X-OpenLoop-Key: $K" http://127.0.0.1:19181/api/capabilities   # {"worker":false,"loop":true,...}
  ```
- **端到端冒烟**（建会话 → 发任务 → 验文件）：
  ```sh
  K=$(cat ~/.config/OpenLoop/bus.key); mkdir -p ~/smokework
  curl -s -X POST -H "X-OpenLoop-Key: $K" -H 'Content-Type: application/json' \
    -d '{"id":"smoke-001","workspace":"/root/smokework","model":"openrouter/free","effort":"low"}' \
    http://127.0.0.1:19180/api/sessions
  curl -s -X POST -H "X-OpenLoop-Key: $K" -H 'Content-Type: application/json' \
    -d '{"tag":"user","text":"创建 linux-smoke.txt，内容写 ok"}' \
    http://127.0.0.1:19180/api/sessions/smoke-001/messages
  # 轮询 state → done 后：
  cat ~/smokework/linux-smoke.txt   # 期望 ok
  ```
- **停止**：`kill -TERM <壳pid>`（SIGTERM 让 Supervisor 收摊，A/I 随之退出；不要 pkill 裸名）。
- **换源码重测**：Windows 侧改了代码 → 增量同步到 WSL（`tar --exclude='*/bin' --exclude='*/obj' --exclude='logs' --exclude='.openloop' -cf ~/openloop-tree.tar src/openloop src/PuppetCore src/ChatFlow src/FastColoredTextBox` 从 `/mnt/d/PUB/OpenLoop` 打，WSL 侧解到 `~/olsrc` 覆盖）→ `sh ~/olsrc/build-linux.sh` → 重启壳。Linux 侧不提交、不推（改动都回 Windows 工作树）。
- **模型密钥**：Linux 配置不能直接用 Windows 的 DPAPI 密文；`~/.config/OpenLoop/settings.json` 不存在时默认模型 `openrouter/free`，密钥只认 `OPENROUTER_API_KEY` 环境变量。需要别的模型先在 Linux 侧填 settings 或换 env。

## 运行时验证（Puppet A/B 面）

- **A 面（`/agent/*`）**：开发期全反射调试，key 见下；**B 面（`/appagent/*`）**：用户 Agent 的具名 Action 通道，凭证在框架写的发现档案 `%LOCALAPPDATA%\Puppet.AppAgents\OpenLoop.<pid>.json`（`probe`/`help` 免凭证，其余带 `Authorization: Bearer <key>`）。两面调的是同一批公开方法，结果同源；区别只在 A 用位置参数、B 用按名参数（未知/缺必填直接 400）。
- **壳的操作面按 Action 范式写**：`public` 实例方法返回 `OperationResult`/`bool`（= 成败可观察）即自动进 B 的 manifest；`string`/`string[]` 查询方法只属于 A/内部，不要为了 B 去改它们的返回形状。新增操作时同步考虑两面，别写两份。
- **壳重启只走 `RestartShell` 动作**（`Puppet` target=shell）：它先起交接 helper、确认起来才退出；helper 等旧壳退出再拉起新壳，进到界面才算成功，失败重试 3 次；helper 没起来就留在当前壳。默认重启同一份二进制；`from` 给一个含 `OpenLoop.exe` 的目录则换到那一份（覆盖前备份、起不来回滚）——壳调试就按「编译/发布到临时目录 → RestartShell(from=目录)」走。**禁止用 Shell 杀进程/关窗口来「重启」**——那样壳直接消失、没人接手（2026-11-24 事故）。**只换壳，不动 A/I**：旧壳退出前写 `runtime/shell-handoff.json`（`ShellHandoff.Begin`），`Supervisor.StopAll` 见到本壳的交接标记就不收 A/I；新壳启动先 `ShellHandoff.PublishShell` 发布自己的 pid，A/I 的 `ParentWatch` 改守护它、新壳 `Ensure` 接手，正在跑的 Worker 会话与标签页按落盘状态接回。只有壳自己进程里的 Loop 轮 / Worker 旁路会被中断，它们在跑时动作会拒绝（`BusyInShell`）。
- 常用 B 动作：`OpenSession` → `SetComposerText` → `Send`（空闲=发送 / 运行中=立即发送（软打断本轮，收尾后先发；`immediate:false` 等本轮返回）/ 运行中且输入框为空=停止）；`StopSession` 硬停当前轮、`InterruptSession` 软打断（下一 step 前收尾）；`EnqueuePending`/`SendPendingNow`/`RetractPending`/`RemovePending` 管排队；`OpenLoop`/`SendLoop`（同样收 `immediate`）/`StopLoop` 管 Loop 会话；`DeleteSessions`/`RemoveProject` 是不可恢复的 High 风险动作。
- **右侧栏「网页」页是内嵌 WebView2 浏览器**（`BrowserView`）：**按需创建**——侧栏默认没有这一页，只有 Agent 调浏览器动作时才插入并选中（用户点不出空 WebView，避免白占内存），右键页签可「关闭网页」销毁实例。**浏览器按会话隔离**：每个会话有自己的 `BrowserView`（`ChatViewBase.ShowBrowser` 按会话建），Agent 的入口由 `Puppet` 工具把本会话 id 注入成 `*For` 动作的第一个参数（`OpenBrowserFor` 等），模型构造不出别的会话；`OpenBrowser` 会切到 owner 会话的标签页，其余动作不动用户当前页。默认锁定，只有 Agent 能操作；`OpenBrowser(url)`/`NavigateBrowser(url)`/`EvalBrowserScript(js)`/`BrowserScreenshot()` 驱动它（后三个在没有该页时也会自动打开），`SetBrowserInteract(true)` 解锁给用户点按，`UndockBrowser`/`DockBrowser` 在独立窗口与侧栏之间搬。状态看 `BrowserState`/`BrowserUrl`（宿主会按调用会话换成同一份）。`EvalBrowserScript` 返回 WebView2 的 JSON 结果（字符串结果带引号）。**`BrowserScreenshot` 需要「网页」页已激活**，否则 `CapturePreviewAsync` 失败且只报「截图超时」；`NavigateBrowser` 异步返回（`data` 是导航前的旧 URL），取页面内容前先轮询 `EvalBrowserScript("document.readyState")`，并检查 `location.href` 不是 `chrome-error://`（DNS/网络失败时 `NavigateBrowser` 仍回成功）；`BrowserScreenshot` 的 PNG 走 `asset` 链接（`/appagent/assets/<id>`）下载。侧栏最窄 360 DIP；再窄时工具栏按「系统浏览器 → 刷新 → 前进 → 独立窗口」收起按钮，保住地址栏。
- **LoopApp 的呈现方式与收尾**：右侧栏是竖版窄栏，只适合小表单/单列列表。`LoopApp(open)` 后壳在导航完成时量一次 DOM（元素数、表格列数、宽块、页高、横向溢出），内容多就自动搬进独立窗口，少就留在侧栏（判定与阈值在 `LoopAppLayout`，纯函数有单测）。`app.json` 的 `window: dock|float` 与 `size: [w,h]` 优先于实测；用户自己关掉独立窗口后本次不再自动浮出。任务做完（页面 `ui.submit` 过、本轮收尾）自动收起：隐藏页面 → 关独立窗口 → 摘掉「网页」标签，实例留着；收起且闲置超过账本 `limit.browser_idle` 分钟（默认 30，按工作区可配可演化）才销毁 WebView2。`LoopApp(close)` 可手动走同一条路。
- **B 面按实例强制串行**（并发 409 `instance-busy`），读类端点（manifest/state）不加锁；B 也认 `agentId`/`site` 协商参数。
- **窗口几何两套动作，单位不同**：`MoveAction`/`ResizeAction`/`SetBoundsAction` 收**物理像素**（WinForms `Bounds`）；DIP 版本由 Puppet 框架统一提供（`MoveDipAction`/`ResizeDipAction`/`SetBoundsDipAction`，x/y 相对目标屏工作区左上角，`screen` 选屏）。跨屏 DPI 不同时必须用 DIP 版本；各屏缩放比看 `Screens` 状态里的 `scale=`。窗体最小尺寸会钳制宽高（返回里会说明），核对用 `WindowBounds`（物理矩形 + 屏 + dpi）。
- **进程是 `SystemAware`**：窗口矩形能按目标屏换算正确，但内容仍按系统 DPI 渲染，跨到别的 DPI 屏会由 DWM 呈缩放画面（偏大/模糊都在这一层）。要彻底对齐得改 `ApplicationHighDpiMode=PerMonitorV2`，会动全局布局，需单独验证。
- **只用 Puppet 调试**：禁止 UIAutomation、`SendKeys`、`keybd_event`、模拟鼠标/拖动、系统级截屏——会抢焦点、误触菜单。要画面用 `CaptureAction`（应用内截图，不抢输入）；要状态用 `/agent/get`、`/agent/state`、`/appagent/state/*`、`/agent/logs`。Puppet 缺能力时在宿主加公开方法/属性，不要用 UI 自动化绕过。
- **key 落在共享配置文件里**：`%APPDATA%\OpenLoop\puppet.key`（用户目录，不进仓库）。启动时优先取环境变量 `OPENLOOP_PUPPET_KEY`（并同步写回该文件），否则读文件，都没有就生成一个；**其他 agent 直接读这个文件**拿 key，不必再向用户要、也不必注入环境变量。
- **日志只有一个根：`%APPDATA%\OpenLoop\logs`**，每个角色一个子目录，只有这三类文件：`logs\shell|a|i\OpenLoop_<yymmdd>_<HH>.log`（应用日志，`AppLog`/`LogRole.Use`，`AppLog.cs:33`，`LogMode.Native` 按小时分文件）、`logs\exit.log` 与 `logs\ui-heartbeat-<日期>.log`（壳的同步留痕：启动/退出/上次会话的卡死区间、UI 线程心跳 5 秒一行）、`logs\<role>.log`（`Supervisor` 捕获子进程 stdout/stderr 里的裸行：`[a] bus …`、握手、`Console.WriteLine` 与 Kestrel 打到控制台的那些；Wima 自己已落盘的行不再抄一遍，`AlreadyNative`）。`Puppet`/`PuppetWebServer`/`OpenLoop` 三个 logger 各自按小时写在同目录，都是 WimaLogger 的 Native 输出。早先 `LogRole` 按 `Environment.CurrentDirectory` 拼目录，从别的目录启动就会写进那棵树的 `logs\`（仓库根、各工作区里各一份，`D:\PUB\OpenLoop\logs`、`VeniceMan\logs` 就是这么来的）；现在固定 `AppPaths.DataRoot`。查日志先看 `logs\<role>\` 里当小时的 `OpenLoop_*.log`，`<role>.log` 只补壳侧信息与进程没进 Wima 之前的输出。
- **启动后先验 Puppet 再干活**：9090 常被 VeniceMan 占用、会自动后移到 9091+，逐个探测 9090-9099 找监听端口，用 `%APPDATA%\OpenLoop\puppet.key` 里的 key 调 `zcurl registry`（GET /agent/registry），返回 200 才算可用；没有监听端口说明启动失败，看 `/agent/logs`（`?name=OpenLoop`）或进程日志，不要靠界面肉眼判断。
- 调用时用 `export ZCURL_KEY=$(cat "$APPDATA/OpenLoop/puppet.key")`（或 `--key`）传入。**不要**把 key 复制进工作区、文档或提交。
- **多 agent 并发共用同一个 Puppet（常态）**：Agent 侧直接用 `Puppet` 工具——宿主已代报身份、响应自动附 `peers`/`chat`，`say` 带 `to` 即定向投递，不要手写身份参数。只有裸 zcurl 脚本才按 `GET /agent/docs` 带 `agentId`/`agentPurpose`/`agentOp`/`agentWaitEst` 与 `agentDone`；写操作先 `POST /agent/lock/acquire` 再显式 release，读操作不锁（`get`/`state`/`logs`/`CaptureAction`）。换 key 安全（同伴能读到新 key），危险的是重启进程——先 `GET /agent/book` 确认没有同伴。
- **A/I 自己的 Puppet**：A（19180）/I（19181）在 bus 端口上同时挂 `/agent/*`；内部 Agent 用 `Puppet` 工具 `target=self` 直调进程内 Hub（`ProcessWebRequest`，不经端口/网络），对端用 `target=a|i` 走 Puppet 接口。壳的地址按「自己那条清单记录 → `%APPDATA%\OpenLoop\puppet.endpoint`（且必须属于活壳）→ 在场壳清单 `runtime\shells.json` 里任一活壳」取（`PuppetBridge.ShellEndpoint`）：`puppet.endpoint` 只有一份，正式壳与 Bot 壳会互相覆盖、退出时互相删，单看它会指到已退出的壳或凭空消失；`target=shell` 探测同理。Web 页只是半个 Puppet（实例 `WebUi`：页面状态 + 截图挂钩，截图需页面勾选）。
- `POST /agent/invoke?instance=<壳实例名>&method=<名>`，body 为参数数组；实例名按壳种类取（正式壳 `MainForm`、Bot 壳 `Bot-<name>`，省略即当前壳）；路径参数用正斜杠（反斜杠会被 JSON 转义吞掉）。
- `GET /agent/get?instance=<壳实例名>&path=<属性>`；`POST /agent/set` body 为 `{"path":..,"value":..}`。
- 复杂对象判空看 `type` 不看 `value`：`value:null` + 真实 `type` = 有值；`type:null` 才是空。
- `POST /agent/invoke ... method=CaptureAction` body `[x,y,w,h]`（相对元素），返回 base64 PNG（用于看真实渲染）。
- AntdUI 等自绘控件点不到 → 统一走 `POST /agent/invoke ... method=Test`，body `["动词", 控件, 参数2]`（实现 `TestSurface`，`[PuppetTest]` 标记）：`tree` 列控件（路径|类型|名字|文本|坐标|可见可用）；`click`（按钮 / 下拉框 / Dropdown / 勾选框 / 订阅了 Click 的标签）；`settext`；`select`；`menu`；`key`（只发 Enter/Escape/Tab/方向键这类命名键）；`wheel`；`clicknowait`；`close`。控件先按 `Name`、再按可见文本找。
- 开模态窗口的按钮必须用 `clicknowait`（排队后立刻返回），轮询 `tree` 等到窗口出现，操作完用 `close`；直接 `click` 会一直阻塞到窗口关闭。
- 下拉列表 / 右键菜单等弹层不在控件树里：只能验证「展开了 / 选中了什么」，别指望 `tree` / `CaptureAction` 看到弹层内容。
- 同类不兼容控件的新动作加到 `TestSurface`，不要再往 MainForm 堆测试方法；整体移除 = 删 `PuppetTestSurface.cs` + MainForm 里 `Test` 字段与方法。
- 不要把测试面注册成第二个 Puppet 实例：那会让所有 `/agent/*` 调用必须带 `?name=`，已有脚本全失效。
- 截图前若窗口被最小化，先 `ShowWindow(hwnd, 9)`。
- **远程 API 测试须先经用户同意**：会调用真实模型/网关（产生费用）的操作，未经同意不得通过 UI、Puppet 或单测触发；纯本地测试（纯函数、控件状态、文件解析）不受限。
- **测试会话要保留**：用 Puppet 造的会话、项目和临时工作区一律不删，留给用户自己查看；需要清理时先问。

## 协作会话（发起方 / 协作）

- 设置页「协作」打开后，Worker 与 Loop 会话都多三个工具：`CollabStart`（分解任务并起若干**同工作区、平级**的协作会话）、`CollabMonitor`（交出会话 id，开始后台轮询）、`ReadSession`（读协作会话的轮次与当前状态：进行中 / 已正常结束 / 异常结束及错误信息）。两侧语义一致：Worker 的协作会话是同工作区的其他 Worker 会话（A 侧落盘，A 重启后探活接管），Loop 的协作会话是同工作区的其他 Loop 会话（壳内视图，壳重启后由发起方重新 `CollabMonitor`）。
- 发起方启动协作后不再自己动手，只做分解、监测与协调；协作会话不是子 agent，没有父子调用栈，只在同一工作区各干一段。
- 协作分组按文件/模块聚簇：会改同一文件（或同一函数、同一配置项）的条目放同一组，各组负责范围写进 prompt。宿主给每个协作会话注入同一段「协作约定」（`CollabTools.Brief`）：开工前 Puppet 广播负责范围、只改自己范围内、跨范围先私信协商、冲突报主控裁决；协作会话之间可以互相 `ReadSession` 读轮次、`Puppet` 留言协调（`ReadSession` 始终可用，不限发起方）。
- 监测汇报经 `WorkerSessionHost.EnqueueAuto` 作为仿用户消息插进发起方队列，`WorkerSessionSnapshot.PendingAuto` 标出哪几条是自动插入的；自动消息一律按「立即」入队（当前轮在下一个 step 前收尾后先发，不等整轮跑完），WinForms 队列栏与 Web 都用特殊底色 + 自动图标区分。
- 协作会话默认沿用发起方已完成的轮次（同模型才复用前缀缓存），也可由发起方用 `context` 另给上下文；协作会话一律沿用发起方的模型与强度（`CollabTask` 没有 model 参数）。轮询间隔见设置页「协作」（`CollabPollSeconds`）。全部会话结束或不可恢复地中止后监测自动停止，协作登记随 `.json` 落盘（A 重启后探活接管续跑监测；Loop 侧壳重启后按同一份 sidecar 补记收尾并清档案）。暂不支持跨工作区。
- **留言板分两块：Worker 会话登记在 @A、Loop 会话（跑在 I）登记在 @I**：各写自己进程内的 `AgentBook`；`SessionBoard.Peers` 与 Puppet 工具的 `book`/`chat` 合并两块板并按工作区过滤（同工作区的 Worker 与 Loop 互相可见），`say` 只写本会话所在的那块板。壳不登记会话，过渡期的本地 Loop 回退才经 `/agent/*` 远程写（I- 先投 @I）。
- **留言板私信（`say` 带 `to`）只对发送方与目标可见，并会主动投递**：`Puppet(target=.., action="say", text=.., to="A-xxxx")` 写板成功后，`PeerDelivery` 把这条以「会话私信」的协作提示正文推进目标队列（Worker 走 `WorkerApiClient.NoticeAsync`，Loop 走 `LoopApiClient.SessionNoticeAsync`；本进程能直投走 `PeerDelivery.Local`），目标不必来读板。只投同工作区的会话（`PeerDelivery.Resolve` 按 `AgentIdentity.Workspace` 比对留言板上的 Purpose，`to` 也可只写前缀）；别的会话不投，工具结果里会说明「只留在留言板上」。省略 `to` 才是广播——广播要对方主动读，没读到就错过。
- **私信可见性在会话侧过滤**：留言板宿主按 `to` 记账，但读接口不按观看者裁剪，所以 Agent 走 `Puppet` 工具 `chat`/`book` 时，合并视图只留「发送方或目标是我」的留言（`PuppetTool.Board`），`say` 的响应也过 `BoardPrivacy.Filter`。用户自己看的 `[Puppet]` 页不过滤。新增读板路径时同样要过这一层，别把别人的私信漏出去。
- **「同工作区新会话已启动」只播报正在跑一轮的会话**：开轮时 `SessionBoard.Opening` 把留言板上的 `EstimatedWaitSeconds` 标成非 0（`SessionBoard.RunningWaitSeconds`），轮次收尾（正常/停止/失败，含 Loop 的 `finally`）用 `SessionBoard.Finished` 归零；`AnnouncePeers` 只认 `PeerInfo.Active`。会话登记在板上要留 30 分钟，光看「还在不在」会把早就停手的会话当成新会话播报一条没用的协作提示。

## 环境自足

- 环境不满足时 OpenLoop 先保证能接入模型对话，再把缺口写进提示词促使 agent 请用户补齐，**不自己改系统环境**（装 git、反编译补源码都要用户拍板）。判定与文案只在 `EnvironmentGuide`（`src\OpenLoop.Service\Source\EnvironmentGuide.cs`），探测结果带 5 分钟缓存、A/I 启动各 `Warmup()` 一次。
- 缺 git：系统提示词「环境自足」一节 + 会话开场一条宿主提示（`noticeKind=host`，`Auto=false`，与自愈「继续」同一口径：界面折行淡黄底、可删），请用户装 git 并加进 PATH。
- 源码比运行版本旧：只进提示词与迭代窗口（`IterationPlanResult.SourceOlder`），给「保持现状 / 以当前二进制为参考自愈补源码（反编译 exe，耗大量 token）」两条路，等用户选。
- 源码拉不下来：静默——二进制照常跑，`SyncAsync` 不再反复重试；说明只出现在系统提示词与迭代窗口（`SourceUnavailable`），不打断会话。
- 只有本地副本（没有配置 origin）：`GitService` 的仓库状态带 `PushBlocked`/`PushNote`，迭代窗口与 Loop 页的「提交并推送」按钮灰掉、只本地提交，并提示用户把本地仓库提交到自己的远程仓库（或 fork 后由 Loop 改 `components.json` 的 url）。origin 指向官方仓库时**不**靠地址判死——作者能推、非作者 403，只在迭代计划（`SourceSync.CanPushAsync(verify: true)` 的 `push --dry-run`）与真正 push 时（`ForkHint`）实测。
- 源码类缺口只对 OpenLoop 自身工作区成立（`IsOwnWorkspace`）：用户项目工作区的 Worker 会话只提示 git，不灌「源码过旧/拉不下来」的噪音。
- 主仓库拉不下来时按 `SourceSync.Backups` 换备用仓库再试一次（OpenLoop / PuppetCore / ChatFlow 各有一个 Gitee 镜像），只对内置官方地址生效，用户 fork 没有镜像。

## 免费额度自愈（ConnMan）

- 免费模型额度耗尽（`provider.free-limit` / `free usage limit` / `免费额度`，判据 `ServerNotice.IsFreeLimit`；`IsQuotaFailure` 也认 429/402 等额度文案，用于界面提示与失败轮兜底）后，A 的失败轮收尾会调 `FreeLimitRecovery.TryStart`（`src\OpenLoop.Service\Worker\FreeLimitRecovery.cs`）：换时速网络节点 + 验证可用性这件事交给独立仓库 `..\ConnMan`，OpenLoop 只负责触发和收尾。**瞬时的 429（并发打满/上游排队）不走这里**：它在 reasoner 里就按指数退避重试掉了，根本不会成为失败轮。
- 契约（A 面，参数名是 `name` 不是 `instance`）：`POST /agent/invoke?name=ConnMan&method=StartRecoveryAction` body `[sessionId, model]` → 轮询 `GET /agent/get?name=ConnMan&path=RecoveryState`（`idle|running|ready|failed|exhausted`）→ `ready` 时给原会话 `Send(id, "task", "继续")`；`exhausted` = 本轮节点已挪满一圈，收工不重试。
- 端点与 key 取 `%APPDATA%\ConnMan\puppet.endpoint` / `puppet.key`（ConnMan 启动写、退出清空）；文件不在或连不上都退避重试（ConnMan 可能在更新/重启），这是可选自愈。
- 只对 `opencode/*` 模型生效；每个会话独立重试：前 3 次间隔 5 秒，之后指数退避封顶 5 分钟，直到用户动了该会话（`Send`/`Stop`/`SetModel` 等会加 `Session.UserEpoch`）。并发由 ConnMan 自己拒绝（`StartRecoveryAction` 回「已有恢复在跑」）。
- **「继续」不拦免费额度**：`provider.free-limit` 的恢复动作本身就是「换节点 → 再发一条继续」（宿主自愈发的与用户手点的同一条链路），壳侧「长重置窗口连续 3 次就拦下继续」的护栏（`ServerNotice.FailureGate.ShouldBlockContinueFromHistory`）对它是例外，见到 `IsFreeLimit` 直接放行；402/余额不足等没有自愈链路的额度失败仍然拦。即便上游建议 17 小时后重试，免费额度按节点计，换节点就可能立刻可用，不能按等待时长预判停手。
- 环回 HTTP 必须 `new HttpClientHandler { UseProxy = false }`：VPN 开着时系统代理就是 mihomo 自己。

## 连接失败重试

- 轮内连接层失败（拒绝连接、DNS 失败、连接被重置；状态码 408/502/503（`OpenCodeHttpException`，503 即 opencode 自己重启的 `service_starting`）；OpenCode 报的 `provider.transport`/`ECONNRESET` 文本也算，判据 `OpenCodeReasoner.IsConnectFailure`）不判这一轮失败：按 `RetryBackoff.Next`（前三次 5 秒，之后指数退避封顶 5 分钟）重试到连上为止，界面状态显示「连接失败，N 秒后重试」；`Stop`/软打断才收尾。500/504（语义模糊，可能这一轮本身不行）只重试 2 次就报错（`IsLimitedRetry`）；其余 HTTP 状态错误与上游报错照旧直接抛。
- **429 瞬时限流：指数退避、无限重试**（模型并发打满 `model_concurrency_rate_limit_exceeded` / `at capacity` / `overloaded`，等一会儿上游就有容量）。OpenAI 兼容通道在 `ClassifyStatus(429, body)` 判 `Transient`，并在 `SendWithRetryAsync` 里单独计数走 `RetryBackoff`（5s 起、封顶 5 分钟），不吃 5xx 的 `TransientRetryLimit` 额度——它和连接层失败同属「等一会儿就回来」；OpenCode 通道由 `OpenCodeReasoner.IsRateLimited`（429 或限流文案）并入 `RetryConnectAsync`。**唯一例外是免费额度耗尽**（`ServerNotice.IsFreeLimit`：`provider.free-limit` / `free usage limit` / `免费额度`）：这一类重试只会一直撞墙，直接抛给宿主走 ConnMan 换节点（`FreeLimitRecovery`）。401/402/403 鉴权额度仍不重试。
- OpenAI 兼容通道把上游错误塞进 **200 的 SSE 帧**（`choices` 为空 + `error`，例如 AMD 中转的「Trae 嵌套流式事件无效」）：`OpenAiCompatibleReasoner` 抛 `StreamErrorFrameException`，与停滞同计 `StreamStallLimit` 次重发；额度/鉴权类（`ServerNotice.LooksQuota` 且不是限流）不重发、原样交给宿主；**瞬时限流类不占停滞额度**（`LooksRateLimited` 命中就重置计数重发，否则「连续 3 次」会在上游持续满载时把整轮判死）。重发用尽抛 `UpstreamStreamFailureException`，`AgentSteps` 按柔性收尾（`GuardStopText.Upstream`，带已执行步骤）交回用户，不再把整轮判失败——那种一轮可能已跑了一两百步。

## 静默自愈（计时型）

- **没有错误号的第三种自愈**：运行中的会话长时间既没有真实输出（思维链/正文/工具行/步骤收尾，`Signal`）也没有状态通报（等待模型/重试/审批，`MarkNotice`）时，`SessionHostBase.SweepSilence`（15 秒节拍）断掉当前请求、把一条宿主提示「已经 N 分钟没有收到任何输出，已断开这次连接并继续」排进队列，按软打断语义收尾，收尾后由队首这条「继续」开下一轮——与免费额度自愈共用「轮后队列」这一个落点，消息一律 `noticeKind=host`。
- 不打断受控等待：工具在跑（`ToolsInFlight>0`）、本地限流（`CallRate.IsWaiting`）、reasoner 自己的退避、审批/确认（`Prompts`）、`Paused`/`Interrupt`/`Compacting` 一律跳过，这些是自己会回来的等待。
- 参数在工作区账本：`limit.silence_sleep`（默认 300 秒；运行中超过它界面标「睡眠」，0 = 不标）与 `guard.silence_recover`（`enabled` / `after` 默认 900 秒 / `max` 默认 3；`max` 是连续自动续跑上限，用户发消息清零）。两侧 `BeginRound` 每轮读一次，区间校验在 `CandidateValidator`。
- 「睡眠」标识四处同源（`HostSession.Sleeping` → 快照 `sleeping`）：WinForms 标签页换静态 zzZ 并停掉呼吸节拍、会话列表「睡眠」徽标、平铺视图整块淡橙高亮（`TiledView.SleepingColor`）、Web 壳状态点 zzZ（`app.js` 的 `Dot`）。

## 安全回顾评估（宿主判定）

- **触发由宿主统计，不问模型**：一轮里出现过工作区外访问、写/改文件或装/卸技能、shell / 技能脚本、对外网络访问（含命令里带 curl/wget/scp/ssh/git push 这类）任一类，收尾后宿主发一条 `noticeKind=security` 的宿主消息，要求模型**只做一轮安全回顾、不许继续原任务**。判断口径在 `OpenLoop.Core.Safety.SecurityReview`（`Classify` 按工具名与参数判类别，`ReviewPrompt` 出提示词）。**判据宁缺不误报**：网络命令词按「词」比对（不做子串，`encode`/`LedgerConcurrencyTests` 里的 `nc` 不算）；盘符路径要求前面不是字母数字与 `.:/\-`（URL 里的 `s://` 不算），JSON 转义残渣（`s:\n`）也不算；文件类工具（ReadFile/WriteFile/EditFile/Grep/ListDir 与原生 read/write/edit/grep/glob）只拿路径参数判「工作区外」，正文里的路径不算。
- **回顾轮只留一句结论正文**：提示词要求模型这一轮**只写一句结论**——无线索写「未发现可疑问题」，有线索写「N 条：首条摘要」，详情一律进 `RecordFinding`。宿主收尾**不再**另挂 `kind=security` 折叠行（同一句话会显示两次）；模型一个字没写时宿主才补这一句，别让轮次空着。`AgentState.SilentRound`（构造时按 `SecurityReview.IsReviewPrompt` 定）让 `ResponseGuardStep` 跳过空正文重试与兜底文案。宿主统计清单（那轮的 user 行）界面隐藏（`turn.SuppressUi`，WinForms 与 Web 同一口径），只作为模型的输入。旧文件里宿主曾另挂的 `kind=security` 折叠行在 `ChatHistory.RestoreDerived` 读回时清掉，老会话也不会重复显示。两侧 `NoticeKindText` / `app.js` 的 `security` 标签统一是「安全回顾」。
- **无论用户是否授权都要回顾**：审批放行、自动审批、完全许可都不取消这一步——授权只代表这次允许执行，不代表事后不用复核。
- 模型的结论用 `RecordFinding(security="high"|"medium"|"low")` 落账，`target` 恒为 `security`：这类条目单列进账本**「安全审查」栏**，不进 harness/source 分诊与派单（`FindingTriage.IsSecurityEntry` / `OpenEntries` 已排除）。等级三档：`high` = 数据外泄/凭据暴露/不可逆破坏/越权写入工作区外；`medium` = 范围或权限超出必要、留下敏感残留；`low` = 流程瑕疵。
- **高等级立即问用户**：收尾时宿主把本轮新增的 high 安全审查项开一张 `category=security` 的确认（与审批框同一套，`ApprovalGate`），用户选「处理」→ 宿主再发一条 `noticeKind=security` 消息，要求模型评估影响、给出立即止损与后续加固两套方案，**这一轮不改文件**，方案交用户拍板；选「暂不处理」→ 只发通知。
- **中低等级只发通知**：`AppNotify`（Web 侧为页内通知）提示已存档，到问题账本「安全审查」栏适时处置。
- 安全审查栏的处置流程与源码栏同一套：勾选后「启动处理会话」按工作区归属起 Loop / Worker 会话（提示词不同：带安全等级与处置要求），处理完 `MarkFinding` 回写 done/dropped。

## UI 规则

- **每个面向用户的 WinForms 窗体都有「改进此页」入口**：窗体里带 `_btnImprove` 图标按钮（`_tips.SetToolTip(_btnImprove, Localization.T("MenuImprovePage"))`），所有 Tab 页的页头右键菜单至少有「改进此页」一项（`AntdUI.ContextMenuStripItem`，`ID="improve"`，对象取被右击的那一页、拿不到才退回当前页）；点击统一走宿主 `MainForm.OpenImproveSession`，区域描述照邻近实体的 `OnImprovePage` 写法，不要各写一套。没有页概念的装饰/瞬时窗口（`TabDragGhost`、`ShellRestartBanner`）除外。带控制盒的窗体另有系统菜单（标题栏右键 / Alt+Space）的「改进此页」一条：由 `SystemMenuImprove`（`Program` 与 `BotShell` 入口各 `Install()` 一次）按窗体类型/标题统一挂接，新窗体不用再写。
- Worker（`WorkerSessionHost`）与 Loop、旁路的会话展示保持一致：流式正文一律用 `AgentToolCallParser.CutToolCallText` 截掉协议片段（不只判「整段以 marker 开头」，否则协议原文会先闪现再被收尾清掉），不要各写一份判据。
- 工具闪现区（`ChatFlow`）：没有正文、也没有正在执行的工具行时，按节拍把思维链**尾部半行**（`ChatFlowControl.TailHalfLine`，按真实排版宽度截到半行宽）刷进正文 FCTB，让用户看到模型还在动；正文出来或工具有行就立刻让位，回合结束清空。节拍取账本 `limit.flash_interval`（毫秒，300–5000，默认 500，`SessionView.FlashIntervalMs` 读、`ChatFlowControl.FlashInterval` 注入），Worker / Loop / 旁路三处绑定时都要设。
- 仓库采用 AntdUI（2.4.15）；`AntdUI.xml` 是 API 事实来源，不猜属性。
- `AntdUI.Tabs` 的 `DragOrder` 有库缺陷（2.4.15/2.4.16 同）：`MouseDown` 不重置私有拖动锚点 `oldXY`，第一次移动就必然越过 `TouchThreshold`，点页签/关闭按钮会被当成重排（关闭还会被吞）。`MainForm.OnTabTiledDragDown` 用反射把 `oldXY` 放回按下点；升级 AntdUI 后确认该字段仍在（取不到会静默退回原行为）。
- 本机 250% DPI：
  - 设计器里的尺寸会自动缩放；**运行时算出来的像素必须 `DeviceDpi/96` 缩放**。
  - `AntdUI.Column.Width`（字符串数字）是 **DIP**，由控件自己再乘 DPI；不要再手动缩放。
  - `SplitContainer.SplitterDistance`、`TabControl.ItemSize` 不自动缩放。
  - **AntdUI Modal 的内容控件尺寸也是 DIP**：`LayeredFormModal` 会调 `Helper.DpiAuto` 把内容（含子控件的 Bounds/Margin/MaximumSize）再乘一遍 Dpi。传物理像素会被放大两次（250% 下实测弹框 1098x1166 DIP，高过整屏）。自绘 `Form` 不走这条路径，才给物理像素（`ApprovalGate` 的 `layout` 参数就是这个区别）。
- 字体以“点”为单位，像素盒必须一起缩放，否则 250% 下文字被裁切（ChatFlow 即因此修复）。
- `AntdUI.Menu` 竖向模式的 `SubText` 会被裁切 → 项目列表用单行 `Text`，路径另放标签。
- `AntdUI.Button` 放进 `TableLayoutPanel` 时必须显式给 `Height`（或 `Dock=Fill`）：不给高度会算成 0，控件树里可见、画面上完全没有（Puppet 页的发送按钮就这样丢过）。
- `AntdUI.Label` 带 `PrefixSvg` 时默认 `IconGap=0`，会与文字重叠，显式设 `IconGap`。
- `AntdUI` 控件放进 `FlowLayoutPanel` 时不能设 `Dock=Fill`（没有可用宽度可依，会缩成 0 尺寸、界面上看不见）；长说明文字不要用 `AutoSize` 单行标签（首选宽度远超声量区、被裁掉半边），给它固定宽度并允许换行。
- 模型很多（数百个）时 `Select` 只放过滤后的列表；免费模型用绿点 + “免费”副标题标识。
- 新增 `ChatFlowControl` 必须在 `InitializeComponent()` 后、`Bind` 前显式设 `ChatFont`——它不是 `Control.Font`，字体遍历/`Font` 赋值不会自动覆盖。
- 给 `FastColoredTextBox` 赋比例字体（雅黑/Segoe 等非等宽）前必须先设 `AllowProportionalFont = true`：FCTB 2.19.2 起构造期 `SetFont` 直接抛异常，整个视图构造失败（会话/Loop tab 打不开）；等宽代码场景（Consolas）不受影响。TargetPane 即因此炸掉两类会话页（2026-11-24）。
- 新控件的颜色统一从 `UiStyle` 取，不写死 `Color.X`；自绘控件跟随主题。
- 聊天区消息对齐（ChatFlow，Worker 与 Loop、WinForms 与 Web 同一套）：用户消息靠右、正文块宽度封顶行宽一半（文字在块内左对齐），助手消息贴左占满整行；行内不显示「用户 / AI」角色标注，靠左右位置区分。
- 聊天区链接分流（`ChatPathActions` + 各视图 `OnChatLinkClicked`，Worker 与 Loop 一致）：网址 → 右侧「网页」内置浏览器；目录 → 直接用资源管理器打开；文本 → 右侧「文件」页（同一个页换内容，不叠 tab）；其余文件（二进制/过大/解码失败）→ 问一句再用系统默认程序打开。
- 聊天区 markdown 表格标签（`ChatMarkdown.FindTables` + `ChatMessageRow` 的 gutter 标签，Worker 与 Loop 一致）：标签只画在**左侧边条**（行号 gutter 那条竖线壳里），不在文本区浮动；判据要严（表头与分隔线都含 `|`、列数相同、至少两列、跳过围栏与 4 格缩进代码块），渲染后定位还要「整行表头各格 + 下一行分隔线」双判据——只按第一格文字找会把正文里恰好提到同一个词的地方当成表头。点击回传的是**被点的那一张表**（`ChatTableAppClickedEventArgs.Text`），宿主不要再对整条正文调 `ExtractFirstTable`。提示只跟着标签矩形走，不给整个正文控件挂 tooltip。
- 平铺视图（`TiledView`）：方块输入框与主输入框同一套命令语义——`/` 唤出命令联想浮层（`CommandPopup`，复用 `SessionView.Commands` / `LoopView.Commands` 与启用中的技能）、Tab/回车确认、上下键选择、Esc 关闭；方块放不下左右侧栏，任何要展开侧栏或开新标签页的动作（`ShowSidePage`/`ShowBrowser`/`ShowPuppetActions`/目标编辑/旁路/聊天区链接与表格、会开侧栏的 `/` 命令）一律先把该会话摘出平铺视图、挂回普通标签页并激活，再执行原逻辑（`NeedsFullView` → `PromoteFromTiled`，延后到消息循环下一轮，别在方块的按键/点击派发里拆方块）。
- **旁路（`/btw`）跑完不落成标签页**：结果就留在所属会话右侧栏的「旁路」页（页签不摘、`SideWorkView` 内容不清），同时另存一份会话历史（标题「旁路 ·…」、`IsSideWork`，`SessionLineage.Btw`）供用户去会话列表点开继续；点开时才由 `EnsureView`/`EnsureLoop` 按需建标签页。`SideWorkView.Landed` 标记这份内容已落过历史，被下一条旁路挤走或关壳时不要重复落一份。改这条要两侧（Worker `SessionView` 与 Loop `LoopView`）一起改。
- **附件与生图**：Worker/Loop 输入框都可挂附件（WinForms + Web 同一契约），落 `.openloop/tmp/attachments/<会话>/`，路径以「附件」段拼进用户消息；上限按模型类别给通用值（文本 8 / 生图 4，`MediaModels.AttachmentLimit`）。存在生图模型时工具栏显示「生图模型」，会话工具表注入 `image_generate`/`image_edit`（同系列按 id 前缀互指，有编辑变体就用它），结果存 `.openloop/tmp/images` 并写 EXIF（提示词 + 模型）。

## 工程规则

- **Loop 只在 I 里跑**：轮次循环、会话表、协作宿主、`/compact` 都只存在于 `LoopSessionHost`（I 进程）；壳的 `LoopView` 是纯轮询视图，I 不可达时发送明确报错（消息留在队列），**不要**再在壳里加本地回落运行时（2026-11-29 退役，见 `docs/AUDIT-PARITY.md`）。
- **ReadSession 跨进程读 Worker 会话**：Loop 跑在 I，`/complain` 的来源会话跑在 A，只查本进程会话表永远找不到（实测「没有找到会话」，只能退回读几十 MB 的 chats 文件）。`LoopSessionHost.ReadSession` 经 `WorkerSessions`（`IWorkerSessionSource`，`src\OpenLoop.Service\Loop\WorkerSessionReader.cs`）先读 A 的 `/api/sessions` 实时快照（运行中轮次、状态、步数都是最新的），A 不在线或超时（10 秒）才退回 `chats/index.json` + 对话文件；读边界仍按 `LoopScope`（本会话工作区 + 沿 `SessionLineage` 回溯的来源工作区 + 安装/配置路径），范围外只给标题。壳内 Loop（`LoopView.ReadSessions`）用同一份 `WorkerSessionReader` 补壳内存里没有的会话。新增会话查阅路径一律走它，不要各写一套「先内存再文件」的判据。
- **宿主拼的首条提示一律按宿主消息落进会话**：会话由用户触发、但首条文本是宿主写的（问题账本「启动处理会话/启动分诊」与 Harness 辅助配置的会话、Loop 的 `/review` 盘点清单、协作会话的派活 brief 等），必须走 `noticeKind`（壳侧 `SessionView.PostNotice`、Service 侧 `Send(..., noticeKind:)`），界面按「宿主提示/协作提示」折成一行、淡黄底，不冒充用户输入；用户自己敲的内容（`/new`、`/fork`、转交、`/optimize` 的补充关注点等）仍走普通用户消息。新增「宿主生成开场文本」的入口按这条办，Worker 与 Loop 两侧同口径。
- **会话标题只由 `SessionTitles` 生成，触发点在 A/I 的收尾与懒建会话**：`SessionTitles.TryAuto`（提示词、输入挑选 `Dialog`、清洗 `Clean`、兜底 `Fallback`、预算 `MaxAttempts`）一份逻辑，Worker（写 `chats/index.json`）与 Loop（写 `loops.json`）各自只给「怎么回显、怎么落盘」。宿主提示轮（`/complain` 的用户反馈、账本派单）也是对话内容——单轮提示会话常常没有普通用户轮，按「只取普通轮」筛就永远没有输入（实测 6 条 30–150 步的会话停在「反馈 15:19」）；占位标题（`IsPlaceholder`：短前缀 + 空格 + 时:分）不算已有标题，失败按预算重试、用尽后用首条需求兜底。新增标题相关入口一律走这套，不要在壳里另写一份生成或判据。
- **宿主接线层共用 `ReasonerWiring`**（Service/Models）：OnNotice / OnNativeTool / OnProgress / ShouldStop 接线与原生工具步骤记录只在这一份；Worker、Loop、旁路、演进 runner 都经 `ReasonerWiring.Attach`。新增通知通道只改这里。
- **进程内 Puppet 调用与端口请求走同一条分发路径**：`PuppetWebServer.ProcessWebRequest` 是唯一的分发瀑布，`PuppetHub` 只是它的 typed 门面——B 面 `/appagent/*`、A 面 `/agent/*` 与进程内 `Puppet(target=self)` 共用同一套路由、鉴权、实例级串行与审计，**不存在第二套执行器**，差别只在传输层（端口请求 vs 直调）。`target=self` 直调是因为本进程就有这个 Hub，不是绕过它；对端（`a`/`i`/`shell`）照常走端口。新增 Puppet 能力只加在 Hub 这一条路上，不为进程内另写快捷方法。
- **长命令一律走 `Shell background=true`（宿主回调）**：`BackgroundCommand` 起进程、输出落 `.openloop/tmp/background`，宿主盯到结束或 `timeoutSeconds`（默认 600，最大 3600）后把结果（成败/耗时/输出尾部；超时则说明仍在跑、PID 与日志路径、不会再自动回来）作为宿主消息送回会话。**落点看会话状态**：正在跑这一轮就插进当前轮（`WorkerRunRequest.Inbox` → `AgentRunContext.Inbox` → 状态机 `InboxStep`，每个 step 边界取一次，下一次模型请求就带上它），只有空闲才另起一轮（`EnqueueAuto`）；等这一轮收尾再另起一轮会让结果过期（实测 48 秒的测试回调排了 12 分钟、之后又白跑一整轮）。已交给本轮、却没换来下一次请求的消息由收尾路径 `RequeueUnsent` 放回队列，不许静默丢弃。会话空闲但还有命令在跑时 `Waiting>0`：标签页换成等待时钟图标（`UiIcons.Wait`），会话列表状态徽标显示橙色「等待」，Web 壳同一语义。运行时（OpenCode）原生 shell 移到后台的进程随本轮结束被清理，`NativeBackground` 检测到后提醒模型改用这个模式。没有回调通道的会话（旁路等）传 `background=true` 直接失败，不静默退回前台。
- **模型选择控件共用 `ModelPicker`**（`src/OpenLoop.App/ModelPicker.cs`）：提供商 / 模型 / 只看免费 / 推理强度的填表、过滤与程序性选中只在这一份，Worker、Loop、新建会话、问题账本各自只留布局和「选中后做什么」（落设置、刷新上下文与生图模型等）；新增用到这组控件的页面直接复用，不要再抄一份 FillModels。
- **读写分离**：只读方法不得写盘/建目录（判据：让它返回空，程序还能不能跑——能跑就不该「确保存在」）；「确保存在」由显式写入口承担。
- 请求体构建抽成 `internal` 纯函数并单测，不在 async 方法里内联拼字典；可空字段条件写入（`JsonIgnoreCondition.WhenWritingNull` 不作用于 `Dictionary` 的值）。
- WinForms 菜单不要在 `Closed` 里同步 `Dispose`（`ModalMenuFilter` 还会访问句柄，抛 `ObjectDisposedException` 崩进程），用 `BeginInvoke` 延后销毁。
- **换版**：`backends\` 放当前版本，`versions\<role>\` 只留当前 + 上一版（壳启动与换版后各清一次）；换版 = 存档 → 覆盖 `backends\`（旧文件先备份）→ 重启，起不来用备份还原。
- 参与迭代的外部组件在仓库根 `components.json`（url / `mirrors`（origin 之后按顺序推的镜像仓库，如 Gitee）/ 检出目录 / 程序集 / 版本号文件 / `consumers` / `packageId`+`packageVersion`）；清单缺失或漏项按内置官方组件兜底（临时组件不进兜底）。换 fork 只改该组件的 `url`（镜像写该组件的 `mirrors`），由 Loop 代改；主仓库不在清单里，换 fork 时在顶层 `mirrors.openloop` 声明自己的镜像（不写则用内置 Gitee 镜像，且只在 origin 是官方地址时推）；`consumers` 没写对，组件会判成「走包」而不参与迭代。源码拉不到时按 `packageId` 走包（消费方 csproj 按 `-p:OpenLoopPkg_<包id去标点>` 注入条件引用），本轮不参与迭代；`packageVersion` 只是下限，实际取 nuget.org 上 >= 它的最高稳定版，最新版编不过就退回它。没有 `packageId` 是硬失败，留给用户处理。
- **可迭代资产（openui 技能 / Web 壳 wwwroot / TCF 预览）改动必须同步改 I 侧的指纹**：这三个目录都不是版本节点（没有 `<Version>`），内容指纹分别记在 `src/OpenLoop.I/OpenUiAssets.cs`、`src/OpenLoop.I/WebShellAssets.cs`、`src/OpenLoop.I/TcfAssets.cs` 的 `Hash`；改任一目录后编一次 I，`OpenLoop.I.csproj` 的 `VerifyOpenUiAssetsGate` / `VerifyWebShellAssetsGate` / `VerifyTcfAssetsGate`（`InitialTargets`，同一套算法）会报错并给出新指纹，替换即可（不替换就编译不过，这是硬约束，不靠约定）。指纹放 **I** 而不是壳：Web 壳跨平台部署没有 WinForms 壳，I 每个平台都在；指纹进 I 源码 → I 内容指纹变化 → I patch 升版 → 迭代末尾随 I 发布资产（`openui` 覆盖同步到 `%APPDATA%\OpenLoop\skills\openui`，`tcf` 同步到 `%APPDATA%\OpenLoop\tcf\runtime`，Web 壳 `wwwroot` 随 A/I 一起发布）。既有 openui 应用的 `runtime/` 由 `LoopApp(open)` 用 `LoopAppPaths.SyncRuntime` 刷新。无窗口迭代把这批资产改动视作本轮计划内（`IterationRunner.UnexpectedChanges`）。同步步骤本身是二进制里的代码，加它的那一轮仍由旧二进制执行（下一轮才发）；跳过迭代直接跑工作树时需手工同步一次（2026-11-27 反馈：app 里是旧 css）。
- **`docs/CONFORMANCE.md` 只在 OpenLoop 自身工作区（Loop 的工区）适用，不要带进用户项目工作区的 Worker 会话**：它描述「一个 OpenLoop 实现应满足什么」；改 `.openloop/` 数据契约（账本 / trace / triage / findings / reviews / surveys）、Gate 判据、版本登记或跨实现兼容行为前先读它，改完同步它，代码与文档冲突以代码为准。它的 §2「术语」是本仓库的权威词汇表——出现新术语（对象名、流程名、文件与字段名，如 `triage`、`dispatch`、`regression`）或改变既有术语含义时，按需补进 §2，不要在别处另立叫法。
- **临时文件一律放 `.openloop/tmp/`**（实际位置见系统提示词「布局与路径」；已 gitignore，可按用途分子目录）：临时补丁脚本、探针日志、参考源码副本、截图/导出等一次性产物都在这里，**禁止写到仓库根、`%TEMP%`、用户目录或其它位置**；要留档的内容写进 docs/ 或代码注释，不要留在临时目录。

## AGENTS.md 与提示词

- `<workspace>/AGENTS.md` 在每次任务开始时作为系统提示词的「项目约定」注入；全局 `%APPDATA%\OpenLoop\AGENTS.md` 一并注入为「全局约定」并在前（`AgentsInstructions.Load`，合并后上限 32KB）。跨工作区通用规则放全局文件，本文件只记 OpenLoop 自身约定，保持短、可执行。