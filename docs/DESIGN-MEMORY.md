# 设计：会话记忆（findings 作为索引层 + AGENTS 分层 + 用户驱动的整理会话）

> 状态：**设计，未实现（本轮已落地数据契约、工具参数、记忆账本「记忆」页与整理会话入口；见 §8 标注）**。日期：2026-12-15。
> 关联：`docs/DESIGN-AGENTS-LAYERED.md`（AGENTS.md / AGENTS.2.md 分层）、`docs/CONFORMANCE.md` §4.5（findings 账本 / triage）、`docs/DESIGN-TASK-SOURCING.md`（用户开处理会话的先例）。

## 1. 问题

agent 需要「跨会话记得」三类东西：现场查不到的事实（为什么这么选、用户拍过什么板）、踩过的坑、硬规则。现状：

- **会话历史**是客观原始库，可按轮读、可按 `query` 全文搜（`ReadSession`），但**散**：没有索引，想「记得」只能靠每轮遍历，代价高且噪声大。
- **findings** 只收「尚未处置、且能分派到某个可改进对象」的问题，是工单不是记忆；「这个项目为什么用 Fill 不用 Auto」没有合法入口。
- **AGENTS.md / AGENTS.2.md** 是已核准的长期记忆，但写入靠人手改，没有从会话/账本沉淀下来的通路。
- 会话历史可被用户删除（这是**特性**：用户拥有记忆边界的决定权），删掉后就没有任何指向它的线索。

目标：不加 memory.md、不加数据库，用现有三件设施组成一套有索引、可深挖、有老化、有质量门、用户可清除的记忆体系。

**非目标**：

- 不新建独立记忆文件或存储。
- 不改变 findings 现有 F-/V-/S- 的语义与分诊流程（只新增一类 M-）。
- 不让 agent 每轮例行检索记忆；只在触发点查。
- 不做宿主的自动摘要/自动 gc：一切写入与淘汰由工具调用或用户操作驱动。

## 2. 三层结构

| 层 | 载体 | 角色 | 谁写 | 老化 |
|---|---|---|---|---|
| 原始真相 | 会话历史 `chats/*.json` + `lineage.json` | 客观事实，不接纳蒸馏内容 | 宿主逐轮落盘 | 用户删除会话；孤儿文件由 `ChatHistory.PruneOrphans` 清 |
| 索引层 | `findings.jsonl` 的 **M- 记忆类**（新增）+ 既有 F-/V-/S- | 可寻址的记忆条目；摘要给 agent 看，`evidence` 指回会话/文件/行号 | agent 经 `RecordFinding`（`memory=true`）或整理会话批量写 | 用户标过期为 `expired`；`dropped` 由清理回收 |
| 核准层 | `AGENTS.md`（每轮注入）→ `AGENTS.2.md`（按 §N 取） | 硬规则与已反复印证、值得每轮都载的结论 | 整理会话经 TargetCentricSession / 编辑面；改内容即新 PromptCatalog 特征 | 定期 review（§6.3） |

原则一句话：**会话是客观事实，M- 是索引，AGENTS 是定稿。** 索引条目自含可读，`evidence` 只是「想深挖时的入口」；会话被删 → 索引仍在，深挖会客观返回查不到（见 §5.4）。

## 3. 记忆类（M-）的筛选原则

落账准入四问，**任一不过不记**：

1. **当前现场能恢复吗？** 读代码/配置/文档就能得 → 不记。可重推导的事实会随代码变旧，是负资产。
2. **有该被改变的对象吗？** 有待修/待派单/待核验 → 走 F-/V-/S-。M- 没有 target，不进 harness/source 分诊。
3. **一句话自含吗？** 摘要本身不依赖翻会话就能用。写成「见会话 X」的不算 M-：要么改成结论，要么别记。
4. **将来谁会因为不知道它而做错/多走弯路？** 说不出具体场景 → 不记。

附加边界：**硬规则（不知道就必然做错）不进 M-，进 AGENTS.md / AGENTS.2.md**。M- 是候选池：被反复印证或用户确认的，整理会话提升进 AGENTS.2；被推翻的标 `expired`。

