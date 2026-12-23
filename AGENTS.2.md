# OpenLoop 开发约定 · 细则（按需读取）

> 本文件**不被自动注入**（注入只认 `AGENTS.md`，见 `AgentsInstructions.cs:40`）。`AGENTS.md` 只写原则并指向本文件的章节号；Agent 需要细节时按章节检索，例如 `ReadFile(path="AGENTS.2.md", pattern="§7")` 或按返回的 offset 续读。
> **一条一行**：每个要点独占一行（行内可以长），便于 `pattern` 定向命中，不必整篇读。
> **章节号是序号，不是 ID**：插入、删除、调整顺序后按顺序重排编号（`§1`–`§N` 连续无空洞），条目本身也可以随意增删改。唯一硬约束是**同一次改动必须把 `AGENTS.md` 里全部 `§N` 引用一起改对**，不留指向旧编号的指针；提交前用 `grep -o '§[0-9]*' AGENTS.md` 回查逐个对得上。

## §1 构建与验证

- 构建：`dotnet build OpenLoop.slnx`。
- Core 测试：`dotnet test tests\OpenLoop.Core.Tests`；Service 测试：`dotnet test tests\OpenLoop.Service.Tests`；App 测试：`dotnet test tests\OpenLoop.App.Tests`。
- ChatFlow 测试：`dotnet test ..\ChatFlow\ChatFlow.Tests`（跨仓库引用）。同级组件在源码根上一级的 `..\<组件>`，不是 `D:\PUB\<组件>`。
- 改了组件源码（`ProjectReference` 走源码）要一起编消费方（`src\OpenLoop.App` / `src\OpenLoop.Service`），只编组件不算验证接口。
- ChatFlow 多目标框架（net7~net10）：构建不要带 `-f`，否则 `net7.0` 的 `#if` 分支漏编。
- `dotnet build` / `dotnet test` 的 stdout 在中文 Windows 是本地码页（工具里看是乱码）：判成败只看退出码与英文关键行（`error CS`、`passed`）。
- Web 壳前端改完跑 `node --check src\OpenLoop.Assets\wwwroot\app.js`。
- 无独立 lint；Release 编译即类型检查。
- 不要用 `dotnet build -t:Compile` 做语法检查（跳过资源生成，之后的增量构建会复用坏产物）；若用过必须 `dotnet build --no-incremental` 重建。
- 编译报文件锁（MSB3027/3021）先结束运行中的进程。
- 运行前先结束旧进程（`OpenLoop.exe` 文件锁）：`Stop-Process -Name OpenLoop -Force`。
- 启动：`Start-Process <bin>\OpenLoop.exe -WorkingDirectory <repo根>`（默认工作区 = CWD）。
- 启动 OpenLoop 后确认 `D:\PUB\ConnMan\connman.exe` 已在跑（VPN 节点自动切换靠它，免费额度自愈也依赖它）：没有就 `Start-Process 'D:\PUB\ConnMan\connman.exe'`。

## §2 WSL2 / Linux 版发布与测评（frontier-harness-eval 在 WSL 里跑）

- 用途：Linux 版（A/I/壳）在 WSL2 Ubuntu-22.04 跑，供只有 Linux CLI 的评测工具用；链路 2026-12-06 实测跑通。
- 环境：SDK 在 `/root/.dotnet`（不在 PATH，用前 `export PATH=/root/.dotnet:$PATH`）；源码在 `~/olsrc/src/openloop`（Windows 侧 tar 同步），组件在 `~/olsrc/src/{PuppetCore,ChatFlow,FastColoredTextBox}`。
- 构建发布：在 WSL 原生盘跑 `sh ~/olsrc/build-linux.sh`（脚本本体在仓库 `scripts/build-linux.sh`：publish shell/A/I + 组装 `~/olsrc/run/`，已带 `-p:RestoreIgnoreFailedSources=true` 绕开 PuppetCore 本地源 NU1801）；勿在 /mnt/d 上编（DrvFs 慢）。
- 启动：`cd ~/olsrc/run && export OPENROUTER_API_KEY=$(cat ~/.config/OpenLoop/openrouter.key) && nohup ./OpenLoop > shell.out 2>&1 &`。
- 密钥：`~/.config/OpenLoop/{bus.key,openrouter.key,puppet.key}`（0600）；Linux 不认 Windows 的 DPAPI 密文，`settings.json` 不存在时默认模型 `openrouter/free`，密钥只认 `OPENROUTER_API_KEY`。
- 验证就绪：带 `X-OpenLoop-Key` 访问 19180 / 19181 的 `/api/capabilities`（A worker=true、I loop=true）。
- 冒烟：`POST /api/sessions` 建会话 → `POST /api/sessions/{id}/messages` 发任务 → 轮询 state=done 后核对产物文件。
- 停止：`kill -TERM <壳pid>`（SIGTERM 让 Supervisor 收摊；不要 pkill 裸名）。
- 换码重测：Windows 侧改码 → tar 增量同步到 `~/olsrc` 覆盖 → 重跑脚本 → 重启壳；Linux 侧不提交、不推。

## §3 运行时验证（Puppet A/B 面）

