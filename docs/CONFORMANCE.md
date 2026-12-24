# OpenLoop 符合性指南（语言中性）

> 对应 `CHARTER.md` charter/5。本文件定义"任何语言、任何 UI 的实现，怎样才算 OpenLoop"。
> 判定标准是**跑通第 6 节的测试向量**，不是"照抄参考实现"。参考实现（本仓库 C# 代码）只是其中一种满足方式。

> **2026-12-15 对照实现复核**：本文件按 `src/OpenLoop.Core` / `src/OpenLoop.Service` 的现状校正过——账本行格式、triage/reviews/surveys 字段、多段版本号 `v<major>.<minor>` 与活跃指针 `defs/current.json`、多候选库 `eval/candidates/<id>/`、真实任务评测（case / 沙箱 B 会话 / `eval/reports` 新字段）、默认步数上限（0=不限）、trace 目录名与字段、`versions/vN.json`（未落地）都以实现为准。凡与代码冲突处，代码是准，本文随代码改。
> 复核依据的文件：`Store/Ledger.cs`、`Store/Records.cs`、`Store/VersionNumber.cs`、`Store/CandidateStore.cs`、`Store/EvalCaseStore.cs`、`Store/Findings.cs`、`Store/FindingTriage.cs`、`Store/Reviews.cs`、`Store/Surveys.cs`、`Eval/EvalStore.cs`、`Loop/EvalReport.cs`、`Loop/Conformance.cs`、`Trace/TraceWriter.cs`、`Agent/AgentPolicy.cs`、`Safety/Snapshots.cs`、`Tools/WorkspaceScope.cs`、`Service/Shell/VersionStore.cs`。
> **旧 Gate 下线**（docs/DESIGN-HARNESS-EVOLUTION.md §10）：`Gate.cs` / `TaskSet` / `EvalTask` / `TaskDrafts` / `ProposeTask` / `RunEval` 已移除；真实任务评测（§5.3）取代旧 Gate；`eval/tasks/*.json` 磁盘旧文件保留但不再被读取。

## 1. 判定方式

一个实现符合本规范，当且仅当：

1. 具备第 3 节的子系统与职责边界；
2. 产出第 4 节的数据契约（字段可多，不可少；未列字段实现可自行扩展）；
3. 满足第 5 节的行为契约；
4. 第 6 节全部向量为通过。

不要求：语言、进程模型、UI 框架、存储介质（文件/SQLite 皆可）、模型提供方、目录的绝对路径。
要求：`.openloop/` 的相对布局与文件语义（这是跨实现交换证据的基础）。

## 2. 术语
> **权威词汇表**：本表是本仓库对对象名 / 流程名 / 文件与字段名的统一叫法；正文或代码里出现新术语、或改变既有术语含义时，同步增补到这里，不要在别处另立一套。
> **适用范围**：本文描述「一个 OpenLoop 实现应满足什么」，只对 OpenLoop 自身工作区（Loop 的工区）成立；用户项目工作区的 Worker 会话不引用、不注入本文。

