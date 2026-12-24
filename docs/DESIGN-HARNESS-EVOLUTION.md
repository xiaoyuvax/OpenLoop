# 设计：Harness 演进（真实任务评测 · 候选版本线 · 多段版本号）

> 状态：**已实现（2026-12-17 复核，WinForms 侧）**。落地：多段版本号 `v<major>.<minor>` + `defs/current.json` 活跃指针 + 缺号回退、多候选库 `eval/candidates/<id>/`（单线 parent / 目标号 / diff / stale 撞号判定 / 采纳改指针）、旧 Gate 与 `TaskSet`/`ProposeTask`/`RunEval`/`TaskDrafts` 下线、`EvalCaseStore`（任务侧 + `runs[]`）、`EvalReport` 字段与版本换型、§6 真实任务评测（`EvalEligibility` 资格判定、轮末终点快照与 `refs/openloop/eval/*`、`EvalSandbox` 沙箱 B 会话、宿主评测请求与 issues→findings、`EvalCleanup` 时间窗与历史 ref 清理）、§7.2 报告页（候选聚合 + 肩并肩 + 采纳按钮）、§7.3 自动采纳（`AutoAdopt` + 阈值/冷却/每日上限）、§9 界面收紧（`_btnPrompt`/`_btnAgents` 仅 `!eval`，`/sysprompt`、`/agents.md` 在 A/B 只读）、§8 `CONFORMANCE.md` 正文已含 case/候选/task-eval 契约。**未落地**：Web 壳的合格轮马形角标（设计 §12.11 允许首版只做 WinForms，已记 finding 延后）。日期：2026-12-17。
> 关联：`docs/CONFORMANCE.md` §2/§4.2/§5.3、`docs/ARCHITECTURE.md` §17、`docs/DESIGN-TASK-SOURCING.md`（其 Gate / 考核题部分被本文取代）。
> 实现完成后须同步 `docs/CONFORMANCE.md` 的术语表、`defs` 契约、Gate 行为契约与测试向量。

## 1. 问题与现状

旧流程：用户在记忆账本 Harness 页勾选 findings → 生成候选包 → 必须有手写考核题（`eval/tasks/*.json`）→ 起两个可见 Loop 会话分别 `RunEval(baseline|candidate)` 跑整套题 → 候选通过数严格大于基线才可采纳（`Gate.cs`、`LoopService.Candidate.cs`）。

痛点：

1. **出题成本高**：用户没有依据和线索去写考题，考题合格率低。
2. **题目与现实脱节**：题目是人为构造的，不是用户真实任务。
3. **候选只有一个包**（`.openloop/eval/candidate/` 单目录，重复评测覆盖它，`CandidateStore.cs:60`），无法保留多个候选或基于旧候选继续修订。
4. **版本号是单调整数**：用户直改基线（`SetObject`/`SetSkill`/`AddRule`/`PromptCatalog` 等直接激活）也会占号，演进线被迫接着涨号，两条线互相扰动，没有「直改出新分支、旧候选与评测仍有效」的概念。
5. **评测是自动裁决的**：`RefreshCandidateStatus` 只认「通过数严格大于」（`LoopService.Candidate.cs:342`），用户不能依据多次评测的累计结果任意选择采纳。

## 2. 目标与非目标

**目标**

1. 在记忆账本 Harness 页选中 findings → 起一个 Loop 会话基于当前演进线（该线最新候选；该线还没有候选时取活跃基线）生成一个**候选版本**；候选有号码、不可变，可反复修订成同线下一个号。
2. 以**用户真实任务**作考题：Worker 无交互完成的一轮，用户即时确认后，用该轮的起点与终点快照跑 B 面（沙箱里同起点、用候选激活集）对比。
3. B 面结束后由宿主在同一个 B 会话里发起客观评测请求（统计数据 + diff），结果写**评估报告**，多次评测按候选聚合胜/负/平。
4. 用户在评估报告页任选一个候选版本采纳为新基线；采纳不覆盖旧版本、不新造基线号。
5. **多段版本号** `major.minor`：直改升 major（另起一线），演进在 minor 递增；旧线候选和报告永远有效。
6. 评测中发现的 harness 问题计入 findings；考题（任务提示 + 起点快照）入库，可再次使用。

**非目标**

- 不做 LLM 主观打分/匿名盲评：评测请求延续 B 会话，依据是客观统计数据与 diff，提示词强调客观性；接受模型评审的固有偏差。
- 不解决 Shell 等工具造成的本地/远端状态副作用：**资格白名单**直接排除这类轮次。
- 不复制 `.gitignore` 忽略的文件进沙箱（构建产物、`.env`、本地配置）——记为已知限制。
- 不做跨工作区共享题库/候选库。
- 不兼容旧 Gate 的自动采纳流程：旧 Gate 下线（见 §10）。

### 2.1 参与演进的对象范围

