# 设计：SettingsMan —— 壳侧统一设置读写（settings 代理）

> 状态：**S1–S4 已落盘并换版验证**（S4 的 WinForms 设置页与 Bot 壳写入路径待人工核验，见 `V-57a21a39`）。日期：2026-12-17。
> 前提：先完成/并行推进 `docs/DESIGN-WEB-SHELL.md`（Web 宿主迁到壳进程）；本文的「配置写者」按该前提归壳。
> 关联：`docs/DESIGN-WEB-SHELL.md`、`docs/DESIGN-DUAL-PROCESS.md` §5/§6、`docs/DESIGN-BOT-MODE.md` §4.4/§5.4、`docs/DESIGN-STATE-HISTORY.md`（状态存档）。
> 范围：`%APPDATA%\OpenLoop\settings.json`（全局）与 `<workspace>/.openloop\settings.json`（工作区覆盖层）的唯一读写入口。插件清单 `plugin.json`、账本、技能库不在 SettingsMan 内（见 §6.6）。

## 1. 现状与问题

### 1.1 写入点清单（2026-12-17 读码）

**A / I 侧（全部是 Web 请求触发，全部写全局 `settings.json`）**

| 位置 | 触发 | 写法 |
|---|---|---|
| `Service/Web/SettingsApiHandler.cs:189-326` | `POST /api/settings` | `Load()` → 改大量字段/提供商 → `Save()`（`:194`、`:324`）；无 Bot 作用域判定 |
| `Service/Web/WorkerApiHandler.cs:56-63` | `POST /api/image-profile` | `Load()` → `ImageProfile` → `Save()` |
| `Service/Web/WorkerApiHandler.cs:424-446` | `POST /api/sessions/{id}/context` | `Load()` → 改 `ModelProps` → `Save()` |
| `Service/Web/WorkerApiHandler.cs:636-643` | 选模型时 `RecordRecent` | `Load()` → `RecordRecentModel` → `Save()` |
| `Service/Web/LoopApiHandler.cs:234-243` | `POST /api/loop/auto` | `Load()` → `AutoEvolve` → `Save()` |
| `Service/Web/LoopApiHandler.cs:630-653` | `POST /api/loop/sessions/{id}/context` | `Load()` → 改 `ModelProps` → `Save()` |
| `Service/Web/LoopApiHandler.cs:931-938` | 选模型时 `RecordRecent` | `Load()` → `RecordRecentModel` → `Save()` |

**壳 / App 侧（WinForms 壳；全部直接调 `Save()`）**

- `MainForm.cs:1532` 启动时 `_settings = AppSettings.Load()`，此后 `_settings` 是长期持有的**旧快照**；`:6098`、`:6423` 等直接 `_settings.Save()`，共 11 处整对象保存（窗口位置/项目/标签/固定页签/主题/语言/设置页/Puppet `SetSetting` 等），并把 `_settings` 传给多个视图共享。
- `MainForm.cs:6063-6111` `ApplySettings(dialog)`：`:6068` 直接 `_settings = dialog.Result`；Bot 形态 `:6072-6080` 用 `WorkspaceSettings.Capture(_settings).Save(workspace)` 写覆盖层。
- `SettingsForm.cs:1107-1186`：`Result = new AppSettings { ... }` 从 `_source` 手写字段白名单重建整对象；`:491-503` `PersistChannels()` `Load()` → 改几项 → `Save()`（探测内置通道前落盘）。
- `DecisionEngine.cs:185`：探测结果 `settings.Save()`（由 `SettingsForm.cs:160,690`、`LedgerForm.cs:223` 等异步触发，是隐藏的独立写者）。
- `NewSessionView.cs:169,281,456`、`SessionView.cs:1024,1031,2619,2777`、`LoopView.cs:1059,1072,2706`、`LedgerForm.cs:302` 等：多处以 `_settings` 旧快照或设置页/面板对象为底，改一个字段后整对象 `Save()`。
- 工作区覆盖层写点：`MainForm.cs:6072-6080`（Bot 设置页）、`SessionView.cs:2609-2614`（Bot 会话 `Persist`）、`SessionView.cs:1575-1577` 与 `LoopView.cs:1584-1586`（详情页安全回顾开关）；`WorkspaceSettings.Save`（`Config/WorkspaceSettings.cs:68-77`）**没有跨进程锁**。

### 1.2 已确认的缺陷（对应 finding）