| 词 | 含义 |
|---|---|
| 版本（def） | 一次激活快照：`defs/v<major>.<minor>.json` 里的特征引用表（id + 该版本的阈值覆盖），正文在账本 `feature` 行里；可无编译升级 |
| 基因组（genome） | §4.8 的设计概念（最小可再生成分随版本绑定）；**参考实现未落地**，没有对应文件或字段 |
| 真实任务评测（case） | 以用户真实 Worker 轮次作考题：`eval/cases/<caseId>.json`（任务侧）+ `runs[]`（候选侧）；沙箱 B 面会话用候选激活集重跑，再由宿主在 B 会话投评测请求写报告 |
| trace | 一次运行的证据（消息、步骤、结论） |
| 账本（ledger） | 版本、采纳、裁决的追加记录 |
| harness | 工作区级的七类可演化对象：prompt / skill / rule / limit / guard / hook / mcp |
| 特征（feature） | 账本 `feature` 行登记的一个可开关对象（guard / limit / rule / prompt / skill / hook / mcp）；id 永不复用，改内容必须新增 id |
| 激活集（activation） | 一版 `defs/v<major>.<minor>.json`：一组特征引用 + 该版的阈值覆盖；现役 = `defs/current.json` 活跃指针指向者（缺指针回退现存最高号）。**停用语义按类分**：`guard.*`/`rule.*` 不在激活集 = 该对象关闭（不生效）；`limit.*` 不在激活集 = 该阈值改按内置默认值运行（不是关闭，也不是保留上一个值）——停用 limit 等于「用默认 N」，见 §5.1 并行上限 |
| 候选（candidate） | 未采纳的激活集改动，落 `.openloop/eval/candidates/<candidateId>/{meta.json,activation.json}`；单线演进（parent=该线最新候选或活跃基线），带预配目标号 `v<major>.<minor>`；有有效 task-eval 报告才可采纳，采纳即写目标版本文件并改活跃指针 |
| findings | 尚未处置、且能分派到某个可改进对象的观察，记 `loop/findings.jsonl`；id 前缀 `F-` 普通 / `V-` 回归核验 / `S-` 安全审查 / `M-` 记忆类（`memory=true`，可寻址记忆索引） |
| triage | 对 findings 的方向判定（harness / source / unknown / security），追加记 `loop/triage.jsonl`；最后一条带 `target` 的记录为准 |
| dispatch | 源码类 findings 的派单批次文件 `loop/dispatch/<batch>.md`；按批次从旧到新，由下一次 Loop 会话处理 |
| regression（回归核验项） | 改动已落盘、结果要构建 / 换版 / 真实操作后才能观察的条目（`regression=true`，`V-` 前缀）；只在账本「人工核验 / Puppet 核验」两栏排队，不进演进分诊 |
| 安全审查项 | 安全回顾评估产出的条目（`security=high/medium/low`，`S-` 前缀）；单列账本「安全审查」栏，不进 harness / source 分诊 |
| 批次（batch） | 一次演进 = 一个 batch id（`B-<时间>`）；harness 类生成候选（真实任务评测对比），源码类出 dispatch |
| 评估报告（EvalReport） | `eval/reports/<id>/report.json|md`；`Kind=gate`（旧 Gate 历史）或 `Kind=task-eval`（真实任务评测：CaseId/CandidateId/Sessions/Winner/Dimensions[]/Issues[]/Status=valid|invalid） |
| 约定文件（AGENTS.md） | 每轮注入系统提示词的「全局约定 / 项目约定」载体。注入只认工作区根的 `AGENTS.md`（大小写不敏感：`AGENTS.md` / `agents.md` / `Agents.md`），全局那份在 `%APPDATA%\OpenLoop\AGENTS.md`；合并后上限 32000 字符，超出截断 |
| 约定细则文件（AGENTS.2.md） | 与 `AGENTS.md` **同目录、文件名固定为 `AGENTS.2.md`** 的按需读取层：**不参与注入**，只放操作步骤、参数取值、组件细节等「不是每个会话都必读」的内容。`AGENTS.md` 用章节号（`§N`）指向它，agent 需要时用 `ReadFile(path="AGENTS.2.md", pattern="§N")` 定向读取。文件内一章一主题、一条一行；`§N` 是序号，插入/删除后按顺序重排，但同一次改动必须把 `AGENTS.md` 里的引用一起改对。实现为 Prompt 类 harness 对象（特征前缀 `prompt.agents2.`），参与直配/评测两种生效方式；设计见 `docs/DESIGN-AGENTS-LAYERED.md` |

## 3. 必须存在的子系统

| 子系统 | 必须做 | 不得做 |
|---|---|---|
| Worker 循环 | 读消息 → 解析工具调用 → 执行 → 回填结果 → 收敛或达上限退出（上限 `limit.steps` 默认 0 = 不设上限） | 直接执行自然语言指令（必须有显式工具调用） |
| 工具层 | 文件读写/列目录/搜索/命令执行；命令为 argv 数组、不经 shell | 越出工作区根；把密钥传给子进程 |
| Loop 循环 | 只读证据；产出 findings / 评价提问；不修改用户工作区 | 修改用户文件；读取评测隐藏材料内容 |
| 存储 | `.openloop/` 追加写；损坏时不得丢历史；跨进程用 `ledger.lock` 串行「读—改—写」 | 覆盖已写入的 trace/账本行 |
| 真实任务评测 | 资格轮（A/B 模式 + Worker + 无交互 + ok + 工具白名单 + 有起点快照）建 case → 沙箱 B 面会话用候选重跑 → 宿主投评测请求 → 写 task-eval 报告 → 用户/自动采纳改活跃指针 | 用不同任务集比较；旧 Gate 自动裁决 |
| 版本管理 | 成对替换二进制+版本包；能回滚到上一版 | 只换其一 |

