# 设计：内建 Token 节省（骨架阅读 + 工具输出压缩）

> 借鉴 [context-mode](https://github.com/mksglu/context-mode) 与 [headroom](https://github.com/headroomlabs-ai/headroom) 的核心思想，**内建到 OpenLoop 引擎**，不引入外部 MCP 服务、不增加 Node/Python 等运行时依赖。
> 状态：已实施（阶段 0+1+2；见 §10 与代码的对照）。日期：2026-11-30。

## 1. 背景与目标

- 外部两个项目解决的问题：**大文件/大工具输出全文进入模型上下文，烧掉大量 token**。
  - context-mode：用钩子把大输出挡在上下文外，全文本地索引（SQLite FTS5），只回相关片段；外加 Code Mode（写脚本本地处理，只把结果拿回来）。
  - headroom：每次 LLM 调用前按内容类型压缩消息历史（JSON/日志/diff/搜索结构），压缩可逆（CCR 存储），需要时可还原原文。
- 两者都要装伴随的 MCP 服务与运行时（Node 24 / Python），使宿主应用臃肿。
- OpenLoop 目标：**只取其核心，内建为引擎行为**；把「无差别截断」升级为「截断前先骨架化 + 按需取回」，把「整体模型摘要」升级为「按类型可逆压缩」。

## 2. 调研结论

### 2.1 context-mode 核心

- 钩子是闸门：`PreToolUse` 对 Read 超阈值 deny（附尺寸与替代路径）；`PostToolUse` 对执行后才知道大小的输出（Bash 等）分块、全文索引、回填最佳匹配块 + 检索提示。
- MCP 工具是绕行路：`ctx_execute`（Code Mode，脚本沙箱执行、只回 print 结果）、`ctx_search`（FTS5 检索，session/worktree/project 三档）、`ctx_index` 等。
- 数据库按项目一份 `context.db`（WAL + busy timeout），journal 行 + 内容行（FTS5）。
- 实测：8.9KB-60KB 输出回填 152-190 字符，答案正确率 16/16；小任务固定加约 2000 token 提示词成本。

### 2.2 headroom 核心

- 请求层管道：CacheAligner（缓存对齐，默认关）→ ContentRouter（检测类型）→ 各类型压缩器。
- 按类型抽提（保留什么 / 压掉什么）：

| 类型 | 保留 | 压掉 | 典型节省 |
|---|---|---|---|
| JSON 数组 | 错误、离群、首尾元素 | 中间重复元素（折叠成统计） | 26-54%（重复数组更高） |
| 日志 | ERROR/异常、时间戳、首尾 | 中间重复 INFO 行 | 85-95% |
| 搜索结构 `file:line:content` | 匹配行 | 无关行 | 80-95% |
| diff | 各文件首尾上下文、hunk 数限制 | 中间大段 | 60-80% |
| 配置 YAML/TOML/INI | 结构化键 | 注释、空行 | 40-70% |
| 源码 | **passthrough 不压缩**（库路径默认） | — | 基本无 |
| 散文 | 不压（收益小） | — | 基本无 |

- **可逆**：压缩产物存 CCR store（按哈希），`headroom_retrieve` 可还原原文——「骨架进上下文，原文按需取回」。
- 形态：库 / HTTP 代理 / MCP / `wrap`。

### 2.3 OpenLoop 现状与差距

已有基础机制：
- `IToolHook`（`src/OpenLoop.Core/Tools/IToolHook.cs`）：`BeforeAsync` 可 deny/换参数、`AfterAsync` 可替换回填文本；`ProcessToolHook` 是常驻子进程、崩了摘掉不影响会话。**context-mode 的钩子半边现成**。
- 钳制：`ToolText.Clip`（2000 行/51200 字节）、`GrepTool` 上限 200 条（每行 200 字符）——无差别截断，不是「索引 + 相关片段」。
- 去重：`HistoryPruner`（`src/OpenLoop.Core/Agent/HistoryPruner.cs:79`）按 SHA256 把重复工具结果换成指针——离线跑（空闲/换模型），只覆盖会话内重复。
- 压缩：`CompressionStep`（`src/OpenLoop.Core/Agent/StateMachine/AgentSteps.cs:49`）在上下文占比达 `policy.CompressAt` 时把中间消息换成**模型摘要**——整体级、不可逆、不可检索；判阈值优先用上游实测 `LastPromptTokens`，本地估算只作后备。
- token 估算：`AgentContext.EstimateTokens`（`src/OpenLoop.Core/Agent/AgentContext.cs:71`）——度量与阶段 2 判断「压不动」都用它。
- 真实窗口学习：`LearnedContextLimit`（`src/OpenLoop.Core/Agent/LearnedContextLimit.cs`）从「上下文超限」错误文案里学回模型的真实窗口，只降不升，落盘在 `%APPDATA%\OpenLoop\runtime\context-learned.json`；`EstimateTokens` 只是估算，真实窗口撞过一次才知道。

差距：缺「截断前先骨架化 + 按需取回（可逆）」与「按内容类型的可逆压缩」。

## 3. 设计原则（已敲定的决策）

1. **不引入外部进程/运行时**：全部内建在 OpenLoop.Core / Service，无 Node、无 Python、无 SQLite 依赖（阶段 0/1/2 用内存字典 + 缓存文件；SQLite 检索留到实测证明是瓶颈再说）。
2. **ReadFile 大文件不走 hook deny + 新工具**：文件大小**调用前可知**，直接在工具内决策（骨架式返回）；不 deny、不教模型新工具名、不加往返。hook deny 只适合「执行后才知道大小」的工具（Shell/Grep/WebFetch）——context-mode 自己也不对 Bash 做大小 deny。
3. **不需要 hash 标记机制**：ReadFile 骨架化后，大文件全文从未进过上下文，「重复发送相同全文」在首次读这层就消失；残留的中等文件重复读由现有 `HistoryPruner` 覆盖。`FileCacheStore` 的内存键仍含哈希/mtime（判变用），但不是为去重设计。
4. **Code Mode 已有执行骨架（ShellTool）**：不新开沙箱 MCP；补的是提示词引导（先脚本聚合、再定向阅读）与 ShellTool 超时/整树 kill 安全确认。
5. **可逆还原只走已有 ReadFile**：收编的原文落 `.openloop/tmp/cache/`，模型用 ReadFile 带 offset 读该文件取片段——不新增 `ReadCached` 工具、不新增 `retrieve` 等价物。
6. **骨架/哈希缓存纯内存**（进程级 LRU，不落盘）；**收编的完整输出落盘**（还原的载体，跨进程/重启可还原）。只读工具不写盘（符合「读写分离」）。
7. **Worker 与 Loop 两侧对齐**：内建钩子挂在 `WorkerSessionService.cs`（`hooks:` 注入）与 `LoopSessionHost.Run.cs` 的同一位置，天然一致（`src/OpenLoop.Service/Worker/WorkerSessionService.cs:288`、`src/OpenLoop.Service/Loop/LoopSessionHost.Run.cs:874`）。

## 4. 功能设计

### 4.1 ReadFile 工具强化（设置开关 1）

`ReadFileTool`（`src/OpenLoop.Core/Tools/Builtin/ReadFileTool.cs`）内建改造：

- **读入后按行数判断**（解码结果进 `FileCacheStore`，再读不重复解码）：超阈值（`SkeletonLineThreshold` = 800 行）进入「骨架模式」。
- **骨架内容**（按内容类型路由，同 4.2 的类型路由表）：
  - 头部 N 行 + 尾部 N 行；
  - 结构行：代码找 `class/method/interface/#region`、markdown 找标题行、JSON 列顶层键路径、其余每 50 行采样 1 行带行号；
  - 返回末尾注明 `（共 N 行，用 offset=<n> 指定要读的行段）`。
- **新增 `pattern` 参数（正则，可选）**：给 `pattern` 时进入「定向骨架」——
  - 命中行及其 ±3 行上下文优先占骨架预算（默认上下文 3 行，`limit` 在 pattern 模式下表示「命中片段上下文各取几行」）；
  - 返回列出全部命中行号（`命中 12 处：第 45,87,210,… 行；用 offset=45 读该片段`）；
  - 无命中照常骨架并注明 `pattern 无命中`；
  - 正则无效报错与 GrepTool 同文案；`pattern` 与 `offset` 同时给时以 pattern 模式为准。
- **内存缓存**：key = 工作区 + 绝对路径 + mtime/size；命中直接给骨架，不重复读盘解码；LRU + 上限（64MB）。key 含 mtime/size，写工具改过文件就自动不命中，不需要显式失效。
- **与 Grep 的分工**：Grep 多文件扫描只回匹配行；ReadFile+pattern 单文件定向、回「全文形状 + 关键片段」，省去「Grep 拿行号 → 拼 offset 再读」的往返。

### 4.2 工具输出压缩（设置开关 2）

- **AfterAsync 收编**（阶段 1b，内建 `IToolHook`，只对执行后才知道大小的工具）：
  - 前置条件：工具要把未截断的输出交上来。Shell 在开启压缩时保留到 200K 字符（`ShellTool` 传 `CollectRetainChars = 200_000` 给 `ProcessRunner.RunAsync` 的 `retainChars`，`ProcessRunner` 默认 6000），否则收编只能存档已被工具截断的头尾；Grep 仍是 200 条 / 每行 200 字符上限；WebFetch 已自带收编（见下），不经本钩子。
  - Shell/Grep 等输出超阈值（`ToolOutputStore.DefaultCollectBytes` = 4096 字节）时：完整输出写入 `.openloop/tmp/cache/<会话>/out-<ticks>.txt`；
  - 回填 = 首部 + 尾部 + 错误/异常行 + 统计（字节数/行数）+ `（完整输出已存 <路径>，需要更多片段用 ReadFile 读该文件并给 offset）`；
  - 不做 deny（执行前不知大小，deny 无意义）；换过的文本照样过 `ToolText.Clip`（只能收紧不能放宽）。
  - **WebFetch 自带收编**：正文超 4096 字节时自行把全文写缓存、回填头尾+统计+缓存路径，同一 URL 本轮内复用缓存（`src/OpenLoop.Core/Tools/Builtin/WebFetchTool.cs`）。因此 `OutputCompressHook` 跳过 WebFetch，避免二次落盘出「头尾的头尾」并把模型引向退化的第二份文件。
- **TypeCompressor 按类型抽提**（阶段 2，增强 `CompressionStep`）：
  - 一张类型路由表（同 2.2）：JSON 数组统计压缩、日志保错误行、`file:line:content` 搜索结构、diff、配置；源码/散文 passthrough；
  - 压缩产物本身不带可逆标记；可逆性依赖上游 `OutputCompressHook` 已把该输出全文收编落盘，模型要原文按回填里的缓存路径 + offset 读文件（只对已被收编的输出成立，见 §10）。
  - 位置：`AgentSteps.CompressionStep` 入口先调 `TypeCompressStep`（`src/OpenLoop.Core/Agent/StateMachine/AgentSteps.cs:129`）压**全部** tool-result 消息（含最近几条），一条都没压下来才走原模型摘要 `CompressAsync`；判「空转」时用 `EstimateTokens` 要求压后 < 压前 × 0.8。

### 4.3 设置页开关（WinForms「工具」页 + Web 对齐）

`AppSettings` 新增两个 bool（默认开，实施时可调）；`WorkspaceSettings` 另有 `bool?` 同名两个字段用于工作区级覆盖（`null` = 跟随全局，合并时覆盖 `AppSettings`，见 `src/OpenLoop.Service/Config/WorkspaceSettings.cs:47`）：

| 开关 | 设置字段 | 开启的作用（界面说明文案） |
|---|---|---|
| ReadFile 工具强化 | `ReadFileBoost` | 开启后，ReadFile 读取大文件时不再把全文一次性塞进上下文：先返回骨架（结构行 + 头尾 + 关键词命中片段），支持 `pattern` 参数按正则返回相关行段，模型要细节时用同一工具带 `offset` 续读；已读文件缓存在内存，重复读取不重复解码。大文件阅读的 token 消耗显著下降，细节按需取回、不丢失。 |
| 工具输出压缩 | `ToolOutputCompress` | 开启后，Shell/Grep/WebFetch 等的大输出不再原样或简单截断进上下文：全文收编到本地缓存，回填保留首尾/错误行/统计的压缩视图与缓存路径，需要原文用 ReadFile 读缓存文件；历史消息中的高冗余内容（JSON/日志/diff/搜索结构）按类型压缩后进上下文，需要时可还原。JSON/日志等场景可省 60-95% token，普通文本基本无损。 |

接线点：
- WinForms：`SettingsForm.Designer.cs` 的 `_tools` 表格加两行（Label + Switch + Hint）；`SettingsForm.cs` 载入（`_switchX.Checked = _source.X`）与 `Result` 组装。
- Web：`SettingsApiHandler.cs` 的 settings 读写同步加两字段。
- Service：`WorkerSessionService.cs` / `LoopSessionHost.Run.cs` 读 settings（`WorkspaceSettings` 合并后的值），开关决定是否启用 ReadFile 改造与 `OutputCompressHook`（`ToolRegistry` 构造时传 `readFileBoost` 与 `collectOutput`，hook 另挂进 hooks 列表）。挂钩**始终安装**（`enabled` 只决定替不替换），关闭时也按压缩后尺寸记 `Simulated`，设置页据此对比开关效果；WebFetch 自带收编，hook 对它放行。

## 5. 分阶段实施计划

| 阶段 | 内容 | 交付 |
|---|---|---|
| 0 | `FileCacheStore`（纯内存 LRU，key=工作区+路径+mtime/哈希；收编输出落盘 `.openloop/tmp/cache/<会话>/`；写后失效） | 基础缓存层，单测 |
| 1 | 1a ReadFile 骨架 + `pattern` 定向骨架；1b AfterAsync 收编（内建钩子，WebFetch 另行自带收编）；1c 提示词/规则加「先脚本聚合、再定向阅读」引导（落在 `ShellTool.Description` 与 ReadFile 工具描述）；1d 确认 ShellTool 超时 + 整树 kill | 本阶段即见 token 节省 |
| 2 | `TypeCompressor` 按类型抽提（JSON/日志/搜索/diff/配置），增强 CompressionStep，可逆还原走缓存文件 | headroom 核心落地 |
| 3（未实施） | compaction 后从会话 journal 重建状态块（context-mode 的恢复思路） | 长会话恢复增强（当前未做；已做的是 `HistoryOmittedHint` 用 `ReadSession(session="self")` 指引模型读回本会话轮次） |

阶段 0+1+2 已一并实施完成（FileCacheStore / ReadFile 骨架+pattern / 收编钩子 / TypeCompressor 按类型压缩）；阶段 3 未做。

## 6. 文件改动清单（已落盘）

- 新增 `src/OpenLoop.Core/Tools/FileCacheStore.cs`（阶段 0）
- 新增 `src/OpenLoop.Core/Tools/ToolOutputStore.cs`（收编落盘，或并入 FileCacheStore）
- 改 `src/OpenLoop.Core/Tools/Builtin/ReadFileTool.cs`（骨架 + pattern + 缓存）
- 新增 `src/OpenLoop.Core/Tools/OutputCompressHook.cs`（内建 IToolHook，阶段 1b；跳过 WebFetch——它自带的收编在 `ToolOutputStore`/`WebFetchTool.Collect`）
- 改 `src/OpenLoop.Core/Tools/Builtin/WebFetchTool.cs`（自带 4096 字节收编 + 同 URL 缓存复用）
- 改 `src/OpenLoop.Core/Tools/ToolRegistry.cs`（构造传 readFileBoost / collectOutput）
- 新增 `src/OpenLoop.Core/Agent/LearnedContextLimit.cs`（从上下文超限错误学回真实窗口，落盘运行态；配合 `AgentContext` / `AgentSteps.InferenceStep`）
- 新增 `src/OpenLoop.Core/Agent/TypeCompressor.cs`（阶段 2，纯函数）
- 改 `src/OpenLoop.Core/Agent/StateMachine/AgentSteps.cs`（阶段 2 接线）
- 改 `src/OpenLoop.Service/Config/AppSettings.cs`（两个 bool）
- 改 `src/OpenLoop.Service/Config/WorkspaceSettings.cs`（工作区级 bool? 覆盖）
- 改 `src/OpenLoop.App/SettingsForm.cs` + `SettingsForm.Designer.cs`（工具页两开关）
- 改 `src/OpenLoop.Service/Web/SettingsApiHandler.cs`（Web 对齐）
- 改 `src/OpenLoop.Service/Worker/WorkerSessionService.cs` + `src/OpenLoop.Service/Loop/LoopSessionHost.Run.cs`（接线）
- 提示词/规则：1c 引导文案（`SystemPromptBuilder` 或 AGENTS.md）

## 7. 测试计划

- `FileCacheStore`：命中/失效（写后失效、mtime 变化失效）、LRU 逐出、跨实例不共享（进程级）。
- `ReadFileTool`：现有 `ReadLineLimitTellsNextOffsetAndResumes` / `ReadReportsActuallyReturnedLinesWhenCapped` 不回归（不给 pattern 行为不变）；新增——骨架模式触发阈值、pattern 命中片段优先、命中行号列表、无命中提示、正则无效报错、pattern 与 offset 互斥。
- `OutputCompressHook`：阈值内不动、超阈值收编 + 回填首尾/错误行/指针、`ToolText.Clip` 仍生效、钩子异常当放行；WebFetch 走自带的收编路径、钩子跳过它（`tests/OpenLoop.Core.Tests/TypeCompressorTests.cs:209` `OutputCompressHookTests`）。
- `TypeCompressor`：JSON 数组/日志/搜索/diff 各类型抽提保真（错误/离群/首尾保留）、源码/散文 passthrough、收益 < 阈值跳过；配套 `ReadFileBoostTests` 覆盖骨架阈值与 pattern（`tests/OpenLoop.Core.Tests/TypeCompressorTests.cs:12,124`）。
- `ReadSkill` 骨架：超大正文/参考文件返回骨架 + offset 续读并记 `TokenSavingStats`（`tests/OpenLoop.Core.Tests/SkillTests.cs:413,444,461`）。
- 集成：构建 `dotnet build OpenLoop.slnx` + `dotnet test tests\OpenLoop.Core.Tests`；`node --check src\OpenLoop.Service\wwwroot\app.js`（若动 Web）。

## 8. 度量

- **常设探针**：`TokenSavingStats` 写 `.openloop/tmp/cache/token-saving.jsonl`。收编（Shell/Grep 经 `OutputCompressHook`；WebFetch 自收编自记）、ReadFile 骨架/定向、`ReadSkill` 骨架都埋点：开关开记 Applied，收编开关关记 Simulated。设置页「工具」页与 Web 设置页的「刷新统计」按工具聚合展示「实际 / 理论」两组。
- 真实会话对比：同任务开/关两开关，比较 trace 里每次请求的 `TokensIn`（`trace.Request` 已记录；本地估算用 `AgentContext.EstimateTokens`）与总成本。
- 观察 `limit.tool_result` 截断是否被骨架/收编替代。

## 9. 决策记录（已确认）

- `pattern` 参数名（正则，内部按正则处理）。
- 两个开关默认**开**。
- 骨架阈值：>800 行；收编阈值：4096 字节（context-mode 同款，已验证 8.9-60KB 输出回填 152-190 字符且答案正确）。
- 阶段 0+1+2 一并实施（FileCacheStore / ReadFile 骨架+pattern / AfterAsync 收编 / TypeCompressor 按类型压缩）。

## 10. 实施结果（与本文的差异）

- `pattern` 与 `offset` 同时给时按 pattern 处理（`offset` 被忽略）；只给 `offset>1` 时按段续读、不骨架——否则骨架会覆盖续读。
- 骨架结构行：代码 `class/public/.../interface/enum/#region`、markdown 标题、JSON 顶层键（缩进两格的 `"key":` 启发式）、其余每 50 行采样；不做语言级语法解析。
- 阈值是常量（`SkeletonLineThreshold` / `ToolOutputStore.DefaultCollectBytes`），暂未接账本可配。
- 收编只对成功结果生效：失败结果（exit≠0）仍按工具自身 6000 字符头尾回填，状态机不替换失败文本。
- WebFetch 自带收编（4096 字节阈值、全文落盘 + 回填头尾/统计 + 同 URL 本轮缓存复用），`OutputCompressHook` 跳过 WebFetch；Grep 仍是 200 条/每行 200 字符上限，收编的是它返回的文本；Shell 在开关开启时保留到 200K 字符，收编才能拿到完整输出。
- 超过 2MB 的缓存文件 ReadFile 拒读（沿用工具上限），需要更大片段时用 Shell 分段取。
- 类型抽提（`TypeCompressor`）**只对已经收编的输出可逆**：原文落盘的是 `OutputCompressHook`（阈值 4096 字节、且只对成功结果与非 ReadFile/ListDir/ReadSkill/ReadEvidence/WebFetch 工具；WebFetch 自身收编另算）。1KB–4KB 的结果、以及 ReadFile 的结果被类型抽提后原文没有存档，压缩产物里也没有 `原文已存 <路径>` 标记——这部分丢失不可还原（当前接受为有损压缩）。
- `TypeCompressStep` 压的是**全部** tool-result 消息（含最近几条），不是只压中间段；除类型抽提外还有 `TryTrimToolResult` 兜底（≥4096 字符的 tool-result 即使类型压不动也直接截到 4096 字符，`src/OpenLoop.Core/Agent/StateMachine/AgentSteps.cs:155-157`）；抽提后不再复核是否已低于阈值，直接跳过模型摘要（下一轮仍超阈值时会再判一次，最终落到模型摘要）。
- 压缩触发阈值判据优先用上一轮上游实测的 `LastPromptTokens`（`usage.prompt_tokens`），本地 `AgentContext.EstimateTokens` 只作后备与「空转」相对比较（`AgentSteps.cs:59-66`）——本地估算对代码/英文严重偏低，纯用它会漏压。
- 压缩后的界面/模型提示区分两种：有摘要时折叠区展示摘要；没有摘要（中段被确定性丢弃）时 `AgentCompaction.Omitted=true`，宿主追加 `AgentContext.HistoryOmittedHint` 要求模型用 `ReadSession(session="self")` 读回原任务，不要去翻 git 历史（`src/OpenLoop.Core/Agent/AgentCompaction.cs`、`AgentContext.cs:154-167`、`AgentSteps.cs:110-121`）。
- 真实上下文窗口会从「上下文超限」错误文案里学回：`LearnedContextLimit.Learn` 只降不升、落盘 `%APPDATA%\OpenLoop\runtime\context-learned.json`，`Limit(model)` 在压缩判阈值前由 `ModelCatalog.ContextLimit` 一并使用（`src/OpenLoop.Core/Agent/LearnedContextLimit.cs`、`LoopSessionHost.Compact.cs:77`、`WorkerSessionHost.cs:622`）——服务商自报窗口常虚高（免费模型自报 1M、实际 128k）。
- 两个开关除全局 `AppSettings` 外还有工作区级 `WorkspaceSettings.ReadFileBoost/ToolOutputCompress`（`bool?`，未设时继承全局），配置按工作区合并（`src/OpenLoop.Service/Config/WorkspaceSettings.cs:47-48,94-95`）。
- JSON 数组只保留首 3 + 尾 3 项，没有识别「错误/离群」项；配置启发式（5 行以上含 `=`/`:`）对空行多的源码也可能命中，实际只去掉空行与 `#`/`;` 注释行。
- ReadFile 只在真正返回骨架/定向片段时记 `Applied`；开关关闭时记不了 `Simulated`（关闭走原路径，不会为统计白算一份骨架）。
- 旁路（`SideWorkView`）与演进 runner（`AgentTaskRunner`）不读这两个设置：走 `ToolRegistry` 默认值（ReadFile 强化开、收编钩子不挂）。
- `ReadSkill` 与 ReadFile 同口径：正文或参考文件超过 16000 字符、或超过工具结果 2000 行上限时不再静默截断，先给骨架（头部 20 行 + 小标题 + 尾部 10 行，带行号）并标明 `offset` 续读；参考文件清单跟着骨架尾部一起返回。省下的字节记 `TokenSavingStats`（工具名 `ReadSkill`，kind `body-skeleton`/`file-segment` 等），设置页统计里与 ReadFile 并列。
