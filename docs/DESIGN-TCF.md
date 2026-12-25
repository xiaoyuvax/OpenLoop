# 设计：TCF —— TargetCentricFacility（左栏文本编辑器与目标工具架构）

> 状态：**架构定稿（2026-11-24，用户给出设计要求）；实现完成（2026-11-25）**；运行时验收需迭代换版后按 §8.3 执行，现状见 §8.1。
> 非文本目标（svg / html / gltf）**设计定稿（2026-12-02，用户拍板）；三类均已实现**（实现状态见 §10.11）。
> 目标读者：实现者；也用于判断改动是否越界。

## 1. 定性

**TCF（TargetCentricFacility）= 面向用户的文本多轮可视化编辑交互工具类型**：
从跟用户的视觉交互过程中获取数据，对**某一个数据对象**做多轮次的「雕塑性」修改
（每轮看效果、再改，直到用户满意）。

- 性质类似内建 Tool，但不走工具调用的「请求→结果」形态：它有持久可见的界面，
  数据在多轮之间驻留。
- **不是常设工具**：TCF 内建于壳、只有壳支持时才能启用，且只用于特定任务。
  **系统提示词只给「它存在、干什么用、怎么授权」这一句概念**（§7），
  具体操作用法（动作清单、`sessionId`、路径、保存语义）不进提示词、不进常设工具表，
  要用户执行 `/tcf <路径>` 打开面板确认授权后才由宿主注入。启用方式见 §2。
- 现有实例：会话左栏的编辑目标面板（`TargetPane`，TargetCentricSession 的编辑面，
  prompt / agents 两种 Kind）。以后引入面向其他类型文件的编辑器
  （svg / gltf / 网页等）= 新 Kind + 新呈现控件 + Bind，不改会话主流程
  （沿用 `TargetSpec` 的扩展约定）。

### 1.1 与 LoopApp（OpenUI）的关系

TCF 与 LoopApp 不是能力互斥，而是**可见性与启用时机**不同：

| | TCF（目标编辑面） | LoopApp（OpenUI） |
|---|---|---|
| 定性 | 壳内建宿主控件，对同一数据对象**多轮雕塑性编辑** | agent 即时生成的可视化交互页面（**通常用于一次性任务**） |
| 数据 | 会话绑定的目标文件（`.openloop/prompts/system.md`、`AGENTS.md`；Loop 直配模式是源码根那份，以后可扩） | `.openloop/tmp/LoopApps/<slug>/` 下的自包含应用 |
| agent 操作通道 | Puppet：`target=shell`（Worker）/ `self`（Loop），`instance=<壳实例名>`（正式壳 `MainForm` / Bot 壳 `Bot-<name>`，省略取当前壳），按 `sessionId` 转发到面板 | 改文件 + `LoopApp(eval/reload)`，页面经 `ui.submit` 回消息 |
| agent 如何知道它 | 系统提示词「进程与 Puppet」一节常驻概念一句（它存在、干什么用、要用户 `/tcf` 打开面板才授权、别猜动作名）；**动作清单、参数与 `sessionId` 仍只有启用提示注入后才有**（不进常设工具表） | openui 技能常设，agent 随时可用 |
| 生命周期 | 跟随会话目标模式，关闭=折叠、内容驻留内存直到保存或放弃 | 任务做完收起，闲置销毁 |
| 典型场景 | 「把这段提示词第 3 节改紧一点，我看着你改」 | 表单收集、看板、向导等一次性交互 |

要点：

- TCF 的概念常驻系统提示词（「有这个能力、要用户 `/tcf` 打开面板才授权、不猜动作名」），
  **但动作清单与 `sessionId` 仍只有启用提示注入后才有**——用户没执行 `/tcf` 时，
  LoopApp 完全可以承担多轮雕塑性任务，没有限制。
  （2026-12-14 改：原设计是「不进提示词、未启用时 agent 不知道它存在」；实测用户提到「左栏编辑」时
  agent 无任何概念，只能反问。改为概念进提示词、用法留授权注入——概念可发现，操作仍需授权。）
- **一次性可视化交互建议 agent 走 openui 技能（LoopApp）实现**；
  LoopApp 通常用于一次性任务，但这只是建议，不是能力边界。
- 只有启用提示出现时（告知 `sessionId` 与操作接口），编辑该目标才交给 TCF，
  不另起 LoopApp 抢场景。openui 技能正文里已按这条写
  （`src/OpenLoop.Assets/openui/SKILL.md`）。

## 2. 启用方式与数据填充

### 2.1 术语：不叫「宿主消息」

代码里的「宿主消息」有确定含义：`User == null`、只在界面上可见、**不进模型上下文**
（`ChatStore` / `SessionView` 里的压缩进度就是这类）。TCF 需要的不是它。

**TCF 启用提示** = 面板打开期间、**需要时才拼在用户消息前面**的一块操作说明
（替换现在 `TargetDirective` 的那一句）：`target`、`sessionId`、路径、动作清单、保存语义。
它同时承担**授权**语义：用户执行 `/tcf <路径>` 打开面板 = 同意 agent 经 Puppet 操作这个目标；
提示没出现过，agent 就没有任何动作名可用（概念只在系统提示词里，见 §7）。
不新增消息类型、不唤醒空闲会话、不产生队列项；面板一关就自然消失。
**不逐条重复**：同一目标只给一次，目标或改变规则的状态（只读页、磁盘已变、候选包、编辑器类型）变了才再给一次；
换目标时开头交代「之前那条目标说明作废」，免得模型两条都认。动作名从 B 面 manifest 生成（所有 `Target*` 动作，当前 14 个），参数与行号基准直给，
不要求 agent 先 `describe`；正文控制在一屏内（面板打开期间才付这份成本）。