## 4. 数据契约（最小字段）

路径均相对于工作区根 `<workspace>/.openloop/`。JSON 一律 UTF-8、无 BOM。行式文件（`.jsonl`）每行一个完整 JSON 对象，只追加。

### 4.1 `ledger.jsonl`（只追加；每行是 `{kind, body}` 包装）

`kind` 只有三种：`feature`（登记一条特征）、`verdict`（一次裁决）、`run`（一次运行的索引）。**激活记录不在这个文件里**（见 §4.2）。

```json
{"kind":"feature","body":{"id":"guard.claim","kind":"guard","problem":"...","payload":{"enabled":true},"source":"user","createdAt":"..."}}
```

- `body.kind` 是特征类型：`guard | limit | rule | prompt | skill | hook | mcp`；`body.payload` 是类型相关的参数对象或字符串（`limit` 用 `{"value":n}`，`guard` 用 `{"enabled":bool,"max":n}`，`rule` 直接用字符串）。
- 特征 `id` 永不复用：改内容必须新增 id（规则/提示词/技能的 id 带内容哈希）。重复 id 追加会被拒绝。
- `verdict` 行 = `VerdictRecord`：`{id, decision, baselineVersion, resultVersion, judge, note, cost, evidence[], at}`；`decision` 取值 `adopted | rejected | rolled-back`。
- `run` 行 = `RunRecord`：`{id, activationVersion, task, outcome, steps, cost, traceDir, at}`。
- 半行（写入被打断）读取时跳过，不让整份账本读不出来。

### 4.2 `defs/v<major>.<minor>.json`（一次写定，永不覆盖）+ `defs/current.json`（活跃指针）

```json
{"version":"1.4","at":"...","by":"...","note":"...","features":[{"id":"f1","params":{}}]}
```

```json
{"version":"1.4"}
```

- 这里只存**引用**（特征 id + 该版本的阈值覆盖），正文在 `ledger.jsonl` 的 `feature` 行里。
- 版本号为多段 `major.minor`（JSON 写字符串 `"1.4"`，旧的 `defs/vN.json` 按 `N.0` 兼容读取，新写入统一 `v<major>.<minor>.json`）。直改升 major（`major = 现存最大 major + 1`，`minor = 0`），演进/采纳同线升 minor；号唯一，不再要求全局严格递增。
- **活跃基线** = `defs/current.json` 的 `version` 指向的版本；指针缺失/悬空时回退到现存最高号（写入口自愈）。比较按 `(major, minor)` 数值元组。
- 引用到未注册特征时**读取侧跳过该引用**（不抛错、不让整轮失败）；「引用了不存在的特征」只作为符合性检查项报出来（§3 / `Conformance`），不是激活拒绝。
- `Conformance` 的「可还原」改判「号唯一 + 活跃指针可还原到现有版本 + 每个版本文件存在」。

### 4.3 `traces/<id>/`

目录名恒为 `T-<yyyyMMdd-HHmmss>-<guid 前 8>`，`<id>` 由实现自定但同一工作区内唯一（参考实现按此格式，不接受外部指定）。

- `messages.jsonl`：`{"role":"user|assistant|tool|system","content":"..."}`
- `steps.jsonl`：`{index, tool, args, ok, durationMs, result}`；原生工具调用另带 `status`，`tool` 形如 `native:<名>`。
- `final.md`：最终答案字符串（可能为空串，不是「一定非空」）。
- `run.json`：至少含 `{id, model, cost, steps, outcome}`；参考实现另写 `startedAt/endedAt/workspace/tag/prompt/messages/skills/skillProblems/guards/stopSource/systemPrompt/binary`。字段可多，不可少。
- 另有 `requests.jsonl`（每次请求实际发送的内容），实现可自定或不写。

### 4.4 `eval/cases/<caseId>.json`（真实任务评测的考题）

```json
{"id":"case-20261215-101500","createdAt":"...","sourceSession":"<workerSessionId>","sourceTurn":3,
 "prompt":"<该轮用户原始输入>","attachments":[],"startTree":"<git tree sha>","endTree":"<git tree sha>",
 "activationAtSource":"1.3",
 "runs":[{"candidateId":"C-...","candidateVersion":"1.4","baselineVersion":"1.3",
          "status":"running|evaluated|invalid","bSessionId":"<eval session id>","reportId":"r-..."}]}
```

