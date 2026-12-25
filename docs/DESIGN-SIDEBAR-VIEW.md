# 设计：侧栏视图（Sidebar View）

> 状态：**设计定稿（2026-12-25，用户拍板 11 条 + 左栏右上角 X 退出 + 工作区标题行「新建会话」素色图标按钮 + 工作区区改为列表+折叠（不用 TreeView））；实现已落源码（WinForms 壳），换版 0.1.243 后人工核验**（核验项见 `.openloop/loop/` 回归清单 `V-da02222f`、`V-0b93a6e8`、`V-04190215`、`V-f1d3023a`、`V-2c440752`、`V-982b0101`）。
> 关联：`docs/ARCHITECTURE.md`（子系统索引）、`docs/DESIGN-TCF.md`（左栏 TCF）、`docs/WEB-PARITY.md`（Web 壳尚未实现）。
> 源码：`src/OpenLoop.App/MainForm.SidebarView.cs`、`SidebarExplorer.cs` / `SidebarExplorer.Designer.cs`、`WorkspacePalette.cs`、`MainForm.Designer.cs`（`_sidebarExplorer`、`_root` 双列）、`ChatViewBase.cs`（`CanRecycleIdleView`）。

## 1. 定性

「侧栏视图」是会话页的一种**聚焦模式**（不是新页面）：把标签栏收敛到当前根会话的 lineage，把壳左侧（`_root` 第 0 列）让给一个「项目与会话浏览器」，让用户在一个会话系里连续切换。

- 入口：标签栏右键菜单「侧栏视图 Ctrl+0」（`MainForm.cs` `OnTabMenu` 的 `sidebarview` 分支），`Ctrl+0` 切换（`ProcessCmdKey`）。
- 退出：再按 `Ctrl+0`；点左栏右上角 **X**（`SidebarExplorer._btnClose` → `CloseRequested` → `SetSidebarView(false)`）；或进入平铺视图（`Ctrl+3` / 平铺视图菜单 / `OpenTiledView` / `ActivateTiledView` 均先 `SetSidebarView(false)`）。退出后回到默认标签页视图：stash 里活动的标签归位、左栏浏览器收起、`NormalizeTabOrder` 恢复常规顺序。

## 2. 标签栏规则