- A 面（`/agent/*`）：开发期全反射调试；B 面（`/appagent/*`）：用户 Agent 的具名 Action 通道，凭证在 `%LOCALAPPDATA%\Puppet.AppAgents\OpenLoop.<pid>.json`（`probe`/`help` 免凭证，其余带 `Authorization: Bearer <key>`）。
- 两面调同一批公开方法：A 用位置参数，B 用按名参数（未知/缺必填直接 400）。
- 壳的操作面按 Action 范式写：`public` 实例方法返回 `OperationResult`/`bool` 即自动进 B 的 manifest；`string`/`string[]` 查询方法只属于 A/内部，不要为 B 改返回形状。
- 壳重启只走 `RestartShell` 动作（`Puppet` target=shell）：先起交接 helper、确认起来才退出；helper 等旧壳退出再拉起新壳，进到界面才算成功，失败重试 3 次；helper 没起来就留在当前壳。默认重启同一份二进制，`from` 给含 `OpenLoop.exe` 的目录则换到那一份（覆盖前备份、起不来回滚）。**禁止用 Shell 杀进程/关窗口来「重启」**。
- 只换壳、不动 A/I：旧壳退出前写 `runtime/shell-handoff.json`（`ShellHandoff.Begin`），`Supervisor.StopAll` 见到交接标记就不收 A/I；新壳 `ShellHandoff.PublishShell` 发布 pid，A/I 的 `ParentWatch` 改守护它、新壳 `Ensure` 接手，运行中的 Worker 会话与标签页按落盘状态接回。壳自己进程里的 Loop 轮 / Worker 旁路会被中断，在跑时动作拒绝（`BusyInShell`）。
- 常用 B 动作：`OpenSession` → `SetComposerText` → `Send`（空闲=发送 / 运行中=立即发送（软打断本轮，收尾后先发；`immediate:false` 等本轮返回）/ 运行中且输入框为空=停止）；`StopSession` 硬停、`InterruptSession` 软打断（下一 step 前收尾）；`EnqueuePending`/`SendPendingNow`/`RetractPending`/`RemovePending` 管排队；`OpenLoop`/`SendLoop`/`StopLoop` 管 Loop 会话；`DeleteSessions`/`RemoveProject` 是不可恢复的 High 风险动作。
- B 面按实例强制串行（并发 409 `instance-busy`），读类端点（manifest/state）不加锁；B 也认 `agentId`/`site` 协商参数。
- 调用形态：`POST /agent/invoke?instance=<壳实例名>&method=<名>` body 为参数数组；实例名按壳种类取（正式壳 `MainForm`、Bot 壳 `Bot-<name>`，省略即当前壳）；路径参数用正斜杠（反斜杠会被 JSON 转义吞掉）。`GET /agent/get?instance=<实例名>&path=<属性>`；`POST /agent/set` body 为 `{"path":..,"value":..}`。
- 复杂对象判空看 `type` 不看 `value`：`value:null` + 真实 `type` = 有值；`type:null` 才是空。
- 截应用内画面：`POST /agent/invoke ... method=CaptureAction` body `[x,y,w,h]`（相对元素），返回 base64 PNG。截图前若窗口被最小化，先 `ShowWindow(hwnd, 9)`。
- AntdUI 等自绘控件点不到 → 统一走 `POST /agent/invoke ... method=Test`，body `["动词", 控件, 参数2]`（实现 `TestSurface`，`[PuppetTest]` 标记）：`tree`（路径|类型|名字|文本|坐标|可见可用）、`click`、`settext`、`select`、`menu`、`key`（只发 Enter/Escape/Tab/方向键这类命名键）、`wheel`、`clicknowait`、`close`；控件先按 `Name`、再按可见文本找。
- 开模态窗口的按钮必须用 `clicknowait`（排队后立刻返回），轮询 `tree` 等窗口出现，操作完用 `close`；直接 `click` 会阻塞到窗口关闭。
- 下拉列表 / 右键菜单等弹层不在控件树里：只能验证「展开了 / 选中了什么」。
- 同类不兼容控件的新动作加到 `TestSurface`，不要再往 MainForm 堆测试方法；整体移除 = 删 `PuppetTestSurface.cs` + MainForm 里 `Test` 字段与方法。
- 不要把测试面注册成第二个 Puppet 实例：那会让所有 `/agent/*` 调用必须带 `?name=`。
- 只用 Puppet 调试：禁止 UIAutomation、`SendKeys`、`keybd_event`、模拟鼠标/拖动、系统级截屏。要画面用 `CaptureAction`；要状态用 `/agent/get`、`/agent/state`、`/appagent/state/*`、`/agent/logs`。Puppet 缺能力时在宿主加公开方法/属性。
- key 落在共享配置文件 `%APPDATA%\OpenLoop\puppet.key`（不进仓库）：启动时优先取环境变量 `OPENLOOP_PUPPET_KEY`（并写回该文件），否则读文件，都没有就生成；**其他 agent 直接读这个文件**拿 key。调用时 `export ZCURL_KEY=$(cat "$APPDATA/OpenLoop/puppet.key")`（或 `--key`）。
- 启动后先验 Puppet 再干活：9090 常被 VeniceMan 占用、会自动后移到 9091+，逐个探测 9090-9099 找监听端口，用 key 调 `zcurl registry`（GET /agent/registry），返回 200 才算可用；没有监听端口说明启动失败，看 `/agent/logs`（`?name=OpenLoop`）。
- 多 agent 并发共用同一个 Puppet（常态）：Agent 侧直接用 `Puppet` 工具（宿主已代报身份）；裸 zcurl 脚本按 `GET /agent/docs` 带 `agentId`/`agentPurpose`/`agentOp`/`agentWaitEst` 与 `agentDone`；写操作先 `POST /agent/lock/acquire` 再显式 release，读操作不锁。换 key 安全，危险的是重启进程——先 `GET /agent/book` 确认没有同伴。
- A/I 自己的 Puppet：A（19180）/I（19181）在 bus 端口上同时挂 `/agent/*`；内部 Agent 用 `Puppet` 工具 `target=self` 直调进程内 Hub（`ProcessWebRequest`），对端用 `target=a|i`。壳地址按「自己那条清单记录 → `%APPDATA%\OpenLoop\puppet.endpoint`（且必须属于活壳）→ `runtime\shells.json` 里任一活壳」取（`PuppetBridge.ShellEndpoint`）。
- TCF（左栏目标编辑面）的操作入口是 Puppet `Target*` 动作，没有独立工具；系统提示词「进程与 Puppet」一节只给它一句定性（有能力、要用户 `/tcf <路径>`｜`/sysprompt`｜`/agentsmd` 打开面板才授权、别猜动作名），动作清单与 `sessionId` 仍只由壳的启用提示拼在用户消息前（`TargetPane.Prompt`）。概念进提示词、接口留注入，是为了让别的工作区不手工配 `AGENTS.md` 也能发现这个能力（`docs/DESIGN-TCF.md` §7）。
- 窗口几何两套动作单位不同：`MoveAction`/`ResizeAction`/`SetBoundsAction` 收物理像素（WinForms `Bounds`）；DIP 版本由 Puppet 框架统一提供（`MoveDipAction`/`ResizeDipAction`/`SetBoundsDipAction`，x/y 相对目标屏工作区左上角，`screen` 选屏）。跨屏 DPI 不同时必须用 DIP；各屏缩放比看 `Screens` 状态里的 `scale=`；核对用 `WindowBounds`。
- 进程是 `SystemAware`：窗口矩形按目标屏换算正确，但内容仍按系统 DPI 渲染，跨到别的 DPI 屏由 DWM 缩放（偏大/模糊）。彻底对齐要改 `ApplicationHighDpiMode=PerMonitorV2`，动全局布局，需单独验证。
- 远程 API 测试须先经用户同意：会调真实模型/网关（产生费用）的操作，未经同意不得通过 UI、Puppet 或单测触发；纯本地测试（纯函数、控件状态、文件解析）不受限。
- 测试会话要保留：用 Puppet 造的会话、项目和临时工作区一律不删，需要清理先问。
- 日志只有一个根 `%APPDATA%\OpenLoop\logs`，每角色一子目录，只有三类文件：`logs\shell|a|i\OpenLoop_<yymmdd>_<HH>.log`（应用日志，`AppLog`/`LogRole.Use`，`LogMode.Native` 按小时分）、`logs\exit.log` 与 `logs\ui-heartbeat-<日期>.log`（壳的启动/退出/卡死区间、UI 心跳 5 秒一行）、`logs\<role>.log`（`Supervisor` 捕获子进程 stdout/stderr 的裸行；Wima 自己已落盘的不再抄）。查日志先看 `logs\<role>\` 里当小时的 `OpenLoop_*.log`。
- `LogRole` 曾按 `Environment.CurrentDirectory` 拼目录（从别的目录启动会写进那棵树的 `logs\`），现已固定 `AppPaths.DataRoot`。

## §4 协作会话、留言板、私信

- 设置页「协作」打开后，Worker 与 Loop 会话都多三个工具：`CollabStart`（分解并起若干同工作区、平级协作会话）、`CollabMonitor`（交出会话 id，开始后台轮询）、`ReadSession`（读协作会话的轮次与状态）。
- 两侧语义一致：Worker 的协作会话是同工作区的其他 Worker 会话（A 侧落盘，A 重启后探活接管），Loop 的协作会话是同工作区的其他 Loop 会话（壳内视图，壳重启后由发起方重新 `CollabMonitor`）。
- 发起方启动协作后不再自己动手，只做分解、监测与协调；协作会话不是子 agent，没有父子调用栈。
- 协作分组按文件/模块聚簇：会改同一文件（或同一函数、同一配置项）的条目放同一组，各组负责范围写进 prompt。
- 宿主给每个协作会话注入同一段「协作约定」（`CollabTools.Brief`）：开工前 Puppet 广播负责范围、只改自己范围内、跨范围先私信协商、冲突报主控裁决；协作会话之间可互相 `ReadSession`、`Puppet` 留言协调。
- 监测汇报经 `WorkerSessionHost.EnqueueAuto` 作为仿用户消息插进发起方队列，`WorkerSessionSnapshot.PendingAuto` 标出哪几条是自动插入的；自动消息一律按「立即」入队（当前轮在下一个 step 前收尾后先发），WinForms 队列栏与 Web 用特殊底色 + 自动图标区分。
- 协作会话默认沿用发起方已完成的轮次（同模型才复用前缀缓存），也可由发起方用 `context` 另给上下文；协作会话一律沿用发起方的模型与强度（`CollabTask` 没有 model 参数）。轮询间隔见设置页「协作」（`CollabPollSeconds`）。
- 全部会话结束或不可恢复地中止后监测自动停止，协作登记随 `.json` 落盘（A 重启后探活接管续跑监测；Loop 侧壳重启后按同一份 sidecar 补记收尾并清档案）。暂不支持跨工作区。
- 留言板是**按工作区分的聊天室**：一个工作区一间聊天室 = [Puppet] 页里的一个 Tab；`@A` 每个工作区一间（同工作区的多个 Worker 会话同处一室），`@I` 只有 OpenLoop 自身工作区一间；`PuppetBoard` 合并两块板并按工作区过滤。房间里的内容 = 状态卡（被动广播 = 宿主广播：每会话一张，宿主周期刷新、原地覆盖，不调模型）+ 消息流（`U` / `DM` / `ToAll` / `Ended`；其中 `ToAll` 是主动广播 = Agent广播：发送方模型写正文，房间内参与的全部会话都会收到）。Puppet 工具的 `chat` 读本会话所在房间（状态卡 + 自己可见的消息），`book` 只作运行态探针；跨工作区互不可见。设计见 `docs/DESIGN-PUPPET-CHAT.md`。
- `say` 必须给 `to`（私信，可只写会话 id 前缀）或 `toAll=true`（同房间群发）；两者都没有直接报错，不再默认广播。
- 私信只对发送方与目标可见并会主动投递：`PeerDelivery` 把这条以「会话私信」的协作提示正文推进目标队列（Worker 走 `WorkerApiClient.NoticeAsync`，Loop 走 `LoopApiClient.SessionNoticeAsync`；本进程能直投走 `PeerDelivery.Local`），只投同工作区的会话。`ToAll`（主动广播 = Agent广播）房间内参与的全部会话都会收到：`PeerInbox` 对 `to` 为空的非状态留言逐会话投递（`tag=broadcast`，发送方自己除外、跨工作区不投）。会话结束时写 `Ended` 告知；`DM` / `ToAll` / `U` / `Ended` 同受保留期（`AgentBook.Retention`）与每房间条数上限约束，阈值为 0 时不自动清理。
- 私信可见性在会话侧过滤：Agent 走 `Puppet` 工具 `chat`/`book` 时，合并视图只留「发送方或目标是我」的留言（`PuppetTool.Board`），`say` 的响应也过 `BoardPrivacy.Filter`；用户自己看的 `[Puppet]` 页不过滤。新增读板路径同样要过这一层。
- 「同工作区新会话已启动」只播报正在跑一轮的会话：开轮时 `SessionBoard.Opening` 把 `EstimatedWaitSeconds` 标成非 0（`SessionBoard.RunningWaitSeconds`），轮次收尾（含 Loop 的 `finally`）用 `SessionBoard.Finished` 归零；`AnnouncePeers` 只认 `PeerInfo.Active`。会话登记在板上留 30 分钟。

## §5 静默自愈（计时型）

- 没有错误号的第三种自愈：运行中的会话长时间既没有真实输出（`Signal`）也没有状态通报（`MarkNotice`）时，`SessionHostBase.SweepSilence`（15 秒节拍）断掉当前请求、把一条宿主提示「已经 N 分钟没有收到任何输出，已断开这次连接并继续」排进队列，按软打断语义收尾，收尾后由队首这条「继续」开下一轮——与免费额度自愈共用「轮后队列」，消息一律 `noticeKind=host`。
- 不打断受控等待：工具在跑（`ToolsInFlight>0`）、本地限流（`CallRate.IsWaiting`）、reasoner 自己的退避、审批/确认（`Prompts`）、`Paused`/`Interrupt`/`Compacting` 一律跳过。
- 参数在工作区账本：`limit.silence_sleep`（默认 300 秒；超过它界面标「睡眠」，0 = 不标）与 `guard.silence_recover`（`enabled` / `after` 默认 900 秒 / `max` 默认 3；`max` 是连续自动续跑上限，用户发消息清零）。两侧 `BeginRound` 每轮读一次，区间校验在 `CandidateValidator`。
- 「睡眠」标识四处同源（`HostSession.Sleeping` → 快照 `sleeping`）：WinForms 标签页换静态 zzZ 并停掉呼吸节拍、会话列表「睡眠」徽标、平铺视图整块淡橙高亮（`TiledView.SleepingColor`）、Web 壳状态点 zzZ（`app.js` 的 `Dot`）。

## §6 Hook / Mcp 扩展

- 安装层：`%APPDATA%\OpenLoop\hooks\<id>\hook.json`（`command` / `args` / `timeoutMs`）与 `%APPDATA%\OpenLoop\mcp\<id>\mcp.json`（`url` 或 `command`/`args`、`keyEnv`/`keyFile`、`timeoutMs`），各一份独立清单，不写在 `plugin.json` 里。
- 读写走 `ExtensionStore`，运行时装载走 `ExtensionCatalog`（`src\OpenLoop.Service\Plugins\`）；根路径由 `AppPaths.HooksRoot` / `McpRoot` 给出（可用 `OPENLOOP_HOOKS_ROOT` / `OPENLOOP_MCP_ROOT` 覆盖）。插件清单的全局根 `PluginCatalog.GlobalRoot` 同样可用 `OPENLOOP_PLUGINS_ROOT` 覆盖（测试隔离用）。
- 激活层：账本特征 `hook.<id>` / `mcp.<id>`，与 skill 同一套「在不在激活集」语义。Worker（`WorkerSessionService`）与 Loop（`LoopSessionHost.Run`）开轮都按激活集装载，没激活的一个都不接；拿不到激活集时与其余 harness 同口径（全部关闭）。
- 插件：Worker 与 Loop 同一份装配（`PluginCatalog.For(workspace, policy)`），OpenLoop 自身工作区与其他工作区没有差异；工作区 `.openloop/plugins` 总接，全局 `%APPDATA%\OpenLoop\plugins` 是否接入由账本 `limit.global_plugins`（`value` 0/1，默认 1）控制，区间校验在 `CandidateValidator`。
- 装不等于用：`ListObjects` 时按安装现状登记特征并清掉已卸载的引用（`RegisterFeatures` / `Prune`），但新装的不自动启用。
- 界面：设置页「挂钩」「MCP」两页管安装（全局，无工作区副本）；Harness 配置窗口的「挂钩」「MCP」两页管本工作区启停，没有参数与恢复默认（参数在安装清单里）。
- 旧 `plugin.json` 的 `mcp` / `hooks` 段仍被读到（`ExtensionCatalog` 的只读兼容，按 url/command 去重），但 `PluginCatalog.IsPlugin` 不再把「只有 mcp/hooks」的清单算作插件：不出现在插件页，也不在插件目录起进程。

## §7 环境自足

- 环境不满足时 OpenLoop 先保证能接入模型对话，再把缺口写进提示词促使 agent 请用户补齐，**不自己改系统环境**（装 git、反编译补源码都要用户拍板）。判定与文案只在 `EnvironmentGuide`（`src\OpenLoop.Service\Source\EnvironmentGuide.cs`），探测结果带 5 分钟缓存、A/I 启动各 `Warmup()` 一次。
- 缺 git：系统提示词「环境自足」一节 + 会话开场一条宿主提示（`noticeKind=host`，`Auto=false`，界面折行淡黄底、可删），请用户装 git 并加进 PATH。
- 源码比运行版本旧：只进提示词与迭代窗口（`IterationPlanResult.SourceOlder`），给「保持现状 / 以当前二进制为参考自愈补源码（反编译 exe，耗大量 token）」两条路，等用户选。
- 源码拉不下来：静默——二进制照常跑，`SyncAsync` 不再反复重试；说明只出现在系统提示词与迭代窗口（`SourceUnavailable`），不打断会话。
- 只有本地副本（没有配置 origin）：`GitService` 的仓库状态带 `PushBlocked`/`PushNote`，迭代窗口与 Loop 页的「提交并推送」按钮灰掉、只本地提交，并提示用户把本地仓库提交到自己的远程仓库（或 fork 后由 Loop 改 `components.json` 的 url）。
- origin 指向官方仓库时不靠地址判死——作者能推、非作者 403，只在迭代计划（`SourceSync.CanPushAsync(verify: true)` 的 `push --dry-run`）与真正 push 时（`ForkHint`）实测。
- 源码类缺口只对 OpenLoop 自身工作区成立（`IsOwnWorkspace`）：用户项目工作区的 Worker 会话只提示 git，不灌「源码过旧/拉不下来」的噪音。
- 主仓库拉不下来时按 `SourceSync.Backups` 换备用仓库再试一次（OpenLoop / PuppetCore / ChatFlow 各有一个 Gitee 镜像），只对内置官方地址生效，用户 fork 没有镜像。

## §8 免费额度自愈（ConnMan）

- 免费模型额度耗尽（`provider.free-limit` / `free usage limit` / `免费额度`，判据 `ServerNotice.IsFreeLimit`；`IsQuotaFailure` 也认 429/402 等额度文案）后，A 的失败轮收尾会调 `FreeLimitRecovery.TryStart`（`src\OpenLoop.Service\Worker\FreeLimitRecovery.cs`）：换节点 + 验证可用性交给独立仓库 `..\ConnMan`，OpenLoop 只负责触发和收尾。**瞬时的 429（并发打满/上游排队）不走这里**：它在 reasoner 里按指数退避重试掉了。
- 契约（A 面，参数名是 `name` 不是 `instance`）：`POST /agent/invoke?name=ConnMan&method=StartRecoveryAction` body `[sessionId, model]` → 轮询 `GET /agent/get?name=ConnMan&path=RecoveryState`（`idle|running|ready|failed|exhausted`）→ `ready` 时给原会话 `Send(id, "task", "继续")`；`exhausted` = 本轮节点已挪满一圈，收工不重试。
- 端点与 key 取 `%APPDATA%\ConnMan\puppet.endpoint` / `puppet.key`（ConnMan 启动写、退出清空）；文件不在或连不上都退避重试，这是可选自愈。
- 只对 `opencode/*` 免费模型生效；每个会话独立重试：前 3 次间隔 5 秒，之后指数退避封顶 5 分钟，**不设次数上限**，直到用户动了该会话（`Send`/`Stop`/`SetModel` 等会加 `Session.UserEpoch`）或 ConnMan 报 `exhausted`——换节点要时间，固定次数上限会在恢复完成前掐断自愈（用户反馈 2026-12-18，已删 `MaxAutoAttempts`/`CountAttempt`/`RememberSent`）。并发由 ConnMan 自己拒绝（回「已有恢复在跑」）。
- `FreeLimitRecovery.Recover`/`TryStart` 返回「是否已开始一轮 ConnMan 恢复」：Worker/Loop 收尾拿到 true 时这一轮**不计入** `ServerNotice.FailureGate`（连续失败 3 次劝换模型），否则第 3 次就提示换模型，与上面的无上限自愈自相矛盾。
- 「继续」不拦免费额度：`provider.free-limit` 的恢复动作本身就是「换节点 → 再发一条继续」，壳侧「长重置窗口连续 3 次就拦下继续」的护栏（`ServerNotice.FailureGate.ShouldBlockContinueFromHistory`）对它例外，见到 `IsFreeLimit` 直接放行；402/余额不足等没有自愈链路的额度失败仍然拦。免费额度按节点计，换节点就可能立刻可用，不能按等待时长预判停手。
- 其他通道（非 opencode 免费模型）没有这条 ConnMan 自愈链，靠 reasoner 的退避重试：`OpenAiCompatibleReasoner.RetryBaseDelayMs` 默认 **2000ms**（2s、4s、8s…封顶 30s，原先 1000ms），连接层失败与 429 仍不设上限；`RetryBackoff`（opencode 连接层/限流）与账本 `guard.connect_retry.base`（默认 5 秒）未改——它们的起点本来就比 1 秒长。
- 环回 HTTP 必须 `new HttpClientHandler { UseProxy = false }`：VPN 开着时系统代理就是 mihomo 自己。

## §9 连接失败重试

- 轮内连接层失败（拒绝连接、DNS 失败、连接被重置；408/502/503（`OpenCodeHttpException`，503 即 opencode 自己重启的 `service_starting`）；`provider.transport`/`ECONNRESET` 文本也算，判据 `OpenCodeReasoner.IsConnectFailure`）不判这一轮失败：按 `RetryBackoff.Next`（前三次 5 秒，之后指数退避封顶 5 分钟）重试到连上为止，界面显示「连接失败，N 秒后重试」；`Stop`/软打断才收尾。
- 500/504 只重试 2 次就报错（`IsLimitedRetry`）；其余 HTTP 状态错误与上游报错照旧直接抛。
- 429 瞬时限流：指数退避、无限重试（`model_concurrency_rate_limit_exceeded` / `at capacity` / `overloaded`）。OpenAI 兼容通道在 `ClassifyStatus(429, body)` 判 `Transient`，在 `SendWithRetryAsync` 里单独计数走 `RetryBackoff`（5s 起、封顶 5 分钟），不吃 5xx 的 `TransientRetryLimit` 额度；OpenCode 通道由 `OpenCodeReasoner.IsRateLimited`（429 或限流文案）并入 `RetryConnectAsync`。
- 429 的唯一例外是免费额度耗尽（`ServerNotice.IsFreeLimit`）：这一类重试只会一直撞墙，直接抛给宿主走 ConnMan 换节点。401/402/403 鉴权额度仍不重试。
- OpenAI 兼容通道把上游错误塞进 200 的 SSE 帧（`choices` 为空 + `error`，例如 AMD 中转的「Trae 嵌套流式事件无效」）：`OpenAiCompatibleReasoner` 抛 `StreamErrorFrameException`，与停滞同计 `StreamStallLimit` 次重发；额度/鉴权类（`ServerNotice.LooksQuota` 且不是限流）不重发、原样交给宿主；瞬时限流类不占停滞额度（`LooksRateLimited` 命中就重置计数重发）。
- 重发用尽抛 `UpstreamStreamFailureException`，`AgentSteps` 按柔性收尾（`GuardStopText.Upstream`，带已执行步骤）交回用户，不再把整轮判失败。

## §10 安全回顾评估

- 触发由宿主统计，不问模型：一轮里出现过工作区外访问、写/改文件或装/卸技能、shell / 技能脚本、对外网络访问（含命令里带 curl/wget/scp/ssh/git push）任一类，收尾后宿主发一条 `noticeKind=security` 的宿主消息，要求模型只做一轮安全回顾、不许继续原任务。判断口径在 `OpenLoop.Core.Safety.SecurityReview`（`Classify` 按工具名与参数判类别，`ReviewPrompt` 出提示词）。
- 判据宁缺不误报：网络命令词按「词」比对（不做子串，`encode`/`LedgerConcurrencyTests` 里的 `nc` 不算）；盘符路径要求前面不是字母数字与 `.:/\-`（URL 里的 `s://` 不算），JSON 转义残渣（`s:\n`）也不算；文件类工具（ReadFile/WriteFile/EditFile/Grep/ListDir 与原生 read/write/edit/grep/glob）只拿路径参数判「工作区外」，正文里的路径不算。
- 回顾轮只留一句结论正文：无线索写「未发现可疑问题」，有线索写「N 条：首条摘要」，详情一律进 `RecordFinding`。宿主收尾不再另挂 `kind=security` 折叠行；模型一个字没写时宿主才补这一句。`AgentState.SilentRound`（按 `SecurityReview.IsReviewPrompt` 定）让 `ResponseGuardStep` 跳过空正文重试与兜底文案。宿主统计清单（那轮的 user 行）界面隐藏（`turn.SuppressUi`）。
- 旧文件里宿主曾另挂的 `kind=security` 折叠行在 `ChatHistory.RestoreDerived` 读回时清掉。两侧 `NoticeKindText` / `app.js` 的 `security` 标签统一是「安全回顾」。
- 无论用户是否授权都要回顾：审批放行、自动审批、完全许可都不取消这一步。
- 模型结论用 `RecordFinding(security="high"|"medium"|"low")` 落账，`target` 恒为 `security`：单列进账本「安全审查」栏，不进 harness/source 分诊与派单（`FindingTriage.IsSecurityEntry` / `OpenEntries` 已排除）。`high` = 数据外泄/凭据暴露/不可逆破坏/越权写入工作区外；`medium` = 范围或权限超出必要、留下敏感残留；`low` = 流程瑕疵。
- 高等级立即问用户：收尾时宿主把本轮新增的 high 项开一张 `category=security` 的确认（`ApprovalGate`），用户选「处理」→ 宿主再发一条 `noticeKind=security` 消息，要求评估影响、给出立即止损与后续加固两套方案，这一轮不改文件；选「暂不处理」→ 只发通知。
- 中低等级只发通知：`AppNotify`（Web 侧为页内通知）提示已存档，到记忆账本「安全审查」栏适时处置。
- 安全审查栏的处置流程与源码栏同一套：勾选后「启动处理会话」按工作区归属起 Loop / Worker 会话（提示词带安全等级与处置要求），处理完 `MarkFinding` 回写 done/dropped。

## §11 UI 规则（AntdUI / DPI / 聊天区）

- 每个面向用户的 WinForms 窗体都有「改进此页」入口：带 `_btnImprove` 图标按钮（`_tips.SetToolTip(_btnImprove, Localization.T("MenuImprovePage"))`）；所有 Tab 页的页头右键菜单至少有「改进此页」一项（`AntdUI.ContextMenuStripItem`，`ID="improve"`，对象取被右击的那一页、拿不到才退回当前页）；点击统一走 `MainForm.BeginImprovePick`（两段式拾取）或 `OpenImproveSession`（菜单/整页直达），区域描述照邻近实体的 `OnImprovePage` 写法。新窗体挂拾取时 `OnImprovePage` 收 `sender` 当源控件传下去（别退化成 `_btnImprove` 常量，否则「再点一次=整页」判不出来）。
- 「改进此页」是**两段式控件拾取**（`ImprovePick`，借鉴 Windows 对话框帮助按钮 SC_CONTEXTHELP 的思路，不用 OLE 拖放、不给控件挂 `AllowDrop`）：点按钮 → 扳手光标 + 描边高亮 + 说明气泡 → 点目标控件落定；拾取期间再点同一按钮 = 改进整页；Esc/右键/点到壳外 = 取消。命中靠 `WindowFromPoint` + `GetChildAtPoint` 向下钻（非窗口化的 AntdUI 自绘控件也能精确到），note 里带控件路径、Name/Text、Designer 行号线索与**双端分野**说明（WinForms 控件→共用层改动两端同源生效、纯壳交互仅 WinForms；WebView2→仅 Web 端生效、通用逻辑回填）。
- 没有页概念的装饰/瞬时窗口（`TabDragGhost`、`ShellRestartBanner`）不挂「改进此页」。带控制盒的窗体另有系统菜单（标题栏右键 / Alt+Space）的「改进此页」一条：由 `SystemMenuImprove`（`Program` 与 `BotShell` 入口各 `Install()` 一次）按窗体类型/标题统一挂接，新窗体不用再写。
- 仓库采用 AntdUI（`Directory.Packages.props` 当前 2.4.21）；`AntdUI.xml` 是 API 事实来源，不猜属性。
- `AntdUI.Tabs` 的 `DragOrder` 有库缺陷（2.4.15/2.4.16 同）：`MouseDown` 不重置私有拖动锚点 `oldXY`，第一次移动就必然越过 `TouchThreshold`，点页签/关闭按钮会被当成重排（关闭还会被吞）。`MainForm.OnTabTiledDragDown` 用反射把 `oldXY` 放回按下点；升级 AntdUI 后确认该字段仍在（取不到会静默退回原行为）。
- 本机 250% DPI：设计器里的尺寸会自动缩放；**运行时算出来的像素必须 `DeviceDpi/96` 缩放**。
- `AntdUI.Column.Width`（字符串数字）是 **DIP**，由控件自己再乘 DPI；不要再手动缩放。
- `SplitContainer.SplitterDistance`、`TabControl.ItemSize` 不自动缩放。
- AntdUI Modal 的内容控件尺寸也是 DIP：`LayeredFormModal` 会调 `Helper.DpiAuto` 把内容（含子控件的 Bounds/Margin/MaximumSize）再乘一遍 Dpi。传物理像素会被放大两次（250% 下实测弹框 1098x1166 DIP，高过整屏）。自绘 `Form` 不走这条路径，才给物理像素（`ApprovalGate` 的 `layout` 参数就是这个区别）。
- 字体以「点」为单位，像素盒必须一起缩放，否则 250% 下文字被裁切（ChatFlow 即因此修复）。
- `AntdUI.Menu` 竖向模式的 `SubText` 会被裁切 → 项目列表用单行 `Text`，路径另放标签。
- `AntdUI.Button` 放进 `TableLayoutPanel` 时必须显式给 `Height`（或 `Dock=Fill`）：不给高度会算成 0，控件树里可见、画面上完全没有（Puppet 页的发送按钮就这样丢过）。
- `AntdUI.Label` 带 `PrefixSvg` 时默认 `IconGap=0`，会与文字重叠，显式设 `IconGap`。
- `AntdUI` 控件放进 `FlowLayoutPanel` 时不能设 `Dock=Fill`（没有可用宽度可依，会缩成 0 尺寸）；长说明文字不要用 `AutoSize` 单行标签（首选宽度远超可用区、被裁掉半边），给它固定宽度并允许换行。
- 控件布局：控件尽量 `AutoSize` 以适应窗口 resize；同一行控件按逻辑左右分组，组间左右对齐、垂直居中（配合 `Anchor`/`Dock`/`TableLayoutPanel` 单元格对齐，不写死坐标）。
- 模型很多（数百个）时 `Select` 只放过滤后的列表；免费模型用绿点 + 「免费」副标题标识。
- 已有窗口的单例入口一律走 `WindowFocus.ShowOrActivate(form, owner)`，不要只写 `Activate()`：单靠 `Activate()` 唤不回最小化/隐藏/压在后面的窗口，用户点了按钮看不到变化就以为按钮失灵（`BringToFront()` 单独用也不还原最小化）。新增「点按钮打开已存在窗口」的入口照这条写。
- 新增 `ChatFlowControl` 必须在 `InitializeComponent()` 后、`Bind` 前显式设 `ChatFont`——它不是 `Control.Font`，字体遍历/`Font` 赋值不会自动覆盖。
- 给 `FastColoredTextBox` 赋比例字体（雅黑/Segoe 等非等宽）前必须先设 `AllowProportionalFont = true`：FCTB 2.19.2 起构造期 `SetFont` 直接抛异常，整个视图构造失败（会话/Loop tab 打不开）；等宽代码场景（Consolas）不受影响。
- 新控件的颜色统一从 `UiStyle` 取，不写死 `Color.X`；自绘控件跟随主题。
- 容器底色不能留系统默认 `Control` 色：`Panel`/`TableLayoutPanel`/`FlowLayoutPanel`/`SplitterPanel`/`TabPage`/`UserControl` 都不继承父容器底色，深色主题下 resize 新露出的区域会先刷一块浅灰再被子控件盖住（看起来就是闪白；系统深色模式时浅色主题反过来闪深色）。启动时 `UiStyle.InstallBackgroundDefaults()`（`Program` / `BotShell` 各一次）在首个 Idle 把仍是默认色的容器改成父容器色，并靠 `ControlAdded` 覆盖后加的子控件；普通控件（`Button`/`Label`）不改（会把默认深色文字压成看不清）。
- 深色主题必须先 `Application.SetColorMode(SystemColorMode.Dark)`（浅色/灰蓝用 `Classic`）再建任何 UI：WinForms 内建控件的默认色来自 `SystemColors`，不跟 `AntdUI.Config.IsDark`，不切这一档时没显式设过 `BackColor` 的控件每次重绘都用浅色系统底刷一遍，几乎全部控件闪白。由 `UiStyle.Apply` 在建窗之前设一次（`ColorModeSet` 保证只调一次；`ShellRestartUi` / `Program` / `BotShell` 三个入口都早于建窗），`InheritDefaultBackColor` 的 `Control.DefaultBackColor` 比较也随之取到暗色值。需要 Windows 11+，Win10 上是空操作。
- 聊天区消息对齐：用户消息靠右、正文块宽度封顶行宽一半（文字在块内左对齐），助手消息贴左占满整行；行内不显示「用户 / AI」角色标注，靠左右位置区分。
- 聊天区链接分流（`ChatPathActions` + 各视图 `OnChatLinkClicked`）：网址 → 右侧「网页」内置浏览器；目录 → 直接用资源管理器打开；文本 → 右侧「文件」页（同一个页换内容，不叠 tab）；其余文件（二进制/过大/解码失败）→ 问一句再用系统默认程序打开。
- 聊天区 markdown 表格标签（`ChatMarkdown.FindTables` + `ChatMessageRow` 的 gutter 标签）：标签只画在左侧边条（行号 gutter 那条竖线壳里），不在文本区浮动；判据要严（表头与分隔线都含 `|`、列数相同、至少两列、跳过围栏与 4 格缩进代码块），渲染后定位还要「整行表头各格 + 下一行分隔线」双判据。点击回传的是被点的那一张表（`ChatTableAppClickedEventArgs.Text`），宿主不要再对整条正文调 `ExtractFirstTable`。提示只跟着标签矩形走，不给整个正文控件挂 tooltip。
- 工具闪现区（`ChatFlow`）：没有正文、也没有正在执行的工具行时，按节拍把思维链尾部半行（`ChatFlowControl.TailHalfLine`，按真实排版宽度截到半行宽）刷进正文 FCTB；正文出来或工具有行就立刻让位，回合结束清空。节拍取账本 `limit.flash_interval`（毫秒，300–5000，默认 500，`SessionView.FlashIntervalMs` 读、`ChatFlowControl.FlashInterval` 注入），Worker / Loop / 旁路三处绑定时都要设。**思维区展开时正文区不闪**：`ChatFlowItem.Text` 与 `ReserveBody` 都看 `ThinkingExpanded`，展开着只等模型正文，不显示执行中工具行/闪现/最近工具行（信息已在思维区里）；折叠时保持旧规则（执行中工具行 → 闪现 → 最近工具行）。
- 平铺视图（`TiledView`）：方块输入框与主输入框同一套命令语义——`/` 唤出命令联想浮层（`CommandPopup`，复用 `SessionView.Commands` / `LoopView.Commands` 与启用中的技能）、Tab/回车确认、上下键选择、Esc 关闭；**带参数命令的参数联想**（`CommandArgs`，见下条）也走同一份浮层。任何要展开侧栏或开新标签页的动作（`ShowSidePage`/`ShowBrowser`/`ShowPuppetActions`/目标编辑/旁路/聊天区链接与表格、会开侧栏的 `/` 命令）一律先把该会话摘出平铺视图、挂回普通标签页并激活，再执行原逻辑（`NeedsFullView` → `PromoteFromTiled`，延后到消息循环下一轮，别在方块的按键/点击派发里拆方块）。
- 命令参数联想（`CommandArgs`，Worker / Loop / 平铺方块 / 新建会话页共用）：命令名后写参数时弹同一份 `CommandPopup`，底部多一行灰色参数提示（`CommandPopup.Open(matches, hint)`），Tab/回车补全、只替换正在写的那个词、文件夹补完带尾部分隔符接着往里写。覆盖面：`/tcf` 路径（`TargetPathResolver.Candidates` 按层向外走：先当前层，再往下最多 2 层且只在前缀非空时下探，所以 `/tcf DESIGN` 能命中 `docs\DESIGN-*.md`；只敲空格时用 `Recommended` 推荐可能想开的文件；同义写法 `/.`、`/dir`、`/ls` 同一套，见 `SessionView.TargetFileCommands` / `IsTargetFileCommand`）、`/agentsmd` 的 `2|global`、`/init` 的 `bot|--force`、`/new` 的 `host`、`/report` 的工作区名（设置里的项目目录名 + `host`）、`/puppet` 的 action 名（用 `PuppetActions.Cached`）。判据在 `CommandArgs.Detect/Items/Complete/IsExact` 四个纯函数里，浮层与输入控件不各自复制逻辑；该词已经写成一项时（`IsExact`）回车直接执行、不再补全。
- 页签栏滚轮只作用于页签头：主窗体的 `_tabs` 用 `TabStrip : AntdUI.Tabs`（`src\OpenLoop.App\TabStrip.cs`），`OnMouseWheel` 对「落点在选中页内容区（Y 在页签下沿以下）」直接吞掉，不进 `base`——AntdUI 的 Tabs 不看指针位置，页内容（输入框、输入区灰底、聊天区）没消费的 `WM_MOUSEWHEEL` 冒泡到 Tabs 会横滚页签条或切页签。页签头区域的滚轮行为照旧。其它窗口的 `AntdUI.Tabs`（设置页等）未走这条，遇到同样反馈再换。
- 页签「固定到头部」（`AppSettings.PinnedTabs`，键 `w|会话id` / `l|工作区|Loop会话id`，`MainForm.NormalizeTabOrder` 排序）是**会话属性**：只关页签不摘记录（重开还在头部），只有会话真被删（`DeleteSessions` / `DeleteLoopSession`）才摘；启动时 `RestoreTabs` 先 `PrunePinnedKeys()` 清掉指向已不存在会话的键（存在性看 `ChatStore.SavedSessions` / `LoopIndex`，不看 `_sessions`）。平铺方块的「固定到首位」（`TiledItem.Pinned`）是纯内存态，不落盘，不随重启恢复。
- 平铺方块标题栏悬停的「会话信息」（工作区/模型/强度/上下文/轮数/步数）用自绘浮窗 `InfoTipWindow`（`src\OpenLoop.App\InfoTipWindow.cs`）：贴指针右下 14 DIP、出屏翻到另一侧、11 DIP 字号、主题色描边、`WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW` 且 `ShowWithoutActivation`。**不要换回 WinForms `ToolTip`**：它没有字体属性（只能吃系统 9pt）且成块多行文本会被系统挪到离指针很远的空白处——这正是它被换掉的两个原因。标题 `AntdUI.Label` 同时 `ShowTooltip = false`，免得它的全文 tooltip（按控件矩形定位）与浮窗打架。
- 旁路（`/btw`）跑完不落成标签页：结果留在所属会话右侧栏的「旁路」页，同时另存一份会话历史（标题「旁路 ·…」、`IsSideWork`，`SessionLineage.Btw`）供去会话列表点开继续；点开时才由 `EnsureView`/`EnsureLoop` 按需建标签页。`SideWorkView.Landed` 标记已落过历史，被下一条旁路挤走或关壳时不要重复落。该页签随闲置回收：超过设置页「闲置对象回收」的分钟数（默认 30，可选 5/15/30/不回收）没摆在前台（跑着不算闲置）或右键「关闭」时摘掉标签并清空内容（`ChatViewBase.CloseSideWorkPage`，`SideWorkView.Busy` 时拒绝关闭），下次 `/btw` 重新插入；跑完落成的会话 id 由 `SideWorkView.SessionId` 回填，右键「打开会话」据此出现。
- 附件与生图：输入框都可挂附件，落 `.openloop/tmp/attachments/<会话>/`，路径以「附件」段拼进用户消息；上限按模型类别给通用值（文本 8 / 生图 4，`MediaModels.AttachmentLimit`）。存在生图模型时工具栏显示「生图模型」，会话工具表注入 `ImageGenerate`/`ImageEdit`（同系列按 id 前缀互指，有编辑变体就用它），结果存 `.openloop/tmp/images` 并写 EXIF（提示词 + 模型）。
- 右侧栏「网页」页是内嵌 WebView2 浏览器（`BrowserView`）：按需创建——侧栏默认没有这一页，只有 Agent 调浏览器动作时才插入并选中，右键页签可「关闭网页」销毁实例。
- 右侧栏「后台」页（`ChatViewBase.ApplyTasks`，Web 壳 `app.js` 同口径）：Agent 启动后台任务时若右侧栏开着就自动切到「后台」页激活（侧栏收着不展开，动作不主动弹侧栏），全部后台任务结束后自动关闭该页并切回「详情」页。
- 浏览器按会话隔离：每个会话有自己的 `BrowserView`（`ChatViewBase.ShowBrowser` 按会话建），Agent 的入口由 `Puppet` 工具把本会话 id 注入成 `*For` 动作的第一个参数（`OpenBrowserFor` 等），模型构造不出别的会话；`OpenBrowser` 会切到 owner 会话的标签页，其余动作不动用户当前页。
- 浏览器默认锁定，只有 Agent 能操作：`OpenBrowser(url)`/`NavigateBrowser(url)`/`EvalBrowserScript(js)`/`BrowserScreenshot()` 驱动它（后三个在没有该页时也会自动打开），`SetBrowserInteract(true)` 解锁给用户点按，`UndockBrowser`/`DockBrowser` 在独立窗口与侧栏之间搬。状态看 `BrowserState`/`BrowserUrl`。
- `EvalBrowserScript` 返回 WebView2 的 JSON 结果（字符串结果带引号）。`BrowserScreenshot` 需要「网页」页已激活，否则 `CapturePreviewAsync` 失败且只报「截图超时」；PNG 走 `asset` 链接（`/appagent/assets/<id>`）下载。
- `NavigateBrowser` 异步返回（`data` 是导航前的旧 URL），取页面内容前先轮询 `EvalBrowserScript("document.readyState")`，并检查 `location.href` 不是 `chrome-error://`（DNS/网络失败时 `NavigateBrowser` 仍回成功）。
- 侧栏最窄 360 DIP；再窄时工具栏按「系统浏览器 → 刷新 → 前进 → 独立窗口」收起按钮，保住地址栏。
- LoopApp 的呈现方式与收尾：右侧栏是竖版窄栏，只适合小表单/单列列表。`LoopApp(open)` 后壳在导航完成时量一次 DOM（元素数、表格列数、宽块、页高、横向溢出），内容多就自动搬进独立窗口，少就留在侧栏（判定与阈值在 `LoopAppLayout`，纯函数有单测）。
- LoopApp 的 `app.json` 里 `window: dock|float` 与 `size: [w,h]` 优先于实测；用户自己关掉独立窗口后本次不再自动浮出。任务做完（页面 `ui.submit` 过、本轮收尾）自动收起：隐藏页面 → 关独立窗口 → 摘掉「网页」标签，实例留着；收起且闲置超过「闲置对象回收」分钟数（设置 → 普通，`AppSettings.IdleRecycleMinutes`：5/15/30/0=不回收，默认未设置）才销毁 WebView2；未设置时按账本 `limit.browser_idle`（默认 30，按工作区可配可演化）。`LoopApp(close)` 可手动走同一条路。

## §12 迭代、版本与组件

- 换版：`backends\` 放当前版本，`versions\<role>\` 只留当前 + 上一版（壳启动与换版后各清一次）；换版 = 存档 → 覆盖 `backends\`（旧文件先备份）→ 重启，起不来用备份还原。
- 参与迭代的外部组件在仓库根 `components.json`（url / `mirrors`（origin 之后按顺序推的镜像仓库，如 Gitee）/ 检出目录 / 程序集 / 版本号文件 / `consumers` / `packageId`+`packageVersion`）；清单缺失或漏项按内置官方组件兜底（临时组件不进兜底）。
- 换 fork 只改该组件的 `url`（镜像写该组件的 `mirrors`），由 Loop 代改；主仓库不在清单里，换 fork 时在顶层 `mirrors.openloop` 声明自己的镜像（不写则用内置 Gitee 镜像，且只在 origin 是官方地址时推）；`consumers` 没写对，组件会判成「走包」而不参与迭代。
- 源码拉不到时按 `packageId` 走包（消费方 csproj 按 `-p:OpenLoopPkg_<包id去标点>` 注入条件引用），本轮不参与迭代；`packageVersion` 只是下限，实际取 nuget.org 上 >= 它的最高稳定版，最新版编不过就退回它。没有 `packageId` 是硬失败，留给用户处理。
- 可迭代资产（openui / Web 壳 wwwroot / TCF 预览）是独立版本节点：三个目录分别是 `src/OpenLoop.Assets/{openui,wwwroot,tcf}`，各有自己的 csproj 与 `<Version>`，已登记进版本图（`VersionGraph.Nodes()`：wwwroot 的 upstream = [shell]，openui 的 upstream = [a, i]，tcf 无上游，见 `src/OpenLoop.Service/Source/VersionGraph.cs:51-64`）。
- 改资产即升该节点版本，指纹走统一的 git tree + 构建配置 + 包闭包计算（见 `charter.md` §4 与 `docs/DESIGN-VERSIONING.md`），不再有单独的 I 侧内容指纹门。旧的 `src/OpenLoop.I/{OpenUiAssets,WebShellAssets,TcfAssets}.cs` 与 `VerifyOpenUiAssetsGate`/`VerifyWebShellAssetsGate`/`VerifyTcfAssetsGate` 已删除，只在 `IterationRunner.cs:360-362` 的迁移期删除白名单里留痕。
- 发布时 `openui` 同步到 `%APPDATA%\OpenLoop\skills\openui`、`tcf` 同步到 `%APPDATA%\OpenLoop\tcf\runtime`，Web 壳 `wwwroot` 随壳发布（A/I 不再带副本）；既有 openui 应用的 `runtime/` 由 `LoopApp(open)` 用 `LoopAppPaths.SyncRuntime` 刷新。
- 临时文件一律放 `.openloop/tmp/`（实际位置见系统提示词「布局与路径」；已 gitignore，可按用途分子目录）：临时补丁脚本、探针日志、参考源码副本、截图/导出等一次性产物都在这里，禁止写到仓库根、`%TEMP%`、用户目录或其它位置；要留档的内容写进 docs/ 或代码注释。

## §13 工程规则（并发、协议、宿主接线）

- Loop 只在 I 里跑：轮次循环、会话表、协作宿主、`/compact` 都只存在于 `LoopSessionHost`（I 进程）；壳的 `LoopView` 是纯轮询视图，I 不可达时发送明确报错（消息留在队列），不要再在壳里加本地回落运行时（已退役，见 `docs/AUDIT-PARITY.md`）。
- ReadSession 跨进程读 Worker 会话：`LoopSessionHost.ReadSession` 经 `WorkerSessions`（`IWorkerSessionSource`，`src\OpenLoop.Service\Loop\WorkerSessionReader.cs`）先读 A 的 `/api/sessions` 实时快照（运行中轮次、状态、步数都是最新的），A 不在线或超时（10 秒）才退回 `chats/index.json` + 对话文件。读边界仍按 `LoopScope`（本会话工作区 + 沿 `SessionLineage` 回溯的来源工作区 + 安装/配置路径），范围外只给标题。壳内 Loop（`LoopView.ReadSessions`）用同一份 `WorkerSessionReader`。新增会话查阅路径一律走它。
- 宿主拼的首条提示一律按宿主消息落进会话：会话由用户触发、但首条文本是宿主写的（账本「启动处理会话/启动分诊」、Harness 辅助配置、Loop 的 `/review` 清单、协作派活 brief 等），必须走 `noticeKind`（壳侧 `SessionView.PostNotice`、Service 侧 `Send(..., noticeKind:)`），界面按「宿主提示/协作提示」折成一行、淡黄底；用户自己敲的内容仍走普通用户消息。
- 会话标题只由 `SessionTitles` 生成，触发点在 A/I 的收尾与懒建会话：`SessionTitles.TryAuto`（提示词、输入挑选 `Dialog`、清洗 `Clean`、兜底 `Fallback`、预算 `MaxAttempts`）一份逻辑，Worker（写 `chats/index.json`）与 Loop（写 `loops.json`）各自只给「怎么回显、怎么落盘」。
- findings 处理会话回写 `done` 前必须给证据链：引用提交号或 `git diff` 行号证明改动真的在工作树/HEAD；只确认「代码里存在」不算数——还要验证该代码真的拦得住原始 case（F-7f6eb519 曾被判据被 `store.Current` 空值短路而失效，done 与效果脱节后复发）。接手同一 finding 先读上一条 triage note，避免处理会话互相覆盖。
- 宿主提示轮（`/complain` 的用户反馈、账本派单）也是对话内容——单轮提示会话常常没有普通用户轮，按「只取普通轮」筛就永远没有输入；占位标题（`IsPlaceholder`：短前缀 + 空格 + 时:分）不算已有标题，失败按预算重试、用尽后用首条需求兜底。新增标题相关入口一律走这套。
- 宿主接线层共用 `ReasonerWiring`（Service/Models）：OnNotice / OnNativeTool / OnProgress / ShouldStop 接线与原生工具步骤记录只在这一份；Worker、Loop、旁路、演进 runner 都经 `ReasonerWiring.Attach`。新增通知通道只改这里。
- 进程内 Puppet 调用与端口请求走同一条分发路径：`PuppetWebServer.ProcessWebRequest` 是唯一的分发瀑布，`PuppetHub` 只是它的 typed 门面——B 面 `/appagent/*`、A 面 `/agent/*` 与进程内 `Puppet(target=self)` 共用同一套路由、鉴权、实例级串行与审计，不存在第二套执行器。新增 Puppet 能力只加在 Hub 这一条路上。
- 长命令一律走 `Shell background=true`（宿主回调）：`BackgroundCommand` 起进程、输出落 `.openloop/tmp/background`，宿主盯到结束或 `timeoutSeconds`（默认 600，最大 3600）后把结果（成败/耗时/输出尾部；超时则说明仍在跑、PID 与日志路径、不会再自动回来）作为宿主消息送回会话。
- opencode 会话的原生 shell/bash/`execute`(Code Mode) 永远被拒（`OpenCodePermissions.IsBlockedAction`，没有审批能放行）：提示分两层——每轮 prompt 的 `ShellBlockedHint` 先承认「shell/bash 确实列在原生工具表里，但每次都被宿主拒绝」，拒绝回执 `NativeToolHint` 点名「永久不可用，命令只走 `tool-call: {"tool":"Shell",...}`」；被拒的原生 shell 一次就打断本步（`OpenCodeReasoner.IsNativeShellCall`），文件类原生工具仍按 `RejectedLoopLimit` 三次累计。ACP（dsh）不走这条：权限跟随 `settings.FullAccess`，完全许可下运行时 shell 会真的执行，所以通用系统提示（`SystemPromptBuilder.Protocol`，只在非直连通道注入）只说「运行时自带的 shell 没有宿主兜底、命令走宿主 Shell」；直连通道（`OpenAiCompatibleReasoner`）的原生工具就是宿主工具本身，不注入这条。
- 后台回调落点看会话状态：正在跑这一轮就插进当前轮（`WorkerRunRequest.Inbox` → `AgentRunContext.Inbox` → 状态机 `InboxStep`，每个 step 边界取一次），只有空闲才另起一轮（`EnqueueAuto`）；等这一轮收尾再另起一轮会让结果过期（实测 48 秒的测试回调排了 12 分钟、之后又白跑一整轮）。已交给本轮、却没换来下一次请求的消息由收尾路径 `RequeueUnsent` 放回队列，不许静默丢弃。
- 会话空闲但还有命令在跑时 `Waiting>0`：标签页换成等待时钟图标（`UiIcons.Wait`），会话列表状态徽标显示橙色「等待」，Web 壳同一语义。运行时（OpenCode）原生 shell 移到后台的进程随本轮结束被清理，`NativeBackground` 检测到后提醒模型改用这个模式。没有回调通道的会话（旁路等）传 `background=true` 直接失败，不静默退回前台。
- 模型选择控件共用 `ModelPicker`（`src/OpenLoop.App/ModelPicker.cs`）：提供商 / 模型 / 只看免费 / 推理强度的填表、过滤与程序性选中只在这一份，Worker、Loop、新建会话、记忆账本各自只留布局和「选中后做什么」；新增用到这组控件的页面直接复用，不要再抄一份 FillModels。
- 读写分离：只读方法不得写盘/建目录（判据：让它返回空，程序还能不能跑——能跑就不该「确保存在」）；「确保存在」由显式写入口承担。
- 请求体构建抽成 `internal` 纯函数并单测，不在 async 方法里内联拼字典；可空字段条件写入（`JsonIgnoreCondition.WhenWritingNull` 不作用于 `Dictionary` 的值）。
- WinForms 菜单不要在 `Closed` 里同步 `Dispose`（`ModalMenuFilter` 还会访问句柄，抛 `ObjectDisposedException` 崩进程），用 `BeginInvoke` 延后销毁。
- `docs/CONFORMANCE.md` 只在 OpenLoop 自身工作区（Loop 的工区）适用，不要带进用户项目工作区的 Worker 会话：改 `.openloop/` 数据契约（账本 / trace / triage / findings / reviews / surveys）、Gate 判据、版本登记或跨实现兼容行为前先读它，改完同步它，代码与文档冲突以代码为准。它的 §2「术语」是本仓库的权威词汇表，出现新术语或改变既有术语含义时按需补进 §2，不要在别处另立叫法。
