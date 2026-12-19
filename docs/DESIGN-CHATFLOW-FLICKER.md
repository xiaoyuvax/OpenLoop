# 设计：WinForms 壳的闪白 / ChatFlow 闪烁排查存档（会话接续用）

> 状态：**已解决（2026-12-19 换版实测通过）**。定案方案：显示瞬间用 DWM cloak 遮挡（`UiStyle.CloakOnShow`）+ ChatFlow 自身 `WS_EX_COMPOSITED`；聊天窗不再设窗口级 `WS_EX_COMPOSITED`。见 §4 末条、§5 第 0 条。
> 失败路线与证据保留在 §4/§5，避免重复踩。
> 关联：`docs/ARCHITECTURE.md`、`docs/DESIGN-BOT-MODE.md`，源码 `src/OpenLoop.App/UiStyle.cs`、`MainForm.cs`、`FloatingSessionForm.cs`，
> ChatFlow 组件 `D:\PUB\OpenLoop\src\ChatFlow`（`ChatFlowControl.cs`、`ChatMessageRow.cs`）。

## 1. 问题与现象（按用户实测演进）

1. **showing 白块（最早就有的问题）**：深色主题下，设置窗 / 记忆账本 / 迭代窗 / 主窗体（MainForm）打开或恢复（Hide→Show）时，**控件区域闪现白色块、很快被覆盖**；标题栏不闪，resize 不闪。
2. **ChatFlow 文字闪烁**：WS_EX_COMPOSITED 开着时，转移焦点闪一次、新 FCTB 行出现时上方 FCTB 行都闪一下、滚动到底/「工作中」胶囊转动时持续闪。
3. **焦点切换抖动**：`OnRowFocused` 无条件 `RemeasureLayout()` 导致整屏重测重排。
4. **Hide→Show 后退化**：启用过 WS_EX_COMPOSITED 后，Hide→Show 一次，就从此像「合成常驻」一样闪——即使 ExStyle 读出来合成位已是 0。

## 2. 已确认的事实（实验证据）

### 2.1 WS_EX_COMPOSITED 的作用与取舍
- **治 showing 白块有效**：非聊天窗（设置窗/账本/迭代窗/About/…）在 `CreateParams` 常驻 WS_EX_COMPOSITED → 白块治住（用户实测）。
- **副作用是 ChatFlow 文字闪**：WS_EX_COMPOSITED 让整窗离屏合成、每帧重绘都走合成，与 ChatFlow（FCTB 富文本自绘）的重绘路径叠加就闪。
- **对比实验**（三 bot 实例，`--composed`/`--nobuffer` 等开关，现已移除）：
  - baseline（无 COMPOSITED + 开双缓冲）：**不闪，换行稳**（体验最好）；
  - current（有 COMPOSITED + 开双缓冲）：闪（甚至比主壳更明显）；
  - nobuffer（有 COMPOSITED + 关双缓冲）：闪、略更明显。
  → 结论：**闪烁由 WS_EX_COMPOSITED 引入**，与 ChatFlow 自身双缓冲开/关无关。
- 独立会话浮动窗口（拖出的 tab 页窗口）也承载 ChatFlow，必须与 MainForm 同一套处理（已抽 `FloatingSessionForm`）。

### 2.2 动态开关：初始加载 vs Hide→Show 的关键差异
- 初始加载：`CreateParams`（**建窗时**）带 WS_EX_COMPOSITED → 显示（合成治白块）→ `OnVisibleChanged(Visible=true)` 里 `BeginInvoke(关合成)` → **关合成生效** → 之后运行中 **不闪**（用户确认 perfect）。
- Hide 时（曾用 `SetComposited(true)` **运行时**用 SetWindowLong 加回合成）→ Show → 再 `SetComposited(false)` 去位 → **不生效**：ExStyle 位读出来是 0（`CompositedExStyle()`＝0x50100），但**行为仍像合成常驻**（转移焦点闪、新 FCTB 上方闪）。
- **关键推断（未验证）**：WS_EX_COMPOSITED 的合成态是窗口创建时由 Windows 建立的；运行时 SetWindowLong 去位不会撤销已建立的合成态。要让关合成真正生效，可能需要「重建窗口句柄」（`RecreateHandle`，让 CreateParams 重新执行）等「恢复动作」。用户也推测「关了合成之后还需要做一系列初始化动作才能恢复到最初的状态」。
- 用户另观察：从头启动时窗体加载很长，看到的未绘制区是**黑色方块（不是白）**（MainForm.BackColor=`UiStyle.Page` 深色、`_root.BackColor=UiStyle.Page`）——所以「初始加载不闪白」是否真是合成的功效，仍待确认（曾临时注释 CreateParams 的合成做对照实验，现已恢复）。