| 编号 | 缺陷 | 证据 |
|---|---|---|
| F-ab1240cc | 跨进程/跨窗口 `Load → 改 → Save` 无整体锁；并发时后写者整对象覆盖前者。且 `AppSettings.Load()`（`Config/AppSettings.cs:551-565`）解析失败静默返回 new 默认对象，随后 `Save()` 把用户配置清空；现有 `Save()`（`:788-829`）的 mutex 只包写盘，不包读改写。 | 全局；`WorkspaceSettings` 更无锁 |
| F-112c4fe3 | 壳长期持 `_settings` 快照 + 整对象保存；设置窗打开期间 A/I 或 Web 改了别的字段，保存时一起盖回去。 | `MainForm.cs:1532,6098` 等 |
| 本轮新确认 H1 | `SettingsForm.Result` 字段白名单漏项：`RecentModels`、`ImageProfile`、`AutoAdoptMinEvals/AutoAdoptWinRate/AutoAdoptCooldownMinutes/AutoAdoptPerDay`、`WindowX/Y/Width/Height/WindowMaximized`、`OpenTabs`、`ActiveTab`、`PinnedTabs`、`GraphShowPrivate`、`DshCommand/DshProfile` 等未赋值的字段在每次点「保存」时被重置为默认值。 | `SettingsForm.cs:1130-1182` vs `AppSettings.cs` 字段 |
| 本轮新确认 H2 | Bot 配置越界与覆盖层不保底：① `SettingsApiHandler.Save` 无 Bot 判定；② Bot 设置页/会话保存以全局为底 `Capture()` 整个覆盖层，未合并既有覆盖层，且 `_settings` 本身来自 `AppSettings.Load()`（`MainForm.cs:1532`）而非 `AppSettings.For(workspace)`，其它覆盖项被重置为全局值；③ `DecisionEngine.cs:185` 在 Bot 设置窗内探测模型时也会写全局。 | `SettingsApiHandler.cs:189-326`、`MainForm.cs:1532,6072-6080`、`SessionView.cs:2611-2613`、`SettingsForm.cs:160,690`、`DecisionEngine.cs:185` |
| 本轮新确认 H3 | 覆盖层坏文件被当成「没有覆盖」：`WorkspaceSettings.Load`（`:52-65`）对损坏与不存在都返回 null；调用方 `overlay = Load(ws) ?? new WorkspaceSettings()` 后改一项 `Save(ws)`，会用只有一项的新对象覆盖掉原来的坏文件/其它字段。 | `SessionView.cs:1575-1577`、`LoopView.cs:1584-1586` |

另外，`WorkspaceSettings` 可覆盖白名单（`WorkspaceSettings.cs:37-49`、`Apply :84-100`）只有 Model/ReasoningEffort/OnlyFreeModels/FullAccess/AllowOutsideWorkspace/AllowSensitiveActions/SecurityReview/WebFetchMode/ImageProfile/ReadFileBoost/ToolOutputCompress/UseAgentsMd；**不含** `ModelProps`、`RecentModels`、`DisabledModels`、`AutoEvolve` 以及提供商/主题/语言等。Web 端 `context`（写 `ModelProps`）、`RecordRecent`（写 `RecentModels`）、`/api/settings` 的其它字段在 Bot 壳里没有合法的覆盖层落点。

## 2. 目标与非目标

**目标**

1. 全局 `settings.json` 与工作区 `.openloop/settings.json` 各有**唯一写入口**：`SettingsMan`。所有壳形态（WinForms 正式/Bot、控制台正式/Bot）与过渡期回退 handler 都只经它写。
2. 写入语义：**字段级补丁 + 跨进程锁 + 锁内严格重读最新文件 + 只改本次字段 + 原子替换**；不同字段的并发写不丢；同字段串行（带基线时可报冲突）；整集合替换有版本/冲突保护。
3. 严格区分文件状态：不存在=默认；存在但损坏=**先尝试从状态存档恢复，再拒绝写入并报错**，绝不拿默认对象回写。
4. 壳形态决定作用域：正式壳写全局；Bot 壳只写工作区覆盖层；Bot 绝不写全局（读取全局作为底）。
5. A/I 在稳态**只读**设置（`AppSettings.Load/For`、`WorkspaceSettings.Load`），不再有设置写入口；SettingsMan 依赖 Service/Core，无 WinForms 依赖，壳与 A/I 都可链接但不互相 IPC。
6. 单一文件格式、路径与既有 JSON 兼容；过渡期（新旧二进制并存）可安全降级。

**非目标**

- 不做独立设置守护进程/跨机同步；SettingsMan 是壳进程内的共享服务（“代理”指写请求统一代理到它，不新增进程）。
- 不把插件清单、密钥库、技能开关、账本、`WorkspacePermissions` 等其它文件塞进 `settings.json`（见 §6.6）。
- 不改 `settings.json` 的路径与字段名（维持单文件，不拆 `shell.json`；§8 第 3 条）。
- 不改 Puppet/HTTP 对外路径；`/api/settings` 响应仅可选增加 `revision`/`scope` 等只增字段。

## 3. 前提与边界

