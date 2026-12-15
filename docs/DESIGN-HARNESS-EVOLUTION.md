# 设计：Harness 演进（真实任务评测 · 候选版本线 · 多段版本号）

> 状态：**设计，未实现**。日期：2026-12-15。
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

1. 在记忆账本 Harness 页选中 findings → 起一个 Loop 会话基于某个基线（含未采纳候选）生成一个**候选版本**；候选有号码、不可变，可反复修订成同线下一个号。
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

## 3. 总流程

```
记忆账本 Harness 页 findings（勾选）
  → Loop 会话生成候选版本 C（parent = 当前基线或某个候选，版本号 = 同线下一个空闲 minor）
  → 用户正常用 Worker；某轮在 A/B 模式（HarnessMode.Eval）下无交互完成且工具在白名单内
  → 轮末宿主拍终点快照；会话出现「马」形 gutter 图标 + 浮窗征询（默认候选 = 当前基线的最新候选，可改选）
  → 用户点确认 → 建 case（任务 + 起点/终点快照 + 基线版本）→ 沙箱从起点还原 → B 面 Worker 会话用候选激活集跑同一任务
  → B 面跑完 → 宿主在同一 B 会话投评测请求（读 A 轮次历史、统计、diff）→ 结构化评测结果
  → 评估报告（有效/无效、逐项肩并肩对比）→ 评测中发现的 harness 问题记入 findings；case 入库
  → 用户可再用任何 case 评测任意候选（含历史快照窗口内的轮次）
  → 用户从报告中选定某候选采纳：活跃指针指向该候选号
  → 可继续基于新基线生成候选；如用户直改则升 major 另起一线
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
- **候选唯一性**：新候选的 `features` 必须与 `parentVersion` 的激活集**不同**（规范化排序后比较，不能只比 JSON 字节）。继续修订某候选时以其为目标 parent。
- **候选版本号分配**：同 major 内取现存最大 minor + 1；若该号已被占用（并发或陈旧记录）则重试取下一个。候选号在候选被采纳前只是「预配」，不会有同名 `defs/` 文件；采纳时才写 `defs/v<target>.json` 并改活跃指针。
- **候选状态**：`draft`（生成完，未评测）→ `evaluated`（有一份或多份有效评测报告）→ `adopted`（被采纳，可被后续选为基线）或 `dropped`（用户丢弃）。候选**永不**因评测结果自动变成 `rejected`：评测结果由人看报告决定（见 §7）。
- **一个候选可被多次评测**（不同 case/不同次重跑），报告按候选聚合。

### 4.3 删除、缺号与自愈

- **删除旧版本**（用户显式操作）：删 `defs/v<major>.<minor>.json`；活跃指针若指向它则回退到现存最高号。引用它的报告/候选/verdict 一并清理或标为失效（实现时选一并在日志写明）。
- **意外缺失**：启动或打开账本时扫引用（活跃指针、候选 parent、评估报告、verdict）；引用了不存在的版本文件 → 清掉引用方（报告、候选等一并删），写日志、通知用户；活跃指针悬空 → 回退现存最高号；一个都没有 → 当未初始化。
- **复用**：清理后不再有记录引用该号，下一次分配可能重新使用它。这是「永不覆盖」的唯一例外。
- **不覆盖已有号**：`Ledger.WriteActivation` 同号已存在即抛异常的规则保留（`Ledger.cs:409-410`）。

## 5. 候选生成

- 入口仍在记忆账本 Harness 页：勾选 findings → 调 `LoopService.PrepareCandidate`（`LoopService.Candidate.cs:44`）。
- **去掉「没有考核题」前置检查**（`LoopService.Candidate.cs:93-95`）：这个检查现在不再成立（考题是事后沉淀的）。
- **输入**：选中的 harness findings + `parentVersion`（默认当前活跃基线；用户可选某个未采纳候选作为 parent 继续修订）+ 现存候选列表（用于分配号与防重）。
- **Loop 提议**：沿用 `LoopAgent` / `LoopService.PrepareAsync` 的候选提议调用；产出 `ActivationRecord`（`By` 记 `"loop"` 或 `"user"`、`Note`），按 §4.2 校验（`CandidateValidator.Validate`）、算 `diff`、落候选目录。
- **采纳**：`AdoptCandidate(workspace, candidateId)`：校验候选合法 → 写 `defs/v<target>.json`（若不存在）→ 写活跃指针 → 写 `VerdictRecord`（`decision=adopted`、`baselineVersion=parent`、`resultVersion=target`、`judge=user`）→ 写 `EvalReport` → 把该候选 `findings[]` 标 `done`（`FindingTriage.Append(..., "随 v<target> 采纳")`）→ 候选状态 `adopted`。
- **不新造基线号**：采纳旧候选（如活跃 2.0 时采纳老的 1.4）就是把活跃指针指到 1.4；2.0 文件仍在、可随时切回。
- **findings 生命周期不变**：只在采纳时标 done；候选被拒或弃掉时 findings 仍开着，可在下一个候选里再次勾选。

## 6. 真实任务评测（case）

### 6.1 一轮能不能当考题（资格）

**只对 Worker 会话、只在 `HarnessMode.Eval`**（`HarnessMode.IsEval(workspace)`，`loop/harness.json`）且满足以下条件时提供征询：

| 条件 | 判据（实现落点） |
|---|---|
| 无交互 | 本轮没有第二条用户消息、没有 `AskUser`、没有审批闸、没有安全回顾/宿主通知（`turn.Notice`/`NoticeKind` 为空） |
| 正常收尾 | `result.Outcome == "ok"` |
| 工具白名单 | 本轮调用的工具全部属于：内置文件工具（ReadFile/WriteFile/EditFile/ListDir/Grep）、只读 `WebFetch`、`image_generate`/`image_edit`、LoopApp；**排除** `Shell`、`RunSkillScript`、插件/MCP、会改外部状态的浏览器动作、`ManageSkill(global)` |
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

- **入口**：资格轮的 gutter 出现**马形图标**（代表 run/match），点击打开浮窗。
- **保留期**：图标与浮窗**一直保留**，直到该轮快照 ref 被时间窗清理、无法再重提评测为止（§6.2）；允许用户在历史会话里随时点它重提评测。**不在会话历史里回放**旧轮标记——图标是宿主按快照 ref 存活状态**实时算出来**的（qualify 判定结果 + ref 存在），不是写进聊天记录的字段。用户点「忽略」只隐藏本次浮窗，图标仍在；重提成功后该轮标记为已建 case（仍可再次用同一轮针对其他候选发起评测）。
- **gutter 落点**：聊天区 gutter 标签现有实现是 `D:\PUB\OpenLoop\src\ChatFlow\ChatFlow\ChatMessageRow.cs` 的 `TableTagIcon`/`TableTag`（gutter 画图标、命中矩形点击、悬停提示），马形图标同法新增一种标签（`ChatFlow` 组件改动，牵动 chatflow 组件版本）；`TargetPane.Gutter.cs` 里的 overlay 是同一套路。
- **浮窗内容**：
  - 标题：**把这轮当作考题，评测候选 vX.Y？**
  - 默认候选 = **当前活跃基线的最新候选**；同一基线有多个候选时可展开列表，每个显示：`C-<id>（vX.Y）· 有效评测 n · 胜 a / 负 b / 平 c`，样本少标「样本不足」。默认选中用户上次选过的，其次是刚创建的。
  - 按钮：「开始评测」「忽略」。
- **确认后**：把起点/终点两个 SHA 固化进 case 记录（§6.4），**立即**建 B 面会话（§6.5）。
- **不自动按胜率排名，也不自动采纳**：浮窗只展示统计，报告页才做聚合，采纳始终由用户点。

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
  "baselineVersion": "v1.3",
  "candidateId": "C-20261215-095000",
  "candidateVersion": "v1.4",
  "activationAtSource": "v1.3",
  "status": "running | evaluated | invalid",
  "bSessionId": "<eval session id>",
  "reportId": "r-20261215-102000-xxxx"
}
```