### 2.3 运行时观察工具
- `MainForm.CompositedExStyle()`（`[PuppetAction]`）→ 返回主窗体当前 ExStyle；含 `0x02000000` = 合成开。
  实测：启动后 0x50100（合成位 0 = 关）。UI 实测用 Puppet `invoke MainForm CompositedExStyle []`。
- 方案已有测试钉住：`tests/OpenLoop.App.Tests/CloakLifecycleTests.cs`（`UiStyle.CloakLifecycle` 状态机，9 例；DWM 属性与句柄部分由换版后 Puppet `Cloaked()` 核验）。

### 2.4 ChatFlow 自身的防抖改动（已进 ChatFlow 0.1.100/0.101）
- `ChatFlowControl.PlaceRow`：`Relayout` 两处 `SetBounds` 改为 bounds 没变就跳过（WinForms SetBounds 即使值不变也 Invalidate → FCTB 重绘闪 → 「新 FCTB 出现时上方 FCTB 闪」）。
- `ChatFlowControl.OnRowFocused`：只在存在未实测行时才 `RemeasureLayout()`（原来每次焦点进入都清空行高缓存重排 → 「焦点切换抖一下」）。
- `ChatMessageRow.RowTextBox()` 构造：初始按 `ChatTheme.Current?.Back` 设 `BackColor`/`IndentBackColor`（FCTB 基类默认 White/WhiteSmoke；Bind 前可能被画一帧白底）。
- 这些改动**不等于**解决 WS_EX_COMPOSITED 引起的闪烁；用户实测「Hide→Show 后长闪」是合成态残留所致。

## 3. 当前代码状态（2026-12-19 最后一版：DWM cloak）

- `UiStyle.cs`：
  - `ExStyleOf(Control)` 保留（Puppet 诊断 `CompositedExStyle()`）；旧 `WithComposited`/`SetComposited` 已删；
  - **DWM cloak**：`CloakOnShow(Form)` —— 建句柄即 cloak；`VisibleChanged(显示)`/`Shown` 里 `BeginInvoke` 先 `Invalidate(true)` + `RedrawWindow(RDW_INVALIDATE|ERASE|FRAME|ALLCHILDREN|UPDATENOW)` 同步画完整窗树，再 `DwmSetWindowAttribute(DWMWA_CLOAK,0)` 揭开；隐藏时重新 cloak；排队期间又隐藏则保持遮住。`IsCloaked` / `SetCloak` 为其辅助；状态转移在 `CloakLifecycle`（纯逻辑，`tests/OpenLoop.App.Tests/CloakLifecycleTests.cs` 9 例钉住）；
  - 旧的 `SetComposited`（运行时 SetWindowLong 开关合成）与其 P/Invoke **已删除**（实测撤不掉合成态，方案废弃）。
- `MainForm.cs`：
  - `CreateParams` **不再带 WS_EX_COMPOSITED**（只补 WS_THICKFRAME/WS_MAXIMIZEBOX）；构造里 `UiStyle.CloakOnShow(this)`；
  - `OnVisibleChanged`/`_compositedClosedOnce`（合成动态开关）**已删除**；
  - `ShowFromTray`：Show/Activate 后 `Invalidate(true); Update();`（缩小无合成时的 showing 空窗，cloak 之外的第二层兜底）；
  - `FloatTabWindow` 用 `FloatingSessionForm`，Show 前 `UiStyle.CloakOnShow(form)`；
  - Puppet 诊断：`CompositedExStyle()`（应恒为无合成位）、`Cloaked()`（正常显示后应为 false）。
