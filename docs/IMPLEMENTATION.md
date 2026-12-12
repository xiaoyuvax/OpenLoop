# OpenLoop 实施方案

> 状态：M1–M5、双进程化与逐条验收均已落地；本文以 2026-12-12 的 `src/` 实现为准。
> 实现是按里程碑叠加的：下文 §2–§6 保留 M1 当时的计划与目标，§7、§11 记已经补上的部分；凡与实现冲突处，以代码为准。
> 规范见 `charter.md`，语言中性契约见 `docs/CONFORMANCE.md`；双进程现状与逐条验收见 `docs/PLAN-DUAL-PROCESS.md`，版本规则见 `docs/PLAN-VERSION-MANAGEMENT.md`。

---

## 1. 目标与范围

M1 结束时应当有三样东西：

1. `ChatFlow`：独立仓库的 WinForms 对话控件库，零业务依赖，VeniceMan 与 OpenLoop 共用
2. `OpenLoop.Core`：不依赖 UI 的 agent 库（循环、工具、trace、推理边界）
3. `OpenLoop.App`：WinForms 宿主，在真实目录里跑完一次任务，trace 完整落盘

**M1 当时不做**（后续已补，见 §7、§11）：Loop 角色、账本、门禁、更替、任务集、流式输出。
**M1 当时不做但现已实现**：Puppet 接入、多 provider（opencode / dsh / OpenAI 兼容）、跨平台壳、插件与 MCP。当前明确不做见 §9。

---

## 2. 仓库与项目布局

实际解决方案包含以下项目（`OpenLoop.slnx`）：

```
OpenLoop.slnx
├── src/OpenLoop.Core/          net10.0，不依赖 UI
├── src/OpenLoop.Service/       编排、Worker/Loop 宿主、Web/API、版本、存储
├── src/OpenLoop.App/           WinForms 壳（含 WebView2 侧栏）
├── src/OpenLoop.Shell/         跨平台 CLI 壳
├── src/OpenLoop.Shell.Common/  壳共用
├── src/OpenLoop.A/             Worker 可执行文件
├── src/OpenLoop.I/             Loop 可执行文件
├── src/OpenLoop.Assets/        wwwroot / OpenUI / TCF 前端资源
├── src/OpenUI/                 内嵌界面运行时
└── tests/                      Core / Service / App 三个测试工程
```

组件仓库与源码根同级，走 `ProjectReference`：`../ChatFlow`、`../PuppetCore`、`../FastColoredTextBox`；版本与来源登记在 `components.json`（FCTB 当前为 `Vax-FCTB` 2.19.0.233）。安装布局由启动同步克隆到 `<安装根>/src/`，两者等效，路径由 `SourceSync` 解析。

**依赖方向**