| 内容 | 归宿 |
|---|---|
| 「用户拍板 AntdUI 表统一 Fill，缺省 Auto 不改」 | M-（决策 + 理由） |
| 「LedgerForm 深色页签条留浅灰」 | F-（有可修对象） |
| 「项目用 AntdUI 2.4.21」 | 不记（读 csproj 就有） |
| 「UI 线程禁止 .GetAwaiter().GetResult()」 | AGENTS（硬规则） |
| 「上次构建失败是文件锁，杀掉进程即可」 | M-，若已进 AGENTS.2 则不再单记 |

## 4. 数据契约

### 4.1 `findings.jsonl` 增字段（向后兼容）

```json
{"id":"M-1a2b3c4d","at":"...","kindClass":"memory","memory":true,
 "topic":"ui-antdui","summary":"...","evidence":"session:<sessionId>#turn3 或 文件:行号",
 "suggestion":"适用场景 / 怎么用", "source":"loop|worker|user", "status":"active"}
```

- `id` 前缀 `M-`（`FindingsLog.Append` 现在按 `security`→`S-`、`regression`→`V-`、其余 `F-` 选前缀，`src/OpenLoop.Core/Store/Findings.cs:128-132`；新增 `memory`→`M-` 同构）。**读取端靠 `memory=true` 判类型，不认前缀**（与 `CONFORMANCE.md:138` 的既定口径一致）。
- `topic`：可选、短标签（kebab-case），摘要工具按它分组/过滤；不建议枚举，先自由文本。
- `status`：不进 `triage.jsonl` 的 sticky 状态机也行——M- 的处置只有两类：`active`（默认）与 `expired`。为统一查找与账本筛选，仍写 `triage.jsonl`：新增状态常量 `FindingTriage.Expired = "expired"`，`MarkFindingTool.Statuses` 增设（`src/OpenLoop.Core/Tools/Builtin/MarkFindingTool.cs:20-24`）。`expired` 只影响摘要纳入，**不删记录**；`LedgerCleanup` 维持现状（只回收 `dropped`）。
- 与其它三类互斥：`memory=true` 的条目**不进** `OpenEntries`（`FindingTriage.IsFinding` 增加 `!entry.Finding.Memory` 的条件，`src/OpenLoop.Core/Store/FindingTriage.cs:299-300`），因此不进「未分诊」栏、不参与 harness/source 分诊与派单。

### 4.2 `triage.jsonl`

复用现有行形状，新增 `status:"expired"` 取值，不改字段。状态流转：`active`(=open，未处置) → `expired`（用户手动驳回或整理会话判定失效）→ 可回 `open`（恢复）。用户手动过期在账本页右键操作，`by:"user"`。

## 5. 读取：摘要工具（宿主生成，不落盘）

新增只读工具（暂名 `Recall`，挂在 `ToolRegistry.cs` 的 Loop/Worker 共用区；`ToolRegistry.cs:81-94` 的 Loop 证据组与 `WorkerSessionService.cs:229-238` 的 Worker 扩展位同构）：

参数：`category`（`memory|finding|security|verify|all`，默认 `memory`）、可选 `topic` / `query` 关键字、`limit`（默认 30）。

- 输出每行：`id · 状态 · topic · 摘要`，单行截断到固定宽度（如 160 字符）。只列**纳入摘要**的条目：
  - `memory=true`：active 全部；`expired` 不列。
  - F-：`done` 列（已修但坑仍在），`dropped`/`expired` 不列。
  - V-：默认不列，仅 `category=verify` 时列未完成（非 verified/dropped）的。
  - S-：仅 `category=security` 时列。
- 头部一行写「命中 N 条（只列摘要；要看原文用 ReadEvidence(query=id)；要挖证据里指回的会话用 ReadSession(session=…, query=…)）」。
- **不落盘、不缓存**：每次调用时从 `findings.jsonl` 现算，读的是同一份账本。
- 不替代 `ReadEvidence`：摘要给候选，深挖仍是 `ReadEvidence(query=<id>)` 与 `ReadSession`。

### 5.1 深挖路径