- **前提（已落地，P4 后）**：Web 宿主（`WebUiHandler`、`SettingsApiHandler`、`WebPuppet` 的 Web 门面）与全部设置副作用从 A/I 迁到壳。A/I 的 7 处 `Save()` 已随 handler 下线；`AppSettings.Save` / `WorkspaceSettings.Save` 已删除，所有写入只走 `SettingsMan`。
- **壳内单写入口**：`SettingsMan` 放 `OpenLoop.Service/Config/SettingsMan.cs`（设计名），由壳进程构造并持有；WinForms 壳与无头壳用同一实现。`AppSettings.Save()` / `WorkspaceSettings.Save()` **直接删除**（§8 第 4 条），序列化只在 SettingsMan 内部实现，不留 `internal` 逃生口，防止新代码绕过。
- **多壳共存**：正式壳与 Bot 壳可以同时运行并同时改配置（`DESIGN-BOT-MODE.md` §7 Q9/v4）。两者写不同文件（全局 vs 工作区覆盖层）时互不冲突；同写一个覆盖层（例如正式壳某视图也改该工作区安全回顾，Bot 壳同时改）由文件锁 + 字段补丁串行化。
- **依赖状态存档**：损坏恢复依赖 `docs/DESIGN-STATE-HISTORY.md` 的本地状态 git 仓库（全局 worktree `%APPDATA%\OpenLoop`、工作区 worktree `<workspace>\.openloop`，`settings.json` 在两边白名单内）。存档尚未实现或不存在时按「无可用存档」降级到拒绝写入分支（§4.3/§6.4），不影响其余契约。2026-12-17：状态存档 P1–P4 已落盘（见 `DESIGN-STATE-HISTORY.md`），此降级分支仍保留。
- **锁不在 UI 线程上等**：`SettingsMan` 核心是同步纯数据服务；WinForms/Web handler 在需要等待锁时走 `Task.Run`/异步包装，UI 线程不 `.Wait()`/`.Result`，结果经事件/`BeginInvoke` 回 UI。

## 4. SettingsMan 设计

### 4.1 作用域与文件

| Scope | 文件 | 读取语义 | 写入语义 |
|---|---|---|---|
| `Global` | `%APPDATA%\OpenLoop\settings.json` | 全局设置 | 全部字段可写（设置页/Web/壳字段） |
| `Workspace(ws)` | 规范化后的 `<ws>\.openloop\settings.json` | **有效设置** = `WorkspaceSettings.Apply(Global)`；另可取原始覆盖层 | 只写白名单覆盖字段；其它字段拒绝/只读；不写全局 |

- `Read(Global)` 返回全局快照；`Read(Workspace(ws))` 返回全局+覆盖层合并后的有效快照（供 Bot 设置页/Web 展示），并带覆盖层原始值/可写字段集。
- 规范化工作区：`Path.GetFullPath(ws.Trim())`，去尾分隔符；Windows 下大小写不敏感统一（`ToUpperInvariant`），Linux 保留原大小写。锁名与路径都以规范化为准。
- 工作区层不存密钥/提供商（沿用 `WorkspaceSettings` 约束）。

### 4.2 接口（概念契约）

```csharp
enum SettingsScopeKind { Global, Workspace }
readonly record struct SettingsScope(SettingsScopeKind Kind, string Workspace = "");

sealed class SettingsSnapshot {
    AppSettings Values;        // 有效值（Workspace 已 Apply）
    AppSettings Global;        // Workspace 时为全局底（供只读字段展示）
    WorkspaceSettings Overlay; // Workspace 时为原始覆盖层（可为 null）
    string Revision;           // 该文件当前内容的稳定标识（如内容 SHA-256）
    SettingsScope Scope;
}

sealed class SettingsPatch { /* 声明式字段操作，见 4.3；不携带整对象 */ }

SettingsResult<SettingsSnapshot> SettingsMan.Read(SettingsScope scope);
SettingsResult<SettingsSnapshot> SettingsMan.Update(SettingsScope scope, SettingsPatch patch);
event Action<SettingsScope> Changed;   // 成功写入后触发（进程内）
```

- 返回 `SettingsResult`：`Ok(snapshot)` 或 `Error(kind, message)`；错误种类至少：`Corrupt`、`Busy`、`Conflict`、`Invalid`、`IoError`。失败时不改盘、不静默吞错，调用方决定提示/重试。
- `SettingsPatch` 是**声明式数据**（字符串字段名/枚举 + 值），锁内只执行数据合并，**不执行调用方回调**（遵守「锁内不 await、不回调外部代码」）。提供的最小操作：
  - `SetScalar(field, value)`（含可空语义：`null` = 不改）
  - `SetKeyed(map, key, value)` / `RemoveKeyed(map, key)`（如 `ModelProps`）
  - `RecordRecent(model)`（内部做去重/截断，避免调用方持有列表）
  - `ReplaceCollection(field, items, baseRevision)`（如 `Providers`、`Projects`、`PinnedTabs`；锁内检查该字段的基线版本，变过则 `Conflict`，不静默覆盖）
  - `UpsertProvider(provider)` / `RemoveProvider(name)`（按 Name 标识的字段级操作，优于整表替换）
- `SettingsSnapshot.Revision` 只增字段地暴露给 Web GET，设置表单打开时记录 `_sourceRevision`；**只有集合/整表补丁**回带（`Providers`、整表 `ModelProps`、`Projects`、`PinnedTabs`），锁内不一致返回 `Conflict`。标量/单键补丁不带 revision：同一字段按「串行、最后一次显式写胜出」（§8 第 5 条）。
- `SettingsPatch` 只允许指定作用域白名单内的字段：`Workspace` 作用域收到 `Language`、`Providers`、`ModelProps`（未扩展前）等非覆盖字段时返回 `Invalid`（或在 View 中标记只读），绝不悄悄写全局或丢弃。

### 4.3 锁、严格读取与原子写