```
OpenLoop.A / OpenLoop.I ──▶ OpenLoop.Service ──▶ OpenLoop.Core
                                   │            ──▶ Puppet.Core
OpenLoop.App ──▶ OpenLoop.Service / OpenLoop.Shell.Common ──▶ ChatFlow ──▶ Vax-FCTB
OpenLoop.Shell ──▶ OpenLoop.Service / OpenLoop.Shell.Common
- 版本图（PuppetCore → Service → {A, I, shell}、Core → Service、ChatFlow → shell）与指纹级联见 `docs/PLAN-VERSION-MANAGEMENT.md`。

- `OpenLoop.Core` 不引用 WinForms、不依赖 UI；UI 与编排在 Service / App / Shell。
- `ChatFlow` 不引用 `OpenLoop.Core`，只做对话控件。
- 版本图（PuppetCore → Service → {A, I, shell}、Core → Service、ChatFlow → shell）与指纹级联见 `docs/PLAN-VERSION-MANAGEMENT.md`。
---

## 3. 里程碑与顺序

| 里程碑 | 内容 | 验收 |
|---|---|---|
| **M1a** | 抽取 `ChatFlow` | 独立测试程序能渲染含 markdown / 工具行 / 思考折叠的对话；三个测试文件全绿 |
| **M1b** | 抽取 `OpenLoop.Core` | 库不认识 WinForms / VeniceMan；解析、压缩、重复检测、参数自愈、话术护栏有单测 |
| **M1c** | `OpenLoop.App` 接线 | 真实目录跑完一次任务，`.openloop/traces/` 四件齐全 |
| **M1.5** | VeniceMan 改引用 `ChatFlow` | OpenLoop 跑通之后再动 |

先做 M1a：它是唯一需要改动别处已有代码的部分，越早暴露问题越好。

---

## 4. M1a — 抽取 ChatFlow

### 4.1 搬运清单

| 源（VeniceMan） | 目标 | 处理 |
|---|---|---|
| `Controls\ChatFlowControl.cs`（37 KB） | `ChatFlowControl.cs` | 改命名空间、切主题、去资源 |
| `Controls\ChatMessageRow.cs`（19 KB） | `ChatMessageRow.cs` | 改命名空间、切主题 |
| `Controls\ChatTextStyler.cs`（34 KB） | `ChatTextStyler.cs` | 改命名空间、切主题、去 AttachmentHelper |
| `Models\ChatTurn.cs`（6 KB） | `ChatModels.cs` | 改类型名、并入 ChatMessage |
| （新） | `ChatTheme.cs` | 调色板 + 事件 |
| （新） | `ChatMedia.cs` | 图片扩展名判断 |

三个源文件均为 UTF-8 无 BOM。搬运用逐字节复制，再定点修改，不做编码往返。

### 4.2 四个接缝（已核对，全部在此）

| # | 接缝 | 出现处 | 处理 |
|---|---|---|---|
| 1 | `ThemeMan.CurrentPalette` | 控件 3 处、行 1 处、样式 1 处 | → `ChatTheme.Current` |
| 2 | `ThemeMan.ThemeChanged` | 控件订阅/退订各 1 处 | → `ChatTheme.Changed` |
| 3 | `Venice.Models` | 控件与行（`ChatTurn` 等）、`LlmMessage` | → 库内 `ChatMessage` |
| 4 | `Properties.Resources.arrow_up_color_16xLG` | `ChatFlowControl.cs:708` | **改为 GDI+ 画箭头**，不带资源 |
| 5 | `Venice.Agent.AttachmentHelper.IsImage` | `ChatTextStyler.cs:146` | → `ChatMedia.IsImage` |

### 4.3 `ChatPalette` 的字段

只收被实际用到的成员（已逐处统计）：

```csharp
public sealed class ChatPalette
{
    public Color Back, Fore, ForeDim, Accent, Border, Control, MenuHover;
    public Color InputBack, InputFore;
    public Color ChatFore, ChatThinkingFore;
}
```

语义约定：**`ChatTheme.Current == null` 表示浅色主题，控件回退到原有硬编码颜色。** 这条保留 VeniceMan 现有的双态行为，不新增主题框架。

```csharp
public static class ChatTheme
{
    public static ChatPalette Current { get; private set; }
    public static event Action Changed;
    public static void Set(ChatPalette p) { Current = p; Changed?.Invoke(); }
}
```

### 4.4 库内模型

```csharp
public sealed class ChatMessage
{
    public string Role { get; set; } = "";
    public string Text { get; set; } = "";
    public Dictionary<string, byte[]> Attachments { get; set; }
}
```

`ChatTurn`、`ChatTurnBook`、`SystemMessageWrapper` 原样搬入（`LlmMessage` 换成 `ChatMessage`，`GetMessageText` 简化为 `.Text`）。
`ChatFlowItem`、`ChatFlowItemKind`、`ChatLinkClickedEventArgs` 保持留在 `ChatFlowControl.cs` 内，不移动，减少改动面。

**多模态取舍**：v0 的对话只显示文本；附件（`byte[]`）走 `Attachments`。VeniceMan 接入时把 `LlmMessage` 的文本项拼成 `Text` 即可，适配层不超过 20 行。

### 4.5 测试迁移

| 文件 | 需改 |
|---|---|
| `ChatTextStylerTests.cs` | `Venice.Controls` → `ChatFlow`（`venice.ai` 是测试文本，不动） |
| `ChatThinkingRowTests.cs` | 同上 + `ThemeMan` → `ChatTheme.Set(...)` + `LlmMessage` → `ChatMessage` |
| `ChatLinkClickTests.cs` | 同上 + `Venice.Models` → `ChatFlow` |

保留 `[Collection("ThemeState")]`——静态主题状态不能被并行测试争用。
测试项目需 `Xunit.StaFact`（STA 线程），与 VeniceMan 现有配置一致。

### 4.6 验收

- `dotnet build` 通过（net10.0-windows）
- `dotnet test` 通过（三个文件共 32 个用例）
- 一个临时 WinForms 冒烟程序：塞 5 条消息（含 markdown 代码块、工具行、折叠的思考区），肉眼确认渲染与滚动正常

---

## 5. M1b — 抽取 OpenLoop.Core

### 5.1 模块与文件

```
OpenLoop.Core\
├── Messages\LlmMessage.cs            Role + Content + Attachments
├── Reasoning\
│   ├── IReasoner.cs
│   ├── CompletionResult.cs
│   └── OpenAiCompatibleReasoner.cs
├── Agent\
│   ├── AgentLoop.cs                  移植 + 改造
│   ├── AgentPolicy.cs                新：护栏开关与阈值
│   ├── AgentToolCallParser.cs        原样移植
│   ├── AgentTool.cs                  AgentTool + AgentToolResult
│   ├── AgentArgs.cs                  原样移植
│   ├── AgentStepRecord.cs
│   ├── AgentRunResult.cs
│   ├── StateMachine\                 状态机管线
│   │   ├── AgentState.cs
│   │   ├── AgentRunContext.cs
│   │   ├── AgentStepResult.cs
│   │   ├── AgentEffects.cs
│   │   ├── AgentStateMachine.cs
│   │   └── AgentSteps.cs
│   └── SystemPromptBuilder.cs        新
├── Tools\
│   ├── ITool.cs
│   ├── ToolArgs.cs
│   ├── ToolRegistry.cs
│   ├── WorkspaceScope.cs
│   └── Builtin\
│       ├── ReadFileTool.cs
│       ├── WriteFileTool.cs
│       ├── ListDirTool.cs
│       ├── GrepTool.cs
│       └── ShellTool.cs
└── Trace\
    ├── TraceWriter.cs
    └── TraceRecord.cs