`Recall` 命中 → `ReadEvidence(path="loop/findings.jsonl", query=<id>)` 取原文 → 原文 `evidence` 若是 `session:<id>#turnN`：`ReadSession(session=<id>, query=<关键字>)` 按轮查，必要时沿 `SessionLineage`（`src/OpenLoop.Service/Storage/SessionLineage.cs:77-80`）看衍生关系。会话已被用户删除 → `ReadSession` 返回「没有找到会话 / 无轮次」时，**如实告诉用户查不到**（索引仍在，真相已不可得），不改写索引、不猜。

## 6. 写入与整理

### 6.1 触发点引导（提示词）

放 `ConditionalPrompts`（`src/OpenLoop.Service/Worker/ConditionalPrompts.cs`，Worker / Loop 共用，`WorkerSessionService.cs:432`、`LoopSessionHost.Run.cs:894`），随「记忆」开关注入。**不写「每轮先查」**，只写触发点：

- 现场与已知约定矛盾（「代码为什么这么写」「上次不是这么说的」）→ `Recall(category="memory")`；
- 准备改一处看似多余的写法、或第二次撞上同一个失败 → `Recall(query=<关键字>)`；
- 用户说出「以后都这样 / 这次算了 / 别再」这类判定 → 既是 M- 候选，也可能是 `reviews.jsonl` 的判定；
- 要往 AGENTS.md / AGENTS.2.md 加东西前先 `Recall` 去重；
- 收尾前自问：本轮有没有「值得将来想起」的东西 → `RecordFinding(memory=true)`。

显式反例：**不要每轮开头例行查一遍**；摘要没有命中就停，不深挖。

### 6.2 整理会话（用户驱动）

模仿记忆账本「启动分诊 / 处理源码 findings」的起会话路径（`src/OpenLoop.App/LedgerForm.cs:1890-1895` 的 `StartSession` → `MainForm.OpenLedgerSession` / `OpenWorkerSession`，`MainForm.cs:3004-3033`）。入口在账本/设置页的「记忆」页：

- 用户给一个**课题**（可选，自由文本）+ 可选的筛选（时间范围 / 会话数上限 / topic）。点「整理记忆」→ 宿主拼一条**宿主消息**（不冒充用户输入，走 `PostNotice` / `view.Post(prompt, "host")` 两条既有通道）→ 开一个该工作区的会话（OpenLoop 自身工作区=Loop 会话，其它项目=Worker 会话）。
- **会话启动后，即使没有用户指导，宿主提示本身就指导它按默认流程做整理**：枚举候选会话 → `ReadSession` 按轮抽样/按 `query` 定位 → 按 §3 四问筛 → 写 M- → 去重 → 顺便整理 AGENTS.md / AGENTS.2.md（§6.3）。
- 用户课题存在时：提示词把课题放在默认流程最前面，会话按课题定向提取，流程不变。

宿主提示的骨架（写进 `BuildMemoryPrompt`，与 `LedgerForm.BuildTriagePrompt` 同构）：

1. 候选来源：本工作区近期会话（`ReadSession` 不给 session 列清单），或用户课题指定的会话/关键词。
2. 逐条筛：§3 四问；不合格的不写。
3. 查重：先 `Recall(category="all")` 拿现有摘要；已有相同/近似条目的，**不新写**：要么用 `MarkFinding` 更新（note 填新证据）、要么跳过。同一事实只留一条 M-。
4. 写入：`RecordFinding(memory=true, topic=…, summary=…, evidence=…, suggestion=…)`。
5. 淘汰：合并/被推翻的旧条目 `MarkFinding(id, status="expired", note=…)`；不确定的**保留**，不改状态。
6. 整理 AGENTS（见 §6.3）：按宿主编进提示词里的分层规则直接对 AGENTS.md 分层（直配模式落盘登记；评测模式落候选包）。
7. 收尾：回复里列出新增/过期/合并的 id 与理由，别只报「已完成」。

### 6.3 纳入 AGENTS.md / AGENTS.2.md 的整理（宿主提示里编码分层规则）

整理会话的宿主提示词**自带完整的分层规则**（即 `docs/DESIGN-AGENTS-LAYERED.md` §2–§3 的判据与文件规范），它不只提建议，而是**直接对 AGENTS.md 做分层**：