| 对象 | 参与演进 | 说明 |
|---|---|---|
| Skill / Rule / Limit / Guard | 是 | 激活集里的特征，启停/参数可被候选修订；Skill 启停（在 features 快照里列出/不列出）可直接调整；Rule 的修订/新增经 `SaveCandidate(rules: [{name, text}])` 登记成新规则特征并进快照，下架旧规则 = 在 features 里去掉旧 id |
| Hook / MCP | 是（量化 bool） | 全局安装、工作区选择启闭：`hook.<id>` / `mcp.<id>` 在激活集里存在=启用，候选可增删（bool 值）参与评估 |
| AGENTS.md、系统提示词模板（及 AGENTS.2.md） | **是（试行纳入演进）** | 虽然文本不可量化，但影响最大，先试行纳入：候选可改文本——候选生成会话用 `SaveCandidate(prompt?, agents?)` 传全文进入候选包 `.openloop/eval/candidates/pending/`，采纳后覆盖正式文件；编辑面在 A/B 模式下也写同一候选包。**界面收紧**：Harness 页的「编辑系统提示词」「AGENTS.md」两个按钮只在**直配模式**下显示，A/B 模式隐藏；输入框命令 `/agents.md`、`/sysprompt` 在 A/B 模式下只读（不打开编辑面、不落盘） |
| 插件（`plugin.json` 的 tools / providers） | **否** | 插件清单本身不在 Harness 配置里、不作为候选对象；工作区 `.openloop/plugins` 总接，全局 `%APPDATA%\OpenLoop\plugins` 是否接进本轮由账本 `limit.global_plugins`（0/1，默认 1）控制，Worker 与 Loop 同一份装配（`PluginCatalog.For`）。它影响会话：贡献的工具会列进系统提示词的工具表、每次调用走插件进程。演进评测把「用了插件工具」的轮次直接排除在资格白名单外（§6.1） |



## 3. 总流程

```
记忆账本 Harness 页 findings（勾选）
  → Loop 会话生成候选版本 C（单线：parent = 该线最新候选；该线还没有候选时 = 当前活跃基线；版本号 = 同线下一个空闲 minor）
  → 轮末宿主拍终点快照；首次侦测确认符合标准后**自动弹出浮窗**征询（默认候选 = 该线最新候选，可改选该线任一候选）；该轮 gutter 出现并保留马形图标
  → 用户点确认 → 建 case（任务 + 起点/终点快照 + 基线版本）→ 沙箱从起点还原 → B 面 Worker 会话用候选激活集跑同一任务
  → B 面跑完 → 宿主在同一 B 会话投评测请求（读 A 轮次历史、统计、diff）→ 结构化评测结果
  → 评估报告（有效/无效、逐项肩并肩对比）→ 评测中发现的 harness 问题记入 findings；case 入库
  → 用户可再用任何 case 评测任意候选（含历史快照窗口内的轮次）
  → 用户从报告中选定某候选采纳：活跃指针指向该候选号
  → 可继续基于新基线生成候选；如用户直改则升 major 另起一线
  → 若开启 AutoEvolve：同线候选的有效评测数与胜率达标 → 自动采纳为活跃基线（§7.3），下一轮会话即生效
```

## 4. 版本与候选模型

### 4.1 版本号 `major.minor`

- **形态**：`v<major>.<minor>`（例如 `v1.4`、`v2.0`）。旧的整数 `vN` 文件按 `N.0` 兼容读取（`defs/v3.json` 与 `defs/v3.0.json` 视为同一版本；新写入统一用 `v<major>.<minor>.json`）。
- **身份**：版本号仍是「人读标签」，不可复用于不同内容（§4.3 的缺号清理除外）。
- **minor 分配**：在同一 major 线上，取现存记录（`defs/` 文件 + 现存候选 + 活跃指针）中该 major 的最大 minor + 1。预配的候选号就是它的目标号。
- **major 分配**：直改（`SetObject` / `SetSkill` / `AddRule` / `PromptCatalog` 直接激活等）产生新基线时，`major = 现存最大 major + 1`，`minor = 0`，例如 `v2.0`。
- **活跃基线指针**：`.openloop/defs/current.json`（或账本附录，见 §4.3）记录当前活跃版本号。`Ledger.Current` 从「按号最大取最后一条」改为**读活跃指针**；指针文件缺失/损坏时回退到现存最高号（自愈并记日志）。
- **比较**：按 `(major, minor)` 数值元组比较（`v2.10 > v2.9`）。`Conformance.cs:51` 的「版本号必须严格递增」**作废**，改为「号唯一 + 活跃指针可还原」。
- **VerdictRecord / EvalReport / CandidateMeta / EvalRoleResult / 会话的 `ActivationVersion`**：`int` 改 `string Version`（或结构化 `VersionNumber { int Major, Minor }`），展示统一 `v<major>.<minor>`。

### 4.2 候选版本