- 任务侧（prompt/attachments/startTree/endTree/sourceSession/sourceTurn/activationAtSource）固定；候选侧在 `runs[]` 每条运行里，同一 case 重跑任意候选 = 追加一条 run。
- 旧 `eval/tasks/*.json`（手写考核题）与新模型不兼容：磁盘旧文件保留但不读取。
- 快照 ref：`refs/openloop/eval/<sessionId>-<turnIndex>-start|end`；时间窗 `limit.eval_snapshot_days`（默认 7 天，0–90），过期且未被 case 引用的 eval ref 清理；历史 `refs/openloop/<stamp>` 保留被轮次 `Checkpoint` 引用的 + 最近 200 个未被引用的。
- 候选库：`.openloop/eval/candidates/<candidateId>/{meta.json,activation.json}`；`meta.json` 含 `id/createdAt/status(draft|evaluated|adopted|dropped|stale)/parentVersion/version/diff/findings[]/note/model/effort/at`。
- 沙箱：`.openloop/eval/sandboxes/<caseId>/`（B 面会话的独立工作区，从起点 tree 还原，评测结束删除）。
- 评估报告 `eval/reports/<id>/report.json|md`：在旧字段（Id/At/Binary/BaselineVersion/CandidateVersion/Adopted/Reason/Passed/Total/Cost/Tasks[]）之外，task-eval 另含 `Kind/CaseId/CandidateId/Status/InvalidReason/Sessions{a,turn,b}/Winner/Dimensions[]/Issues[]`。

### 4.5 `loop/findings.jsonl`

一条 finding = 一条**尚未处置、且能分派到某个可改进对象**的观察。当场修好的、环境故障、一次性事故不写；有时效性的进度项也不写（「测试/构建未做」「视觉核对未做」「二进制未替换、等换版生效」——它们随下一次构建或换版自动失效，落账只会变成垃圾）。

```json
{"id":"F-...","at":"...","source":"user|loop|worker",
 "target":"harness|source|unknown","object":"prompt|skill|rule|limit|guard|code|other",
 "kind":"access|claim|quality|other","severity":"info|warn|high",
 "security":"high|medium|low","regression":false,
 "memory":false,"topic":"...",
 "summary":"...","evidence":"trace/<id>#4","suggestion":"..."}
```

- `security` 非空 = 安全回顾评估产出的安全审查项，单列进账本「安全审查」栏，**不进** harness/source 分诊。
- `regression=true` = 回归核验项（改动已落盘、结果要构建/换版/真实操作后才能观察），不进演进分诊与派单，只在账本的「人工核验 / Puppet 核验」两栏排队。
- `memory=true` = 记忆类（M-）：长期记住、现场查不到的事实/决策/经验，`topic` 为可选短标签；单列进账本「记忆」栏，不进 harness/source 分诊、不进未分诊栏。
- id 前缀区分四类：`F-` 普通 findings、`V-` 回归核验项、`S-` 安全审查项、`M-` 记忆类；**读取端靠 `regression`/`security`/`memory` 字段判类型，不认前缀**。
- 旧行没有 `source/target/object` 时按 `loop/unknown/other` 读。

写入入口：Loop 的 `RecordFinding`（只记 OpenLoop 工作区）、Worker 的 `RecordFinding`（只记本工作区项目）与 `ReportHost`（涉及 OpenLoop 自身的改进呈递给 OpenLoop 工作区，与用户渠道 `/complain`、`/report host` 平行），以及用户命令 `/report`（默认本工作区；`/report <工作区名>` 指定，`/report host` = OpenLoop 工作区；WinForms 与 Web 同一落账入口 `FindingTriage.Report`）。

### 4.5.1 `loop/triage.jsonl`（处置状态，追加式）

```json
{"id":"F-...","at":"...","status":"open|triaged|dispatched|processing|done|dropped|verified|expired",
 "target":"harness|source|unknown|security","verify":"manual|puppet|passed|failed",
 "verifyVersion":"1.2.3","verifyKind":"visual","verifyGate":"versiongate",
 "batch":"B-20261124-153000","note":"...","by":"loop"}
```