关闭时的未保存由壳的对话框就地处理（§4.3），**不发通知**——
agent 从下一次动作返回的 `state.visible`（或直接失败）就能知道面板已经关了。

### 2.2 数据填充只有一条路径

**壳预填充**：

- 面板打开时，壳把目标文件读进编辑器（缓冲就是编辑器文本，见 §4.1）。
- 启用提示直接给：`target`、`instance`（壳实例名：正式壳 `MainForm` / Bot 壳 `Bot-<name>`）、`sessionId`、绝对路径、
  候选/正式标记、行数与字符数、动作清单与保存语义。
- agent 想重建内容（文件被外部改、怀疑不同步）就调 `TargetReload`。
  原设计的「agent 自行填充」不再单列——它就是 Reload 动作。

## 3. 操作通道：Puppet + 寻址

TCF 位于壳内，agent 操作一律走 **Puppet**（与「只用 Puppet 调试」同一条路，
不走 UI 自动化）。`Puppet` 工具本身常驻（`PuppetTools.For()` 总是注入），
TCF 不新增工具。

### 3.1 两面同源的两个硬约束

- **B 面只收 `bool` / `OperationResult`**（`ActionizePolicy`）：读取类动作若返回 `string`，
  就只有 A 面可见，agent 走 B 面读不到。所以所有动作统一返回 `OperationResult`，
  正文放进 `data`。
- **B 面 state 只收简单类型属性**：复杂对象属性 B 看不到。状态统一序列化成 JSON 字符串；
  `TargetState` 属性只能反映**当前标签页**（A 的 `get` 没有参数），
  所以**每个动作的返回里都带自己的 `state`**，后台会话以动作返回为准。

### 3.2 寻址（必须写进实现）

- Worker 会话跑在 A 进程：`target=self` 是 A 的 Hub，那里没有壳实例。
  TCF 一律 `target=shell`，`instance` 用壳的实例名（正式壳 `MainForm`、Bot 壳 `Bot-<name>`；
  `Puppet` 工具省略 `instance` 时自动填当前壳那个）。
- Loop 会话在壳进程内：`target=self`。
- 一个壳里有多个会话标签，Loop 会话也各有自己的面板（`LoopView`）。
  **所有动作第一个参数 `sessionId`**，从启用提示里拿；**空 id 一律失败、不回落当前标签**
  （`MainForm.Target.cs` 的 `OnTarget` / `TargetOpen` 对空 id 直接返回失败，宿主会注入 id）。
  只有无参的 `TargetState` 属性取当前标签、供手工调试；后台会话绝不靠缺省。
- 动作声明在 `MainForm`（partial），按会话转发给对应 `TargetPane`：
  照 `MainForm.OpenUi.cs` 的 `LoopApp*For` + `FindBrowserById` 模式加 `TargetPaneFor(sessionId)`。
  `[PuppetAction]` 只扫 DeclaredOnly，别指望在 `TargetPane` 上声明的动作自动出现在
  `MainForm` 的 manifest 里。
- A→壳的传输不用另写：agent 的 `Puppet` 工具自带 `target=shell`；宿主侧已有
  `ShellPuppet.InvokeAsync("MainForm", ...)`（壳内直调 LocalHub、A 走 HTTP）与
  `ShellLoopAppHost` 这层先例，`TargetPaneFor` 与它同一形状。
- 动作统一在 UI 线程执行（Puppet 对 `ISynchronizeInvoke` 目标自动 marshal），
  面板内部不要再自己 `Invoke`。

### 3.3 状态（JSON）

字段（核心）：`kind`、`title`、`path`、`session`、`candidate`、`actual`、`visible`、`dirty`、
`pendingSave`、`lines`、`chars`、`lastError`。
Web/文件夹目标返回时还有：`editor`（text|svg|html|gltf|tree|list）、`folder`、`asset`、`sidecar`、
`webgl`、`previewStale`、`persistent`、`idleBlocked`、`banner`、`status`、`isMarkdown`、
`markdownRendered`、`language`、`diskChanged`（见 `TargetPane.StateObject`，`TargetPane.cs:1372`）。

形态：动作返回里的 `state` 对象；`MainForm.TargetState` 属性是当前标签页的同一份 JSON
（给 `get` / `state` 清单与手工排查用，后台会话不要依赖它）。

- `visible` 让 agent 知道用户是不是正看着面板（收起时改得再对也看不到）。
- `lastError` 必须有：agent 不能悬停 tooltip，保存失败/冲突的原因要能从状态里读到。
- `actual=true`（「实际」页，只读 trace）时编辑动作一律拒绝。
- 没有绑定面板时返回最小状态（`session` 为空、`visible=false`），不抛异常。

### 3.4 动作（核心 6 个文本动作；全部动作 14 个）

6 个文本/保存动作是 TCF 的核心，下表逐条定义；其余动作在后续章节展开：
打开面板 `TargetOpen`（§10.8 / §11.1，含 `kind=prompt|agents|globalagents|file|folder`）、
文件夹 `TargetFolderList/Create/Rename/Delete`（§11.2）、
预览排查 `TargetPreviewDiagnostics/TargetPreviewEval` 与截图 `TargetShot`（§10.4/§10.5）。
另外 `TargetStateFor(sessionId)` 是严格的状态查询属性（空 id 给空状态、不回落当前标签）；
`TargetState`（无参）只给当前标签、仅供手工调试。