同一次 `Update` 的全部步骤在同一临界区内完成，顺序固定：

1. 取进程内门锁 + 跨进程命名 mutex：
   - 全局：沿用 `OpenLoop.settings`（`AppSettings.cs:781`）；
   - 工作区：`OpenLoop.settings.ws.<规范化路径的 SHA-256 前 16 字节 hex>`（避免路径字符与 mutex 名限制）。
   - 获取超时 5 秒 → `Busy`；**不再像旧 `Save()` 那样命名锁不可用时退回仅进程锁静默写入**，无法获得跨进程锁就失败并提示（宁可拒绝写入也不制造覆盖）。
2. **严格重读**当前文件文本（不走 `AppSettings.Load()` 的默认回退，也不走只读缓存）：
   - 文件不存在 → 以 `new AppSettings()` 为底（仅允许「首次创建」语义；若 patch 是修改既有字段且文件本应存在，由调用方决定是否接受，见 §6.4）；
   - 反序列化失败 → 走**损坏恢复流程**（同一锁内，顺序固定）：
     1. 只读查询状态存档：定位该 scope 的状态仓库 worktree（全局 `%APPDATA%\OpenLoop`、工作区 `<ws>\.openloop`），取 `settings.json` 最近一次已提交版本（`git -C <worktree> show <rev>:settings.json`），**不执行写工作树的 `checkout`**（写盘由后续原子替换统一完成）；查不到仓库/无提交/git 失败均视为无可用存档。
     2. 校验取回内容：必须能严格反序列化为合法设置对象；解析失败则视为该存档版本不可用，继续向更早提交回退（只回退到最近一个可解析版本，不无限翻历史；上限如最近 20 个提交）。
     3. 找到可用版本：把当前损坏文件先备份为同目录 `settings.json.corrupt-<yyyyMMdd-HHmmss>.bak`（不覆盖已有备份；白名单外不进状态存档），再按 §4.3 第 4 步用唯一临时名 + 原子替换写入恢复内容；日志记路径、所用存档提交与备份路径；`Changed` 事件告知界面刷新。恢复成功后继续把本次 patch 应用到恢复后的对象上（同一次锁内完成读改写），不让恢复版本与 patch 分成两次落盘。
     4. 无可用存档或所有候补版本都不可解析：**返回 `Corrupt`**，原文件**一字节不动**，不写临时文件、不替换、不备份改名；日志与 UI/Web 错误均给出文件路径和「状态存档无可用版本」的原因，由用户手工修复或从状态存档人工恢复。
   - 锁内恢复不需要像手工 `git checkout` 那样先停壳：写路径唯一且不休眠保存旧副本，恢复成功后立即 `Changed` 刷新所有界面快照，不会出现内存旧副本把恢复结果盖回去。
3. 对最新对象应用 `SettingsPatch`（只改 patch 列出的字段；集合操作做基线检查）。
4. 序列化到同目录唯一临时文件（UTF-8 无 BOM，沿用 `WriteIndented` 兼容旧格式），`File.Move(temp, path, overwrite: true)` 原子替换；`finally` 清理残留临时文件。失败保留旧文件。
5. 成功后使本进程读缓存失效并触发 `Changed(scope)`。
6. 读路径（`Read`/`AppSettings.Load`）永远看到旧或新完整文件，不会看到半截 JSON；读取与写入分离，读方法不建目录。

只读侧继续兼容现状：`AppSettings.Load()`（供 A/I 等只读调用）保留磁盘解析失败的默认回退，但**不得再被写路径使用**；建议壳 UI 用 `SettingsMan.Read` 获得 `Corrupt` 明确错误，避免界面显示默认值诱导用户再保存。A/I 若要感知错误可选提供 `TryLoad`，非本设计前置条件。

### 4.4 字段补丁与整对象退场

- 禁止新增/保留任何「拿 `AppSettings` 对象 `Save()`」的写路径；`SettingsMan.Update` 是全仓唯一落盘动作。
- WinForms 设置窗体：
  - 打开时记录 `_source = SettingsMan.Read(scope).Values` 与 `_sourceRevision`；
  - 点击保存时比较控件值与原快照，**只生成被用户改动字段的 patch**；未改字段不进入 patch，因此设置窗打开期间 Web/其它壳改的字段不会被旧副本覆盖；
  - 整集合（提供商列表、ModelProps 全表若整表编辑）若用户确实整表重排/删除，带 `baseRevision` 提交；锁内发现集合变了返回 `Conflict`，窗口提示重新读取/合并后再保存；
  - 删除 `Result = new AppSettings { ... }` 的整对象重建路径，从根上消除 §1.2 H1 的漏字段重置。
- 零散开关/下拉（语言、主题、窗口位置、标签、固定页签、模型、强度、只看免费、生图档位、上下文上限、安全回顾等）各自生成单字段/键级 patch，不再读写整对象。
- `DecisionEngine.DetectAsync` 不再自行 `settings.Save()`；探测产生 `ModelProps`/`DecisionModels` 的加密增量后调用 `SettingsMan.Update`（patch 只含探测改动的键），并按调用方 scope 决定写全局还是拒绝（Bot 下不写全局）。
- 所有壳侧视图不再共享可变 `_settings` 作为写缓冲；`_settings` 仅作只读展示快照，写入成功后由返回快照/事件刷新，避免一个视图的旧副本覆盖另一个视图的修改。