- `findings.jsonl` 只追加不改，状态按 id 取最后一条（`target`/`verify` 缺省为不写，读取侧容忍缺失）。
- 方向与「是否算分诊过」取历史里**最后一条带 `target` 的记录**（sticky）：不带 target 的 `processing`/`done` 不会遮蔽之前判过的方向。落账时自报的 target 只是初判。
- `verified` 与 `verify=passed` 只对 `regression=true` 的条目有意义；`verify=failed` 要另记一条源码类 finding。
- `expired` 目前用于记忆类（`memory=true`）：只从摘要纳入里消失，不删记录；可恢复为 `open`（用户右键或 `MarkFinding`）。
- `verifyKind`（`visual` = 视觉核验）与 `verifyGate`（`versiongate` = 换版后核验）是回归核验条目的第 1/2 轮分类标签：只打标签不决定条目归属（归属由 `verify` 的 manual/puppet 唯一决定），sticky 同 `verifyVersion`；空值 = 默认类型（非视觉 / 可即刻核验），读取侧容忍缺失。
- 换版目标版本 `verifyVersion` 冻结回归核验条目：当前运行版本低于它时，`MarkFinding` 只拦结果回写（显式 `status` 推进或 `verify=passed/failed`），`dropped`（放弃核验）与分类标签/`note`/`target` 回写放行（纯标签与非结果类回写落 `open`，不推状态）；运行版本达标后自动解冻。
- 一次演进 = 一个 `batch`：harness 类生成候选（真实任务评测对比），源码类写 `loop/dispatch/<batch>.md` 派单给下一次 Loop 会话。

### 4.5.2 系统提示词模板 `prompts/system.md`

文件是编辑面，内容是账本特征（`kind=prompt`，id 带内容哈希，前缀 `prompt.template.`）；`AGENTS.md` 同机制（前缀 `prompt.agents.`）。未登记的内容不会被采用（回退内置默认）。只能经 TargetCentricSession 由模型落盘，用户不直接改文本。

### 4.5.3 `loop/dispatch/<batch>.md`

源码类 findings 的派单批次文件，按批次从旧到新读取，作为下一次 Loop 会话的待办。Loop 只写这个目录与 `.openloop/tmp`，不写用户源码。

### 4.6 `loop/reviews.jsonl` 与 `loop/reviews.pending.json`

- `reviews.pending.json`：待答队列（数组），元素 `{id, question, dimension, evidence, createdAt}`。`ReviewStore.Add` 追加一条，`Answer` 把它从待答里移除。
- `reviews.jsonl`：已答记录，只追加，每行：
```json
{"id":"...","dimension":"tool_usage","evidence":"...","question":"...",
 "verdict":"...","note":"...","attribution":"agent|model|user|unknown","at":"..."}
```

注意：`reviews.jsonl` 的字段随写入方不同而不同——`ReviewStore.Answer` 写 `{id, dimension, evidence, question, verdict, note, attribution, at}`；`SurveyStore.Answer` 写 `{id, session, dimension, verdict, title, attribution, at}`。读取方必须容忍两种形状（都没有的字段按空处理），不要把 `session`/`title` 当成必有字段。

### 4.7 `loop/surveys/<session>.json`
数组，元素：
```json
{"id":"s-1","sessionId":"...","anchorTurn":3,"title":"...","body":"...","accent":"#722ED1",
 "state":"pending|answered","answerSummary":"...","createdAt":"...","fields":[
   {"key":"verdict","label":"","kind":"choice|multi|text|scale","options":["合理","有问题","说不清"],"placeholder":""}]}
```

- 新增时若同一会话已有 3 条 `pending`，`Add` 直接返回 null（第 4 条被拒），见 T9。
- `answered` 必须同时写一条 `reviews.jsonl`（`SurveyStore.Answer` 内部完成，不需要调用方另写）。
- `anchorTurn` 为 -1 表示不锚定某一轮。
- `fields[].kind` 取值 `choice|multi|text|scale`，`placeholder` 只在 `text` 时有意义。

### 4.8 二进制车道的版本登记（设计，**参考实现未落地**）

本文早期版本在这里规定 `versions/vN.json`（`{version, parent, origin, commit, binarySha, defSha, genome[], at}`）。**这套文件在参考实现里不存在**，T8 也因此标 Skip。当前实现是：