全部返回 `OperationResult`；行号 **1-based 闭区间**，`toLine=0` 表示到末尾，
越界返回失败（不静默钳制）。每次编辑是一个 undo 组（`BeginUpdate/EndUpdate`），保留光标位置。

| 动作 | 参数 | 语义 |
|---|---|---|
| `TargetRead` | `sessionId, fromLine=1, toLine=0` | `data = { text, fromLine, toLine, totalLines, chars, dirty, nextLine }`；`nextLine=0` = 已读完；不传区间 = 从第 1 行起读一页 |
| `TargetReplace` | `sessionId, fromLine, toLine, text` | 替换 `[fromLine, toLine]`；`fromLine=toLine+1` 即插入，`text=""` 即删除 |
| `TargetAppend` | `sessionId, text` | 尾部追加（等于 `fromLine=totalLines+1`；按原样追加，不自动补换行） |
| `TargetReload` | `sessionId` | 丢弃缓冲、重读磁盘（原「agent 自行填充」模式） |
| `TargetRequestSave` | `sessionId` | 只把状态推到 `pendingSave`（按钮变色/闪），**不写盘** |
| `TargetDiscard` | `sessionId` | 丢弃缓冲、回到磁盘内容（需用户已确认） |

- **每个动作的 `data` 里都带 `state`**（字段同 §3.3）：改完立刻知道 `dirty`/`pendingSave`/
  `lastError`，后台会话不必再查一次。
- **读取要翻页**：工具结果回填模型的上限是 2000 行 / 51200 字节（对齐 OpenCode 的 `tool_output`，
  见 `ToolText.Clip`），30KB 的 AGENTS.md 一次就占掉大半上下文；Puppet 响应另有账本
  `limit.puppet_result`（默认同值，可单独收紧）。`TargetRead` 按页返回并用
  `nextLine` 给下一页起点（单页按 ≤4000 字符切）；提示里说明「要全文就按 `nextLine` 读到 0」，
  按行号编辑时只读目标区段。
- **不暴露 Undo**：FCTB 的撤销栈和用户 Ctrl+Z 共用，agent 调 undo 可能撤掉用户/模型的东西
  或撤不掉。回滚用「读回 + 反向 `TargetReplace`」。
- `TargetDiscard` 标 `Risk=High`（丢掉未保存的编辑）；`TargetRequestSave` 不标，编辑类动作也不标。

### 3.5 启用提示

- 内容从 B 面 manifest 生成（`PuppetActions.LoadAsync` 已有这套），不硬编码动作清单，
  否则接口一改提示就漂。
- 必须含：`target`、`sessionId`、绝对路径、候选标记、行号基准、
  「只改这个文件、不要动其它文件」、「改的是内存、落盘等用户确认」、
  「**不要用 WriteFile 改这个文件**」。
- 明确说「不需要先探测 manifest、不需要读文档」：照提示直接调。

## 4. 编辑与保存语义

### 4.1 缓冲

- **缓冲 = 编辑器里的文本**，不另存副本（另存一份就多一份要同步的状态）。
- 所有 agent 编辑只改内存，实时反映在面板上。
- **关闭 = 折叠面板**，不 `Bind(null)`：内容与脏标志留在控件里。
- 折叠期间可以停掉 watcher；重新打开时先按 §4.2 判定（干净就重读，脏就保留并标记「磁盘已变」）。
- 只有目标（Kind / 工作区 / 直配↔评测）变化才重新 `Bind`；此时有脏内容先按 §4.3 处理。
- 切 Kind（prompt ↔ agents）会换目标：有脏内容就三选一（保存 / 放弃 / 取消），
  **不引入多缓冲**。
- 应用退出不保留脏内容（不做草稿持久化，见 §9）。

### 4.2 与磁盘写入的冲突

现有 watcher 是无条件覆盖（`Reload`），模型 `WriteFile` 一落盘就会静默冲掉未确认的编辑。
规则：

- 缓冲脏时，watcher **不覆盖正文**，只置「磁盘已变」标志并在面板上提示。
- 保存前比对基线 hash（读入时记录）；不一致 → 拒绝保存，返回失败并说明
  「磁盘已被改动，先 Reload 再改」。
- 解决路径只有 `TargetReload`（丢弃缓冲重读）；**不提供强制覆盖**，
  避免无声吞掉别人的改动。
- 多会话绑同一文件（Worker 与 Loop 同时开 AGENTS.md）走同一条规则，后保存者被挡住。

### 4.3 保存必须经用户确认

状态：`clean` / `dirty` / `pendingSave` / `failed`；保存成功回到 `clean`。

- agent 的 `TargetRequestSave` 只把状态推到 `pendingSave`（保存按钮变色/闪）；
  **写盘只由用户点保存按钮触发**。agent 拿到的是 `pendingSave`，不能谎报「已保存」。
- 写盘成功 → `clean`，并在此处调 `_changed` 登记账本（只在保存成功后调，不在每次 Reload 调）；
  失败 → `failed` + `lastError`。
- **关闭时有脏内容：壳自己弹三选一（保存 / 放弃 / 取消）**，不绕 agent。
  理由：用户点的关闭，壳直接问最快；不受会话 paused／失败轮「队列不续发」影响；
  省一次模型调用。就地落盘或丢弃后再关。agent 不需要被通知：`visible` 立刻为 false，
  下一次动作会明确失败。
- 保存目标目录不存在时，由保存动作创建（写入口 ensure，只读侧不建目录）。

### 4.4 写回保真

- 保留原文件的 **BOM 有无**与**换行风格**（读原始字节判断；本仓库的 `AGENTS.md`
  与 `.openloop/prompts/system.md` 都是 CRLF）。