- 宿主提示里写死的规则：
  1. 判据只有一条：**「这个会话不知道它就一定做错吗？」** 是 → 留在 `AGENTS.md`（原则层，守 8000 字符目标）；否 → 挪进同目录 `AGENTS.2.md`（细则层，不注入、按需 `ReadFile(pattern="§N")` 读）。
  2. `AGENTS.md` 里每条细则的位置只留一句 `§N` 指针；正文在 `AGENTS.2.md` 对应章节。
  3. `AGENTS.2.md` 一章一主题、一条一行；`§N` 是序号：插入、删除、调整顺序后按顺序重排（连续无空洞），**同一次改动必须把 `AGENTS.md` 里全部 `§N` 引用一起改对**（改完用 `grep -o '§[0-9]*' AGENTS.md` 回查）。
  4. 编码 UTF-8 无 BOM、行尾 CRLF，与仓库其它 Markdown 一致。
  5. 哪些条目该留、该下沉、该删，与 §3 四问同源：过时（代码现状矛盾）→ 改写或删；硬规则 → 原则层；操作细节/参数/坑 → 细则层。
- 整理会话的动作顺序：
  1. 读 `AGENTS.md` 与 `AGENTS.2.md`（工作区根，不在 `.openloop` 下，ReadFile 可达）。
  2. 把 M- 里「反复出现 / 被用户确认 / 属于硬规则」的条目并入 AGENTS；同时把 `AGENTS.md` 里已经膨胀的细则**下沉**到 `AGENTS.2.md`（分层不是只增：每次整理都把原则层压回 8000 字符目标以内）。
  3. 按上面的规则改文件：原则层与细则层同一次改完，`§N` 引用一致。
  4. 收尾：回复里列出新增/下沉/改写/删除的条目与理由。
- 落盘路径与生效方式（照 `PromptCatalog` 现有机制，`src/OpenLoop.Core/Store/PromptCatalog.cs`）：
  - **直配模式**（`HarnessMode` 非 eval）：直接写 `AGENTS.md` / `AGENTS.2.md` 后走 `PromptCatalog.SyncAgents` / `SyncAgentsNotes` 登记特征（改内容即新 id，激活即生效）。
  - **评测模式**（eval）：写 `.openloop/eval/candidates/pending/agents.md` / `agents2.md`，由候选包过 Gate 后 `CommitPending` 覆盖正式文件；整理会话**不**改正式文件。
  - 依赖：`PromptCatalog` 的 `agents2` 接入（`PendingKinds` / `OverlayPending` / `CommitPending` / `SyncAgentsNotes`）目前是 `DESIGN-AGENTS-LAYERED.md` §5 列的「待做」；本设计的前提是那一步先落地（`PendingKinds` 的 `new[] { SystemKind, AgentsKind }` 处补 `AgentsNotesKind`，`SessionView.cs:969` 的 `SyncAgents` 旁补 `SyncAgentsNotes`）。

### 6.4 去重规则（会话内 + 跨运行）

- 表：`summary` 归一化（去空白、小写）后与现有 M- 摘要精确/高相似即视为重复 → 跳过并记一条 note。
- 近似判定先做最简：同 `topic` 且共享 ≥2 个显著中文/英文词（如 4 字以上词元），或用户课题下人工确认。不要为此引入嵌入/向量库。
- 重复时优先**更新旧条目证据**（`MarkFinding` note = 新 evidence），而不是新写。

### 6.5 老化（用户驱动）

- 用户手动：账本页 M- 栏右键「标记过期」→ `MarkFinding(id, status="expired")`；「恢复」→ `status="open"`。
- 整理会话提出、用户确认后过期（§6.2 第 5 步）。
- 不做自动 TTL：`Recall` 的纳入条件本身就是「状态 ≠ expired/dropped」，不需要时钟。
- 过期只从摘要里消失；原文和证据仍在账本里，仍可 `ReadEvidence` 查到（「不再是我推荐的记忆」≠「没发生过」）。

## 7. 开关与配置