```

### 5.2 关键类型

```csharp
public interface IReasoner
{
    Task<CompletionResult> CompleteAsync(IReadOnlyList<LlmMessage> messages, CancellationToken ct);
}

public sealed class CompletionResult
{
    public string Content { get; init; }
    public decimal? Cost { get; init; }
    public string FinishReason { get; init; }
}
```

```csharp
public interface ITool
{
    string Name { get; }
    string Description { get; }
    string ParamsSchema { get; }
    bool IsReadOnly { get; }
    Task<AgentToolResult> ExecuteAsync(ToolArgs args, CancellationToken ct);
}
```

```csharp
public sealed class AgentPolicy
{
    public int MaxSteps = 0;               // 0 或负数 = 不设上限
    public double CompressAt = 0.8;

    public bool RepeatCallGuard = true;   public int MaxRepeatCalls = 3;
    public bool ExplorationGuard = true;  public int MaxExplorationSteps = 30;
    public bool ClaimGuard = true;
    public bool PromiseGuard = true;
    public bool ArgRepair = true;
    public bool MalformedRetry = true;    public int MaxMalformedRetries = 2;
}
```

**不上 `IGuardrail` 接口**：护栏不可互换，只需独立开关。`AgentPolicy` 本身就是账本词汇表的运行时形态（`guard.repeat_call` → `policy.RepeatCallGuard`）；现已扩展到重复调用、探索/停滞、失败复焦、步数检查点、谎报/承诺、参数自愈、格式重试、连接重试、免费额度与静默自愈等十几个开关，见 `src/OpenLoop.Core/Agent/AgentPolicy.cs`。

**只读由工具声明**（`ITool.IsReadOnly`），不再像 VAgent 那样在循环里硬编码工具名单。

### 5.3 从 VAgent 的映射

| VAgent | 处理 |
|---|---|
| `AgentToolCallParser.cs` | 原样（仅换命名空间） |
| `AgentTool.cs` / `AgentArgs.cs` | 原样 |
| `AgentContext.cs` | 去 `PlatformMan`；上下文上限由参数传入 |
| `AgentLoop.cs` | 拆护栏进 `AgentPolicy`；`LlmMessage` 换库内类型；`FormatDuration` 换库内实现；只读判断改走 `ITool` |
| `AgentOptions` | 丢弃（A/B 通道、确认旁路属 VeniceMan） |
| `AgentPrompts.BaseSystemPrompt` | **不搬**。基础规则改由 `SystemPromptBuilder` 生成通用版本，VeniceMan 的领域规则以后作为规则特征提供 |
| 所有 `*Skills` / `SkillRegistry` | 不搬 |

### 5.4 通用系统提示（`SystemPromptBuilder`）

三段，全部通用，不含领域词汇：

1. 定位：你是一个在文本工作目录里工作的 agent，只能通过工具访问环境
2. 工具清单：`ITool.RenderPrompt()` 逐条
3. 协议与安全：`tool-call:` 单行协议、一轮一工具、不谎报完成、参数按说明修正、步数上限

### 5.5 工具（`ToolRegistry`）

| 工具 | 只读 | 说明 |
|---|---|---|
| `ReadFile` / `ListDir` / `Grep` | 是 | 工作目录内读取、列目录、搜索 |
| `WriteFile` / `EditFile` | 否 | 写文件与按区段编辑 |
| `Shell` | 否 | `argv` 数组、不经 shell，带审批与沙箱策略（§10） |
| `WebFetch` | 是 | 按账本模式提供，只读网页正文 |
| `ReadSkill` / `RunSkillScript` | 只读 / 否 | 有激活技能时追加，脚本需审批 |

此外按角色追加：`ToolRegistry.Workspace` 接宿主传入的 extra（如 `AskUser`、`ManageSkill`、`Puppet` 等）；`ToolRegistry.Loop` 追加只读证据与落账工具 `ReadEvidence`、`RecordFinding`、`RecordRegression`、`MarkFinding`、`ProposeTask`。

约束：

- 所有路径过 `WorkspaceScope.Resolve()`，越界即失败（返回 `AgentToolResult.Failure`，不抛异常）
- `Shell` 只接受 `argv: string[]`；可执行文件与参数分开传（`ProcessStartInfo.ArgumentList`），危险命令拒绝、风险命令走审批（§10）
- 单次工具输出回填模型前按 2000 行 / 51200 字节（UTF-8）截断（对齐 OpenCode 的 `tool_output`；账本 `limit.tool_result` 只调字节上限，行数上限固定）；Puppet 响应另有 `limit.puppet_result`（默认同值），可单独收紧（会话板、日志、截图 base64 都在这一条通道上）

### 5.6 测试

从 `AgentLoopTests.cs`（111 个）**选择性移植**，保留与机制相关的：

- 工具调用解析（含跨行、尾随文字、标签式、OpenAI 风格、截断）
- 上下文压缩切分（不拆散 tool-call / tool-result 对）
- 重复调用签名（长参数不误撞）
- 参数自愈（去空参、类型纠正、非参数错误不重试）
- 承诺话术 / 谎报完成判定
- 步数预算与软停止
丢弃图像、模型册、Venice 领域相关的用例。
丢弃图像、模型册、Venice 领域相关的用例。
### 5.7 验收

- `dotnet build` + `dotnet test` 全绿
- `OpenLoop.Core.csproj` 的 `PackageReference` 为空
- 用假 `IReasoner` 能跑完一轮带工具的脚本化对话（单测内即可）

---

## 6. M1c — OpenLoop.App 接线

### 6.1 界面

```
┌───────────────────────────────────────────────────────────┐
│ workspace [路径....] [浏览]  baseUrl [..] model [..] key [**]│
├──────────────────────────────────┬────────────────────────┤
│ ChatFlowControl（对话 + 思考折叠） │ loop 面板（M1 只读占位） │
│                                  │ workspace / 本 run 成本 │
│                                  │ def: —（M2 才有）       │
├──────────────────────────────────┴────────────────────────┤
│ [输入框]                                     [发送任务]   │
└───────────────────────────────────────────────────────────┘
```

- 对话区用 `ChatFlowControl`，数据源 `ChatTurnBook`
- 步骤不另开列表：工具行直接进 `ChatTurn.ToolCallLines`，思考区显示 `ToolTraceText`（复用控件已有能力，不新造视图）
- 正文出现即分段：`ChatTurn.Phases`（每段 = 该段思维与工具 + 该段正文），ChatFlow 按段各出一条助手条与折叠区；旧数据分段为空时退回整轮一条
- 每段的折叠状态各自独立：`ChatTurn.PhaseExpanded`（键 = 分段下标），`ChatFlowItem.ThinkingExpanded` 按段取值；`ChatTurn.ThinkingExpanded` 只服务不分段的旧数据

### 6.2 配置与密钥

默认走 OpenRouter：`https://openrouter.ai/api/v1` + `openrouter/free`。

