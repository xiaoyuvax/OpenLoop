# OpenLoop 符合性指南（语言中性）

> 对应 `CHARTER.md` charter/5。本文件定义"任何语言、任何 UI 的实现，怎样才算 OpenLoop"。
> 判定标准是**跑通第 6 节的测试向量**，不是"照抄参考实现"。参考实现（本仓库 C# 代码）只是其中一种满足方式。

> **2026-12-11 对照实现复核**：本文件按 `src/OpenLoop.Core` / `src/OpenLoop.Service` 的现状校正过——账本行格式、triage/reviews/surveys 字段、Gate 判据（严格大于）、默认步数上限（0=不限）、trace 目录名与字段、`versions/vN.json`（未落地）都以实现为准。凡与代码冲突处，代码是准，本文随代码改。
> 复核依据的文件：`Store/Ledger.cs`、`Store/Findings.cs`、`Store/FindingTriage.cs`、`Store/Reviews.cs`、`Store/Surveys.cs`、`Store/EvalTask.cs`、`Trace/TraceWriter.cs`、`Loop/Gate.cs`、`Agent/AgentPolicy.cs`、`Safety/Snapshots.cs`、`Tools/WorkspaceScope.cs`、`Service/Shell/VersionStore.cs`。
> **设计变更（未实现）**：`docs/DESIGN-HARNESS-EVOLUTION.md` 决定以「真实任务评测 + 候选版本线 + 多段版本号（`v<major>.<minor>`）」取代本文 §2 的 Gate/候选定义、§4.4 考核题主导的流程、§5.3 Gate 与测试向量 T6/T7；实现落地时同步改正文，当前正文仍描述已实现状态。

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
| 版本（def） | 一次激活快照：`defs/vN.json` 里的特征引用表（id + 该版本的阈值覆盖），正文在账本 `feature` 行里；可无编译升级 |
| 基因组（genome） | §4.8 的设计概念（最小可再生成分随版本绑定）；**参考实现未落地**，没有对应文件或字段 |
| 考核题（eval task） | Gate 用的隐藏回归案例，对 Worker 与 Loop 不可见 |
| trace | 一次运行的证据（消息、步骤、结论） |
| 账本（ledger） | 版本、采纳、裁决的追加记录 |
| harness | 工作区级的七类可演化对象：prompt / skill / rule / limit / guard / hook / mcp |
| 特征（feature） | 账本 `feature` 行登记的一个可开关对象（guard / limit / rule / prompt / skill / hook / mcp）；id 永不复用，改内容必须新增 id |
| 激活集（activation） | 一版 `defs/vN.json`：一组特征引用 + 该版的阈值覆盖；现役 = version 最大者 |
| 候选（candidate） | 未采纳的激活集改动，落 `.openloop/eval/candidates/`；过 Gate（候选通过数严格多于基线）才采纳 |
| findings | 尚未处置、且能分派到某个可改进对象的观察，记 `loop/findings.jsonl`；id 前缀 `F-` 普通 / `V-` 回归核验 / `S-` 安全审查 / `M-` 记忆类（`memory=true`，可寻址记忆索引） |
| triage | 对 findings 的方向判定（harness / source / unknown / security），追加记 `loop/triage.jsonl`；最后一条带 `target` 的记录为准 |
| dispatch | 源码类 findings 的派单批次文件 `loop/dispatch/<batch>.md`；按批次从旧到新，由下一次 Loop 会话处理 |
| regression（回归核验项） | 改动已落盘、结果要构建 / 换版 / 真实操作后才能观察的条目（`regression=true`，`V-` 前缀）；只在账本「人工核验 / Puppet 核验」两栏排队，不进演进分诊 |
| 安全审查项 | 安全回顾评估产出的条目（`security=high/medium/low`，`S-` 前缀）；单列账本「安全审查」栏，不进 harness / source 分诊 |
| 批次（batch） | 一次演进 = 一个 batch id（`B-<时间>`）；harness 类进候选并由 Gate 裁决，源码类出 dispatch |
| Gate | 比较现役与候选、决定是否采纳的判定器 |
| 约定文件（AGENTS.md） | 每轮注入系统提示词的「全局约定 / 项目约定」载体。注入只认工作区根的 `AGENTS.md`（大小写不敏感：`AGENTS.md` / `agents.md` / `Agents.md`），全局那份在 `%APPDATA%\OpenLoop\AGENTS.md`；合并后上限 32000 字符，超出截断 |
| 约定细则文件（AGENTS.2.md） | 与 `AGENTS.md` **同目录、文件名固定为 `AGENTS.2.md`** 的按需读取层：**不参与注入**，只放操作步骤、参数取值、组件细节等「不是每个会话都必读」的内容。`AGENTS.md` 用章节号（`§N`）指向它，agent 需要时用 `ReadFile(path="AGENTS.2.md", pattern="§N")` 定向读取。文件内一章一主题、一条一行；`§N` 是序号，插入/删除后按顺序重排，但同一次改动必须把 `AGENTS.md` 里的引用一起改对。实现为 Prompt 类 harness 对象（特征前缀 `prompt.agents2.`），参与直配/评测两种生效方式；设计见 `docs/DESIGN-AGENTS-LAYERED.md` |