- **候选不占版本号，但有目标号**：候选记录写在 `.openloop/eval/candidates/<candidateId>/`（per-file 目录，写后不改），`id = C-<yyyyMMdd-HHmmss>`，字段 `parentVersion`（`vX.Y`）、`version`（目标号 `vX.(Y+k)`）、`features`、`diff`（相对 parent）、`findings[]`、`status`（draft/evaluated/adopted/dropped）、`note`、`model`、`effort`、`at`。
- **单线演进（不分叉）**：同一工作区同一 major 线只有一条候选线。已有候选时，新候选的 parent 固定取该线**最新候选**（没有候选时才是当前活跃基线）；不提供从基线或更早候选分叉的入口。旧候选是不可变历史，仅保留供用户任选其一采纳为最终激活集。
- **候选版本号分配**：同 major 内取现存最大 minor + 1；若该号已被占用（并发或陈旧记录）则重试取下一个。候选号在候选被采纳前只是「预配」，不会有同名 `defs/` 文件；采纳时才写 `defs/v<target>.json` 并改活跃指针。
- **撞号（`stale`）**：采纳某候选时，若 `defs/v<target>.json` 已存在且内容与该候选不同（该预配号被别的候选或直改先占了）→ 该候选标 `stale`、不采纳、不自动采纳，提示用户基于当前线重新生成；手动采纳同样拒绝并给出原因。
- **候选状态**：`draft`（生成完，未评测）→ `evaluated`（有一份或多份有效评测报告）→ `adopted`（被采纳，可被后续选为基线）/ `dropped`（用户丢弃）/ `stale`（预配号被占，见上）。候选**永不**因评测结果自动变成 `rejected`：评测结果由人看报告决定（见 §7）。
- **候选版本号分配**：同 major 内取现存最大 minor + 1；若该号已被占用（并发或陈旧记录）则重试取下一个。候选号在候选被采纳前只是「预配」，不会有同名 `defs/` 文件；采纳时才写 `defs/v<target>.json` 并改活跃指针。
- **候选状态**：`draft`（生成完，未评测）→ `evaluated`（有一份或多份有效评测报告）→ `adopted`（被采纳，可被后续选为基线）或 `dropped`（用户丢弃）。候选**永不**因评测结果自动变成 `rejected`：评测结果由人看报告决定（见 §7）。
- **一个候选可被多次评测**（不同 case/不同次重跑），报告按候选聚合。

### 4.3 删除、缺号与自愈

- **删除旧版本**（用户显式操作）：删 `defs/v<major>.<minor>.json`；活跃指针若指向它则回退到现存最高号。引用它的报告/候选/verdict 一并清理或标为失效（实现时选一并在日志写明）。
- **意外缺失**：启动或打开账本时扫引用（活跃指针、候选 parent、评估报告、verdict）；引用了不存在的版本文件 → 清掉引用方（报告、候选等一并删），写日志、通知用户；活跃指针悬空 → 回退现存最高号；一个都没有 → 当未初始化。
- **复用**：清理后不再有记录引用该号，下一次分配可能重新使用它。这是「永不覆盖」的唯一例外。
- **不覆盖已有号**：`Ledger.WriteActivation` 同号已存在即抛异常的规则保留（`Ledger.cs:409-410`）。
- **孤儿占位**：候选生成先落 `meta.json` 再写 `activation.json`；中途失败或进程退出会留下 `draft` 且无 `activation.json` 的占位。它不是有效候选：单线 parent 解析跳过并标 `dropped`（`reason=生成中断，占位作废`），界面/摘要跳过它，缺号自愈删除超龄（默认 10 分钟）的孤儿占位目录（F-b60241fb）。

## 5. 候选生成

- 入口仍在记忆账本 Harness 页：勾选 findings → 调 `/api/loop/candidate/begin` 建候选占位（目标号 / parent / findings）→ 起一个**可见 Loop 候选会话**（`SessionLineage` purpose=`candidate`、`Target`=候选 id），由它调 `SaveCandidate` 工具校验并落盘（`CandidateValidator` + `CandidateStore.Save`）。`SaveCandidate` 工具与参数范围附录只注入这类会话，其他会话没有。旧 `LoopService.PrepareCandidate`（I 进程内不可见的 LoopAgent 单发提议）仍保留给 `AutoEvolve` 自动触发用。
- **旧线 findings 不进入本次会话（不 drop）**：findings 可能是在不同基线（不同 major 线）下记录的。勾选里凡不属于当前 parent 版本的演进线（不同 major，或是在已过时基线下产生的）**不进入本次 Loop 会话的上下文**——只是会话不处理，**不改 findings 状态、不 drop**；界面提示「N 条不在当前演进线，本次未纳入」。它们仍留在待处置集合里：未来用户退回旧版继续演化时，这些 findings 仍可用；除非用户显式 drop 或清理。
- **Loop 提议**：候选会话经 `SaveCandidate` 工具（只在该会话注入）把 `ActivationRecord`（`By` 记 `"loop"`）交给 `CandidateValidator.Validate` 校验、算 `diff`、落候选目录；`features` 是完整激活集快照，**Skill / Rule / Prompt 特征的启停**（列出=启用、不列=停用）与 **Guard / Limit 参数**都可改。**规则修订/新增**用 `SaveCandidate(rules: [{name, text}])`：每条登记成新规则特征（id 由名字+正文哈希，`Ledger.AddRule`）并自动并入 features，替换旧规则＝在 features 里去掉旧 id。**系统提示词 / AGENTS.md 修订**用 `SaveCandidate(prompt?, agents?)` 传全文，暂存进 `PromptCatalog` 候选包（`eval/candidates/pending/`，仅 A/B 评测模式允许），经 `OverlayPending` 叠到候选激活集、采纳时 `CommitPending` 覆盖正式文件；校验失败会退回暂存文件、不落半截候选包。`AutoEvolve` 自动触发仍走 `LoopAgent` / `LoopService.PrepareAsync`，其 packet 同样列出参数允许范围（`CandidateValidator.ParamsDescription`）。
- **采纳**：`AdoptCandidate(workspace, candidateId)`：校验候选合法 → 写 `defs/v<target>.json`（若不存在）→ 写活跃指针 → 写 `VerdictRecord`（`decision=adopted`、`baselineVersion=parent`、`resultVersion=target`、`judge=user`）→ 写 `EvalReport` → 把该候选 `findings[]` 标 `done`（`FindingTriage.Append(..., "随 v<target> 采纳")`）→ 候选状态 `adopted`。
- **不新造基线号**：采纳旧候选（如活跃 2.0 时采纳老的 1.4）就是把活跃指针指到 1.4；2.0 文件仍在、可随时切回。
- **findings 生命周期**：候选落盘（`SaveCandidate` / `PrepareAsync`）即把 `meta.findings[]`（含父候选的 findings，单线演进下继承）标 `processing`（`batch`=候选 id），不再停在待处置；候选作废（`stale` / 孤儿占位 `dropped`）时只把它自己标的那批退回 `open`（按 batch 判定），可在下一个候选里再次勾选；采纳时标 `done`。