```json
{ "baseUrl": "...", "model": "...", "keyProtected": "<base64>", "workspace": "..." }
```
```json
{ "baseUrl": "...", "model": "...", "keyProtected": "<base64>", "workspace": "..." }
 → ToolRegistry(policy, workspace) 按角色提供工具（§5.5）

- 密钥用 `ProtectedData.Protect(..., CurrentUser)`（.NET 10 自带，无需 PackageReference）
- 密钥框留空时回退读环境变量 `OPENROUTER_API_KEY` / `OPENAI_API_KEY`
- `免费模型` 按钮实时查 `/api/v1/models`，按 `pricing` 全零过滤——免费清单会变，不硬编码 id
- `测试连接` 发一次最小补全，直接暴露真实错误
- 对话历史按工作目录分文件存 `%APPDATA%\OpenLoop\chats\`（不进工作区）
- `"loopCommand": ["exe","arg",...]` 非空时，Loop 的构思走 `ProcessReasoner`（外部进程，stdin 收提示词）；留空则用同一个 OpenRouter 通道
- **密钥不进 workspace**，避免随仓库提交
- 界面上的 key 输入框只写不显

### 6.3 数据流

```
输入 + 标签
 → TraceWriter 开 .openloop/traces/T-<时间>-<随机>/
 → ToolRegistry(policy, workspace) 按角色提供工具（§5.5）
 → SystemPromptBuilder 生成 system
 → AgentLoop.RunAsync(history, userMessage)
      OnStep        → ChatTurn.ToolCallLines / ToolTraceText
      OnToolStart   → ChatTurn.ToolStatusText
 → final → ChatTurn.AssistantText，Streaming=false
 → TraceWriter 落 run.json / messages.jsonl / steps.jsonl / final.md