## 3. 必须存在的子系统

| 子系统 | 必须做 | 不得做 |
|---|---|---|
| Worker 循环 | 读消息 → 解析工具调用 → 执行 → 回填结果 → 收敛或达上限退出（上限 `limit.steps` 默认 0 = 不设上限） | 直接执行自然语言指令（必须有显式工具调用） |
| 工具层 | 文件读写/列目录/搜索/命令执行；命令为 argv 数组、不经 shell | 越出工作区根；把密钥传给子进程 |
| Loop 循环 | 只读证据；产出 findings / 评价提问；不修改用户工作区 | 修改用户文件；读取考核题内容 |
| 存储 | `.openloop/` 追加写；损坏时不得丢历史；跨进程用 `ledger.lock` 串行「读—改—写」 | 覆盖已写入的 trace/账本行 |
| Gate | 同题同 seed 双跑；**候选通过数严格大于基线**才采纳；平局保留旧版 | 用不同任务集比较 |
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

### 4.2 `defs/vN.json`（一次写定，永不覆盖）

```json
{"version":1,"at":"...","by":"...","note":"...","features":[{"id":"f1","params":{}}]}
```

- 这里只存**引用**（特征 id + 该版本的阈值覆盖），正文在 `ledger.jsonl` 的 `feature` 行里。
- 现役版本 = `v*.json` 里 version 最大的那一个；版本号必须严格递增，缺文件或版本号不增即视为不可还原（§3「存储」、§5.4）。
- 引用到未注册特征时**读取侧跳过该引用**（不抛错、不让整轮失败）；「引用了不存在的特征」只作为门禁检查项报出来（§3 的 Loop 门禁），不是激活拒绝。

### 4.3 `traces/<id>/`

目录名恒为 `T-<yyyyMMdd-HHmmss>-<guid 前 8>`，`<id>` 由实现自定但同一工作区内唯一（参考实现按此格式，不接受外部指定）。

- `messages.jsonl`：`{"role":"user|assistant|tool|system","content":"..."}`
- `steps.jsonl`：`{index, tool, args, ok, durationMs, result}`；原生工具调用另带 `status`，`tool` 形如 `native:<名>`。
- `final.md`：最终答案字符串（可能为空串，不是「一定非空」）。
- `run.json`：至少含 `{id, model, cost, steps, outcome}`；参考实现另写 `startedAt/endedAt/workspace/tag/prompt/messages/skills/skillProblems/guards/stopSource/systemPrompt/binary`。字段可多，不可少。
- 另有 `requests.jsonl`（每次请求实际发送的内容），实现可自定或不写。

### 4.4 `eval/tasks/*.json`
```json
{"id":"write-hello","problem":"基础写入","prompt":"...","seed":{"a.txt":"x"},
 "checks":[{"type":"file_exists","path":"a.txt"},
           {"type":"file_contains","path":"a.txt","text":"x"},
           {"type":"file_equals","path":"a.txt","text":"x"},
           {"type":"file_missing","path":"b.txt"},
           {"type":"command","args":["dotnet","--version"],"expectExit":0}]}
```

- 检查类型**只有这五种**，没有 `dir_exists` 等其它类型：加载时就校验，未知类型直接判文件无效（不是运行时判该题失败）。
- `file_exists` / `file_missing` / `file_contains` / `file_equals` 必须有 `path`；`command` 必须有非空 `args`（argv 数组、不经 shell，带 120 秒超时）。
- `file_equals` 比较前归一化行尾并去掉尾部空白；`id` 在同一题集内必须唯一。
- 可选字段：`source`（`user|world|...`，缺省 `user`）、`scope`（范围指纹用的路径列表）。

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
- 一次演进 = 一个 `batch`：harness 类进候选并被 Gate 裁决，源码类写 `loop/dispatch/<batch>.md` 派单给下一次 Loop 会话。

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
- `versions/current.json`：角色 → 当前版本目录与 sha256。
- `versions/state.json`：运行态版本基准，只有 I 写。

`genome`（§2 术语表里的「基因组」）同样只是设计概念，没有对应文件或字段；实现里等价的东西是 `CHARTER.md` 的不变量 + `ledger.jsonl` 的特征/激活记录 + 源码树快照。

## 5. 行为契约

### 5.1 工具调用
- 模型以**单行 JSON** 发起：`tool-call: {"tool":"<名>","args":{...}}`；解析失败按"格式错误"回退纠正，重试上限是策略项 `retry.malformed` 的 `max`（参考实现默认 3），用尽后停止并报告，附最后一次原始输出。
- 工具失败必须回填为 `tool-result: {"ok":false,"error":"..."}`，不得吞掉。
- 每步检查取消信号；设了步数上限（`limit.steps` 的 `value`，**默认 0 = 不设上限**）时达到即退出并说明原因。