- `FloatingSessionForm.cs`：**不设窗口级 `WS_EX_COMPOSITED`**，只靠 `CloakOnShow`；`Cloaked()` PuppetAction 同主窗。
- **SettingsForm（2026-12-19 用户反馈 Tab 内列表滚动频繁闪，同 ChatFlow 类问题）**：去掉窗口级 `CreateParams` WS_EX_COMPOSITED，构造里改挂 `UiStyle.CloakOnShow(this)`；加 `CompositedExStyle()` / `Cloaked()` Puppet 诊断（应无合成位、显示后 cloak=false）。
- **其余窗口全量迁移（2026-12-19，用户要求「凡用 WS_EX_COMPOSITED 的都改」）**：LedgerForm、IterationForm、AboutForm、EvalReportForm、ExtensionEditForm、FindingDetailForm、ImagePickerForm、ModelPropsForm、NotificationsForm、PluginEditForm、RuleForm、TempCleanupForm、WorkspaceHarnessForm 全部删掉 `CreateParams` 的 WS_EX_COMPOSITED，构造里改挂 `UiStyle.CloakOnShow(this)`。
  至此 `src/OpenLoop.App` 下已无 `cp.ExStyle |= 0x02000000`（仅 ChatFlow 控件自身保留，见上）。
- 临时 bot 命令行切换参数（`--composed`/`--nobuffer`/`--noinherit`）**已移除**；ChatFlow 组件的 `DisableOwnDoubleBuffer` 静态开关**保留**（组件层）。
- 其余三个 `CreateParams`（`ImprovePick`、`InfoTipWindow`、`ShellRestartBanner`）只设层级/工具窗/阴影样式，本就不带 `WS_EX_COMPOSITED`，未改。

## 4. 当前效果（用户实测，2026-12-18 末轮）
- 「只在首次显示后关一次合成、之后 Hide→Show 不再碰 ExStyle」那版（壳 0.1.203）：
  **首次显示后完全不闪**；但 **Hide→Show 闪白回来了**（因为 Hide 不再开合成）。
- 用户确认：**Hide 时启用合成确实解决闪白**——问题是 Show 后关合成不生效（合成就留在开着）。
- **当前源码（未构建/未换版/未验证）**：Hide 时改成 **`RecreateHandle()` 重走建窗**（MainForm + FloatingSessionForm 的 `OnVisibleChanged` 隐藏分支，`BeginInvoke` 里行；`_recreatingHandle` 防重入）——
  让 `CreateParams` 重新执行（建窗时带 WS_EX_COMPOSITED），模拟「初始加载：建窗带合成 → 显示 → 关合成生效」那条路。
  `UiStyle.SetComposited` 的 RedrawWindow 恢复动作仍在（关合成后强制整窗重绘）。
- 壳 0.1.204（双向管理 + RedrawWindow）实测：**首次显示不闪，但 Hide→Show 之后还是要闪** → RedrawWindow 恢复动作不足以撤销合成态，已换 RecreateHandle 方案。
- **2026-12-19（源码已改、未换版未验）**：`FloatingSessionForm` 彻底去掉窗口级 `WS_EX_COMPOSITED`（删 `CreateParams` 与 `OnVisibleChanged` 里的关合成），只留 ChatFlow 自身那层合成。
  依据：`ChatFlowControl.CreateParams` 一直自带 `WS_EX_COMPOSITED`（ChatFlowControl.cs:789-799），浮窗再带一层就是双重合成；
  浮窗是「建窗带合成 → Show → 关合成」，与 MainForm 走同一条路却仍闪，怀疑关合成对已建浮窗不生效。
  验法：换版后拖出会话浮窗，看拖出瞬间/之后是否还闪；不闪即坐实浮窗窗口级合成是闪源。
  代价：浮窗首次 Show 的 showing 白块不再由窗口合成兜底（ChatFlow 自身合成仍在）。
- **2026-12-19 实测（ChatFlow 0.1.102，已回退到 0.1.103）**：`ChatFlowControl` 去掉自身 `WS_EX_COMPOSITED` 的对照实验**失败**：
  ①深色主题下主窗/浮窗**背景闪白依旧**（说明白源不是 ChatFlow 的离屏缓冲）；
  ②虚拟化行复用/搬移的**抖动回归**（子控件逐帧重绘）。→ 已恢复 `CreateParams`，`WS_EX_COMPOSITED` 对该控件是必需的。
  附带确认：深色主题下窗口类背景刷实测已是纯黑（`#000000`，`SystemColors.Control=#202020`），「擦底色擦出白」这条路排除。