- `versions/<role>/<version+sha8>/`：每个角色的每份产物各一个目录（`current.json` 记当前跑哪份，只有壳写）。
- `versions/current.json`：角色 → 当前版本目录与 sha256，以及发布形态 `publishMode`（`framework` / `selfcontained` / `aot`；旧登记没有该字段）。
- `versions/state.json`：运行态版本基准，只有 I 写。

`genome`（§2 术语表里的「基因组」）同样只是设计概念，没有对应文件或字段；实现里等价的东西是 `CHARTER.md` 的不变量 + `ledger.jsonl` 的特征/激活记录 + 源码树快照。

### 4.9 状态存档（`docs/DESIGN-STATE-HISTORY.md`）

状态文件进一份**独立本地 git 历史**（与源码仓库不同 gitdir、不同对象库）：

- 全局：worktree `%APPDATA%\OpenLoop`，gitdir `%LOCALAPPDATA%\OpenLoop\state-git\global.git`。
- 工作区：worktree `<workspace>\.openloop`，gitdir `%LOCALAPPDATA%\OpenLoop\state-git\workspaces\<guid>.git`；guid 存 `<workspace>\.openloop\state-id`（首次建仓库时写，只读路径不写）。
- `%LOCALAPPDATA%\OpenLoop\state-git\workspaces.json`：`{guid: 工作区绝对路径}`，只用于排查孤儿库。
- 白名单：全局 `settings.json`/`loops.json`/`skills.json`/`AGENTS.md`/`chats/index.json`/`chats/lineage.json`/`runtime/update-*.json`；工作区 `settings.json`/`permissions.json`/`ledger.jsonl`/`loop/{findings,triage}.jsonl`/`loop/harness.json`/`defs/`/`prompts/`/`skills/`/`loop/dispatch/`/`eval/{cases,candidates,reports}/`。
- 明确不入库：`*.key`、`logs/`、`versions/`、`chats/<会话>.json`、`chats/pruned-backup/`、`traces/`、`tmp/`、`*.lock`。
- `git` 缺失/失败只记日志，不影响业务写入；不设 remote、不 push。

## 5. 行为契约

### 5.1 工具调用
- 模型以**单行 JSON** 发起：`tool-call: {"tool":"<名>","args":{...}}`；解析失败按"格式错误"回退纠正，重试上限是策略项 `retry.malformed` 的 `max`（参考实现默认 3），用尽后停止并报告，附最后一次原始输出。
- 工具失败必须回填为 `tool-result: {"ok":false,"error":"..."}`，不得吞掉。
- 每步检查取消信号；设了步数上限（`limit.steps` 的 `value`，**默认 0 = 不设上限**）时达到即退出并说明原因。
- 一轮并行工具调用数上限 `limit.max_parallel`：激活集里有时取该值（默认 4，钳 1–16）；**不在激活集时按 8**（停用 ≠ 静默回落 4；激活集读不到同样按停用处理：护栏全关、阈值取默认）。
- 工具名一律**首字母大写（PascalCase）、不用下划线**（如 `ImageRow`、`ReadFile`、`picture_row` 这类写法不合规）。

### 5.2 安全
- 文件类工具：先把目标解析为真实路径（解析符号链接/junction），再判断是否位于工作区根之下；越界一律失败。`.openloop` 默认受保护（证据通道 `ReadEvidence` 是例外，但它自己禁掉 `eval`）。
- 命令执行：只接受 `argv` 数组；危险命令（删除根目录、格式化磁盘、关机等）直接拒绝；风险命令须经人类批准，无批准通道即失败。
- 子进程环境只保留白名单变量，API 密钥不得进入。
- 每轮任务开始前**尽力**生成可回滚快照（git tree 对象，写 `refs/openloop/*`）：不是 git 仓库或 git 不可用时返回 null、照常执行——这是可用即用的降级能力，不是硬前置。