## 6. 真实任务评测（case）

### 6.1 一轮能不能当考题（资格）

**只对 Worker 会话、只在 `HarnessMode.Eval`**（`HarnessMode.IsEval(workspace)`，`loop/harness.json`）且满足以下条件时提供征询：

| 条件 | 判据（实现落点） |
|---|---|
| 无交互 | 本轮没有第二条用户消息、没有 `AskUser`、没有审批闸、没有安全回顾/宿主通知（`turn.Notice`/`NoticeKind` 为空） |
| 正常收尾 | `result.Outcome == "ok"` |
| 工具白名单 | 本轮调用的工具全部属于：内置文件工具（ReadFile/WriteFile/EditFile/ListDir/Grep）、只读 `WebFetch`、`ImageGenerate`/`ImageEdit`、LoopApp；**排除** `Shell`、`RunSkillScript`、插件/MCP、会改外部状态的浏览器动作、`ManageSkill(global)`。插件贡献的 **provider 走模型通道、不算工具调用**、不影响资格；只要本轮没调用插件/MCP 工具就合格 |
| 非评测会话 | 会话记录带 `EvalRole`/`EvalCaseId` 标记的一律排除（见 §6.5） |
| 可快照 | 该轮有起点 `Checkpoint` 且工作区是 git 仓库（`Snapshots.Create` 成功） |

不满足资格时：**不弹征询**（不打扰）；若用户主动点开某轮的 gutter，可以在浮窗里显示一条原因（可选，实现时定）。

### 6.2 快照：起点已有，终点轮末拍

- **起点**：Worker 每轮开始已经拍了一份 git tree——`WorkerSessionService.cs:184` `Snapshots.Create(workspace, "worker")` → `WorkerSessionHost.cs:1046` 挂到 `turn.Checkpoint` → 随轮落盘（`ChatStore.cs:204-205`）。这份正是该轮考题的起点。
- **终点**：只在「A/B 模式开启 + 该轮通过资格」时，**轮末后台异步**拍一份 `Snapshots.Tree(workspace)`（已跟踪 + 未被 `.gitignore` 忽略的文件；本仓库实测 `git add -A` 460ms + `write-tree` 316ms ≈ 0.78s / 675 文件 15.8 MB）。ref 名 `refs/openloop/eval/<sessionId>-<turnIndex>-end`；起点同样可 pin 成 `refs/openloop/eval/<sessionId>-<turnIndex>-start`（或直接引用 turn 的 `Checkpoint` tree，两类写法实现定一）。
- **保存策略**：终点快照（连同它对应的起点 tree）保留**时间窗内**（默认 **7 天**，可设；`limit.eval_snapshot_days` 一类的 limit 项或设置项）。已确认的 case 引用的 tree 不随时间窗清理。时间窗内即使已点过忽略（见 §6.3），仍可**从历史会话里挑轮次重提评测**。
- **清理**：到期、未被任何 case 引用、且不被对话轮次 `Checkpoint` 引用的 `refs/openloop/eval/*` 用 `git update-ref -d` 删除；tree 对象交给 git 自己 gc（不手动 `gc`，避免与别的进程打架）。
- **历史 ref 清理**：现存 4245 个历史 `refs/openloop/<时间戳>`（本仓库现状）给一个清理入口，规则：**保留所有仍被对话轮次 `Checkpoint` 引用的 ref**（清理前扫所有会话的 `Checkpoint` 值，命中即保留，否则「撤回」失效）+ 最近 **200** 个未被引用的；其余删除。
- **已知限制**：`Snapshots` 只覆盖已跟踪 + 未被 `.gitignore` 忽略的未跟踪文件（`Snapshots.cs:7-9`）。B 沙箱里没有构建产物、`.env`、本地配置——写进报告，不额外复制被忽略文件。

### 6.3 征询：马形 gutter 图标 + 浮窗
- **入口**：轮次结束，被首次侦测确认符合标准后**无需点击，直接弹出浮窗**征询用户意见（用户可关闭或忽略）；该轮 gutter 出现**马形图标**（代表 run/match），图标保留。
- **保留期**：首轮征询过后，**图标一直保留**，浮窗改为**点开图标才能看到**；直到该轮快照 ref 被时间窗清理、无法再重提评测为止（§6.2）；允许用户在历史会话里随时点它重提评测。**不在会话历史里回放**旧轮标记——图标是宿主按「该轮是否仍合格（无交互、状态 ok、工具白名单，来自轮次记录）+ 该轮快照 ref 是否仍在」**实时算出来**的，不是写进聊天记录的字段，无需单独持久化标记。用户点「忽略」只隐藏本次浮窗，图标仍在；重提成功后该轮标记为已建 case（仍可再次用同一轮针对其他候选发起评测）。
- **gutter 落点**：聊天区 gutter 标签现有实现是 `D:\PUB\OpenLoop\src\ChatFlow\ChatFlow\ChatMessageRow.cs` 的 `TableTagIcon`/`TableTag`（gutter 画图标、命中矩形点击、悬停提示），马形图标同法新增一种标签（`ChatFlow` 组件改动，牵动 chatflow 组件版本）；`TargetPane.Gutter.cs` 里的 overlay 是同一套路。
- **浮窗内容**：
  - 默认候选 = **该演进线的最新候选**（单线不分叉）；该线有多个候选版本时可展开列表（旧候选仍在），每个显示：`C-<id>（vX.Y）· 有效评测 n · 胜 a / 负 b / 平 c`，样本少标「样本不足」。默认选中最新候选，可改选该线任一候选版本。
  - 按钮：「开始评测」「忽略」。
