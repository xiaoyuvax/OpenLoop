# 设计：WinForms 壳的闪白 / ChatFlow 闪烁排查存档（会话接续用）

> 状态：**未完结**。这是排查过程的「问题前后事实」存档，供会话被压缩后接续用（日期 2026-12-18）。
> 当前壳：0.1.203、ChatFlow 0.1.101。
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
- ChatFlow 侧改动已有测试钉住：`tests/OpenLoop.App.Tests/WithCompositedTests.cs`（`UiStyle.WithComposited` 位逻辑，5 例）。

### 2.4 ChatFlow 自身的防抖改动（已进 ChatFlow 0.1.100/0.101）
- `ChatFlowControl.PlaceRow`：`Relayout` 两处 `SetBounds` 改为 bounds 没变就跳过（WinForms SetBounds 即使值不变也 Invalidate → FCTB 重绘闪 → 「新 FCTB 出现时上方 FCTB 闪」）。
- `ChatFlowControl.OnRowFocused`：只在存在未实测行时才 `RemeasureLayout()`（原来每次焦点进入都清空行高缓存重排 → 「焦点切换抖一下」）。
- `ChatMessageRow.RowTextBox()` 构造：初始按 `ChatTheme.Current?.Back` 设 `BackColor`/`IndentBackColor`（FCTB 基类默认 White/WhiteSmoke；Bind 前可能被画一帧白底）。
- 这些改动**不等于**解决 WS_EX_COMPOSITED 引起的闪烁；用户实测「Hide→Show 后长闪」是合成态残留所致。

## 3. 当前代码状态（2026-12-18 最后一次落盘）

- `UiStyle.cs`：
  - `WithComposited(long, bool)`、`SetComposited(Control, bool)`（P/Invoke SetWindowLongPtr + SetWindowPos SWP_FRAMECHANGED）、`ExStyleOf(Control)`；
  - `SetComposited` 关合成时已加「恢复动作」：关合成后 `RedrawWindow(RDW_INVALIDATE|ERASE|ALLCHILDREN|UPDATENOW|FRAME)`（要求 Windows 按新 ExStyle 重新评估合成态）；`RedrawWindow` 的 P/Invoke 已加。
- `MainForm.cs`：
  - `CreateParams` 带 WS_EX_COMPOSITED（`cp.ExStyle |= 0x02000000`）；
  - `OnVisibleChanged`：**已改回双向管理**——`Visible` → `BeginInvoke(SetComposited(false))`；`!Visible` → `SetComposited(true)`；
  - `ShowFromTray`：Show/Activate 后 `Invalidate(true); Update();`（无合成时缩小 showing 白块，V-7b900eb2）；
  - `FloatTabWindow` 用 `FloatingSessionForm`。
- `FloatingSessionForm.cs`：**不设窗口级 `WS_EX_COMPOSITED`**（2026-12-19 改：删 `CreateParams` 与关合成逻辑，重绘交给 ChatFlow 自身合成；见 §4 末条）。
- 非聊天窗（SettingsForm、LedgerForm、IterationForm、AboutForm、EvalReportForm、ExtensionEditForm、FindingDetailForm、ImagePickerForm、ModelPropsForm、NotificationsForm、PluginEditForm、RuleForm、TempCleanupForm、WorkspaceHarnessForm）各自 `CreateParams` 常驻 WS_EX_COMPOSITED。
- 临时 bot 命令行切换参数（`--composed`/`--nobuffer`/`--noinherit`）**已移除**；ChatFlow 组件的 `DisableOwnDoubleBuffer` 静态开关**保留**（组件层）。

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
- **2026-12-19（源码已改、未换版未验）**：`ChatFlowControl` 也去掉自身的 `WS_EX_COMPOSITED`（删 `CreateParams`，组件 0.1.102）。
  依据：深色主题下窗口类背景刷实测已是纯黑（`#000000`），底色无白可擦；剩下唯一白色来源是该控件常驻的离屏合成缓冲。
  重绘改由 `OptimizedDoubleBuffer | AllPaintingInWmPaint` 承担（文档 §2.1 对照实验：无 COMPOSITED + 开双缓冲体验最好）。
  验法：换版后深色主题下看主窗/浮窗是否还「背景闪白」，同时确认行复用/移动时文字不闪。

## 5. 未决 / 下一步
1. **本轮要验的**：双向管理 + `RedrawWindow` 恢复动作 **实测无效**（壳 0.1.204：首次显示不闪，Hide→Show 之后仍闪）。
   → 已改 **Hide 时 `RecreateHandle()` 重走建窗**（MainForm + FloatingSessionForm）。换版后验：①首次显示后不闪；
   ②Hide→Show 恢复不闪白；③Hide→Show 之后运行（转移焦点/新 FCTB/滚动）仍不闪；④`CompositedExStyle()` 读出合成位 0。
2. **若 RecreateHandle 也不成/有副作用**：Check 是否 `RecreateHandle` 真的重走了 CreateParams（带合成）；风险：主窗体重建句柄会波及子控件/WebView2(BrowserView)/Puppet 等。
3. 验证「初始加载不闪白」是否真由合成造成（曾临时注释 CreateParams 合成做对照，已恢复）。
4. 回归核验项（`.openloop/loop/`）：
   - **V-09316c76**（open）：合成只在首次显示后关一次、Hide→Show 不再碰 ExStyle——首次显示不闪已验证，Hide→Show 待验；
   - **V-7b900eb2**（缩 showing 白块：Show 后 Invalidate+Update）；
   - **V-37b35688**（visual/manual/open）：PlaceRow + OnRowFocused 防抖；
   - V-1a706de1 / V-774343e8 / V-204bf78f / V-2073f8e0 / V-d74be5de(verified) / V-fd1081b7(verified) / V-e47ff068 等历史项。

## 6. 相关历史结论（别重复踩）
- 在 `UiStyle` 里写过 `form.Paint += Recurse`（每帧递归改子控件 BackColor）→ 重绘风暴 → **加重闪白**，已删（**不要再在 Paint 里改 BackColor**）。
- `Application.SetColorMode(Dark)` 只在首次 `Apply` 设一次（`ColorModeSet`）。
- AntdUI.Tabs Card 型：选中字色 = `Fill ?? Primary`，`Fill` 同时是「未选中标签底」——改 `Fill` 会两头变；`BackColor` 不参与标签绘制。
- TabPage 在 `tabs.Pages`（不在 tabs.Controls），`InheritDefaultBackColor` 普通 Recurse 到不了，已加 `foreach (AntdUI.TabPage page in tabs.Pages) InheritDefaultBackColor(page);`。
- FCTB 基类构造默认 `BackColor=White`、`IndentBackColor=WhiteSmoke`。
- `ChatFlowControl.OnVisibleChanged`：`laidOutHidden`（隐藏期间 Relayout）→ 显示时 `RemeasureLayout()`。