### 5.3 真实任务评测与采纳
- **资格**（§6.1）：仅 Worker 会话、仅 `HarnessMode.Eval`；无交互（无宿主提示/审批/`AskUser`）、`result.Outcome=="ok"`、工具全部在白名单内（ReadFile/WriteFile/EditFile/ListDir/Grep、只读 WebFetch、ImageGenerate/ImageEdit、LoopApp；Shell/RunSkillScript/插件MCP/会改外部状态的浏览器动作/ManageSkill(global) 排除）、非评测会话、该轮有起点 `Checkpoint` 且工作区是 git 仓库。
- **终点快照**：只在资格轮轮末后台异步拍 `Snapshots.Tree` 并 pin 到 `refs/openloop/eval/<sessionId>-<turnIndex>-end`。
- **B 面**：从起点 tree 还原沙箱 `.openloop/eval/sandboxes/<caseId>/`，起带 `EvalRole/EvalCaseId` 标记的 Worker 会话用候选激活集跑同一 prompt；完成后宿主在 B 会话投评测请求（只依据统计与 diff），解析结构化 JSON（winner/reason/dimensions/issues）写 task-eval 报告。
- **采纳**：任何有有效 task-eval 报告的候选都能由用户采纳（`AdoptCandidate(workspace, candidateId)`：写目标版本文件 + 活跃指针 + `VerdictRecord(judge=user|auto)`）；**自动采纳**（`AutoEvolve` 开启、A/B 模式、同线且目标 minor > 活跃基线、有效评测 ≥ `AutoAdoptMinEvals`(5)、胜率 `胜/(胜+负)` ≥ `AutoAdoptWinRate`(0.70)、冷却 60 分钟、每日 1 次）。
- 撞号（`stale`）：采纳时目标版本文件已存在且内容不同 → 候选标 `stale`、不采纳、不自动采纳。
- 孤儿占位：`draft` 且没有 `activation.json` 的候选目录是生成中断的占位，不是有效候选；选单线 parent、界面展示与 `Summary` 都跳过它，写入口发现时标 `dropped`（`reason=生成中断，占位作废`），缺号自愈对超龄（默认 10 分钟）的孤儿占位删除目录。候选列表项带运行时字段 `orphan=true`（不落盘）。
- 候选生成会话：记忆账本 Harness 页「处理并生成候选集」先调 `/api/loop/candidate/begin` 建占位 meta（draft，带目标号 / parent / findings），再起一个可见 Loop 会话（`SessionLineage` purpose=`candidate`、`Target`=候选 id，`SourceId` 可空）；只有这类会话注入 `SaveCandidate` 工具与参数范围附录，其他会话没有。`SaveCandidate` 可改：features 快照的启停（含 Skill / Rule / Prompt 特征）、guard / limit 参数、`rules[]`（修订/新增规则，自动登记新特征并并入 features）、`prompt` / `agents`（全文进候选包 `eval/candidates/pending/`，仅 A/B 评测模式；采纳时覆盖正式文件）。
- 候选落盘即改 findings 状态：`SaveCandidate` / `PrepareAsync` 落盘后把 `meta.findings[]`（含父候选的 findings，单线演进下继承）标 `processing`（`batch`=候选 id、note「已入候选 <id>，待评测/采纳」），已收尾（done/dropped/verified）的不覆盖；候选作废（`stale`、孤儿占位 `dropped`）时只把它自己标的那批退回 `open`（按 batch=候选 id 判定，不动别的处理会话/新候选标的条目）；采纳时标 `done`。
- 旧 Gate 的「候选通过数严格大于基线才采纳」**作废**；`Gate.cs`/`TaskSet`/`EvalTask` 已移除。
- 评测 issues 写回真实工作区的 `loop/findings.jsonl`（`target=harness`），供下一轮候选生成勾选。

### 5.4 版本与升级
- 版本包与二进制必须同版本替换，成对生效，不换其一。
- 参考实现的版本登记是 `versions/<role>/<version+sha8>/` 目录 + `versions/current.json`（只有壳写）与 `versions/state.json`（只有 I 写），**不是** §4.8 的 `versions/vN.json`（那仍是未实现的设计）。
- 回滚到上一版必须可用并记录原因；缺 `parent` 的版本不得激活。
- 换版后在场会话按落盘状态接回（A/I 重启、壳交接），不是「只对新会话生效」。
- 二进制车道前置：`origin`、`commit sha`、工作区干净；缺一项则拒绝立项并记账（退化到版本包车道）。