- **确认后**：把起点/终点两个 SHA 固化进 case 记录（§6.4），**立即**建 B 面会话（§6.5）。
- **不自动按胜率排名**：浮窗只展示统计，报告页才做聚合；采纳可由用户点，或在开启 `AutoEvolve` 时按 §7.3 的阈值自动落定。

### 6.4 case 记录（考题入库）

`.openloop/eval/cases/<caseId>.json`（per-file）：

```json
{
  "id": "case-20261215-101500-a1b2",
  "createdAt": "2026-12-15T10:15:00Z",
  "sourceSession": "<workerSessionId>",
  "sourceTurn": 3,
  "prompt": "<该轮用户原始输入>",
  "attachments": [],
  "startTree": "<git tree sha>",
  "endTree": "<git tree sha>",
  "activationAtSource": "v1.3",
  "runs": [
    {
      "candidateId": "C-20261215-095000",
      "candidateVersion": "v1.4",
      "baselineVersion": "v1.3",
      "status": "running | evaluated | invalid",
      "bSessionId": "<eval session id>",
      "reportId": "r-20261215-102000-xxxx"
    }
  ]
}
```

- **case 只存任务侧**（prompt/attachments/startTree/endTree/sourceSession/sourceTurn/activationAtSource）；**候选侧字段在 `runs[]` 每条运行里**（candidateId/candidateVersion/baselineVersion/status/bSessionId/reportId）。同一 case 重跑任意候选就是往 `runs[]` 追加一条，不改任务侧。
- `activationAtSource` 记录 A 那轮运行时的激活版本；run 的 `baselineVersion` 是候选的 `parent`。立即评测的常规路径下两者相同；不同时报告显著标注（见 §6.6）。
- 历史被删（`sourceSession` 的对话被删）：A 轮次历史读不到了 → 该次评测标 `invalid`，不删记录；任务本身（prompt + 快照）仍可重跑。

### 6.5 B 面会话（评测会话）

- **只用 Worker 会话**：在沙箱工作区起一个普通 Worker 会话，激活集用**候选**；标题前缀「评测：」（或本地化文案）+ 独立图标（马形）以示区别。
- **沙箱**：从 `startTree` 用 git `checkout-index`（临时索引 `read-tree` + `checkout-index -a -f`，即 `Snapshots.Restore` 的同一手法但**不写回真实工作区**）还原到 `.openloop/eval/sandboxes/<caseId>/`（不带真实 `.openloop`）。B 会话以它为 workspace 正常跑——相对路径、写盘、`.openloop/tmp` 全部天然隔离。
  - 真实工作区根的**绝对路径**引用：写 → 改写到沙箱；读 → 沙箱没有就回退只读真实路径（路径解析层集中处理）。
  - 沙箱内**不允许弹任何 UI**（`OpenBrowser`/LoopApp 窗口、审批框）——一律自动拒绝，否则「静默」不成立。
- **会话标记**：会话记录持久化 `EvalRole`/`EvalCaseId` → 资格检查直接排除，**不靠标题判断**，排除「评测会话自己再触发征询」的递归。
- **B 面提示**：与 A 轮相同的用户输入（原始 prompt + 附件）；附一句宿主提示：这是评测会话、工作区是沙箱。不把 A 的结果/统计塞给 B。
- **沙箱清理**：评测结束/失效后删除沙箱目录（或按时间窗），不残留。

### 6.6 B 面结束后的评测请求（宿主发起，延续 B 会话）

- **发起方**：宿主在 B 面跑的这轮结束后，向**同一个 B 会话**投一条宿主消息（`PostNotice` 一类的宿主提示，不冒充用户输入）：要求模型读 A 会话对应轮次的历史（`ReadSession`）与相关统计，输出结构化评测结论。
- **客观性**：提示词强调只依据数据（通过/失败、步数、成本、diff、工具调用），不给主观偏好；B 会话沿用自己上下文只是复用信息，不是选择倾向。
- **统计项补足**（现状 `ChatTurn` 只有 `ToolStepCount`/`ToolTotalMs`，`ChatModels.cs:168-172`）：需要在轮次记录里补 token 数、成本、重试次数、每个工具类型的调用次数；B 会话记录同构。
- **可对比的确定性证据**：有起点/终点快照就能算出 A、B 各自改了什么——`git diff <startTree> <endTree>`（以及 B 的沙箱终态）。这是比模型打分硬的信号，必须进评测输入。
- **输出**（结构化 JSON，报告写入 `eval/reports/<id>/report.json|md`）：胜者（A 胜/B 胜/平）、逐维度评语与引用、差异（A vs B 统计：步数、工具调用、成本、token、diff 摘要）、发现的问题列表（issues）。
- **issues → findings**：宿主在评测收尾时把 issues 写回**真实工作区**的 `loop/findings.jsonl`（`target=harness`，`evidence` 指评测 id），供下一轮候选生成勾选——B 在沙箱里写 `.openloop` 是隔离的，写不到真账本。
- **失效规则**：A 或 B 会话任一被删 → 评测标 `invalid`（保留记录、列表可见）；case 的任务样本仍可重跑（用当前基线重跑新评测，不受历史被删影响）。
- **模型评审的固有偏差**（结论非确定性、B 自评可能偏袒）写进报告说明，不追求完全可复现。