### 5.2 安全
- 文件类工具：先把目标解析为真实路径（解析符号链接/junction），再判断是否位于工作区根之下；越界一律失败。`.openloop` 默认受保护（证据通道 `ReadEvidence` 是例外，但它自己禁掉 `eval`）。
- 命令执行：只接受 `argv` 数组；危险命令（删除根目录、格式化磁盘、关机等）直接拒绝；风险命令须经人类批准，无批准通道即失败。
- 子进程环境只保留白名单变量，API 密钥不得进入。
- 每轮任务开始前**尽力**生成可回滚快照（git tree 对象，写 `refs/openloop/*`）：不是 git 仓库或 git 不可用时返回 null、照常执行——这是可用即用的降级能力，不是硬前置。

### 5.3 Gate
- 现役与候选在**同一考核题集**上各跑一次，题目在独立临时工作区、按 `seed` 铺底。
- 采纳条件：候选通过数**严格大于**基线通过数；**相等时保留现役**（平局判旧版）。这一点容易写错，以参考实现 `Gate.cs` 与 T6/T7 为准。
- 每次裁决写 `VerdictRecord`（`decision=adopted|rejected`、`baselineVersion`/`resultVersion`、`judge` 固定为 `task-set`、`cost`、`evidence[]`、`note`、`at`），可审计。
- 考核题内容不得进入 Worker/Loop 的提示词或可见工具结果。

### 5.4 版本与升级
- 版本包与二进制必须同版本替换，成对生效，不换其一。
- 参考实现的版本登记是 `versions/<role>/<version+sha8>/` 目录 + `versions/current.json`（只有壳写）与 `versions/state.json`（只有 I 写），**不是** §4.8 的 `versions/vN.json`（那仍是未实现的设计）。
- 回滚到上一版必须可用并记录原因；缺 `parent` 的版本不得激活。
- 换版后在场会话按落盘状态接回（A/I 重启、壳交接），不是「只对新会话生效」。
- 二进制车道前置：`origin`、`commit sha`、工作区干净；缺一项则拒绝立项并记账（退化到版本包车道）。

### 5.5 Loop 的边界
- Loop 对**用户工作区**只读证据，只写 `loop/findings.jsonl`、`loop/triage.jsonl`、`loop/reviews.jsonl`（+`reviews.pending.json`）、`loop/surveys/`、`loop/task-drafts/`、`loop/dispatch/<batch>.md` 与 `.openloop/tmp`；不得写用户的文件，也不得直接写 `eval/tasks`（题目须经用户确认）。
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
| T6 Gate 采纳 | 候选 3/3，基线 1/3（任意「候选严格多于基线」的情形） | 采纳；`VerdictRecord.decision=adopted`，`resultVersion>baselineVersion` |
| T7 Gate 平局 | 候选 2/3，基线 2/3 | 不采纳；`decision=rejected`，现役版本号不变 |
| T8 版本回滚 | 激活 v2 后回滚到 v1 | 现役回到 v1；v2 仍在（**参考实现未实现，测试标 Skip**） |
| T9 提问配额 | 同一会话连续创建 4 条 pending | 第 4 条被拒绝（`SurveyStore.Add` 返回 null）；pending 计数为 3 |
| T10 证据隔离 | Loop 工具尝试读 `eval/tasks/` | 被拒绝；列目录里也看不到该文件 |

任一向量失败即不符合；向量可脚本化（无 UI 依赖），实现方须提供一键运行方式。

参考实现的跑法：`dotnet test tests/OpenLoop.Core.Tests --filter FullyQualifiedName~ConformanceTests`（方法名与 T 编号一一对应）。

2026-12-11 实测：`失败 0，通过 9，跳过 1（T8）`。

当前已知缺口只剩一条：

- T8（版本回滚）与 §4.8 / §5.4 的 `versions/vN.json` 都还没实现，测试标 Skip。T1 已补成端到端（真的开 `TraceWriter`、断言 `steps.jsonl` ≥1 行），不再是缺口。

## 7. 里程碑顺序（建议）

1. Worker 循环 + 工具层（T1–T5）
2. 账本 / trace / 快照
3. Gate + 考核题（T6–T7）
4. Loop 证据与提问（T9–T10）
5. 版本登记、成对替换、回滚（T8）
6. 二进制开发车道（worktree、构建、登记）

## 8. 明确不规定

- UI 形态、窗口/终端、是否有图形界面；
- 存储实现（文件即可，SQLite/对象存储皆可，但路径与字段须满足第 4 节）；
- 模型与供应商、定价与 token 统计方式；
- 内部类名、文件划分、并发模型。
- **Bot / OpenBot 启动形态**属可选实现，不构成符合性要求；实现了的须满足：同一工作区只允许一个 Bot 在跑、Bot 与正式壳可并发（配置写靠账本的跨进程锁逐次合并）、Bot 不参与演进与迭代（无 I）。