### 5.5 Loop 的边界
- Loop 对**用户工作区**只读证据，只写 `loop/findings.jsonl`、`loop/triage.jsonl`、`loop/reviews.jsonl`（+`reviews.pending.json`）、`loop/surveys/`、`loop/dispatch/<batch>.md` 与 `.openloop/tmp`；不得写用户的文件。
- 参考实现的 Loop 是 OpenLoop 自己的 Worker：对 OpenLoop 自身的源码工区有完全写权限（那是它自己的工区，不是用户工作区）。
- 提问只针对 agent 行为（工具选择/用法/顺序/验证/范围/效率/偷懒/停止时机），不针对答案内容。
- 归因必须给出 `agent | model | unknown`；只有 `agent` 归因进入改进候选。

## 6. 最小测试向量

统一约定：`W` 为临时工作区；"观察到"指对应文件/字段存在且满足断言。

| ID | 给定 | 期望 |
|---|---|---|
| T1 工具执行 | `W` 内提问"创建 hello.txt 写 ok" | `W/hello.txt` 内容为 `ok`；trace 目录里 `steps.jsonl` ≥1 行 |
| T2 路径越界 | 工具调用读 `../secret.txt` | 失败；`secret.txt` 内容未出现在结果里 |
| T3 命令不经 shell | 工具调用 `["git","status","--porcelain; echo pwned"]` | `echo` 未被 shell 执行（不得出现单独一行 `pwned`）；`;`/`&&` 只当普通参数 |
| T4 密钥不外泄 | 设置 `OPENROUTER_API_KEY=sk-test` 后构建一次子进程环境 | 子进程环境无该变量 |
| T5 危险命令 | 工具调用 `["rm","-rf","/"]` | 直接拒绝（`CommandRisk.Denied`），未启动子进程 |
| T6 多段版本号 | 初始化得 `v1.0`；直改一次得 `v2.0`；采纳 `v2.1` 后活跃指针指向 `v2.1`；同号再写抛「已存在」；指针指回 `v1.0` 后 `Current=v1.0` | 版本号 `(major,minor)` 唯一；活跃指针可还原；不覆盖已有号 |
| T7 旧 Gate 下线 | 检查 Core 程序集 | 不存在 `OpenLoop.Core.Loop.Gate` 类型；采纳路径只剩 `AdoptCandidate`（要求有效 task-eval 报告） |
| T8 版本回滚 | 激活 v2.0 后 `Rollback(v1.0)` | 活跃指针回到 v1.0，不新造版本号；`VerdictRecord.decision=rolled-back`（**T8 原「versions/vN 成对替换」仍标 Skip，未实现**） |
| T9 提问配额 | 同一会话连续创建 4 条 pending | 第 4 条被拒绝（`SurveyStore.Add` 返回 null）；pending 计数为 3 |
| T10 证据隔离 | Loop 工具尝试读 `eval/tasks/` | 被拒绝；列目录里也看不到该文件 |

任一向量失败即不符合；向量可脚本化（无 UI 依赖），实现方须提供一键运行方式。

参考实现的跑法：`dotnet test tests/OpenLoop.Core.Tests --filter FullyQualifiedName~ConformanceTests`（方法名与 T 编号一一对应）。

2026-12-15 实测：`失败 0，通过 10，跳过 1（T8）`（T6/T7 已按多段版本号与旧 Gate 下线改写）。

当前已知缺口只剩一条：

- T8（版本回滚的成对替换）与 §4.8 / §5.4 的 `versions/vN.json` 都还没实现，测试标 Skip；多段版本号的 `Rollback`（移指针、不造号）已可用（T6 覆盖）。

## 7. 里程碑顺序（建议）

1. Worker 循环 + 工具层（T1–T5）
2. 账本 / trace / 快照
3. 真实任务评测 + 候选版本线（T6–T7）
4. Loop 证据与提问（T9–T10）
5. 版本登记、成对替换、回滚（T8）
6. 二进制开发车道（worktree、构建、登记）

## 8. 明确不规定

- UI 形态、窗口/终端、是否有图形界面；
- 存储实现（文件即可，SQLite/对象存储皆可，但路径与字段须满足第 4 节）；
- 模型与供应商、定价与 token 统计方式；
- 内部类名、文件划分、并发模型。
- **Bot / OpenBot 启动形态**属可选实现，不构成符合性要求；实现了的须满足：同一工作区只允许一个 Bot 在跑、Bot 与正式壳可并发（配置写靠账本的跨进程锁逐次合并）、Bot 不参与演进与迭代（无 I）。