## 7. 评估报告（多次评测聚合成败，用户选版本）

### 7.1 数据模型

扩展 `EvalReport`（`Core/Loop/EvalReport.cs:23`）或新表（契约最终以 `CONFORMANCE.md` 为准）：

- 现有字段保留：`Id`、`At`、`Binary`、`BaselineVersion`、`CandidateVersion`、`Adopted`、`Reason`、`BaselinePassed`、`CandidatePassed`、`Total`、`Cost`、`Tasks[]`、`DirectoryPath`。
- 新增：`Kind`（`gate` | `task-eval`，区分旧 Gate 与新真实任务评测）、`CaseId`、`CandidateId`（字符串版本）、`Sessions{ a, b }`、`Status`（`valid` | `invalid`，附 `InvalidReason`）、`Dimensions[]`（逐维度分数/评语/diff 摘要、胜者）、`Issues[]`（指向 findings id）。
- `BaselineVersion` / `CandidateVersion` 改字符串版本号（§4.1）。
- `EvalRoleResult.Version` 同样改字符串；`CandidateMeta.BaselineVersion` 改字符串、去掉 `AdoptedVersion`（改由 `adopted` 候选记录与 `VerdictRecord` 承载）。

### 7.2 报告页（`EvalReportForm` 重做）

现状：`EvalReportForm` 是「列表 + markdown 预览」（`EvalReportForm.cs:23-49`），要整页重做：

- **左侧列表**：按时间倒序；每行显示 `候选 C-<id>（vX.Y）· 基于 vB · 胜/负/平 · 状态（有效/无效）· 时间`；可按候选版本筛选。
- **右侧详情**：
  - 顶部结论：胜者/平局、候选与基线、A 运行激活版本（`activationAtSource`）、状态；
  - **肩并肩对比表格**：行=维度/指标（通过、步数、工具调用、成本、token、diff 大小…），列=`基线 vB` / `候选 vX.Y` / `Δ`；
  - 逐题/逐项明细 + `Issues`（可跳账本 findings）；
  - 「打开 A/B 会话」入口、「打开报告目录」。
- **候选维度汇总**：同一候选被多个样本/多次评测过 → 按候选聚合：`parent基线`、有效样本数、胜/负/平、平均步数与成本；样本少标「样本不足」。
- **底部按钮「采纳该候选为新基线」**：任何有有效报告的候选都能点，不要求最优/最新；采纳记录里写清依据的是哪份报告（§5 采纳流程）。
- 现状的自动裁决**去掉**：`RefreshCandidateStatus`（`LoopService.Candidate.cs:317-348`）里的「候选通过数 > 基线才是 ready，否则 rejected」不再成立——候选状态退化为 `evaluated`；`AdoptCandidate` 的 `status != "ready"` 前置（`LoopService.Candidate.cs:355-356`）改成「有此候选的有效评测即可」。

### 7.3 自动演进（自动采纳，`AutoEvolve` 开启时）

在现有「自动演进开关」`AppSettings.AutoEvolve`（自动出候选包，冷却/配额状态 `.openloop/loop/auto.json`，`AutoEvolve.cs`）打开的前提下，评测结果可自动落定为工作区激活集：

**触发条件（全部满足）**

1. 工作区处于 `HarnessMode.Eval`。
2. 候选与**当前活跃基线在同一演进线**：候选目标号与活跃基线同 `major`，且在线的顺序上位于活跃基线之后（目标 minor > 活跃基线 minor）；用户已采纳过的线内先前版本、旧 major 线的候选不参与。
3. 该候选的有效评测（`Status=valid`、`Kind=task-eval`）达到阈值 `AutoAdoptMinEvals`（默认 **5**）；`invalid` 不计入，平局计入样本数但不计入胜率分母。
4. 胜率达到阈值 `AutoAdoptWinRate`（默认 **0.70**）：`胜 ÷ (胜+负) ≥ 阈值`；样本不足或胜率不达标不触发。
5. 不在冷却/每日上限内（复用 `AutoEvolveState` 配额体系：`AutoAdoptCooldownMinutes` 默认 60、`AutoAdoptPerDay` 默认 1）。

**选择规则**：同一演进线多个候选同时达标时，依次按「胜率最高 → 有效样本数最多 → 最新创建」取一个，一次只自动采纳一个。采纳后活跃基线变为该候选号，仅顺序在它之后的候选仍满足条件 2。

**落定动作**（与手动采纳共用同一条 `AdoptCandidate` 路径）

- 写 `defs/v<target>.json`（若不存在）并把活跃指针指向该候选号；
- 写 `VerdictRecord`：`decision=adopted`、`baselineVersion=候选 parent`、`resultVersion=候选号`、`judge=auto`、`evidence=有效报告目录列表`、`note` 带「自动采纳（胜 a / 负 b / 平 c）」；
- 候选状态 `adopted`、对应 `EvalReport.Adopted` 更新、候选 `findings[]` 标 `done`；
- 更新 `AutoEvolveState`（新增 `AdoptAt` / `AdoptCount` / `AdoptCandidateId`）；写日志并通知「已自动采纳候选 vX.Y（胜率…）」；
- **无需重启**：Worker 每轮开轮读激活集走 `LocalActivation.Read(request.Workspace)`（`WorkerSessionHost.cs:1219`），活跃指针落盘后**下一次会话（下一个开轮）即读到新激活集**；I 侧 `LoadActivation` / `LocalActivation.Sync` 同样读指针，无进程内缓存需刷新。评测会话（沙箱）不在范围内。