- 原子写：临时文件 + 替换，避免 watcher 读到半截。
- 写后立即更新基线 hash；随后 watcher 触发的 Reload 若内容相同则不动作
  （不抖光标、不扰动撤销栈）。

## 5. 界面要求

- **保存目标路径**：不必持续展现；放 tooltip，悬停可见。
- **保存状态**：图标 + 色彩 + tooltip（四态：无改动 / 未保存 / 待确认 / 失败），
  **复用保存按钮**，不另加状态栏。颜色不能是唯一信号（用图标形状区分）。
- **工具栏按钮图标化**（带 tooltip），减少多语种维护。
- **顶部淡黄提示条可收起**：右侧一个 × 按钮（`targetBannerClose`），点掉只隐藏这条说明，不影响正文与保存；换目标或面板重新展开时再出现。提示条由 `_bannerBar`（TableLayoutPanel）承载，关闭按钮不占正文宽度，`FitBanner` 量折行高度时扣掉它。
- **undock 时工具栏一起搬**：保存按钮与状态不能留在被折叠的面板里（提示条、预览面同受 `TargetPane` 布局管理一起搬）。
- **面板保持只读**（`ReadOnly = true`）：本设计说的「可编辑」= agent 可编辑，
  用户仍不直接打字（与 TCS 的约定一致）。
- 「实际」页只读，且禁用保存与所有编辑动作。
- 颜色从 `UiStyle` 取，不写死 `Color.X`。

## 6. 与 TargetCentricSession 的关系

- **TargetCentricSession（TCS）是会话模式**：绑定一个唯一编辑目标、聊天驱动模型落盘。
- **TCF 是这类工具的统称与扩展架构**：TCS 的 TargetPane 是 TCF 的第一个实例；
  「agent 可通过 Puppet 操作编辑器本体」是 TCF 对 TCS 现状的增强方向
  （现状面板只读，改动只能由模型经文件工具落盘、watcher 刷新）。
- 两条数据流并存：模型经 WriteFile 落盘 → watcher 刷新（现状）；
  agent 经 Puppet 编辑内存 → 用户确认落盘（本设计）。冲突裁决见 §4.2。
- Loop 直配模式的目标可能是源码根（绝对路径、不在会话工作区）：提示里必须带绝对路径
  与候选标记，不能只写文件名。

## 7. 提示词成本：概念进提示词，用法的注入即授权

分界线只有一条：**「它存在、能干什么、怎么授权」常驻；「怎么用」不常驻。**

**常驻（系统提示词「进程与 Puppet」一节，`SystemPromptBuilder.cs`）**——两句话：

- TCF 是桌面壳左栏的「目标编辑面」：对单个文件做多轮可视化编辑，用户看得见每一步、自己点保存，
  agent 经 Puppet 的 `Target*` 动作操作它。
- 它不是常设工具：只有用户执行 `/tcf <路径>`（或 `/sysprompt`、`/agentsmd`）打开面板后，
  宿主才会把 `sessionId` 与动作清单拼在用户消息前面——**那次注入就是授权**；
  没看到就是面板没开：不猜动作名、不直接写文件抢它的场景，用户要盯着改就请他先执行 `/tcf <路径>`。

**不常驻（只在面板打开期间付成本）**：路径、`sessionId`、动作清单与参数、行号基准、保存语义，
全在**同一块文本**里（§2.1 的操作块，就是改写后的 `TargetDirective`，目标/状态变了才拼到用户消息前）。
这块必须一并改掉「要改就只改这个文件」那类话术——否则模型会继续直接写文件（还会触发 watcher 冲突）。

为什么要让概念常驻：`/tcf` 是**用户的授权动作**，授权的前提是 agent 知道该请他做什么。
概念不进提示词时，用户说「左栏编辑那个文件」，agent 没有任何概念、只能反问或直接上 LoopApp；
而各项目工作区的 `AGENTS.md` 不会（也不该）为这件事手工配置。
常驻的成本是每轮两行；换来的是这个概念在任何工作区都可发现，且**操作能力仍然只能由用户显式授权获取**
（没授权时动作清单与 sessionId 都不在，猜也打不中）。

（2026-12-14 改：原设计是「不进提示词、未启用时 agent 不知道它存在」，
见旧 §1.1 表述；改为概念常驻 + 接口留注入。）

`AGENTS.md` 不再重复这件事。

## 8. 现状、实现顺序、验收

### 8.1 现状（已存在）

- `src/OpenLoop.App/TargetPane.cs` / `.Designer.cs`：**TCF 已实现**——缓冲就是编辑器文本；
  保存状态机（clean/dirty/pendingSave/failed）+ 基线 hash 冲突检测 + 原子写回（保 BOM/CRLF）；
  关闭=折叠（脏内容三选一：保存/放弃/取消）；工具栏图标化并随 undock 一起搬；保存按钮承载四态。
- `src/OpenLoop.App/MainForm.Target.cs`：原 6 个 Puppet 动作（`sessionId` 转发到对应会话面板，
  现已扩到 14 个，见 §3.4）+ `TargetState` / `TargetStateFor` 状态属性；动作返回统一 `OperationResult`，`data.state` 带完整状态。
- `src/OpenLoop.Core/Agent/TargetText.cs`：行号编辑纯函数（翻页读取、区间替换），有单测
  （`tests/OpenLoop.Core.Tests/TargetTextTests.cs`）。
- 启用提示：`TargetPane.Prompt(target)` 从 B 面 manifest 生成动作清单；Worker 用 `target=shell`、
  Loop 用 `target=self`，替换了原来那句 `TargetDirective`。