- `AppSettings` 增 `MemorySystem`（bool，默认 false 或 true 由实现时定；建议与 `EnableFindings` 同款默认 true）与子开关：`AutoExtractMemory`（是否注入 §6.1 提示与 `RecordFinding(memory=true)` 参数）、`MemoryOrganize`（是否允许起整理会话；关闭时记忆页按钮禁用）。落 `WorkspaceSettings` 覆盖（`WorkspaceSettings.cs:36-49` 同款 nullable bool + `Apply` 合并）。
- 「记忆」页（新增）：开关三项 + 「整理记忆」按钮 + 当前 M- 摘要列表（可跳账本）+ 过期筛选（含 `expired`）。对照 `LedgerForm` 右键「清理已处理」与设置页「账本」页的写法。
- 关闭 `EnableFindings` 时 `RecordFinding` 整组工具消失（`WorkerSessionService.cs:236-238`）；`MemorySystem` 从属于它：记账关闭则记忆类 M- 也不可写，`Recall` 仍可读（只读工具不依赖写入）。

## 8. 改动落点（实现时）

| 文件 | 改动 |
|---|---|
| `src/OpenLoop.Core/Store/Findings.cs` | `FindingRecord.Memory`、`Memory`→`M-` 前缀、`Append(..., memory: false, topic: null)` |
| `src/OpenLoop.Core/Store/FindingTriage.cs` | `Expired` 常量；`IsFinding` 排除 memory |
| `src/OpenLoop.Core/Tools/Builtin/RecordFindingTool.cs` | `memory` 参数（Bool）、`topic`；描述补口径 |
| `src/OpenLoop.Core/Tools/Builtin/MarkFindingTool.cs` | `Statuses` 加 `expired` |
| `src/OpenLoop.Core/Tools/Builtin/RecallTool.cs` | 新只读摘要工具 + 注册 `ToolRegistry.cs` |
| `src/OpenLoop.Service/Worker/ConditionalPrompts.cs` | 记忆触发点一节（随开关） |
| `src/OpenLoop.Service/Config/AppSettings.cs` / `WorkspaceSettings.cs` | 开关与覆盖 |
| `src/OpenLoop.App/LedgerForm.cs` ← 或新增记忆页 | 「整理记忆」入口、`BuildMemoryPrompt`、M- 栏/筛选/过期 |
| `docs/CONFORMANCE.md` §2/§4.5 | 词表增 `M-` 记忆类、`expired` 状态；§4.5 数据契约 |
| `docs/DESIGN-AGENTS-LAYERED.md` §4 | M-→AGENTS 的提升路径（review）；§5 的 `agents2` PromptCatalog 接入（`SyncAgentsNotes` / `PendingKinds` / `CommitPending`）作为本设计前置 |

## 9. 被否方案

- **每轮例行 `Recall` / 遍历会话历史**：噪声 + 上下文成本高，且让「查记忆」退化成背景噪音。只保留触发点。
- **独立 memory.md / 向量库 / SQLite**：多一个存储面，且脱离账本的状态机、审计与清理机制；`findings.jsonl` 已够（单文件、append-only、跨进程锁、用户可读）。
- **自动 TTL 老化**：时钟驱动会把「半年没提但仍对」的规则删掉；改为状态驱动（`expired`），摘要纳入时过滤。
- **让 Worker/壳自动摘要会话写 M-**：无用户节奏、无质量门，噪声源头。写入只经 `<agent>` 的 `RecordFinding` 或用户点的整理会话。
- **整理会话直接改 `AGENTS.md`（不经任何分流）**：必须按 §6.3 的分层规则改——原则层与细则层同一次改完，`§N` 引用一致；评测模式下只落候选包过 Gate。
- **让 M- 参与 harness/source 分诊**：它不是待办，进分诊会给 `OpenEntries`/派单制造假任务。

## 10. 未决

- `Recall` 的确切工具名与 `category` 取值（与 Settings 文案、本地化 `Localization.T` 对齐）。
- 整理会话的默认候选范围（最近 N 天？最近 N 个会话？全量？）与上限，由实现时与用法观察后定。
- AGENTS.2 的 review 周期/触发（人工触发即可，先不做定时）。
- `MemorySystem` 全局默认值（true/false）与 Bot 模式下是否可见（Bot 不处置，只读摘要不冲突）。