- `activationAtSource` 记录 A 那轮运行时的激活版本；`baselineVersion` 是候选的 `parent`。立即评测的常规路径下两者相同；不同时报告显著标注（见 §6.6）。
- case 落盘后即「入库」，可在报告页用同一 case 重跑任意候选（新 case 重用原 `prompt`/树，或原 case 追加一次 `runs[]`——实现选一，契约见 §8）。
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

- **记忆账本 Harness 页**（`LedgerForm.cs`）：候选列表改为多候选/多版本；「生成候选」选 parent；「采纳」移到报告页；`HARNESS 26 · 待处置 26` 页签本身只做 findings 勾选与发起生成。
- **聊天区 gutter**：新增马形图标标签（ChatFlow `ChatMessageRow.cs` 的 `TableTag` 同法）——只有资格轮才出现；点击开浮窗（§6.3）。
- **Web 壳**（`src/OpenLoop.Assets/wwwroot/app.js`）：WinForms 的 gutter 在 Web 壳没有对应物；原则是**能同步做就同步做**（消息行上放等价角标/按钮，点开同样的浮层），数据与报告两端同源（都走 `LoopService`）。若首版实现不能做得足够完善，则先只做 WinForms、记一条 finding 延后实现，等 WinForms 版验证后再动。
- **评估报告页**：§7.2。
- **HarnessView / SessionView** 的候选状态文案（`HarnessView.cs:115-133`、`SessionView.cs:1209-1250`）：跟随多候选模型更新；直配模式下候选/报告/回滚仍收起。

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
| 候选库 | `Core/Store/CandidateStore.cs`、`Service/Loop/LoopService.Candidate.cs` | 单包 → 多候选目录；`parentVersion`；diff；采纳改指针；去掉自动 rejected |
| 报告 | `Core/Loop/EvalReport.cs`、`App/EvalReportForm.cs`、`Service/Web/LoopApi*` | 新字段；报告页重做；API 投影 |
| case 与快照 | `Core/Safety/Snapshots.cs`、`Service/Worker/WorkerSessionHost.cs`、`WorkerSessionService.cs` | 轮末终点快照（仅 eval 模式+资格轮）；`refs/openloop/eval/*`；时间窗清理；case 记录 |
| 资格判定 | `WorkerSessionHost.cs`（轮收尾）、`Core/Store/HarnessMode.cs` | 无交互+白名单+非评测会话；发征询信号 |
| 征询 UI | `ChatFlow/ChatMessageRow.cs`（马形 gutter 标签）、`OpenLoop.App/SessionView.cs` | 图标、浮窗、确认→建 case→起 B |
| B 面 | `WorkerSessionHost.cs` + 新 `EvalSandbox`（Core） | 沙箱还原、评测会话标记、禁用 UI 工具、宿主评测请求、issues→findings |
| 清理 | 新 `EvalStore`/`EvalCleanup`（Core） | 过期快照 ref、过期 case/沙箱、历史 `refs/openloop/<stamp>` 保留 K 个 |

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
10. gutter 马形图标与浮窗**一直保留**到快照 ref 被清理、无法重提评测为止（§6.3）；图标按「资格判定 + ref 存活」实时算出，不进聊天记录、不在历史里回放。
11. Web 壳：能同步做就同步做（消息行等价角标/按钮）；首版做不完善则只做 WinForms 并记一条 finding 延后。
12. `TaskDrafts`/`ProposeTask` 全移除（§10）；磁盘旧 `eval/tasks/*.json` 不删、不再读取。