- `src/OpenLoop.Assets/openui/SKILL.md`：有 LoopApp 决策表与 TCF 区分说明（2026-12-14 按「概念常驻、用法留授权」改口径）。
- `src/OpenLoop.Core/Agent/SystemPromptBuilder.cs`：「进程与 Puppet」一节常驻 TCF 概念两句（§7），
  单测 `SystemPromptBuilderTests.Puppet_section_mentions_tcf_as_user_authorized_facility` 守「有概念、无动作名」。
- **已修（2026-11-25）**：`PuppetActions.NoticeText` 收了 `target` 参数却没用，执行说明里写死
  `target=self`；Worker 会话调用时传的是 `shell`，按 §3.2 会打到 A 的 Hub（A 没有壳实例）。
  现在两处（invoke 与 describe）都用传入的 `target`，TCF 复用同一套寻址。

### 8.2 实现顺序

1. 缓冲所有权 + 冲突规则 + 保存状态机 + 三选一关闭 + 写回保真（§4）。
   先做这步：后做必然先丢数据。
2. 界面（图标化、保存状态、路径 tooltip、undock 携带工具栏、只读）。
3. Puppet 状态 + 6 个动作（`MainForm` 转发 + `sessionId`），A/B 两面同源（§8.1 的 `target` 缺陷已修）。
4. 启用提示模板（从 manifest 生成）+ 改写 `TargetDirective`。

### 8.3 验收（可测）

| 用例 | 判定 |
|---|---|
| 正常替换 | agent 读 → 改 → 面板实时变；`TargetRequestSave` 返回 `pendingSave`；用户点保存后动作返回的 `state.dirty=false`、账本已登记 |
| 保存冲突 | 外部先改文件 → 保存被拒、`lastError` 说明；`TargetReload` 后重做成功 |
| 关闭未保存 | 点关闭 → 三选一；选「放弃」后面板回磁盘内容，选「保存」后文件已更新 |
| 写回保真 | BOM 有无、CRLF 与尾随换行与原文件一致 |
| 寻址 | 后台（非当前标签）会话调用只改它自己的面板 |
| 提示自足 | agent 收到提示后不探测 manifest、不读文档，直接完成一次替换 |
| 无 TCF 时 | 系统提示词只有概念一句（有能力、要用户 `/tcf` 打开才授权），**无任何动作名、参数与 sessionId**；会话无目标绑定时面板不出现 |

## 9. 不做 / 待定

- **Web 壳不做**：本期只做 WinForms 壳；Web 壳没有左栏编辑面，这里显式豁免
  「两侧功能对齐」，以后要做得先有文本编辑面。
- **不做草稿持久化**：应用退出即丢脏内容。
- **不做强制覆盖**：冲突只能 Reload 后重做。
- **不做 Undo 动作**：回滚用反向替换。
- **不做多缓冲**：切 Kind 有脏内容时三选一。
- 非文本 Kind（svg / gltf / 网页）见 §10：方案已定，**svg / html / gltf 均已实现**（§10.11）；
  仍待补的只有 glTF 覆盖层烘焙回资产（`GLTFExporter`）与 Draco / KTX2 / meshopt 解码器。

## 10. Web 呈现：SVG / HTML / glTF（三类均已实现）

### 10.1 拍板结论（2026-12-02）

用户采纳以下六条，实现时不再讨论：

1. **HTML 包**：v1 只编辑入口 `.html`，同目录 css/js/图只读、预览取自磁盘；多文件可编辑留 v2。
2. **glTF 雕塑面**：编辑覆盖层 sidecar，不直接改 `.gltf` / `.glb`。
3. **3D 相机**：只有 gltf 预览允许用户拖轨道、滚轮缩放；SVG / HTML 预览保持锁定。
4. **three.js vendor 进仓库**（离线可用），不从 CDN 取。
5. **覆盖层落点**：`<workspace>/.openloop/tcf/`，不污染源文件所在目录。
6. **闲置回收**：面板 30 分钟无动作自动关闭并销毁 WebView2 实例（详见 §10.6）。

### 10.2 呈现与缓冲

**两种编辑模式，判别原则：多文件包走持久态，单文件走内存态**（2026-12-02 用户拍板）：

| 模式 | 判定 | 保存按钮 | 语义 |
|---|---|---|---|
| **内存态** | 单文件（svg、不引用外部资源的 html、prompt / agents） | 显示 | 改动只进缓冲，用户点保存才写盘；可放弃、可检测磁盘冲突 |
| **持久态** | 文件包（glTF 恒为包；html 引用同目录资源时算包） | 隐藏 | 每次改动立刻写盘、立即生效；写盘失败才露出按钮供手动重试 |

- 判定实现：`TargetSpec.IsPackage(path, text)`（`TargetPane.cs`）。glTF/GLB 恒为包；
  html 扫 `src=`/`href=`，出现**相对引用**（非 http/https/data/mailto/javascript///#//）即算包；
  其余单文件。
- 为什么按包分：包依赖同目录资源，预览必须按 URL 从磁盘解析（样式/脚本/贴图才连得上），
  所以只能持久态；单文件不依赖外部资源，内容可以直接进内存/进 data URI，改完即见。
- **单文件 html 走 srcdoc 注入**（`ShowHtmlInline` → `window.tcf.showHtmlInline`），
  不读磁盘、也不需要 URL 拦截。文件包才走 `ShowHtml` 从磁盘读。
- glTF 走持久态：模型带的外部贴图/二进制塞不进内存，只能按 URL 从磁盘取；
  覆盖层是附属产物，立刻生效更自然。