**安全边界**

- 自动采纳只改活跃指针与账本：不删任何版本、不改用户直改出的 major 线（直改仍升 major；同线才可自动）；
- 用户手动采纳优先级更高：手动采纳任何候选后，同线自动采纳按新基线重新判定；
- 关闭 `AutoEvolve` 时不做任何自动采纳（只保留手动）。

## 8. 数据契约变更清单（实现时同步 CONFORMANCE）

| 文件 | 变更 |
|---|---|
| `defs/v<major>.<minor>.json` | 新增；旧 `defs/vN.json` 按 `N.0` 兼容读取 |
| `defs/current.json`（或账本内活跃指针） | 新增：活跃基线版本号；`Ledger.Current` 读它 |
| `eval/candidates/<candidateId>/{meta.json,activation.json}` | 新增（替换单目录 `eval/candidate/`） |
| `eval/cases/<caseId>.json` | 新增：§6.4 的 case 记录 |
| `eval/reports/<id>/report.json|md` | 字段扩展：§7.1 |
| `eval/tasks/*.json` | 保留文件但不再被读取（旧 Gate 下线，§10） |
| `eval/sandboxes/<caseId>/` | 新增：B 面沙箱（临时） |
| `loop/findings.jsonl` | 无新字段；评测 issues 以 `target=harness` 追加 |
| `record` 字段 `int Version` → `string` | `ActivationRecord`/`VerdictRecord`/`EvalReport`/`CandidateMeta`/`EvalRoleResult`/会话 `ActivationVersion` |
| 会话记录 | 新字段 `EvalRole`/`EvalCaseId`（评测会话标记） |
| 轮次记录 `ChatEntry`/`ChatTurn` | 补 token、成本、重试次数、工具调用计数 |
| `loop/harness.json` | 无变更（仍 `mode: direct|eval`） |

## 9. 界面改动

- **记忆账本 Harness 页**（`LedgerForm.cs`）：候选列表改为多候选/多版本；主操作按钮「处理并生成候选集」基于当前演进线（该线最新候选，或该线还没有候选时的活跃基线）；「启动评测」按钮与记账本页的「采纳」入口去掉（采纳只在报告页）；操作条中间的状态标签只显示当前候选集版本（无候选显示「当前候选集：无」）；`HARNESS 26 · 待处置 26` 页签本身只做 findings 勾选与发起生成。
- **聊天区 gutter**：新增马形图标标签（ChatFlow `ChatMessageRow.cs` 的 `TableTag` 同法）——只有资格轮才出现；首次侦测合格时自动弹浮窗征询，之后点图标开浮窗（§6.3）。
- **HarnessView / SessionView**：候选状态文案（`HarnessView.cs:115-133`、`SessionView.cs:1209-1250`）跟随多候选模型更新；直配模式下候选/报告/回滚仍收起。**AGENTS.md / 系统提示词按钮只在直配模式显示**（A/B 模式隐藏，`_btnPrompt.Visible = _btnAgents.Visible = !eval`）；两个入口在 A/B 模式下仍保留现有编辑面指向候选包的机制（Prompt 类纳入演进试行）；输入框 `/agents.md`、`/sysprompt` 命令在 A/B 模式下只读（不打开编辑面、不落盘）。

## 10. 旧 Gate 下线清单

随新流程下线（不删磁盘上的 `eval/tasks/*.json`，只是不再被读取）：

- `Core/Loop/Gate.cs`、`GateReport`、`Conformance` 中针对 Gate 的自动采纳路径；
- `RunEvalTool`（`Service/Web/EvalTools.cs`）与 `MainForm.OpenLedgerEvalSessions`（`MainForm.cs:3038-3043`）的「确定题评测会话」；
- `LoopService.Candidate.cs` 的 `StartEval`/`StopEval`/`RefreshCandidateStatus` 自动 ready/rejected；`LoopService.cs:535` 的 `Gate.EvaluateAsync` 调用与 `TriageAfterGate`；
- `TaskDrafts`/`ProposeTask` 的题目草稿路径**全移除**：删 `ProposeTaskTool`、`TaskDrafts`、`TaskDraftsForm`、`eval/tasks` 的读取路径；Prompt 里不再暴露 `ProposeTask`；磁盘上的旧 `eval/tasks/*.json` 不删（用户数据），只是不再读取；
- `Conformance.cs:51` 的递增检查、`Conformance.cs:106` 的回滚版本检查按 §4.1 改写。

## 11. 实现落点（按模块）