### 4.5 Bot / 工作区作用域

- Bot 壳（WinForms `-BotMode` 与控制台 `-BotMode`）的 `SettingsMan` 只签发 `Workspace(botWorkspace)` 写权限：
  - 设置页/Web `POST /api/settings` 只接受覆盖层白名单字段；全局专属区（提供商与密钥、主题/语言、Checkbox 之外的全局自动演进等）在 Bot 界面只读/隐藏并提示到正式壳修改；请求带了不可覆盖字段时返回 `Invalid`/忽略并给警告，绝不落全局。
  - `POST /api/image-profile`、模型/强度/只看免费/上下文等若映射到覆盖字段则写覆盖层；`ImageProfile` 已在 `WorkspaceSettings` 白名单内，可直接写覆盖层。
  - `DecisionEngine` 在 Bot 设置页内不写全局（见 §4.4）。
- Bot 读全局作底 + 现有覆盖层，不再用 `WorkspaceSettings.Capture(_settings)` 从全局整对象生成覆盖层；写覆盖层时在锁内严格读已有覆盖层，只更新本次 patch 字段，保留其它已有覆盖项。
- 正式壳在全局 scope 写；若正式壳 UI 也要修改某工作区覆盖层（如详情页安全回顾开关），同样走 `Workspace(ws)` scope 的字段 patch，与 Bot 壳串行。
- **覆盖层能力缺口（已拍板，§8 第 1 条）**：`WorkspaceSettings` 只扩展 `ModelProps`（按模型覆盖上下文上限），在 `Apply` 合并；`RecentModels` 在 Bot 下不落盘；`DisabledModels`、`AutoEvolve` 与提供商/密钥/主题/语言在 Bot 下只读并提示到正式壳修改。Bot Web 的 `context` 写覆盖层，`RecordRecent` 跳过，**任何情况都不退回写全局**。

## 5. 写入点迁移映射

| 现写入点 | 迁移后操作 |
|---|---|
| `MainForm.cs:1532` 启动加载 + 11 处 `_settings.Save()` | `SettingsMan.Read(Global)` 作展示快照；窗口位置/项目/标签/固定页签/语言/主题/关系板开关分别 `Update(Global, SetScalar/ReplaceCollection)` |
| `MainForm.cs:6063-6111` `ApplySettings` 整对象替换/保存 | `SettingsForm` 生成字段补丁 → `SettingsMan.Update(Global)`；Bot 下 `Update(Workspace(ws))` 仅白名单字段；成功后刷新 `_settings` |
| `SettingsForm.cs:491-503` `PersistChannels` | `Update(Global, {OpenCodeUrl/Password/DiscoveryFile/AcpAgents})` |
| `DecisionEngine.cs:185` | 返回探测增量，调 `Update` 写 `ModelProps/DecisionModels` 相应键；不再 `Save()` |
| `NewSessionView.cs:169,281,456` | 单字段 patch（OnlyFreeModels/Model 等） |
| `SessionView.cs:1024,1031,2617-2619`（非 Bot） | `Update(Global, 单字段)`；Bot 分支 `Update(Workspace(ws), 覆盖字段)`，不再 `Capture(global)` |
| `SessionView.cs:1575-1577`、`LoopView.cs:1584-1586` 安全回顾 | `Update(Workspace(ws), {SecurityReview})` |
| `LoopView.cs:1052-1073,1129,2700-2707` 模型/强度/生图/上下文 | 字段/键级 patch（`SetScalar`、`SetKeyed(ModelProps,key)`、`RecordRecent`） |
| `LedgerForm.cs:302` 决策模型选择 | `Update(Global, {DecisionModel})` |
| `MainForm.cs:6326-6423` Puppet `SetSetting`/`ConfigureProvider` | 每个动作生成对应字段 patch；`ConfigureProvider` 用 `UpsertProvider`，不整对象 Save |
| `SettingsApiHandler.cs:324` | 移到壳后按 scope 将请求体 nullable 字段转 patch（提供商用 Upsert/Remove/Replace+revision）；Bot 只接受覆盖字段；`Read` 时带 revision/scope 元数据 |
| `WorkerApiHandler.cs:62` `image-profile` | 壳侧 handler：正式 `Update(Global,{ImageProfile})`；Bot `Update(Workspace,{ImageProfile})` |
| `WorkerApiHandler.cs:442`、`LoopApiHandler.cs:648` `context` | 壳侧 handler：`Update(scope, SetKeyed(ModelProps, key, ...))`；Bot 需覆盖层扩 `ModelProps` 否则只读/不持久化 |
| `WorkerApiHandler.cs:643`、`LoopApiHandler.cs:938` `RecordRecent` | 壳侧 handler：`Update(Global/Workspace, RecordRecent)`（按 scope 决策） |
| `LoopApiHandler.cs:241` `/api/loop/auto` | 壳侧 handler：`Update(Global,{AutoEvolve})`（Bot 无 I，不走此端点） |
| `WorkspaceSettings.Save` 所有调用 | 全部改为 `SettingsMan.Update(Workspace(ws), patch)`；`WorkspaceSettings.Save` 不再公开 |