- 保存按钮按模式显隐——让用户一眼看出这种类型需不需要点保存（`UpdateSaveButton`，
  `_spec.Persistent` 为 true 且未失败时 `Visible=false`）。
- **关闭时都提醒未保存**：内存态走三选一（保存/放弃/取消）；持久态正常不会有未保存内容，
  只有写盘失败（`status=failed`）时才提醒。

关键约束：**预览换控件，编辑仍走文本缓冲**——§4 的保存状态机、基线 hash 冲突、
原子写回、三选一关闭对内存态一行不改；持久态复用同一套写回与基线刷新（`TrySavePersistent`）。

| 类型 | 只读资产 | 可写缓冲（面板正文） | 预览来源 |
|---|---|---|---|
| svg | — | `.svg` 文本本身 | 缓冲（`data:image/svg+xml` 进 `<img>`，不执行脚本） |
| html | 同目录 css/js/图（只读） | 入口 `.html` 文本 | 磁盘已保存版本（外部资源靠同目录解析） |
| gltf | `.gltf`/`.glb` + `.bin`/贴图（只读） | 覆盖层 JSON（节点 TRS/可见性、材质、相机、背景） | 资产 + 覆盖层叠加，内存实时 |

- HTML 文件包有脏缓冲时预览仍是已保存版本，面板提示条写「预览为已保存版本，保存后更新」；
  SVG 与单文件 HTML 每次编辑即时重渲染；glTF 覆盖层每次改动直接写盘并重放。
- **单文件 html 走内存态**：内容直接注入 iframe 的 `srcdoc`，不读磁盘、不需要 URL 拦截。
  只有引用同目录资源的 html 文件包才从磁盘按 URL 读（相对路径才解析得出来）。
- glTF 覆盖层首次打开由渲染器 dump 全量节点骨架（每个节点当前 TRS）：它既是雕塑面，
  也是 agent 的「目录」，不另加 `TargetOutline`。
- 明确不做：把覆盖层烘焙回 glTF（`GLTFExporter` 留待以后）。

### 10.3 TargetSpec 扩展

- `TargetSpec` 加三字段：`Editor`（`text|svg|html|gltf`）、`Asset`（只读资产路径，gltf 用）、
  `Sidecar`（可写缓冲路径，只有 gltf 与 `Path` 不同）。
- `Kind` 仍是 `file`：`MainForm.Target.cs` 的转发、`TargetOpen` 白名单、寻址与账本登记都不动。
  `TargetSpec.File` 按扩展名选 `Editor`：`.svg` → svg，`.html`/`.htm` → html，
  `.gltf`/`.glb` → gltf，其余 → text。
- `Path` 的含义按编辑器定：svg/html 就是源文件；gltf 时 `Path` = sidecar（可写）、
  `Asset` = 模型文件（只读）。状态与提示分别报两个路径，不只报一个。
- 寻址与白名单不动：`TargetSpec.FileSpec` / `FromPath`（`TargetPane.cs:158,176`；路径模糊解析走 §11 的
  `TargetPathResolver`）只校验传进来的路径是否在工作区根下，gltf 用它校验模型（`Asset`）；sidecar 由宿主固定在
  `<workspace>/.openloop/tcf/` 下生成，本身就在工作区内，不需要第二条放行规则。
  `SessionView.SyncTarget` / `LoopView.SyncTarget` 对 `FileKind` 直接早退，三类编辑器
  都不登记账本、不参与 A/B 评测。

### 10.4 预览控件

- 新控件 `TargetPreviewView`：薄封装 WebView2，照 `BrowserView` 的 `EnsureCore`/`Pump` 模式，
  **不复制** LoopApp 那套桥。
- 两个虚拟域：`tcf.local` → 运行时资产目录（viewer 页 + three.js），
  `tcf-asset.local` → 目标所在目录（不映射工作区根，避免页面 fetch 到工作区其它文件）。
  `SetVirtualHostNameToFolderMapping` 按 CoreWebView2 实例生效，与 LoopApp 的
  `openui.local`（`BrowserView.OpenUi.cs:25`，另一个实例）不冲突。
- 不能用 `file://`：glTF 的外部 `.bin`/贴图在 `file://` 下被 CORS 挡。
- 宿主 → 页面只走 `ExecuteScriptAsync`（`window.tcf.setSource(text)` / `setScene(json)`）；
  **页面 → 宿主无通道**：不装 shim、不上报消息、不注册 Puppet 实例。
- 可观测面（只读排查，不是回传通道）：页面把每次 `show*` 的结构缺失与异常记进
  `window.__tcfLastError`（`viewer.js` 初始化时断言各 `getElementById` 非空，缺元素直接报
  「预览页结构不完整」）。宿主用 `TargetPreviewDiagnostics` 读页面状态（含 `lastError`）、
  `TargetPreviewEval(js)` 在预览页里跑一段 JS 并取回结果/异常——两者都在壳侧按需调用，
  不走 WebMessage。预览空白时先看 `lastError`，别只看 C# 侧的 `ExecuteScriptAsync` 成功与否。
- 安全：`IsWebMessageEnabled=false`、`IsDevToolsEnabled=false`、右键菜单关；
  `NewWindowRequested` 全取消；只允许两个虚拟域与 `about:blank`；`PermissionRequested` 全拒；
  HTML 再套 `iframe sandbox="allow-scripts"`（不给 `allow-same-origin`）。
- 「模板 / 实际」两页对 web 类变成「预览 / 源码」（预览页只读）；源码页仍是只读 FCTB——
  用户不直接打字，与 §8 一致。「实际」页仍只有 prompt 有。