| 模块 | 文件/类 | 改什么 |
|---|---|---|
| 版本号 | `Core/Store/Records.cs`、`Ledger.cs`、`Conformance.cs` | `Version` 改字符串/结构化；活跃指针；minor/major 分配；缺号自愈 |
| 候选库 | `Core/Store/CandidateStore.cs`、`Service/Loop/LoopService.Candidate.cs` | 单包 → 多候选目录；`parentVersion`；diff；采纳改指针；去掉自动 rejected；`stale` 撞号判定 |
| 报告 | `Core/Loop/EvalReport.cs`、`App/EvalReportForm.cs`、`Service/Web/LoopApi*` | 新字段；报告页重做；API 投影 |
| case 与快照 | `Core/Safety/Snapshots.cs`、`Service/Worker/WorkerSessionHost.cs`、`WorkerSessionService.cs` | 轮末终点快照（仅 eval 模式+资格轮）；`refs/openloop/eval/*`；时间窗清理；case 记录（任务侧 + `runs[]`） |
| 资格判定 | `WorkerSessionHost.cs`（轮收尾）、`Core/Store/HarnessMode.cs` | 无交互+白名单+非评测会话；发征询信号 |
| 征询 UI | `ChatFlow/ChatMessageRow.cs`（马形 gutter 标签）、`OpenLoop.App/SessionView.cs` | 图标、浮窗、确认→建 case→起 B |
| B 面 | `WorkerSessionHost.cs` + 新 `EvalSandbox`（Core） | 沙箱还原、评测会话标记、禁用 UI 工具、宿主评测请求、issues→findings |
| 清理 | 新 `EvalStore`/`EvalCleanup`（Core） | 过期快照 ref、过期 case/沙箱、历史 `refs/openloop/<stamp>` 保留 K 个 |
| 自动采纳 | `Service/Loop/AutoEvolve.cs`、`Service/Loop/LoopService.Candidate.cs`、`Service/Config/AppSettings.cs` | §7.3 阈值与选择规则；自动采纳写 `VerdictRecord(judge=auto)` 并改活跃指针；`AutoEvolveState` 增 `AdoptAt/AdoptCount/AdoptCandidateId` 字段；候选 `stale` 时不自动采纳 |
| Prompt 类纳入演进（试行） | `Core/Store/PromptCatalog.cs`、`App/TargetPane.cs:122-148`、`HarnessView.cs:167-168`、`SessionView.cs:969-970,1252`、`LoopView.cs:1736-1737` | 恢复现有候选包机制：A/B 模式下编辑面指向候选包（`EditingPath` 切候选包、`Candidate` 标记保留），`OverlayPending`/`PendingKinds` 照旧覆盖 prompt/agents/agents2，采纳时 `CommitPending` 覆盖正式文件；`SyncTarget` 在 eval 模式不登记（已如此）。**界面收紧**：`HarnessView`/`SessionView` 的 `_btnPrompt`/`_btnAgents` 可见性改为 `!eval`（A/B 模式隐藏）；输入框 `/agents.md`、`/sysprompt` 在 A/B 模式下只读（不打开编辑面、不落盘）；命令屏蔽点（`SessionView.cs:990-1010` 的命令分派 + `CommandArgs.cs:74` 的联想）待实现时定 |

## 12. 已确认的决策

1. 起点快照用 git tree（现状已有）；非 git 工作区不提供评测。
2. 评测必须短时间/不干扰：改为**快照定型**（起终点 tree 不可变），不锁工作区。
3. 版本号永不复用已出现的号，除非用户显式删除相关旧版本或自愈清理。
4. 直改升 major、演进升 minor、采纳改活跃指针（不新造号）。
5. 评测会话只用 Worker；排除评测会话自身触发征询。
6. 评测用延续 B 会话的客观评测（按统计+diff），不做盲评。
7. 旧 Gate 下线，真实任务评测取代。
8. 候选不占「基线号段」，但带目标版本号 `vX.Y`（同线 minor+1）。
9. 快照时间窗默认 **7 天**；历史 `refs/openloop/<stamp>` 清理：保留所有被对话轮次 `Checkpoint` 引用的 + 最近 **200** 个未被引用的。
10. 轮次结束、首次侦测确认符合标准时**自动弹出浮窗**征询（用户可关闭/忽略）；该轮 gutter 马形图标**一直保留**，之后浮窗**点图标才开**；保留到快照 ref 被清理、无法重提评测为止（§6.3）。图标按「资格判定 + ref 存活」实时算出，不进聊天记录、不在历史里回放。
11. Web 壳：能同步做就同步做（消息行等价角标/按钮）；首版做不完善则只做 WinForms 并记一条 finding 延后。
12. `TaskDrafts`/`ProposeTask` 全移除（§10）；磁盘旧 `eval/tasks/*.json` 不删、不再读取。
13. 开启 `AutoEvolve` 时按 §7.3 自动采纳：同版本线、有效评测数 ≥ 5 且胜率 ≥ 0.70，落定活跃指针，下一轮会话即生效、无需重启；用户手动采纳优先。
14. 演进单线、不分叉：已有候选时新候选只能接着该线最新候选取 parent；与 parent 演进线不同的 findings 只是**不进入本次会话**、不 drop、不改状态（留待将来退回旧版继续演化，除非用户显式 drop/清理）。用户仍可在该线任意候选版本里选最终激活集。
15. Prompt 类对象（AGENTS.md、系统提示词模板、AGENTS.2.md）**试行纳入演进**（文本不可量化但影响最大，先试行）：编辑面在 A/B 模式下进入候选包、采纳后覆盖正式文件；Harness 页「编辑系统提示词」「AGENTS.md」按钮只在直配模式显示（A/B 隐藏），输入框 `/agents.md`、`/sysprompt` 在 A/B 模式下只读。插件不参与演进（不在 Harness 配置里、不能按工作区启闭；用了插件工具的轮次不进资格白名单）。