## 6. 可行性核查：漏洞、冲突与边界

### 6.1 可行性结论

**可行，但前提是「Web 宿主迁壳」与「壳侧所有设置写入都改走 SettingsMan」同轮完成**；只把 `SettingsApiHandler` 搬到壳而不改写入语义，只会把全局覆盖和 Bot 越界写从 A/I 挪到壳。

- 依赖无阻碍：`SettingsMan` 及 `WorkspaceSettings`/`AppSettings` 均在 Service/Core，壳（WinForms 与控制台）都引用 Service，无 WinForms 依赖。A/I 只读无需加载 SettingsMan。
- 锁与存储是现成能力：命名 mutex + 原子临时文件替换已存在（`AppSettings.cs:783-829`），只需把「读改写」纳入锁并补工作区层锁与严格读取。
- 主要工作量在 UI 与 Web handler 的调用形态改造（整对象 → 字段补丁/冲突处理），不是引入新基础设施。

### 6.2 逻辑漏洞与冲突清单（按严重度）

| 编号 | 级别 | 问题 | 处理/验收 |
|---|---|---|---|
| C1 | 高 | 壳长期 `_settings` 旧快照整对象写回（F-112c4fe3）；设置窗打开期间外部写入被盖。 | 禁止整对象 `Save()`；字段补丁 + 锁内重读；单测并发改不同字段均保留。 |
| C2 | 高 | `Load→改→Save` 无整体锁；`Load` 失败退默认后保存清空（F-ab1240cc）。 | 锁包住严格重读→（损坏时先查状态存档恢复）→补丁→原子写；无可用存档时拒绝写入并保留原文件；单测覆盖恢复成功与恢复失败两种分支。 |
| C3 | 高 | `SettingsForm.Result` 漏字段导致保存时重置 `RecentModels`/`ImageProfile`/窗口/标签/AutoAdopt 等（H1）。 | 删除整对象 Result；仅对用户改动字段发 patch；回归测试保存设置不改无关字段。 |
| C4 | 高 | Bot 写全局 + 覆盖层整表重置 + `DecisionEngine` 在 Bot 设置窗写全局（H2）。 | Bot scope 只接受白名单；覆盖层锁内严格读后字段更新；设置页/决定引擎按 scope 分流/禁用；回归测试 Bot 保存不改全局字节。 |
| C5 | 高 | 覆盖层损坏被当无覆盖，`?? new WorkspaceSettings()` 后写一项覆盖整文件（H3）。 | 写路径严格读；损坏先查工作区状态存档恢复（恢复前备份损坏文件）；无可用存档则拒绝并保留；`WorkspaceSettings.Load` 只读仍兼容但写路径不得用其 null 判断创建。 |
| C6 | 中 | 工作区覆盖层写无跨进程锁；正式壳与 Bot 壳可同时写同工作区的不同字段。 | 每工作区独立命名 mutex + 字段补丁；并发安全回顾 vs 模型保存互不丢。 |
| C7 | 中 | `DecisionEngine` 是隐藏异步写者，持有传入的设置对象（可能是设置窗 `_source`）直接保存。 | 改为返回增量并走 SettingsMan；不持有可变对象；按 scope 写/不写。 |
| C8 | 中 | Web `SettingsApiHandler` 无 Bot 判定；提供商/插件写与 `settings.json` 非原子；插件清单写失败仅日志后仍返回成功（`SettingsApiHandler.cs:274-291`）。 | 壳侧 handler 注入 scope；插件清单仍归 PluginStore，但与设置写入分开并返回逐项错误/明确部分成功（或在 UI 立即重读）。 |
| C9 | 中 | 整集合覆盖无并发保护（Providers/ModelProps 等）：两个编辑者基于同一旧列表保存，后写覆盖先写。 | 集合/整表操作携带读时 revision；锁内校验，冲突返回 `Conflict`，不静默合并/覆盖。 |
| C10 | 中 | 过渡期旧二进制：旧壳 / 旧 A/I 回退 handler 仍用旧整对象 Save，即使 named mutex 相同也无法防止读改写丢失。 | 过渡版本把 A/I fallback handler 与壳代码同版切换为 SettingsMan；文档说明升级窗口内旧壳进程仍可能整对象覆盖，交接重启后消失；不宣称对旧二进制提供完全并发保证。 |
| C11 | 中 | Bot 可覆盖字段集缺失：`ModelProps`/`RecentModels` 等无覆盖层落点，Web 端对应写 action 在 Bot 下无合法目标。 | 已拍板（§8 第 1 条）：只扩 `ModelProps`；`RecordRecent` 在 Bot 下跳过；其余只读。任何情况不退回写全局。 |
| C12 | 中 | UI 线程同步等锁最多 5 秒会冻结界面（Windows 壳设置保存/开关）。 | SettingsMan 核心同步；UI 层异步调用 + 超时错误提示 + 事件刷新，不在 UI 线程 `.Wait()`。 |
| C13 | 低 | 只读缓存按 `LastWriteTimeUtc + Length` 判断（`AppSettings.cs:689-714`），多进程高频/低时间精度文件系统理论上可能命中旧文本。 | 写后本进程主动失效；跨进程可在文件里加单调修订字段或改为按内容/更高精度标识校验；至少在目标 NTFS/ext4 上测试同长度连续写入可读新值。 |
| C14 | 低 | 读端 `AppSettings.Load` 对损坏静默退默认，界面可能显示默认值；虽不写盘但误导用户。 | 壳 UI/Web 的 `Read` 返回 `Corrupt` 并附带是否有可恢复的状态存档版本（只读检查，不在 `Read` 里写盘）；恢复写入走 `Update`/壳显式恢复动作。后续再评估是否给 A/I 增加 `TryLoad` 诊断。 |
| C15 | 低 | `SettingsMan` 若允许锁内任意 `Action<AppSettings>` 回调，可能重入/外部阻塞/异常污染锁。 | 只接受声明式 patch，锁内不调用外部代码、不 await；测试死锁/递归更新被拒绝。 |
| C16 | 低 | 依赖对 mutex 不可用吞异常退回进程锁的旧习惯会制造假安全。 | 新写路径拿不到跨进程锁返回 `Busy`，不退回无锁写（§4.3）。 |