- undock 时工具栏一起搬（§8.1 已修，预览控件同受 `TargetPane` 布局管理）。

### 10.5 动作

- 6 个动作语义不变（`TargetRead/Replace/Append/Reload/RequestSave/Discard`），
  行号 = 可写缓冲的行号（gltf 即覆盖层 JSON）。
- 新增 `TargetShot`：截预览页，PNG 走 `PuppetArtifact`；面板在源码页时先切预览页再截，
  面板折叠或未绑定目标时明确失败。形态照 `BrowserView.OpenUi.cs` 的 `LoopAppShot`。
- 不新增 `TargetOutline` / `TargetSetNode`：节点与材质都在覆盖层里，读改即够。
- `TargetState` 增 `editor`、`asset`、`sidecar`、`previewStale`、`webgl`；
  `OperationResult` 形状不变。
- 提示按 editor 分叉：svg/html 说「改源码行、用 TargetShot 看效果」；
  gltf 说「改覆盖层 JSON，不要动资产文件」。

### 10.6 闲置回收

- 面板 30 分钟无动作 → 关闭面板并销毁 WebView2 实例（真正释放内存），不是只折叠。
- 「动作」= 任一 `Target*` 动作成功、面板上的界面交互（切页 / 保存 / undock / dock / 关闭）、
  外部文件 watcher 触发的刷新；页面内相机拖动不算（页面无回传通道，宿主看不到）。
- 计时值优先取设置页「闲置对象回收」（`AppSettings.IdleRecycleMinutes`，5/15/30/0=不回收），
  未设置时复用账本 `limit.browser_idle`（默认 30，`FeatureCatalog.DefaultBrowserIdleMinutes`，
  经 `LoopAppLayout.IdleMinutes(workspace)` 读取，按会话工作区取值），不新增 limit key：
  两类设施回收的都是壳内 WebView2，共用同一份策略。
- 例外（数据安全优先）：有未保存改动时到期不销毁，计时清零、状态标 `idleBlocked=dirty`；
  脏内容不得因无人值守被静默丢弃。变干净后重新计时。
- 销毁后重新打开 = 重建 WebView2 与缓冲（磁盘内容 + gltf 重新 dump 骨架），
  不承诺保留页面状态。
- 计时器在壳内（面板所属会话视图），A / I 不参与；undock 的独立窗口关闭即销毁，不走计时。

### 10.7 资产与迭代

- 仓库目录 `src/OpenLoop.Assets/tcf/`：`viewer.html` / `viewer.js` / `viewer.css` /
  `three/`（`three.module.min.js` + `loaders/GLTFLoader.js` + `controls/OrbitControls.js` 等）+ `LICENSE`（MIT）。
- 运行位置 `%APPDATA%\OpenLoop\tcf\runtime`，由迭代末尾的同步步骤（`TcfPaths.SyncRuntime`，与 `LoopAppPaths.SyncSkill`
  同处）拷过去；壳从 `AppPaths.TcfRuntimeDir` 读，不从仓库读。
- **资产已是版本节点**：`src/OpenLoop.Assets/tcf/OpenLoop.Assets.Tcf.csproj` 带自己的 `<Version>`，
  迭代升版由版本图（`VersionGraph` 的 `tcf` 节点）与 `IterationRunner.UnexpectedChanges` 管理——
  改该目录算本轮计划内，会随节点升版同步发布。早期设计里的 `src/OpenLoop.I/TcfAssets.cs` +
  `VerifyTcfAssetsGate` 指纹门已随这次迁移删除（`IterationRunner.cs:359-367` 把这三个 I 侧
  指纹文件的删除列为计划内）；「资产放 I 侧、跟 I 迭代发」是迁移前的旧方案。
- three.js 是 ESM 包：viewer 页用 `<script type="module">` + import map。Draco / KTX2 / meshopt
  解码器默认不带，遇到 `extensionsRequired` 给明确错误（「该资产用了 Draco，当前预览不支持」），
  不静默渲染空白（`three/loaders/GLTFLoader.js`）。

### 10.8 入口

- 用户入口 `/tcf [路径] [要求]`（Worker / Loop 共用 `SessionView.TargetFileCommand`，
  进 `Commands` 与 `FullViewCommands`）：不带要求只开面板；带要求 = 开面板 + 现有启用提示拼在消息前。
  不带路径 = 工作区文件夹（§11）；路径可模糊。
- `TargetOpen(kind=file|folder, path=…)` 继续可用，命中类型决定编辑器；agent 也能自己开。
- 聊天区链接分流不动（`.svg`/`.html`/`.gltf` 仍进右侧文件预览），要雕塑面用 `/tcf`。

### 10.9 实现顺序

1. `TargetSpec.Editor/Asset/Sidecar` + `TargetPane` 双正文（FCTB / 预览）+ 两页模式，
   先落 **svg**（单文件、实时预览、风险最小）。
2. `TargetPreviewView`（虚拟域、导航白名单、无桥）+ `TargetShot` + 闲置回收（§10.6），svg 一并验证。
3. **html**（预览走磁盘 + 脏提示）。
4. **gltf**：viewer 页（three + GLTFLoader + OrbitControls）、首开 dump 骨架、覆盖层保存。
5. 资产同步 + 版本节点升版 + 文档；TCF 概念已在系统提示词常驻（§7），`AGENTS.md` 不再写。

### 10.10 验收