- 结论：**「显示瞬间背景闪白」与 ChatFlow 无关，也不由窗口底色造成**；它只被「窗口级合成」掩盖（合成期间整帧原子贴出），
  而窗口级合成又会让 ChatFlow 文字闪 —— 这才是真正要解的死结。下一步只能定位「首帧白源」本身（哪一层在窗口可见后、内容画上之前画了白）。
- **2026-12-19（已换版实测通过）**：回退 ChatFlow 的 `CreateParams`（恢复 `WS_EX_COMPOSITED`，版本 0.1.102 → **0.1.103**，止抖动）；
  壳侧改走 **DWM cloak**：`UiStyle.CloakOnShow(form)` 建句柄时 cloak、显示后 `BeginInvoke` 先 `RedrawWindow(UPDATENOW)` 同步画完整窗树再解除 cloak、隐藏时重新 cloak；
  接入 `MainForm` 构造与 `FloatingSessionForm`（`FloatTabWindow` 在 Show 前挂）；并加 `Cloaked()` PuppetAction 供换版后核验（显示完应为 false）。
  思路：cloak 期间窗口不参与 DWM 合成，用户看不到未绘制帧；解除时已是一张画好的帧，最差也是黑不是白，且不常驻合成不影响 ChatFlow 运行中重绘。
  **结果（用户实测）**：深色主题背景闪白消失，ChatFlow 也不抖；Puppet `Cloaked()` 读回 `false`（遮罩正常解除，窗口未卡住）。
  → 这是本问题的**定案方案**：显示瞬间的未绘制帧用 DWM cloak 遮，不用窗口级 `WS_EX_COMPOSITED`。

## 5. 未决 / 下一步
0. **已定案**：DWM cloak（`UiStyle.CloakOnShow`，MainForm + FloatingSessionForm）+ ChatFlow 0.1.103 自身 `WS_EX_COMPOSITED`。
   核验项 V-9e4d9742 已 verified。以下 1-3 条是失败路线的存档，不要再走。
1. ~~双向管理 + `RedrawWindow` 恢复动作~~ **实测无效**（壳 0.1.204：首次显示不闪，Hide→Show 之后仍闪）。
2. ~~`RecreateHandle()` 重走建窗~~ 有异常中间状态、仍闪，已回退；且重建主窗句柄会波及子控件/WebView2(BrowserView)/Puppet。
3. ~~窗口级 `WS_EX_COMPOSITED`（建窗带、显示后关）~~ 会让 ChatFlow 文字闪，且运行时去位撤不掉合成态。
4. 回归核验项（`.openloop/loop/`）：
   - **V-9e4d9742**（verified）：DWM cloak 方案换版实测通过（深色无白闪、ChatFlow 不抖、`Cloaked()=false`）；
   - **V-09316c76**（dropped）、**V-7b900eb2**（dropped）：随旧合成方案一并作废，不再核验；
   - **V-37b35688**（visual/manual/open）：PlaceRow + OnRowFocused 防抖；
   - V-1a706de1 / V-774343e8 / V-204bf78f / V-2073f8e0 / V-d74be5de(verified) / V-fd1081b7(verified) / V-e47ff068 等历史项。

## 6. 相关历史结论（别重复踩）
- 在 `UiStyle` 里写过 `form.Paint += Recurse`（每帧递归改子控件 BackColor）→ 重绘风暴 → **加重闪白**，已删（**不要再在 Paint 里改 BackColor**）。
- `Application.SetColorMode(Dark)` 只在首次 `Apply` 设一次（`ColorModeSet`）。
- AntdUI.Tabs Card 型：选中字色 = `Fill ?? Primary`，`Fill` 同时是「未选中标签底」——改 `Fill` 会两头变；`BackColor` 不参与标签绘制。
- TabPage 在 `tabs.Pages`（不在 tabs.Controls），`InheritDefaultBackColor` 普通 Recurse 到不了，已加 `foreach (AntdUI.TabPage page in tabs.Pages) InheritDefaultBackColor(page);`。
- FCTB 基类构造默认 `BackColor=White`、`IndentBackColor=WhiteSmoke`。
- `ChatFlowControl.OnVisibleChanged`：`laidOutHidden`（隐藏期间 Relayout）→ 显示时 `RemeasureLayout()`。