```

### 6.3.1 状态机管线

`AgentLoop.RunAsync` 现在只是便捷驱动：它创建 `AgentState` 与 `AgentRunContext`，交给 `AgentStateMachine` 反复 `StepAsync → Apply`，直到 `Completed/Yielded/Cancelled`。

- 状态：`AgentState`（消息 + 轮次/护栏计数 + 待处理工具/审批）。
- 一步：`IAgentStep.RunAsync` 返回 `Pass`（不认识）或 `Applied`；`Applied` 带 `AgentStepStatus` 与 `IAgentEffect`。
- 效果：追加/替换消息、记录 usage、记录工具步骤、设置最终答案/预算/停止；UI 流式回调仍由步骤直接触发。
- 管线顺序（`AgentPipeline`）：工具执行 → 进度护栏 → 步数预算 → 回答护栏 → 软停止 → 上下文压缩 → 推理。
- 停机语义：预算耗尽 → `BudgetExhausted`；用户停止 → `StoppedByUser`；护栏判定无进展/格式持续错误 → `StoppedByGuard`。宿主把三者映射为 `budget` / `stopped` / `ok`，不再把护栏停机记成 `ok`。
- 审批：探索护栏达到阈值时返回 `Yielded`；`ConfirmContinue` 存在时由驱动方询问后继续，否则把控制权交回调用方。
- 逐步驱动：`AgentLoop.CreateState/CreateContext/CreateMachine` + `StepAsync/Apply`；宿主可只走一步或把 `Messages`/`Pending*` 落盘后续跑。

行为与旧循环一致，回归由 `AgentLoopTests` 覆盖；状态机本身由 `AgentStateMachineTests` 覆盖（Yield 解析、逐步驱动、审批继续）。

### 6.3.2 运行中的请求队列

- 运行期间输入框保持可用；`Enter` / 发送按钮 = 立即发送（打断本轮：当前轮在下一个 step 前收尾，收尾后先发这一条），`Ctrl+Enter` = 等当前轮返回后再发（不打断）；队列行的「立即」可在两者间切换。
- 队列以抽屉形式出现在聊天区下方、输入框上方（高度封顶约 150 DIP），每行「模式图标 + 文本 + 编辑 / 删除 / 立即」：⚡=立即、🕐=等本轮。
- 发送按钮只有一个：输入框有文字 = 立即发送，清空 = 停止。停止会暂停自动续跑，抽屉里的「全部发送」恢复。
- 当前轮结束后按队列顺序自动发送下一条；打断项优先于队列顺序。队列只在内存，关闭进程即丢弃。
- A 面驱动：`MainForm.RemovePending/RetractPending/SendPendingNow(index)`、`SendAllPending()`，`PendingCount/PendingSummary` 只读。

### 6.4 trace 格式

```
.openloop/traces/T-20261022-153012-7f3a/
  run.json
  {
    "id": "T-...", "startedAt": "...", "endedAt": "...",
    "workspace": "...", "model": "...", "tag": "task",
    "prompt": "...", "cost": 0.0, "outcome": "ok|budget|stopped|error"
  }
  messages.jsonl   每轮一行：{ role, content }
  steps.jsonl      每步一行：{ index, tool, args, ok, durationMs, resultPreview }
  final.md         最终回答
