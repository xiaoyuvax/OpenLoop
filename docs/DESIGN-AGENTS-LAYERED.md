# 分层约定文件（AGENTS.md / AGENTS.2.md）设计

> 状态：**文件分层已落地（2026-12-12），harness 接入待实现**。本文记分层约定、文件规范与演进接入方式；实现在 `src/OpenLoop.Core/Store/PromptCatalog.cs`。
> 关联：`charter.md` §1（Harness 七类）、`docs/CONFORMANCE.md` §2（文件名规范）、`AGENTS.md`（原则层本体）。

## 1. 解决的问题

`AGENTS.md` 每轮注入系统提示词，是 agent 的长期记忆与行为约束载体。它有一个硬上限：`AgentsInstructions.MaxChars = 32000`（合并全局与项目两份之后，超出直接截断，见 `AgentsInstructions.cs:11,24-25`）。

实际使用中必然撞上这个上限——长期沉淀的踩坑记录、命令细节、组件约定越写越多，2026-12-12 实测本仓库的 `AGENTS.md` 已达 35445 字符，**注入时已在被截断**（系统提示词里出现「（AGENTS.md 过长，已截断）」，末尾内容对 agent 静默丢失）。

两条路都不可接受：

- 继续膨胀 → 超出上限被截断，末尾内容静默丢失；且每轮都占用每个会话的上下文预算。
- 一味精简 → 长期记忆无处安放，细节被删掉后同类问题反复踩。

## 2. 分层：三层，按「每轮是否必读」切分

| 层 | 文件 | 是否注入 | 放什么 | 体量目标 |
|---|---|---|---|---|
| 原则层 | `AGENTS.md` | **每轮注入** | 角色与边界、判断口径、红线、唯一对齐原则、跨文件指针 | 保持在 8000 字符以内 |
| 细则层 | `AGENTS.2.md` | **不注入**，按需 `ReadFile` | 操作步骤、参数取值、API 契约、组件/工具细节、易踩的坑 | 不限，一条一行 |
| 专题层 | `docs/IMPLEMENTATION.md`、`docs/DESIGN-*.md`、`docs/PLAN-*.md` | 不注入 | 实现说明、设计决策、验收记录、历史沿革 | 不限 |

分层判据只有一条：**「这个会话不知道它就一定做错吗？」** 是 → 原则层；否 → 细则层或专题层。

原则层里的每一条指向细则时都给出章节号（`AGENTS.2.md` §N）或文档指针，agent 需要细节时按指针检索，不把细节搬回来。

## 3. `AGENTS.2.md` 文件规范

- **文件名固定为 `AGENTS.2.md`**（与 `AGENTS.md` 同目录）。这个名单是跨实现约定，写在 `docs/CONFORMANCE.md` §2。
- **不做自动注入**：注入只认 `AGENTS.md` / `agents.md` / `Agents.md`（`AgentsInstructions.cs:40`），`AGENTS.2.md` 不在其中，保证它不占每轮上下文。
- **写入规则写进 `AGENTS.md` 本体**：`AGENTS.md` 末尾「文档分工」节有一条面向 agent 的写前判据（「这个会话不知道它就一定做错吗？」）：是 → 原则层；否 → 写进 `AGENTS.2.md` 并在 `AGENTS.md` 补 `§N` 指针；同一次改动两边一起完成。这条规则本身必须留在注入层，否则 agent 在后续会话里不知道要往下沉。
- **一条一行**：每个要点独占一行，行内可以写长。便于 `ReadFile(pattern="§7")` 定向命中，不必整篇读。
- **章节号 `§N` 是序号，不是 ID**：插入、删除、调整顺序后按顺序重排（`§1`–`§N` 连续无空洞）；条目内容也可随意增删改。唯一硬约束是**同一次改动必须把 `AGENTS.md` 里全部 `§N` 引用一起改对**，不留指向旧编号的指针；提交前用 `grep -o '§[0-9]*' AGENTS.md` 回查。
- **每章一个主题**：章节标题写清适用范围（如「§11 UI 规则（AntdUI / DPI / 聊天区）」），让 agent 只看标题就能判断该不该读。
- 编码 UTF-8 无 BOM、行尾 CRLF，与仓库其它 Markdown 一致。

## 4. 与 harness 演进的关系

`AGENTS.2.md` 是**工作区级的 Prompt 类 harness 对象**，与系统提示词模板、`AGENTS.md` 并列，参与演进：

- 特征：账本 `kind=prompt`，id 前缀 `prompt.agents2.`（`AGENTS.md` 是 `prompt.agents.`，系统提示词模板是 `prompt.template.`），id 带内容 sha8，改内容即新 id。
- `direct` 模式（`HarnessMode`，`loop/harness.json`）：文件改了下个会话直接生效，与 `AGENTS.md` 同一套 `SyncAgents` 路径。
- `eval` 模式：改动先进候选包 `.openloop/eval/candidates/pending/agents2.md`，演进时与其它候选提示词一起叠到候选激活集上过考核题，**严格更好才 `CommitPending` 覆盖正式文件**；未采纳前正式文件与当前激活集都不变。
- 判据与 `AGENTS.md` 相同：**采纳的是「形态」**——细则怎么组织、哪些内容留在原则层、哪些下沉，都可以作为候选被 A/B 比较。

## 5. 实现状态与待做

**已落地**：

- `AGENTS.md` 已按原则/细则分层重写（77 行 / 5451 字符），细则在 `AGENTS.2.md`（199 行 / 24664 字符）。
- `AgentsInstructions.Load` 不读 `AGENTS.2.md`——这是分层生效的前提，无需改动。

**待做（harness 接入，未实现）**：

1. `PromptCatalog` 增第三类：`AgentsNotesKind = "agents2"`、`AgentsNotesFeaturePrefix = "prompt.agents2."`、`AgentsNotesPath(workspace)`（= `<workspace>/AGENTS.2.md`）、`SyncAgentsNotes` / `ResolveAgentsNotes`；把现有 `kind == AgentsKind` 的三元分支改为按 kind 查表（路径 / 特征前缀 / 名称 / 播种默认）。
2. `PendingKinds` 与 `OverlayPending` 的 kind 遍历加 `agents2`；候选文件名 `agents2.md`。
3. `CommitPending` 覆盖回 `<workspace>/AGENTS.2.md`。
4. Harness 页把 `AGENTS.2.md` 作为一个可编辑提示词对象列出（`HarnessView.cs:174` 的显示名映射加一项）；目标编辑器入口复用现有 `TargetSpec.Agents()` 模式，新增 `TargetSpec.AgentsNotes()`。
5. 单测：登记 → 激活 → 改内容换 id → eval 候选包不污染正式文件 → 采纳后覆盖。

## 6. 不做的

- 不做 `AGENTS.3.md` 以上的多级分层：两级（必读 / 按需）足够，再分层会变成路径迷宫，agent 判断该读哪层的成本超过收益。
- 不把 `AGENTS.2.md` 拆成目录/多文件：单文件才能保证「按章节号定位」这一个简单约定成立。
- 不在注入时自动摘要 `AGENTS.2.md` 的标题：那等于又给每轮加内容，与分层目的相反。