### 6.3 与 Web 宿主迁壳的接口

- `DESIGN-WEB-SHELL.md` P2 的设置写归壳步骤依赖本文 §4 的 SettingsMan 核心；建议先做 S1 核心（纯 Service 单测），再做 P2 Web 设置 handler 与壳 UI 迁移。
- 壳内 Web 与 WinForms UI 共用同一 `SettingsMan` 实例时，Web 改设置后 `Changed` 事件可直接刷新 WinForms 快照（原先 A 写盘后 WinForms 壳不知道）。
- A/I 作为只读消费者，继续用 `AppSettings.For(workspace)` 取全局+覆盖层；不依赖壳进程在线，壳退出期间仍可读盘。

### 6.4 文件损坏与首次创建

- 损坏（文件存在但无法解析）：`Update` 在锁内先查状态存档，取回最近可解析的已提交版本 → 原损坏文件备份为 `*.corrupt-<时间戳>.bak` → 原子写恢复版 → 继续应用本次 patch；无可用存档（或都不可解析）则返回 `Corrupt`、原文件一字节不动。`Read` 是只读方法，不写盘：返回 `Corrupt` 并标明存档里是否有可恢复版本（供 UI 发起恢复或启动流程调用恢复动作）。
- 缺失：`Global`/覆盖层不存在时视为默认/无覆盖；`Update(Global, ...)` 允许首次创建；`Update(Workspace, ...)` 在用户显式保存时创建覆盖层；文件存在但解析失败走损坏分支，不创建默认替代。
- 状态存档的恢复介质以字节级原样为准（`DESIGN-STATE-HISTORY.md` §5 `.gitattributes * -text`）；恢复前若 `Read` 因损坏失败，壳启动流程可对「损坏且存档有可用版本」的 scope 调一次 `Update` 的恢复入口（空 patch）完成恢复并刷新界面。

### 6.5 并发语义概括

- 不同文件（全局 vs 各工作区覆盖层）：独立锁，可并行。
- 同一文件不同字段：锁内重读后只改补丁字段，全部保留。
- 同一字段：串行，最后一次显式写生效；带基线且检测到变化可返回 `Conflict`（设置窗/集合默认带基线）。
- 集合字段：按身份操作（Provider Name、ModelProps key）优先；整表替换必须带 `baseRevision`，否则拒绝或退化为非冲突场景，避免静默吞并。

### 6.6 不在 SettingsMan 内的写

`PluginStore.Save`（插件提供商写回 `plugin.json`，`SettingsApiHandler.cs:276`）、`SkillStore.SetEnabled`/`Install`/`Uninstall`、`ExtensionStore.Save`、`WorkspacePermissions`、`WorkspaceLease` 等继续由各自 Store 负责；但其调用从 A/I Web handler 迁到壳后，同样要按壳形态/工作区路由，并修正吞错后仍报成功的语义（见 C8）。不能把这些写入误并入 `settings.json` 的原子事务里。

## 7. 落地顺序与验证