1. **只显示当前 lineage**：根会话 + 沿 `SessionLineage` 向下展开的全部衍生会话（fork / complain / 协作 / 转交…，多层，所有用途）。**旁路（btw）不自动上标签**，只出现在左栏工作区折叠区里；用户手动打开且属当前 lineage 时可进标签。
2. **活动判据 = A ∪ B**：A = 在跑 / 等待（`IsActiveOwner`：`State == Running || Busy`，Loop 同）；B = 标签页开着（在 `_tabs.Pages` 里）。lineage 里不活动的衍生会话关闭后，重新激活主根不再把它拉起。
3. **切换根会话**：旧 lineage 的标签里**活动的** → 从标签栏摘下、放进 `_sidebarStash` 保留视图缓存；**不活动的** → `CloseTab` 丢弃视图。
4. **根会话固定首位**：`NormalizeTabOrder` 把 `SidebarRootPage()` 排在固定视图页之后、其余页签之前，不能改序。
5. **协作视图替代根会话的标签位**：协作平铺页（`TiledView.IsCollab`）在时，根会话页签收进 stash 不挂回；其它非协作衍生 Tab 保留。协作页被 dismiss（`CloseTab` 平铺分支 → `OnCollabDismissedInSidebarView`）后，成员按 lineage 回标签栏，根页签从 stash 归位并重排首位。
6. **闲置回收**：活动会话视图超过 `IdleRecycleMinutes`（`LoopAppLayout.IdleMinutes`，设置页「闲置对象回收」，0 = 不回收）未被激活即清理视图、后台继续跑（`_viewIdle` 60s 定时 → `CheckIdleViews`；判据 `ChatViewBase.CanRecycleIdleView`：在跑 / 旁路忙 / 压缩中 / 有草稿 / TCF 有未保存编辑 / Loop 在等回调的都不收）。
7. **隐藏「会话」总览页签**：侧栏视图下 `_overviewPage` 从 `_tabs.Pages` 摘掉（`HideOverviewPageInSidebar`，`ApplySidebarView` 末尾调用；选中它时先选到根会话页再摘）；退出侧栏视图时 `RestoreOverviewPageInSidebar` 放回首位（`Pages.Insert(0, _overviewPage)` 后恢复原选中页）。各级「切到会话总览」入口（`SelectOverview`：顶栏菜单「会话列表」、Ctrl+`、`ShowOverview`、`SearchSessions`/`SelectLoopOverview`）在总览页不在标签栏时先退出侧栏视图再切；关页/浮出后的落点走 `SelectAfterClose`：左邻页 → 总览页（在标签栏时）→ 根会话页。

## 3. 左栏：项目与会话浏览器（`SidebarExplorer`）

**壳层唯一实例（2026-12-25 方案 A）**：`MainForm._sidebarExplorer` 放在 `_root` 第 0 列（`MainForm.Designer.cs`；`ColumnStyles[0]` 宽度 0 = 收起，显示时 `Dip(280)`），不再是每个 `SessionView`/`LoopView` 各嵌一份、与 TCF 共用 `_targetSplit.Panel1`。`MainForm.SidebarView.cs` 的 `SyncSidebarExplorer()` 是唯一显隐入口：`_sidebarView && !SelectedTargetExpanded()` 时显示并 `RefreshList()`，否则把列宽置 0；`_sidebarShown` 记上一次显隐避免重复改布局。`WireExplorer` 只在构造时接一次。展开集合 `_expanded`、选中行与 `TopIndex` 留在这一份控件上，切会话/切 lineage 不再丢。`MainForm` 在 `EnsureView` / `EnsureLoop` 把 `view.TargetPane.ExpandedChanged += SyncSidebarExplorer` 接上，`OnSelectedTabChanged` 末尾也调一次（换页时当前页的 TCF 可能展开/收起）。

### 3.0 顶部标题行（`_projectsHeader`）

一行三列：左侧「工作区」标题（占剩余宽度），右侧两个 34 DIP 的图标按钮——`+` 新建会话（`_btnNewSession`）与 **X 退出侧栏视图**（`_btnClose`，`UiIcons.Close`，tooltip「退出侧栏视图」，`CloseRequested` → `MainForm` 的 `SetSidebarView(false)`）。X 与 `Ctrl+0`、进入平铺视图是同一退出入口：stash 里活动的标签归位、左栏浏览器收起、`NormalizeTabOrder` 恢复常规顺序。

**「新建会话」按钮（2026-12-25 需求：在工作区区顶部增加「新建会话」按钮，带图标、素色、不要太鲜明）**
- 位置：与「工作区」标题**同一行**的右侧（`_projectsHeader` 第 1 列），不另起一行——再占一行会挤掉工作区列表的高度，标题行右侧本来就有空位。
- 外观（`SidebarExplorer.Designer.cs:66-76`）：`AntdUI.Button`，`Text = ""`（纯图标，不占文字宽）、`Ghost = true`、`Radius = 8`、`Type = TTypeMini.Default`、`ForeColor = UiStyle.Muted`、`IconSvg = UiIcons.Of(UiIcons.Plus, UiStyle.Muted)`；tooltip「新建会话」（`Localization.T("NewSession")`）。**不用 `Primary` / `UiStyle.Accent`**——那是「会话」页 `_btnNewSession` 的强调样式，这里要「素色、不鲜明」，与 `_btnClose` 同一套轻量外观。
- 行为（`SidebarExplorer.cs` `OnNewSessionClick`）：取 `_projects.SelectedItem` 对应 `ProjectRow.Path`（选中会话行时取它所属的工作区），引发既有 `NewSessionRequested` → `MainForm.SidebarView.cs` 的 `OpenNewSessionTab(workspace)`，新建会话页预选该工作区；未选任何行时用空路径 → 新建会话页落在「新建项目」。与工作区行右键菜单的「新建会话」同一入口。

### 3.1 上半：工作区列表（`ListBox` 自绘 `OwnerDrawFixed`，`_projects`；取代原 `TreeView`）

**决策（2026-12-25 需求：工作区显示换成「列表 + 折叠」那种，TreeView 效果不好）**：不用 WinForms `TreeView`，改成与 §3.2「最近会话」同构的自绘 `ListBox`。理由：TreeView 自带连线/节点缩进框/系统选中框，样式在深浅主题下都难统一，图标还得过 `ImageList`（28px 位图再缩到 16px 发糊）；自绘列表能复用 `BufferedListBox`、选中淡染、`TickPulse` 呼吸图标这套既有机制，行样式完全可控。被否方案：给 TreeView 调属性（`ShowLines=false` 等）仍是系统绘制，效果不变。

- 每个工作区一行（`ProjectRow.Kind == "ws"`：28px 工作区头像 + 名称 + 右侧展开箭头 `PanelOpen`/`PanelClose`，头像配色 `WorkspacePalette.ColorFor` 莫兰迪 8 色散列；字体 9pt，行高 `max(字体高+10, 36 DIP)`）。
- 展开时该工作区的会话行紧跟在下面（`ProjectRow.Kind == "session"`，缩进 28 DIP + 16px 状态图标 + 标题），**默认折叠**；单击工作区行展开/折叠（展开状态记在 `_expanded` 路径集合），单击会话行即打开（双击不重复触发）。旁路会话只在这里出现（行前缀「旁路 ·」）。
- 列表扁平存放（`List<ProjectRow>`），`BuildProjects` 签名去重（Kind + Path + 文本 + 相位 0 图标 + 展开位），重建时按 `ProjectKeyOf`（工作区路径 / owner 身份：`id` 或 `工作区|Loop会话id`）保住选中项与 `TopIndex`——`LoopRef` 每次 `LoopIndex.List()` 都是新对象，按引用比会丢选中；运行中条目的状态图标随 `TickPulse` 呼吸。
- 工作区行右键菜单与「会话」页项目栏同一套：打开活动会话 / 打开工作区路径 / 复制路径 / 新建会话 / 记忆账本 / 删除项目（`OnProjectMouseUp`，回调接到 `MainForm` 既有入口）。

### 3.2 下半：最近会话（`ListBox`，自绘 `OwnerDrawFixed`）

- Worker 按 `LastActiveAt`、Loop 按 `UpdatedAt` 合并倒序，展示条数 = 视口能完整放下的行数（`RecentCapacity(视口高度, 行高)` 向下取整，不出现纵向滚动条；窗口/屏幕越高条数越多，`_recent.Resize` 时容量变了才重建）；Loop 标题用 `Session.ComposeTitle`（不带 `[Loop]` 前缀）。
- 每条左侧状态图标（与 Tab 页同源；运行中随 `_tabPulse` 呼吸）。呼吸帧**不走 `Invalidate`**：native `ListBox` 的局部失效会在裁剪区里重跑整行 `DrawItem`（文字重排 + 焦点框），选中行整条文字跟着抖。`TickPulse` 改为 `PaintIconOnly`：直接用 `list.CreateGraphics()` 在图标矩形里铺回该行底色（`RowBack(selected)`）再贴位图，不碰文字与焦点框。选中行按主题淡染。
- **单击**：与当前根同 lineage → 追加/切到该标签（根不变）；异 lineage → 切换根会话（旧 lineage 按 §2 规则收起/关闭）。**只用单击**（2026-12-25 需求：把双击改为单击，`OnRecentDoubleClick` 已去掉，`MouseClick` 左键即 `OpenRequested`）。
- 防抖：`BufferedListBox`（`DoubleBuffered` + 吞 `WM_ERASEBKGND`）；`BuildRecent` 签名去重（Id + 文本 + 相位 0 图标不变不重建），重建时按 owner 键（`IdOfOwner`）保住选中项与 `TopIndex`。

### 3.3 左栏右边界圆角与 TCF 分槽

- **右边界上下两角圆角**（2026-12-25）：`ChatViewBase.ApplySidebarCorners(_targetSplit)`（SessionView/LoopView 构造里各调一次）把 `_targetSplit.Panel1` 的窗口 `Region` 裁成「右侧上下圆角、圆角半径 8 DIP×DPI」的路径，两个角露出 `SplitContainer` 的页面底色（`UiStyle.Page`）——左栏看上去是一块圆角卡片。Panel1 的尺寸/DPI 变化时重建 Region（旧 Region 释放）；Panel1 折叠时区域照旧、无影响。只影响 WinForms 壳（布局层）。

- **TCF 与工作区列分槽（2026-12-25 用户拍板）**：TCF 仍在各视图 `_targetSplit.Panel1`，壳左侧的工作区列是 `MainForm` 的 `_root` 第 0 列，两者不再互斥。当前选中页的 TCF 展开时（`TargetPane.ExpandedChanged` / `SelectedTargetExpanded()`）临时收起工作区列（列宽 0），TCF 关掉（`CloseTarget` → `Collapse`）再放回。`OpenTarget` / `CloseTarget` 里不再碰 explorer；各视图的 `ShowExplorer` / `_explorerWanted` / `ApplyExplorerLayout` 已删除。

## 4. 配色与过滤

- **莫兰迪色板**（`WorkspacePalette`）：`#5B7C99 #6E9A7A #C08A5E #5E8C8A #85749E #B0738B #6E80A8 #A8894F`，散列与旧算法相同（只换色板）。会话页项目栏（`SessionOverview.AvatarColors`）、侧栏浏览器、Web 壳（`wwwroot/app.js` 的 `AVATAR_COLORS`）共用这一份。
- **过滤 `openloop-*` 测试临时工作区**：`ChatHistory.IsTempWorkspace` 认两类——`<repo>\.openloop\tmp\temp\` 下的目录，以及 `%TEMP%\openloop-*`（如 `openloop-loop-host-*`）。过滤点：`ChatStore.SavedSessions`、`MainForm.SyncWorkerSessionsAsync`、`LoopIndex.IsGhost` / `MigrateOrphans`、`LoopSessionHost.List`、`ChatHistory.PruneIndex`（无宽限期）、`SessionOverview.RebuildProjects`、`SidebarExplorer.RefreshList`（sessions / loops / projects 三处）。

## 5. 数据与状态

| 状态 | 落点 |
|---|---|
| 侧栏视图开关 | `MainForm._sidebarView` |
| 当前根 | `MainForm._sidebarRootId` |
| 活动标签的隐藏缓存 | `MainForm._sidebarStash`（owner → `TabPage`） |
| 视图最后激活时刻 | `MainForm._viewSeen`（`RememberViewSeen`） |
| 闲置回收定时 | `MainForm._viewIdle`（60s） |

不新增持久化文件；`SaveOpenTabs` 仍按当前标签栏快照保存。

## 6. 未决 / 待验证

- 全部规则只在源码树里，运行中的 0.1.242 壳看不到；换版 0.1.243 后按回归清单逐条人工确认（`V-da02222f`、`V-0b93a6e8`、`V-04190215`、`V-f1d3023a`，以及本轮新增的 `V-2c440752`「新建会话」按钮、`V-982b0101` 工作区列表+折叠）。
- Web 壳尚未实现侧栏视图（`docs/WEB-PARITY.md` 未登记这一项）。