```

全部 append-only；`run.json` 在结束时一次写入。

### 6.5 验收

- 在真实目录里完成一次"读文件 → 改内容 → 跑命令确认"的任务
- `.openloop/traces/` 四件齐全，`steps.jsonl` 与界面显示一致
- 符合性三问的第一问可当场演示（"把上次运行调出来"）
- 应用退出后重新打开，能加载历史对话——**已做**：`App\ChatStore` 按工作目录存 `%APPDATA%\OpenLoop\chats\`，每次运行结束与关窗时保存

---

## 7. M2 / M3 已实现

**M2**：

- `Store\Records`：`FeatureRecord` / `FeatureRef` / `ActivationRecord` / `VerdictRecord` / `RunRecord`
- `Store\Ledger`：append-only `.openloop/ledger.jsonl` + 一次写定的 `.openloop/defs/vN.json` + `eval\` 目录
- `Store\FeatureCatalog`：种子特征（guard / limit / rule）随实现扩充，激活记录 → `AgentPolicy` / 规则文本；当前 `SeedFeatures()` 的条数以 `src/OpenLoop.Core/Store/FeatureCatalog.cs` 为准
- 规则按激活顺序进 `SystemPromptBuilder` 的「经验规则」段
- 每次运行写一条 `run` 证据（版本、结果、步数、成本、trace 指针）
- `Rollback(version)` 写新版本 + `rolled-back` 裁决，不覆盖任何旧文件
- 验收：`LedgerTests` 覆盖种子、id 复用拒绝、收窄、回滚不改旧文件、规则顺序、证据成本

**M3**：

- `Loop\CandidateValidator`：只能引用账本已有特征；参数有范围；规则不接受参数；布尔/数字类型校验
- `Loop\Conformance`：可回指 / 可还原 / 可裁决 / 外部裁决 / 可回滚，五项都是结构检查
- `Loop\Gate`：构建检查（可选注入）→ 符合性 → 任务集 A/B；**严格更好才更替，平局判旧版**；无论结果都写裁决
- `Loop\AgentTaskRunner`：每题在 `.openloop/eval/runs/` 下开隔离目录，播种 → 真 Worker 执行 → 自动判定，留 `final.md` / `run.json`
- `Loop\LoopAgent`：读账本生成构思包（**不含考核题**，O5 隔离），只收 JSON 候选，写完过校验
- 失败候选存 `.openloop/eval/candidates/`（休眠，留证据，不影响当前版本）
- UI：侧栏 `演进一轮` / `回滚上一版`
- 验收：`GateTests` 覆盖采纳、平局判旧版、构建失败短路、符合性失败短路、校验器、指纹、判定器、构思解析、隔离执行

**M3 收尾（已完成）**：

- `Reasoning\ProcessReasoner`：提示词走 stdin、回答取 stdout；Loop 可用 `settings.json` 的 `loopCommand` 切换成外部进程
- OpenRouter 请求带 `usage.include`，`usage.cost` 解析进 `CompletionResult.Cost`，账本里的成本不再是空值
- 流式输出：`IStreamingReasoner` + SSE 解析；`AgentLoop.RunAsync` 加 `onDelta`，界面走 ChatFlow 的 UpdateStreamingMessage（250ms 合并重建）；工具调用片段不回显
- 对话历史持久化：`App\ChatStore`
- 验收：`ReasonerTests` 覆盖成本解析、SSE 解析、外部进程往返与退出码

**未实现**：VeniceMan 改造（M1.5）。Puppet 接入已在后续里程碑完成：A/I 默认在 loopback 上启用，
key 落在 `%APPDATA%\OpenLoop\puppet.key`，见 `docs/PLAN-DUAL-PROCESS.md`。

**考核题格式**（`.openloop/eval/tasks/*.json`，由 User 提供）：

```json
{
  "id": "write-hello",
  "problem": "基础写入",
  "prompt": "在当前目录创建 hello.txt，内容写 ok。",
  "seed": { "notes/a.txt": "起始内容" },
  "checks": [
    { "type": "file_exists", "path": "hello.txt" },
    { "type": "file_contains", "path": "hello.txt", "text": "ok" },
    { "type": "file_equals", "path": "hello.txt", "text": "ok" },
    { "type": "file_missing", "path": "old.txt" },
    { "type": "command", "args": ["cmd", "/c", "exit", "0"], "expectExit": 0 }
  ]
}
```

**护栏观测**：`AgentRunResult.Guards` 记录 repeat/exploration/claim/promise/empty/malformed/argRepair/compress 的命中次数，写入 trace 的 `run.json` 和考核运行的 `run.json`（`guards` 字段），只用于评估，不参与决策。`samples/eval/tasks/` 提供四个探针任务（步数、谎报完成、占位话术、只读侦察误停），复制到 `.openloop/eval/tasks/` 后即可参与 A/B。

**提示词归因**：`run.json` 的 `systemPrompt.sha256/chars` 记录实际注入的系统提示指纹（不落原文），`binary` 记录 `RuntimeInfo.Version`，用于区分“提示词变了”还是“二进制变了”。

**规则登记**：`Ledger.AddRule(name, text)` 把用户规则写成休眠特征，id = `rule.<slug>_<sha8(正文)>`，同文重复登记幂等，改字即新 id。Worker 侧栏“新增规则”调用它；启用仍由 Loop 提案 + 门禁 A/B 决定。`LoopAgent` 的构思包含规则正文（截断 400 字），否则它无法判断该启用哪条。

**规则优化**：`RuleAssistant` 用独立系统提示（只润色规则、不执行任务）把用户草稿压成单行祈使句；结果只回填输入框，由用户检查后登记，不自动写入账本或激活集。

**让 AI 帮我配置**：设置页底部按钮，关掉对话框把当前栏名交给 `MainForm.OpenSettingsAssistant`：新建一个 Loop 会话（没有项目时用配置目录当工作区），先读 `SettingsSummary`，再逐项问清缺的参数，用 Puppet 动作 `SetSetting(key, value)` / `ConfigureProvider(name, baseUrl, kind, models, apiKey)` 写回（`AppSettings.Protect` 落密钥，保存后与设置页同样同步 `MarkdownMaxChars` 与模型目录），最后回读 `SettingsSummary` 复核。主题/语言仍需重启；技能栏的启用、停用、安装只由用户点按钮，Loop 仅给建议。

**完全许可**：关闭路径越界检查、`.openloop` 保护、风险命令审批与子进程环境隔离（格式化/关机等 Denied 命令仍拒绝），因此可直连网络；仅作用于交互 Worker，Loop 与门禁运行保持受限。开启需二次确认。

**设置（多栏）**：`SettingsForm` 分「普通」「模型」「技能」「挂钩」「MCP」等多栏。普通栏管理语言、主题、完全许可（Full Access）与 AGENTS.md 开关；模型栏管理多个 provider（名称、地址、密钥、模型列表），内置 provider（OpenRouter / OpenCode / dsh）可拉取 `/models`，自定义 provider 手动添加；技能、挂钩、MCP 栏管全局安装与各工作区启停（Hook / Mcp 全局安装、按工作区启用）。`AppSettings.EndpointFor(model)` 按模型找到 provider 的地址与密钥；会话模型下拉合并 provider 模型与 OpenRouter 目录。

除新增 `onDelta` 回调外，`AgentLoop` 在 M2/M3 **没有改动**——只换它拿到的 `AgentPolicy`、工具集和提示词。这是 M1b 抽取是否成功的判据。后续已重构为状态机管线（见 6.3.1），公开的 `RunAsync` 签名不变。

---

## 8. 风险与已知缺口

| 风险 | 处理 |
|---|---|
| 抽取 ChatFlow 触碰 VeniceMan 现有行为 | 只复制不修改原地；三个测试文件随库走；VeniceMan 接入放到 M1.5 |
| 静态主题状态被并行测试污染 | 保留 `[Collection("ThemeState")]` |
| `arrow_up_color_16xLG` 换成自绘后观感变化 | 自绘保持 16×16 与同色，冒烟时肉眼核对 |
| 长任务界面像卡住 | **已解决**：流式 SSE + ChatFlow 的 UpdateStreamingMessage；工具调用片段不回显 |
| 单次 A/B 噪声 | 与本阶段无关（M3 才用），届时靠"判据确定 + 平局判旧" |
| `Shell` 无沙箱 | **P0 已落地**（见 §10）：argv-only、路径 realpath、环境白名单、危险命令拒绝/风险命令审批、每轮 git 快照、超时与输出上限 |
| Core 里混入 UI 依赖 | 验收项写死：`OpenLoop.Core.csproj` 无 `UseWindowsForms`、无 `PackageReference` |

---

## 9. 明确不做
---

## 9. 明确不做

- 不引入需要 Room / 完整 IDE 级沙箱的重型依赖；当前 P1 未做：Linux bubblewrap/Landlock、Windows 低完整性令牌/AppContainer、出网限制、内存上限（见 §10）
- 主题系统仍用现成主题，不自造主题框架；自定义绘制控件与第三方 UI 包不引入
- VeniceMan 改造（M1.5）仍未做

（M1 时列为「明确不做」的 Puppet 接入、多 provider、插件/MCP、跨平台壳现均已实现，见 §11；当前 Harness 对象是七类，见 §12.1。）

---

## 10. 安全边界（P0，已验证）

跨平台、全部在 Core，不依赖 WinForms：

- **不经 shell**：`Shell` 只接受 `argv: string[]`；旧的 `command` 字符串直接报错。可执行文件与参数分开传递（`ProcessStartInfo.ArgumentList`）。
- **路径牢笼**：`WorkspaceScope` 先解析 symlink/junction（`ResolveLinkTarget`，最深已存在祖先 + 拼回尾部），再按平台比较大小写（Windows/macOS 忽略，Linux 敏感）。
- **环境白名单**：`ChildEnvironment` 只放行 PATH/TEMP/HOME/LANG 等，API Key 等敏感变量不进子进程。
- **命令策略**：`CommandPolicy` 分 Safe/Risky/Denied。Denied（`rm -rf /`、`format`、`shutdown`、`dd of=/dev/*`）直接拒绝；Risky（shell 解释器、`git reset --hard`、`git clean -f`、`git push`、包管理器安装、`rm/del`、`curl/wget`、`taskkill/reg/sc/net`）经 `Func<CommandRequest,bool>` 审批，无审批通道即失败。
- **快照**：任务开始前用临时索引 `git add -A` + `git write-tree` 记录整个工作树（已跟踪 + 未被 `.gitignore` 忽略的未跟踪文件），`refs/openloop/<时间戳>` 钉住 tree 对象，不触碰真实索引/工作区/分支；`Snapshots.Restore` 恢复内容并删除快照之后新建的文件（忽略文件不动），是显式回滚入口。
- **资源**：超时（1–600s，杀进程树）、工具结果截断（2000 行 / 51200 字节，见 `ToolText.ModelBytes` / `ModelLines`；`limit.tool_result` 按工作区调字节上限，Puppet 响应另有 `limit.puppet_result`）。

测试：`tests/OpenLoop.Core.Tests/SafetyTests.cs`（拒绝/风险/安全分类、`..` 与 symlink 逃逸、环境无密钥、argv 执行、快照）、`tests/OpenLoop.Core.Tests/SnapshotsTests.cs`（新建文件删除、忽略文件保留、索引不变）。

未做（P1）：Linux 的 bubblewrap/Landlock、Windows 的低完整性令牌/AppContainer、出网限制、内存上限。

---

## 11. 后续增补（2026-11，已验证）

双进程化（壳 + A 前台 Worker + I 后台 Loop）的契约、待办与逐次验收记录都在
`docs/PLAN-DUAL-PROCESS.md`，这里只记与本文相关的增量：

- **插件**：清单可贡献 OpenAI 兼容 provider（`keyFile` / `modelsUrl`）与 MCP 服务端
  （Streamable HTTP 或本地 stdio 子进程）；MCP 工具在每轮开始前 `tools/list` 动态注册。
  没有沙箱，插件就是本机进程，只装可信来源。
- **工具挂钩**（`plugin.json` 的 `hooks`）：一个常驻子进程，每次工具调用前发 `before`、后发 `after`，
  可换参数 / 拒绝 / 换回填文本。契约 `IToolHook`（Core），实现在 `ProcessToolHook`（Service），
  插入点是 `AgentSteps.ExecuteWithHooksAsync`——**唯一**的执行入口，串行与并行批次、参数自动修复重试都走它。
  挂钩只能收紧：工具名只读、换过的参数照样进 `WorkspaceScope` 与审批、换过的文本照样过 `ToolText.Clip`、
  `Pending`/附件原样保留；挂钩抛异常或超时一律放行，崩一次重起、再崩摘掉。只注入 Worker，不进 Loop。
  样例 `samples/plugins/fold-hooks/`（before 拒一次越界路径、after 折一次长输出）。
- **更新通道**：`POST /bus/stage`（只校验登记）+ `POST /bus/restart`（忙 409）+ 壳侧
  `ApplyUpdate`/回滚；发布与换版由 I 执行（`/api/loop/iteration` → `versions/<role>/<ver>-<contentSha8>` → stage），
  不再有发布脚本。版本规则见 `docs/PLAN-VERSION-MANAGEMENT.md`。
- **流式的两道闸**：单次静默 90 秒（`StreamIdleTimeout`）重发；连续 3 次停滞（含首包无响应）
  判这一轮失败，避免界面永远停在「运行中」。
- **压缩闸**：只有估算 token 真的下降才替换消息。尾部消息自己就超阈值时不再压缩，
  否则状态机会一直重入压缩、每圈打一次模型。
- **会话可见性**：索引下沉到 `ChatHistory`，壳每 3 秒同步 A 的会话，网页/API 建的会话也会出现在壳里。

## 12. 当前实现快照（2026-12-12）

上文多数段落写于 M1/M3，按当时的计划口吻陈述。以下列出后来落地、但正文尚未展开的能力，均以 `src/` 现状为准。

### 12.1 Harness：七类可演进对象

工作区 harness 从最初的五类扩到七类：**Prompt**（系统提示词模板 + `AGENTS.md`）、**Skill**、**Rule**、**Limit**、**Guard**、**Hook**、**Mcp**。Limit / Guard 含自愈参数：连接重试、免费额度换节点（ConnMan）、退化输出重试、静默计时自愈、参数修复。Hook 与 Mcp 是「全局安装、按工作区启用」：清单位于 `%APPDATA%\OpenLoop\hooks\<id>` / `mcp\<id>`，不在 `plugin.json` 里（旧段只读兼容）。设置页管安装，Harness 配置窗口管启停。

Harness 有两种生效方式（`loop/harness.json` 的 `mode`）：`direct` = 用户直配，下个会话直接生效；`eval` = 改动先进候选包 `.openloop/eval/candidates/pending/`，过考核题且严格更好才 `CommitPending` 覆盖正式文件。问题账本（`LedgerForm`）把 findings 分「未分诊 / 源码 / Harness 方案 / 安全审查 / 回归核验」几栏，harness 改动经 Gate A/B 才采纳，源码类写 `.openloop/loop/dispatch/*.md` 派单，两条线与二进制迭代互不触发。

### 12.2 用户可见能力增量

- **会话与协作**：pending 队列（Enter / Ctrl+Enter / Shift+Enter 键位语义见下）、`/btw` 只读旁路、`/fork`、`/new`、`/complain`、`/report`、协作（`CollabStart` / `CollabMonitor` / `ReadSession`，同工作区平级会话 + 留言板私信定向投递）、Bot 形态（`-BotMode`，单会话、不拉 I、工作区租约）。
  - **键位语义**：Enter=本步后发送（运行中软打断本轮，收尾后先发这一条）、Ctrl+Enter=本轮后发送、Shift+Enter=软换行。
  - **「立即/等本轮」双向切换**：切回「等本轮」、删除该条或进入编辑都要收回打断（A 侧发 `Interrupt(on:false)`，Loop 侧 `_interrupt` 跟随 `AnyImmediate`）；打断标记留在原地会让整批排队消息在步后提前发出。
  - **失败轮不续发队列**：`执行失败：…`、额度耗尽等错误中断时不续发——步后与轮后都不发，队列留在原地；等新的输入（用户发送，或自愈发的「继续」）激活会话后，才按原规则继续处理队列。
- **目标中心会话（TCF）**：`/sysprompt`、`/agentsmd`、`/tcf <路径>` 把会话绑到唯一编辑目标（文本、`AGENTS.md`、文件夹树、svg/html/glTF 预览），左栏呈现原文，用户用聊天让模型改，编辑只在内存、点保存才落盘；设计见 `docs/DESIGN-TCF.md`。一次性可视化交互走 openui（LoopApp）。
- **会话衍生关系**：`SessionLineage` 记录 `/complain`、`/fork`、`/new` 等衍生边；`/new host` 直接开 Loop 会话。衍生会话的工作区看它自己的值，不从源会话推。
- **模型与自愈**：opencode 本地服务自动发现（`opencode/<model>@<provider>`）、dsh provider（`dsh/<provider>/<model>`）、其它 OpenAI 兼容端点；连接失败指数退避重试、免费额度换节点 + 自愈「继续」、退化输出重试、上游 SSE 错误柔性收尾；安全回顾评估按工具类别触发，结论写 `RecordFinding(security=...)`。
- **静默自愈**：长时间无输出/状态通报时 `SweepSilence` 断连并自动续跑，参数 `limit.silence_sleep` / `guard.silence_recover`，「睡眠」标识同步到 WinForms 与 Web 壳。

### 12.3 壳与 Web

WinForms 壳与 Web 壳（A 在 bus 端口服务的 `wwwroot`）功能对齐：同一套会话/队列/停止/附件/模型选择/Harness 页；右侧「网页」页是会话隔离的 WebView2 浏览器，由 Agent 经 Puppet 动作驱动。壳重启只走 `RestartShell`（交接 helper 先起再退，失败回滚），禁止用杀进程代替。版本与迭代流程见 `docs/PLAN-VERSION-MANAGEMENT.md`。