| 阶段 | 内容 | 验证 |
|---|---|---|
| S1 | 新增 `SettingsMan` 核心（Service/Config）：Global/Workspace scope、严格读取、命名锁、字段补丁/键级/集合 revision、原子写、损坏先查状态存档恢复（无存档/存档不可解析则拒绝）、Changed 事件；旧 `Save` 暂留待迁移 | Service.Tests：并发不同字段不丢；损坏+有效存档恢复并留损坏备份；损坏+无/坏存档返回 Corrupt 且文件字节不变；工作区锁并发不丢；集合冲突返回 Conflict；路径规范化 |
| S2 | 壳 UI 逐点迁移：`MainForm` 长期副本、`SettingsForm` 补丁/删 Result 白名单重建、`DecisionEngine` 增量、SessionView/LoopView/NewSessionView/LedgerForm/`SetSetting`/`ConfigureProvider`；Bot scope 走 Workspace 且只读全局区 | 单测 + WinForms 手工/自动：并发改不同字段都保留；保存设置不动窗口/标签/RecentModels/ImageProfile；Bot 设置保存不改全局文件。**2026-12-17 已实现**：`SettingsWrites`（读快照→副本改→差量 patch→Update）、`SettingsForm.Patch`（删整对象 Result 写回）、`_settings` 改为 Changed 事件刷新的只读快照、`ClearScalar`；App.Tests 66 / Service.Tests(SettingsMan\|WorkspaceSettings) 18 通过 |
| S3（与 Web 迁壳 P2 同步） | `SettingsApiHandler`/Worker/Loop 设置副作用改由壳调用 SettingsMan；Bot 白名单/`ModelProps` 决策；A/I 回退 handler 同版改调 SettingsMan | Web API 测试：正式全局、Bot 覆盖层；并发保存不丢；无活壳 Web 时回退仍安全；Bot 全局 mtime 不变 |
| S4（已换版验证，Web 侧） | 删除 `AppSettings.Save`/`WorkspaceSettings.Save` 公开写入口与 `WorkspaceSettings.Capture`；Unix 0600 权限收敛移到 `SettingsMan.TryWriteAtomic`；文档同步（`ARCHITECTURE.md` §10/§13、`DESIGN-DUAL-PROCESS.md` §5） | grep 全仓无 `settings.Save()`/`overlay.Save`/`Capture(`；Release 构建 exit=0、相关测试 79 通过 |

## 8. 已拍板（2026-12-17）

1. **Bot 覆盖层范围（原 Q1）——按建议执行**：`WorkspaceSettings` 只扩展 `ModelProps`（按模型覆盖上下文上限）并在 `Apply` 合并；`RecentModels` 在 Bot 下不落盘（选模型只影响本会话）；`DisabledModels`、`AutoEvolve`、提供商与密钥、主题/语言在 Bot 下只读，并提示到正式壳修改。Web 的 `context` 在 Bot 下写覆盖层，`RecordRecent` 在 Bot 下跳过，任何情况都不退回写全局。
2. **「损坏文件」的含义与处理（原 Q2，2026-12-17 修订：先查 git 存档恢复）**：指 `settings.json` / `.openloop/settings.json` **文件存在但无法解析**——典型来源是旧 `Save()` 直接覆盖写在中间崩掉留下半截 JSON、手工编辑语法错误、被非 UTF-8 工具改写编码。它与「文件不存在」是两件事：不存在=用默认值且允许首次写入；损坏=数据还在盘上、只是读不出来。处理顺序：① **先查状态存档恢复**（`DESIGN-STATE-HISTORY.md` 的本地状态 git 仓库里该文件最近的可解析已提交版本；取 `git show <rev>:settings.json` 校验可解析后，原损坏文件备份为 `*.corrupt-<时间戳>.bak`，再原子写回恢复版并继续本次操作）；② **再按推荐设计做**：存档不存在、不可解析或 git 读失败时，写路径拒绝写入并返回 `Corrupt`，原文件一字节不动，界面/Web 明确报错并给出文件路径，让用户先备份或手工修复；**不自动改名、不自动用默认值覆盖**。本期不做「一键重置损坏设置」按钮。状态存档 P1–P4 已落盘（2026-12-17）；无存档时按 §7 S1 的降级分支处理。
3. **配置文件数量（原 Q3）——维持单文件**：不拆 `shell.json`；全局设置仍是 `%APPDATA%\OpenLoop\settings.json` 一份，壳专属字段（窗口/标签/Projects）与运行参数同文件，由 SettingsMan 按字段补丁写入。
4. **写接口唯一（原 Q4）——只留 SettingsMan**：`AppSettings.Save()` 与 `WorkspaceSettings.Save()` 直接删除，不保留 `internal` 逃生口；序列化只在 SettingsMan 内部实现。全仓不得再有「拿对象写盘」的路径。
5. **revision（原 Q5）——只在必要处加**：仅集合/整表操作（`Providers`、整表 `ModelProps`、`Projects`、`PinnedTabs`）携带读时 `revision`，锁内校验不一致返回 `Conflict`；标量/单键补丁不带 revision（同一字段按最后显式写生效）。理由：整表替换是两个编辑者互相吞并的唯一途径，标量补丁没有这个问题，加 revision 只会让前端多背一份状态。若前端本期不改，Web 的整表保存退化为无冲突保护（WinForms 侧仍带 revision）。

## 9. 备注

- 2026-12-17 现状：S1（`SettingsMan` 核心）、S2（壳 UI 逐点迁移）、S3（Web 设置写归壳）、S4（删除 `Save`/`Capture` 公开写入口）均已落盘；S2/S3/S4 已随换版验证（S4 的 Web 侧已实测只改目标字段并恢复原样；WinForms 设置页与 Bot 壳覆盖层写入待人工核验）。行号以 2026-12-17 工作树读码为准。
- 相关既有 finding：`F-ab1240cc`（settings 无锁/损坏清空）、`F-112c4fe3`（壳长期副本整对象保存）；本轮新确认 H1–H3 与 C 清单待记账。