| 用例 | 判定 |
|---|---|
| svg | 改文本 → 预览即时变；保存后磁盘变；外部改文件 → 保存被拒 |
| html | 改文本 → 提示「预览为已保存版本」；保存 → 预览刷新 |
| gltf | 首开生成覆盖层（节点齐全）；改节点位置 → 预览变；保存只写覆盖层、资产 hash 不变 |
| 安全 | 页面里 `fetch('/../.openloop/loop/findings.jsonl')` 打不到；`window.open` 被拦；无 Puppet 实例注册 |
| 寻址 | 后台会话调 `TargetShot` 只截它自己的面板 |
| 降级 | WebGL2 不可用 → `state.webgl=false` + 面板文案，不崩 |
| 空闲 | 干净面板 30 分钟无动作 → 面板关闭、WebView2 销毁；脏面板到期不销毁、状态标 `idleBlocked` |
| 窄栏 | 420 DIP 下可用；undock 后工具栏一起搬 |

### 10.11 实现状态（2026-12-02）

- 已实现：svg / html / **gltf** 三类 `TargetSpec.Editor` + 预览面
  （`src/OpenLoop.Assets/tcf/viewer.*` + `three/`，虚拟域 `tcf.local` / `tcf-asset.local`，无页面→宿主通道）、
  「预览 / 源码」两页、`TargetShot`、闲置回收（`limit.browser_idle`，脏面板只标 `idleBlocked`）、
  `/tcf <路径> [要求]`、运行时资产发布（`TcfPaths.SyncRuntime`，迭代步骤 `tcf` →
  `%APPDATA%\OpenLoop\tcf\runtime`）。
- gltf 细节：首开由渲染器 dump 节点骨架到覆盖层 sidecar（`<workspace>/.openloop/tcf/`），
  覆盖层改动在内存里即时叠加到资产预览；保存只写覆盖层、资产文件 hash 不变。
- 资产已独立成版本节点：`src/OpenLoop.Assets/tcf/`（`OpenLoop.Assets.Tcf.csproj` 带 `<Version>`），
  迭代随节点升版同步发布；旧的 I 侧指纹门（`TcfAssets.cs` / `VerifyTcfAssetsGate`）已删除（见 §10.7）。
- 直接跑工作树（不迭代）时预览资产不会自动发布：手工把 `src/OpenLoop.Assets/tcf` 拷到
  `%APPDATA%\OpenLoop\tcf\runtime`，否则面板提示「缺少 TCF 预览资产」。
- 另已实现（2026-12 后续增补）：md 文件的「Markdown 渲染 / 源码」视图切换（`IsMarkdown` +
  `MarkdownTextBox`，`TargetPane.cs:80,882`）；文件夹目标树形管理器与 `TargetFolder*` 动作（§11）；
  Bot 形态的 `/tcf bot` 只读历史列表（`BotSessionsKind`，`TargetPane.cs:34,224`）。

## 11. 文件夹目标与路径解析（2026-12-06）

文件夹本身也是雕塑对象：用户会在 TCF 里多轮增删改目录结构，与反复改一段文本是同一类交互。
因此新增 `TargetSpec.FolderKind`（`editor=tree`）。

### 11.1 入口与路径解析

- `/tcf`（Worker 与 Loop 同一套）：不带参数 = **本会话工作区文件夹**；带路径 = 打开该路径，
  命中文件夹进文件夹管理器、命中文件按扩展名选编辑器（§10）。
  同义写法 `/.`、`/dir`、`/ls`（`SessionView.TargetFileCommands`，`TargetFileCommand` 与 `CommandArgs` 共用这一个判据；Web 壳 `app.js` 同口径）。
- 路径解析统一走 `TargetPathResolver`（Core，纯函数 + 单测），不要求精确写法：
  绝对路径、工作区相对路径、`/docs/plan.md`、`./docs/plan.md`、`docs\plan.md` 等价；
  只写文件名（`plan.md`）或可判定的目录后缀按工作区内模糊匹配。
- **只有确实指向已存在的一项才自动打开**（相对路径后缀 / 同名 / 前缀命中）。
  子串命中与拼写相近（`pln.md`）不自动打开——输入不存在时按编辑距离返回至多 3 条候选，
  由 `TargetPathNotFound` / `TargetPathSuggestions` 拼进通知，避免静默打开相近的另一项。
- 模糊扫描只在工作区内（跳过 `.git`/`bin`/`obj`/`node_modules`/`.openloop`，上限 4 万项）；
  工作区外只能靠精确路径命中，打开前过 `ApprovalGate`（`ApprovalKind.OutsideWorkspace`）。

### 11.2 呈现与操作

- 正文区是 WinForms `TreeView`（AntdUI 无树控件）：根 = 目标文件夹，子目录懒加载，
  每层最多 500 项；`FileSystemWatcher`（含子目录）+ 400ms 防抖重建树并保留展开状态。
- 用户：右键新建文件夹/文件、重命名、删除（确认框）、用文件目标打开、资源管理器定位、刷新；
  单击文件 = 换成本会话的文件目标（`FileOpenRequested`），不另开面板；单击文件夹 = 展开/折叠（`OnTreeClick`，2026-12-25 需求：把双击改为单击）。
- agent：`TargetFolderList` / `TargetFolderCreate` / `TargetFolderRename` / `TargetFolderDelete`，
  全部直接落盘、没有「保存」这一步；`data.state` 同 §3.3（`folder=true`）。
- 越界防护：所有操作解析后必须仍在目标文件夹内（`TargetPathResolver.Inside`）；
  目标文件夹自身不能重命名/删除；删除目录是递归删除（`Risk=High`）。
- 列表与新建返回的路径相对目标文件夹、统一正斜杠，方便 agent 直接回填。
