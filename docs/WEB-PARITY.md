# Web 壳 × WinForms 壳 界面对齐清单

> 基线：2026-12-20 源码静态审阅（`src/OpenLoop.App` 与 `src/OpenLoop.Assets/wwwroot/app.js` 当前工作树）。
> 范围：只列用户可见的界面项（入口、控件、菜单、对话框、文案/交互差异）；A/I 与双壳的架构对齐见 `docs/AUDIT-PARITY.md`。
> 口径：`一致`＝两侧都有且行为按源码同口径；`差异`＝两侧都有但不一致，括号里写差异；`仅WinForms`／`仅Web`＝只有一侧有。
> 优先级：`P0` 核心入口或主流程缺失/行为不同；`P1` 常用功能差异；`P2` 文案、图标、布局、细节。
> **证据性质**：本清单由源码静态对照产出；2026-12-20 已对 SD-15、LG-01/LG-02、SF-02/04/07 等做运行时复核，其余标「未核实」的细节仍以实机复核为准。

## 区域索引与汇总

| 前缀 | 区域 | 行数 | 一致 | 差异 | 仅WinForms | 仅Web |
|---|---|---|---:|---:|---:|---:|
| SF | 壳框架：顶栏、主菜单、标签栏、快捷键、通知、关于、新建会话 | 23 | 16 | 2 | 5 | 0 |
| OV | 会话列表（概览页） | 12 | 11 | 0 | 1 | 0 |
| GR | 表格视图 | 13 | 9 | 1 | 3 | 0 |
| TL | 平铺视图 | 11 | 7 | 1 | 3 | 0 |
| RL | 关系视图 | 11 | 6 | 0 | 5 | 0 |
| SP | 会话页：头部、聊天流、审批、队列、输入、命令 | 24 | 20 | 1 | 3 | 0 |
| SD | 会话页右侧栏（详情/Harness/Puppet/后台/LoopApp/文件/旁路）与 TCF/浏览器 | 18 | 9 | 5 | 4 | 0 |
| LP | Loop 页与 Harness | 15 | 9 | 1 | 5 | 0 |
| LG | 账本、迭代、评估、其他辅助窗体 | 16 | 9 | 2 | 5 | 0 |
| SE | 设置页 | 13 | 12 | 0 | 1 | 0 |
| PP | Puppet 留言板页 | 7 | 6 | 0 | 1 | 0 |
| | **合计** | **163** | **114** | **13** | **36** | **0** |

## 1. 壳框架（SF）

| ID | 项 | WinForms 证据 | Web 证据 | 判定 | 优先级 |
|---|---|---|---|---|---|
| SF-01 | 顶栏结构：菜单按钮、标题+副标题、右侧功能按钮 | `MainForm.Designer.cs:38-194`（`_btnMenu/_lblTitle/_lblSub/_rightFlow`） | `app.js:1092-1119` `TopBar` | 一致 | |
| SF-02 | 顶栏右侧按钮顺序 | `MainForm.Designer.cs:181-188`：左→右 通知·设置·改进此页（+分隔线·最小·最大·关闭） | `app.js` `TopBar`：左→右 通知·设置·改进此页 | 一致 | |
| SF-03 | 窗口最小化/最大化/关闭 | `MainForm.Designer.cs:154-188` `_btnMin/_btnMax/_btnClose` | 无 | 仅WinForms（桌面专属） | P2 |
| SF-04 | 顶栏按钮图标 | `UiIcons` SVG（`MainForm.Designer.cs:88,121,130,139`） | `app.js` `ICON_SVG`/`Icon`，顶栏与主菜单均为内联 SVG | 一致 | |
| SF-05 | 主菜单项与分组 | `MainForm.cs:6041-6102` `BuildMainMenu`：新建/会话列表/通知记录/…/Loop 会话/主题/语言/设置/改进此页/关于 | `app.js:5990-6015` 同组菜单 | 一致 | |
| SF-06 | 主菜单：在浏览器打开 / 复制 Web 地址 / 退出 | `MainForm.cs:6059-6067,6098-6101` | 无（`app.js:5986-5988` 注释：桌面专属不摆） | 仅WinForms（桌面专属） | P2 |
| SF-07 | 主菜单项图标 | `BuildMainMenu` 每项 `IconSvg`（`MainForm.cs:6043-6101`） | `app.js` 主菜单每项带 `mi()` 内联图标 | 一致 | |
| SF-08 | 主题/语言二级单选 + 当前项打勾 | `MainForm.cs:6029-6040` `Choice(...)` | `app.js:6000-6009` `check(...)` ✓ | 一致 | |
| SF-09 | 快捷键 `Ctrl+`` 回到会话列表 | `MainForm.cs:5766-5768` | `app.js` 全局快捷键处理（`Backquote` 回概览） | 一致 | |
| SF-10 | 快捷键 Ctrl+1/2/3（表格/关系/平铺） | `MainForm.cs:5769-5771` | `app.js:5901-5922` | 一致 | |
| SF-11 | 标签栏页签、固定槽位顺序、可关闭 | `MainForm.Designer.cs:207-233`；`NormalizeTabOrder` 槽位 | `app.js:6154-6166`（会话→表格→关系→平铺→会话页签） | 一致 | |
| SF-12 | 页签拖拽排序 | `MainForm.Designer.cs:214` `DragOrder = true` | Antd `Tabs editable-card` 未启用拖拽（`app.js:6254-6275`） | 仅WinForms | P2 |
| SF-13 | 页签状态点 / 后台·协作后缀 | `MainForm.cs:5863-5864` `TabText`；`UpdateTabIcon` | `app.js:6143-6150` `Dot` + `· 后台 N`/`· 协作 N` | 一致（待答 ● 未在 Web label 中出现，未核实） | |
| SF-14 | 页签右键：表格/关系/平铺、加入平铺视图 | `MainForm.cs:5196-5209` | `app.js:6076-6102` | 一致 | |
| SF-15 | 页签右键「打开」：所有活动会话 / 最近5个会话 | `MainForm.cs:5170-5173` | `app.js` `tabMenu` 的 `openall` / `recent5` | 一致 | |
| SF-16 | 页签右键「关闭」：当前/其他/左侧/右侧/非活动/Worker/Loop/全部 | `MainForm.cs:5176-5190` | `app.js` `tabMenu` 的 `close` 子项与 `closeTab` 全部动作 | 一致 | |
| SF-17 | 页签右键「协作视图」入口 | `MainForm.cs:5196` `collabview` | 无 | 仅WinForms | P2 |
| SF-18 | 标签拖入/拖出平铺视图 | `MainForm.Designer.cs:217-220`、`OnTabTiledDrag*` | 无 | 仅WinForms | P2 |
| SF-19 | 通知记录：列表、清空、复制、打开来源 | `NotificationsForm.Designer.cs`（`tblNotifications`、`NotificationClear`）；`NotificationsForm.cs:73-117` | `app.js` 通知记录弹窗：时间/级别/来源表格、清空、右键复制/打开来源 | 一致 | |
| SF-20 | 「关于」：版本列表 / README / 仓库 / 拉取最新 / 退回上一版本 / 状态 | `AboutForm.Designer.cs` `_tabVersions/_tabReadme/_btnRepo/_btnPullLatest`；`AboutForm.cs:38-417` | `app.js:6309-6318` 仅壳名/角色/默认工作区/模型数/会话数/Puppet 截图开关 | 差异（信息大幅简化；版本/回滚属桌面能力） | P1 |
| SF-21 | 新建会话：全页编辑器（Logo/副标题/大输入框/项目选择+新建项目/路径/提供商/模型/只看免费/强度/附件/改进此页/命令与 @ 弹层） | `NewSessionView.Designer.cs:7-260`；`NewSessionView.cs:60-265,429-632` | `app.js` 新建会话弹窗：项目选择、工作目录、模型、只看免费、强度；缺附件与改进此页入口 | 差异（缺附件/改进此页） | P2 |
| SF-22 | 「改进此页」两段式控件拾取 | `ImprovePick.cs`；`MainForm.cs:6143-6149` | `app.js:871-1088` `createImprovePick`；`app.js:5648-5656` | 一致 | |
| SF-23 | Bot 形态：无标签栏、新建/会话列表/Loop 置灰 | `MainForm.cs:6046-6073`；`MainForm.Designer.cs` 标签栏 | `app.js:5855-5860,5991-5999,6252-6253` | 一致 | |

## 2. 会话列表 / 概览页（OV）

| ID | 项 | WinForms 证据 | Web 证据 | 判定 | 优先级 |
|---|---|---|---|---|---|
| OV-01 | 左栏工作区/项目列表 + 数量 | `SessionOverview.Designer.cs` `_lblProjects`/`menuProjects` | `app.js:1235-1251` | 一致 | |
| OV-02 | 新增/删除项目按钮 | `SessionOverview.Designer.cs` `_btnAddProject/_btnRemoveProject` | `app.js` `OverviewPage` 侧栏顶部新建与删除项目按钮 | 一致 | |
| OV-03 | 项目右键菜单（打开活动会话/迭代/记忆账本/打开路径/复制路径/新建会话/删除项目） | `SessionOverview.cs:571-608` | `app.js` `OverviewPage` `projectMenu` / `loopMenu`（含记忆账本） | 一致 | |
| OV-04 | 左栏底部 `[Loop]` / `[Puppet]` 固定入口 | `SessionOverview.Designer.cs` `_btnLoop/_btnPuppet` | `app.js:1252-1263` | 一致 | |
| OV-05 | 搜索：标题/ID 子串 | `SessionOverview.cs:434-437`；`_txtSearch` | `app.js:1178-1206,1267-1270` | 一致 | |
| OV-06 | 搜索：全文检索 `btnFullText`（二态合一：未检索=全文搜索，已检索=X 清除搜索）/ `re:` 正则 | `SessionOverview.cs:434-437,548-560` | 二态合一按钮（`app.js:1677-1681`），全文检索本身 Web 无 | 仅WinForms | P1 |
| OV-07 | 表格列：会话/状态/工作区 + 表头三态排序 | `SessionOverview.cs:384-505`；`app.js:1287-1319` | 同左 | 一致 | |
| OV-08 | 勾选 + 删除选中（Popconfirm 确认） | `_btnDelete`；`SessionOverview.cs` | `app.js:1219-1230,1272-1279` | 一致 | |
| OV-09 | 新建会话按钮（Worker/Loop 分流） | `_btnNewSession` | `app.js:1280-1281` | 一致 | |
| OV-10 | 当前项目路径标签 + 打开路径按钮 | `_lblProjectPath` / `_btnOpenPath` | `app.js` `OverviewPage` 路径栏 + 打开路径按钮（`/api/open-path`） | 一致 | |
| OV-11 | 行状态文案/徽标优先级（睡眠>后台/协作>状态） | `SessionOverview.cs:487-505` | `app.js:1310-1317` | 一致 | |
| OV-12 | 空态「暂无会话」 | 表格 `EmptyText` | `app.js:1285-1286` | 一致 | |

## 3. 表格视图（GR）

| ID | 项 | WinForms 证据 | Web 证据 | 判定 | 优先级 |
|---|---|---|---|---|---|
| GR-01 | 列集合 | `SessionGrid.cs:88-97,313-323`：勾选/状态/会话/ID/关系/服务商/模型/活动时间/步数/上下文/操作 | `app.js` `GridPage`：勾选列（表头三态+行勾选）及其余 10 列 | 一致 | |
| GR-02 | 行操作：打开工作区 / 停止 / 前往会话 | `SessionGrid.cs:890-893` | `app.js:1409-1423` | 一致 | |
| GR-03 | 状态列（徽标 + 睡眠/后台/协作文案 + 排序次序） | `SessionGrid.cs:843-845,1161-1167` | `app.js:1325-1338,1362-1369` | 一致 | |
| GR-04 | 筛选：搜索/状态/角色/服务商/模型 + 计数 | `SessionGrid.cs:189,395-408,550-551,609` | `app.js:1427-1452` | 一致 | |
| GR-05 | 全文/正则搜索（`re:`） | `SessionGrid.cs:629-632` | 无 | 仅WinForms | P1 |
| GR-06 | 批量操作菜单（打开工作区/停止/继续/打开/关闭） | `SessionGrid.cs:217,1043-1047` | `app.js` `GridPage` 批量栏：打开工作区/停止/打开/关闭页面，缺「继续」 | 差异（缺「继续」） | P1 |
| GR-07 | 行右键菜单（固定到首位/取消固定/打开工作区/前往会话/停止/关闭页面） | `SessionGrid.cs:959-976` | 无 | 仅WinForms | P1 |
| GR-08 | 固定行到首位（pinned） | `SessionGrid.cs:962` | `app.js` `GridPage` 行内固定/取消固定并按 `pinned` 排序 | 一致 | |
| GR-09 | Ctrl/Shift 多选调整勾选而非打开 | `SessionGrid.cs:918-946` | 无勾选概念 | 仅WinForms | P2 |
| GR-10 | 行点击打开会话 / Loop 标题着色 | `SessionGrid.cs:918` `OpenRow` | `app.js:1372-1376,1458` | 一致 | |
| GR-11 | 关系列（协作主控/协作参与） | `SessionGrid.cs:91`；`Relation` 字段 | `app.js:5676-5695,1379` | 一致 | |
| GR-12 | 列排序（状态/服务商/模型/活动时间/步数/上下文） | `SessionGrid.cs` 列 sorter | `app.js:1363-1407` 各列 `sorter` | 一致 | |
| GR-13 | 空态「没有打开的会话」 | `_table.EmptyText` | `app.js:1457` | 一致 | |

## 4. 平铺视图（TL）

| ID | 项 | WinForms 证据 | Web 证据 | 判定 | 优先级 |
|---|---|---|---|---|---|
| TL-01 | 方块网格、头部状态点/标题/关闭 | `TiledView.cs` 方块构建 | `app.js:1546-1572,1647-1661` | 一致 | |
| TL-02 | 方块正文＝最新一轮 Turn（含思考/工具/工作中胶囊） | `TiledView.cs` 复用 Turn 行 | `app.js:1573-1593` + `TurnRow` | 一致 | |
| TL-03 | 排队栏：自动🤖/立即发送✈/立即⚡-等本轮⏰/编辑✎/撤回✕ | `TiledView.cs` 排队操作 | `app.js:1594-1626` | 一致 | |
| TL-04 | 方块单行输入：Enter=本步后、Ctrl+Enter=本轮后、Esc 取消编辑 | `TiledView.cs:457,606-614` | `app.js:1627-1644` | 一致 | |
| TL-05 | 方块右键菜单（总结标题/移出平铺视图/改进此页/固定到首位） | `TiledView.cs:512-529` | 无 | 仅WinForms | P2 |
| TL-06 | 方块/页签拖拽重排、拖入拖出 | `TiledView.cs:650-662,1175-1208`；`MainForm.OnTabTiledDrag*` | 无 | 仅WinForms | P2 |
| TL-07 | 输入框斜杠命令/技能命令弹层（Up/Down/Esc 选择） | `TiledView.cs:491-493`；`CommandPopup` | 无 | 仅WinForms | P2 |
| TL-08 | 方块悬停详情（ID/工作区/提供商/模型/强度/上下文/轮数/步数） | `TiledView.cs:1116-1126` | 仅 title 显示「标题（工作区）」（`app.js:1564`） | 差异（悬停信息简化） | P2 |
| TL-09 | 单方块解散规则（剩 ≤1 时解散平铺页） | `TiledView.Dissolved` | `app.js:5830-5842` `closeTab` | 一致 | |
| TL-10 | 方块输入草稿持久化（drafts） | `TiledView` 草稿 | `app.js:5523,1468-1471` | 一致 | |
| TL-11 | 空态「没有打开的会话」 | `TiledView` 空态 | `app.js:1648-1651` | 一致 | |

## 5. 关系视图（RL）

| ID | 项 | WinForms 证据 | Web 证据 | 判定 | 优先级 |
|---|---|---|---|---|---|
| RL-01 | 节点集合＝打开中的会话、边＝衍生关系、用途标签、按分支着色 | `SessionGraphView.cs` + `SessionLineage` | `app.js:1779-1932` `RelationView`/`layoutLineage` | 一致（布局算法细节未逐点比） | |
| RL-02 | 节点形状区分（普通/loop/fork/btw/bot）与状态色 | `SessionGraphView.cs` 节点绘制 | `app.js:1871-1905` | 一致 | |
| RL-03 | 刷新按钮 + 截断提示 | `SessionGraphView.cs:98,188` | `app.js:1848-1852` | 一致 | |
| RL-04 | 节点右键菜单（打开/打开工作区/关闭页面/停止） | `SessionGraphView.cs:573-586` | `app.js:1906-1914` | 一致 | |
| RL-05 | 节点点击打开会话 | `SessionGraphView.cs` `OnNodeMenu`/打开 | `app.js:1916-1919` | 一致 | |
| RL-06 | 顶部图例/操作说明（颜色含义、拖动、滚轮缩放、虚线=私信、类型图例） | `SessionGraphView.cs:62-64` | 无 | 仅WinForms | P2 |
| RL-07 | 「显示私信」复选框 + 私信虚线 | `SessionGraphView.cs:73` | 无 | 仅WinForms | P2 |
| RL-08 | 「适应窗口」按钮 | `SessionGraphView.cs:89` | 无 | 仅WinForms | P2 |
| RL-09 | 拖动节点调整布局 | `SessionGraphView.cs` 拖动节点 | 无（静态 SVG） | 仅WinForms | P2 |
| RL-10 | 滚轮缩放 | `SessionGraphView.cs:595-597` | 无 | 仅WinForms | P2 |
| RL-11 | 节点数文案「关系图节点数 / 截断 N」 | `SessionGraphView.cs:188-189` | `app.js` `RelationView` 直方图节点计数与截断提示 | 一致 | |

## 6. 会话页：头部、聊天流、审批、队列、输入（SP）

| ID | 项 | WinForms 证据 | Web 证据 | 判定 | 优先级 |
|---|---|---|---|---|---|
| SP-01 | 会话头部：状态点、标题、重新总结标题、睡眠/后台/协作标签 | `SessionView.Designer.cs:221-275`（`lblTitle/_btnSummary`） | `app.js:3502-3524` | 一致 | |
| SP-02 | 选择模式：勾选轮次 → 已选 N 轮 / 复制 / 转给对面 / 删除 | `SessionView.Designer.cs:236-257`；`ChatViewBase` 选择动作 | `app.js:3526-3541` | 一致 | |
| SP-03 | 操作菜单：停止当前轮 / 打断 / 继续 / 压缩上下文 / 复制工作区 | `SessionView.Designer.cs:247-257` `_selMenu` | `app.js:3542-3562` | 一致 | |
| SP-04 | 上下文占用圆环 + 百分比 + 侧栏开合按钮 | `SessionView.Designer.cs` `_ctx/_btnPanel` | `app.js:3563-3566` | 一致 | |
| SP-05 | 轮次渲染：用户/助手、思考折叠、工具调用、Markdown（表格/代码/链接/图片）、复制/撤回/评测标签 | `ChatViewBase.cs`、`ChatView*.cs`、`ChatFlow` | `app.js:1976-2404`（md）、`2477-2683`（Turn） | 一致（渲染细节未逐像素核） | |
| SP-06 | 运行中的轮不可撤回（提示先停止） | `ChatFlow` 撤回限制 | `app.js:3583-3584,3342` | 一致 | |
| SP-07 | 审批/确认 prompts：允许一次 / 同类都允许 / 拒绝；继续 / 停止；rate 调整；security 处理 / 暂不处理 | `ApprovalGate.cs`、`SessionView` prompts | `app.js:3611-3629` | 一致 | |
| SP-08 | 排队栏：排队标签、自动项🤖、立即发送✈、立即⚡/等本轮⏰、编辑✎、撤回✕、编辑冻结 | `PendingQueueView.cs/.Designer.cs` | `app.js:3631-3666` | 一致 | |
| SP-09 | 输入框：多行自适应、Enter=本步后发送、Ctrl+Enter=本轮后发送、Shift+Enter 换行、IME 组字 | `ComposerKeys.cs`；`ChatViewBase` | `app.js:3747-3771` | 一致 | |
| SP-10 | 输入框占位与排队项编辑提示（Enter 保存/Esc 取消/清空撤回） | `SessionView.Designer.cs:713` `ComposerHint` | `app.js:3750,3753-3758` | 一致 | |
| SP-11 | 附件：添加/按项移除（二次确认）/拖放/粘贴/计数 | `SessionView.Designer.cs:747-757` `_btnAttach/_lblAttach`；`AttachmentsUi.cs` | `app.js:3668-3692,3744-3745,3764-3770` | 一致 | |
| SP-12 | 附件数量上限 | `NewSessionView.cs:111,120` `MediaModels.AttachmentLimit`（按模型） | `app.js:2999,3689-3691` 固定最多 8 个 | 差异（上限口径不同） | P2 |
| SP-13 | 工具条：工作区路径、提供商、模型搜索下拉、生图模型/参数、只看免费、强度、发送/停止/继续/保存 | `SessionView.Designer.cs:726-854` | `app.js:3694-3740` | 一致 | |
| SP-14 | 生图模型/参数选择（ImagePickerForm） | `ImagePickerForm.cs`；`SessionView.Designer.cs:793-812` | `app.js:3711-3728` 下拉 🖼 | 一致 | |
| SP-15 | 斜杠命令：/btw /sysprompt /agentsmd /tcf（同义写法 /. /dir /ls）/complain /compact /init /review /optimize /puppet /loopapp /fork /new /report | `SlashCommands.cs`、`CommandPopup.cs`、`SessionView.cs` | `app.js` `SessionPage` 命令分流；`/tcf`（含 `/.` `/dir` `/ls`）、`/sysprompt`、`/agentsmd` 已接入左栏目标面板并实机复核 | 一致 | |
| SP-16 | 技能命令 `/技能名`（按工作区启用技能列表展开为任务） | `SlashCommands.cs:16-56`；`NewSessionView.cs:444` | 无 | 仅WinForms | P1 |
| SP-17 | 斜杠命令补全弹层（参数补全 CommandArgs） | `CommandPopup.cs`、`CommandArgs.cs` | 无 | 仅WinForms | P2 |
| SP-18 | `@会话标题` 提及选择器 | `MentionPicker.cs` | 仅正文里把 `@标题` 渲染成链接（`app.js:2130,2004-2035`），无输入选择器 | 仅WinForms | P2 |
| SP-19 | 限流中胶囊与「跳过 N 分钟」 | Turn 限流状态 | `app.js:3593-3601,3314-3319` | 一致 | |
| SP-20 | 工作中胶囊：步数·耗时、催促、让他收尾、收尾阈值 `limit.steps_hint` | `ChatViewBase` 工作胶囊 | `app.js:1576-1591,3602-3609` | 一致 | |
| SP-21 | 宿主提示/空正文/压缩进度样式锚点 | `ChatFlow` 锚点 | `app.js:1938-1945` | 一致 | |
| SP-22 | 上下文上限下拉（自动/32K…/1M，含已保存非档位值） | `DetailRows.cs`；`_ctx` | `app.js:3805-3818,3860-3863` | 一致 | |
| SP-23 | 模型/强度只跟开轮与收尾刷新，不抢用户轮内选择 | `ChatViewBase` 同口径 | `app.js:2754-2770,3797-3804` | 一致 | |
| SP-24 | 历史已收起到磁盘的空态提示（`historyReleased`） | `ChatViewBase`；`SessionView` | `app.js:3571-3575` | 一致 | |

## 7. 会话页右侧栏与目标面板（SD）

| ID | 项 | WinForms 证据 | Web 证据 | 判定 | 优先级 |
|---|---|---|---|---|---|
| SD-01 | 侧栏页签集合（按需出现） | `ChatViewBase.cs:266-272,583,600,790,807`；`SessionView.cs:1028-1029`：详情/Harness/网页/旁路/Puppet/后台/LoopApp/文件 | `app.js:4049-4066`：详情/Harness/Puppet/后台/LoopApp/文件 | 差异（Web 无「网页」「旁路」页签，旁路只有占位） | P1 |
| SD-02 | 详情页字段：工作区+打开、会话 ID（点击复制）、模型、强度、上下文、成本、状态 | `DetailRows.cs`；`SessionView.Designer.cs:569-635` | `app.js:3830-3870` | 一致 | |
| SD-03 | 详情页 Loop 扩展：开始时间、轮次（模型步·工具步） | `DetailRows.cs` | `app.js:3864-3868` | 一致 | |
| SD-04 | 清理临时产物按钮 + 类目弹窗（大小/文件数/全选/清理选中） | `SessionView.Designer.cs:614-621` `_btnTempCleanup`；`TempCleanupForm.cs` | `app.js:3872-3897` | 一致 | |
| SD-05 | 侧栏 Harness 页：直配 / A-B 模式切换 | `SessionView.Designer.cs:424-431` `_btnMode` | `app.js:3788-3789,4099-4135` `HarnessModeRow` | 一致 | |
| SD-06 | 侧栏 Harness 页：Prompt / AGENTS.md / 工作区配置 编辑入口 | `SessionView.Designer.cs:522-548` `_btnPrompt/_btnAgents/_btnWorkspaceConfig` | `app.js` `/sysprompt`、`/agentsmd` 打开左栏目标面板（侧栏无按钮） | 差异（侧栏无按钮，命令可用） | P2 |
| SD-07 | 侧栏 Harness 页：草稿、评估报告、演进 findings、分诊、源码 findings、核验、回滚、新增规则 | `SessionView.Designer.cs:433-504` `_btnDrafts/_btnReport/_btnEvolve/_btnTriage/_btnSourceFindings/_btnVerify/_btnRollback/_btnRule` | 无（LoopPage 里只有「登记规则」「回滚上一版」） | 仅WinForms | P1 |
| SD-08 | 侧栏 Harness 页动态信息：待答按钮 / def / 考核点 / trace / 版本 | `SessionView.Designer.cs:378-418`；`HarnessView` | `app.js:3788-3795`：「待答」Button 无 onClick，`def: —`、`考核点: —` 为固定占位 | 差异（Web 为占位） | P1 |
| SD-09 | 侧栏「旁路」页（SideWorkView） | `SideWorkView.cs/.Designer.cs`；`ChatViewBase.cs:807` | `app.js:4074` 占位「旁路未接入浏览器」 | 仅WinForms | P1 |
| SD-10 | 侧栏 Puppet Action 清单（筛选/刷新/表格/双击填入命令） | `PuppetActionView.cs/.Designer.cs`；`ChatViewBase.cs:583` | `app.js:3918-3961` | 一致 | |
| SD-11 | 侧栏后台页：任务卡片（超时/耗时/PID/日志路径复制/右键强制结束/内部任务隐藏菜单） | `BackgroundTasksView.cs`；`ChatViewBase.cs:790` | `app.js:3963-3995` | 一致 | |
| SD-12 | 侧栏 LoopApp 页（列表/刷新/iframe） | `LoopAppView.cs`；`ChatViewBase.cs:600` | `app.js:3997-4014` | 一致（基本版） | |
| SD-13 | 侧栏文件页（路径 + 关闭 + 预览） | `SessionView.cs:1028-1029`；`FilePreviewView.cs` | `app.js:4016-4027` iframe `/api/file` | 差异（Web 无按类型分支的预览） | P2 |
| SD-14 | 页签闲置回收（Puppet/LoopApp/后台） | `ChatViewBase.cs` 闲置回收 | `app.js:2816-2887` | 一致 | |
| SD-15 | **目标面板 TCF**（模板/实际分段、保存、预览、后退/前进、独立窗、关闭、未保存/磁盘变化提示、文件夹/文件/git/Bot历史） | `TargetPane.cs`、`TargetPane.Designer.cs`、`TargetPane.Folder.cs/.Git.cs`、`TargetPreviewView.cs`、`SessionView.cs:289-306` | `app.js` `TargetPanel`/`TargetTreeDir` + `TargetApiHandler.cs` `/api/target/*`（独立窗以页内浮层实现；已实机复核文件夹/文件/Markdown/保存/磁盘冲突/提示词） | 一致（独立窗为页内浮层） | |
| SD-16 | **内嵌网页页签**（后退/前进/刷新/URL/Go/交互锁/独立窗口/外部打开） | `BrowserView.cs`、`BrowserView.Designer.cs`、`BrowserView.OpenUi.cs`；`ChatViewBase.cs:266-272` | 无（会话页无网页页签） | 仅WinForms | P1 |
| SD-17 | 会话浮动窗口（独立窗口展示会话） | `FloatingSessionForm.cs`；`MainForm.cs:2863-2871` | 无 | 仅WinForms（桌面专属） | P2 |
| SD-18 | 新建会话页与 `/tcf` 目标面板联动、LoopApp 弹窗详情 | `LoopAppView.cs`、`MainForm.OpenUi.cs` | `app.js:3997-4014` 仅 iframe 内嵌 | 差异（未核实细节） | P2 |

## 8. Loop 页与 Harness（LP）

| ID | 项 | WinForms 证据 | Web 证据 | 判定 | 优先级 |
|---|---|---|---|---|---|
| LP-01 | 工作区输入 + 激活版本/特征/规则摘要 + 技能列表 | `LoopView.cs`；`LoopView.Designer.cs` | `app.js:4232-4241,4400-4402` | 一致 | |
| LP-02 | 直配 / A-B 评测模式切换 | `LoopView` `btnMode`；`HarnessView` | `app.js:4099-4135,4242` | 一致 | |
| LP-03 | 直配模式隐藏 候选/考核题/评估报告/演进/回滚/迭代 | `HarnessView` 直配模式 | `app.js:4147-4148,4244-4376`（`evalMode` 门控） | 一致 | |
| LP-04 | 演进：模型输入、演进、停止、自动演进开关、状态行（含进度/耗时） | `LoopView` 演进按钮/状态；`LoopView.Designer.cs` | `app.js:4245-4280` | 一致 | |
| LP-05 | 规则登记（id + 内容） | `RuleForm.cs/.Designer.cs` 独立对话框 | `app.js:4282-4297` Loop 页内联两输入框 | 差异（形态不同，功能有） | P2 |
| LP-06 | 回滚上一版（确认） | `LoopView` `btnRollback` | `app.js:4298-4308` | 一致 | |
| LP-07 | 迭代：开始迭代 / 仅更新壳 / 生成计划 / 停止 / 连壳 / 发布形态 / 进度 / 计划文本 | `LoopView.cs`；`IterationForm.cs`；`LoopView.Designer.cs` | `app.js:4310-4377` | 一致 | |
| LP-08 | 迭代：退回上一个版本 / 仅提交 / 提交并推送 | `IterationForm.Designer.cs` `_btnRollback/_btnCommit/_btnPush`；`LoopView.Designer.cs` `btnCommit/btnPush/btnRollback` | 无（LoopPage 只有「回滚上一版」） | 仅WinForms | P1 |
| LP-09 | 总结当前会话（`btnSummary`，Loop 页头部） | `LoopView.Designer.cs` `btnSummary` | 无（会话页有 ⟳ 重总结） | 仅WinForms | P2 |
| LP-10 | 候选草稿 TaskDrafts / 评估报告 EvalReports / Harness findings / 分诊 / 源码 findings / 核验 | `HarnessView.cs/.Designer.cs`；`LedgerForm.cs` | 无 | 仅WinForms | P1 |
| LP-11 | 工作区 Harness 配置对话框（Skills/Rules/Limits/Guards/Hooks/Mcp 六页签 + AI 配置） | `WorkspaceHarnessForm.cs/.Designer.cs` | 无 | 仅WinForms | P1 |
| LP-12 | 右侧：工作区、Loop 会话列表（状态点/后台·协作后缀）、账本、技能 | `LoopView` 侧栏 | `app.js:4379-4402` | 一致 | |
| LP-13 | 命令弹出补全（斜杠/技能命令） | `LoopView.Designer.cs:281-283`、`CommandPopup` | 无 | 仅WinForms | P2 |
| LP-14 | Loop 会话页详情（开始/轮次分开计模型步/工具步/成本/状态） | `LoopView` 详情；`DetailRows.cs` | `app.js:3864-3868` | 一致 | |
| LP-15 | 临时产物清理入口 | `LoopView.Designer.cs` `btnTempCleanup` | 在会话详情页提供同一入口（`app.js:3872`） | 一致（位置不同） | |

## 9. 账本、迭代、评估与其他辅助窗体（LG）

| ID | 项 | WinForms 证据 | Web 证据 | 判定 | 优先级 |
|---|---|---|---|---|---|
| LG-01 | 账本窗口（7 页签：未知/源码/Harness/安全/人工核验/Puppet 核验/记忆） | `LedgerForm.Designer.cs` `_tabUnknown/_tabSource/_tabHarness/_tabSecurity/_tabVerifyManual/_tabVerifyPuppet/_tabMemory` | `app.js` `LedgerModal` + `LedgerApiHandler.cs` `/api/ledger`（7 页签齐全，项目右键与 Loop 页入口；已实机复核） | 一致（Web 为模态弹窗） | |
| LG-02 | 账本窗口操作：筛选/隐藏已核实/勾选/批量删除/重置分诊/改派/清理 | `LedgerForm.cs:444-640,809-1069,1904-1945` | `app.js` `LedgerModal` 筛选栏/工具栏/复选框 + `/api/ledger/action`（已核对主要动作接口） | 一致 | |
| LG-03 | HarnessView（Loop 侧栏的 Harness 面板） | `HarnessView.cs/.Designer.cs` | 无（会话侧栏 Harness 只有模式切换+占位，见 SD-05~08） | 仅WinForms | P1 |
| LG-04 | EvalReportForm（报告标题/问题列表/打开文件夹/打开 A、B 会话/采纳按钮） | `EvalReportForm.Designer.cs`；`EvalReportForm.cs` | 无（会话轮次「评测标签」可发起评测，`app.js:3899-3917`；无报告查看） | 仅WinForms | P1 |
| LG-05 | FindingDetailForm（账本条目详情） | `FindingDetailForm.cs/.Designer.cs` | `app.js` `LedgerModal` 详情弹窗（编号/时间/来源/状态/类型/级别/方向/类别/摘要/证据/建议，只读文本） | 差异（只读文本，无复制编号） | P2 |
| LG-06 | IterationForm 独立迭代窗（汇总/日志/开始/仅壳/退回/仅提交/提交并推送） | `IterationForm.cs/.Designer.cs` | 部分并入 LoopPage（`app.js:4310-4377`） | 差异（缺提交/推送/退回） | P1 |
| LG-07 | WorkspaceHarnessForm | `WorkspaceHarnessForm.cs/.Designer.cs` | 无 | 仅WinForms | P1 |
| LG-08 | PluginEditForm（插件增/改） | `PluginEditForm.cs/.Designer.cs` | `app.js:5392-5426` 设置→插件弹窗 | 一致 | |
| LG-09 | ExtensionEditForm（挂钩/MCP 增/改） | `ExtensionEditForm.cs/.Designer.cs` | `app.js:5427-5478` 设置→挂钩/MCP 弹窗 | 一致 | |
| LG-10 | RuleForm（规则编辑/新增） | `RuleForm.cs/.Designer.cs` | 无独立对话框（LoopPage 内联登记） | 仅WinForms | P2 |
| LG-11 | ModelPropsForm：模型 ID、名称、上下文（自动/固定档）、类型（auto/chat/decision）、调用频率 | `ModelPropsForm.cs/.Designer.cs`；`ModelPropsForm.cs:22-24` | `app.js` 模型属性弹窗（名称/上下文上限/调用频率/模型类型） | 一致 | |
| LG-12 | TempCleanupForm | `TempCleanupForm.cs/.Designer.cs` | `app.js:3872-3897` 弹窗 | 一致 | |
| LG-13 | DecisionEngine / 改进选择 HUD（ImprovePick.Hud） | `ImprovePick.cs`、`ImprovePick.Hud.cs` | `app.js:871-1088` 拾取覆盖层 | 一致 | |
| LG-14 | 记忆页（LedgerForm `_tabMemory`） | `LedgerForm.Designer.cs` | `app.js` `LedgerModal` `memory` 页签（标记过期/恢复有效） | 一致（并入账本模态窗） | |
| LG-15 | 系统托盘、重启横幅、提示浮窗、页签拖拽幽灵、InfoTipWindow | `TrayIcon.cs`、`ShellRestartBanner.cs`、`TabDragGhost.cs`、`InfoTipWindow.cs` | 无 | 仅WinForms（桌面专属） | P2 |
| LG-16 | Eval 候选浮层（选择候选/忽略/开始评测） | `ChatFlow` 评测标签 | `app.js:3899-3917` | 一致 | |

## 10. 设置页（SE）

| ID | 项 | WinForms 证据 | Web 证据 | 判定 | 优先级 |
|---|---|---|---|---|---|
| SE-01 | 页签与顺序：普通/安全/迭代/工具/模型/技能/插件/挂钩/MCP/协作/账本 | `SettingsForm.Designer.cs` `_pageGeneral…_pageLedger` 与 `Pages.Add` 顺序 | `app.js:5373-5387` | 一致 | |
| SE-02 | 普通页：语言、主题色、AGENTS.md、思考过程、宽模式 | `SettingsForm.Designer.cs` `_lblAgentsHint/_lblThinkingHint/_lblNarrowHint`；`SettingsForm.cs` | `app.js:4922-4951` | 一致 | |
| SE-03 | 普通页：流式样式（round/step/step-tools） | `SettingsForm.Designer.cs:80-83` `_lblStreamStyle/_cboStreamStyle`；`MainForm.cs:6683,6717-6720` | `app.js` `SettingsPanel` 流式样式选择 + `/api/settings` `streamStyle` | 一致 | |
| SE-04 | 安全页：完全许可、自动审批、工作区外访问（含联动禁用）、安全回顾 | `SettingsForm.Designer.cs` `_lblFullAccessHint/_lblAutoApproveHint/_lblOutsideWriteHint`；`SettingsForm.cs:1232-1233` | `app.js:4953-4977` | 一致 | |
| SE-05 | 迭代页：自动演进、自动迭代、自动核验 + 说明 | `SettingsForm.Designer.cs`；`SettingsForm.cs` | `app.js:4979-5003` | 一致 | |
| SE-06 | 迭代页：补推送 `IterRetryPush` | `SettingsForm.Designer.cs` `_btnRetryPush`；`SettingsForm.cs:1479-1510` | 无 | 仅WinForms | P1 |
| SE-07 | 模型页：提供商增删、显示 Key、拉取模型、测试连接、模型增删/清空、属性、内置通道探测、按裸名@提供商分键 | `SettingsForm.cs:467-992` | `app.js:4775-4865,5120-5330` 等 | 一致（字段细节未逐项核） | |
| SE-08 | 工具页：WebFetch 模式、ReadFile 优化、工具输出压缩、token 节省统计（会话下拉/刷新/清除）、禁用原生 Shell | `SettingsForm.Designer.cs` `_lblNativeShell/_lblStatsTitle/_btnRefreshStats/_btnClearStats` | `app.js:5080-5110,5192` | 一致 | |
| SE-09 | 技能页：全局/项目作用域、列表（名称/作用域/状态）、启用/停用、安装/卸载确认 | `SettingsForm.cs:1035-1216` | `app.js` skills 相关 | 一致（安装入口形态：目录选择器 vs 路径输入，未核实） | |
| SE-10 | 插件页：列表/添加/编辑/卸载 | `SettingsForm.Plugins.cs` | `app.js:5392-5426` | 一致 | |
| SE-11 | 挂钩 / MCP 页：列表/添加/编辑/卸载 | `SettingsForm.Extensions.cs` | `app.js:5325-5369,5427-5478` | 一致 | |
| SE-12 | 协作页：启用协作、监测间隔、沿用上下文 | `SettingsForm.Designer.cs` `_lblEnableCollabHint/_lblCollabReuseHint/_lblCollabNote` | `app.js:5005-5030` | 一致 | |
| SE-13 | 账本页：扫描全部已知工作区、重新扫描、清理 dropped 条目的列表 | `SettingsForm.Ledger.cs` | `app.js:5032-5078` | 一致 | |

## 11. Puppet 留言板页（PP）

| ID | 项 | WinForms 证据 | Web 证据 | 判定 | 优先级 |
|---|---|---|---|---|---|
| PP-01 | 顶部：Puppet 标题/主机/在线主机/留言条数/错误态 | `PuppetView.cs:147-148` | `app.js:4458-4465` | 一致 | |
| PP-02 | 留言流：用户/agent、广播/私信/状态标签 | `PuppetView.cs:193-196` | `app.js:4466-4476` | 一致 | |
| PP-03 | 输入框：Enter 发送、Shift+Enter 换行、发送按钮 | `PuppetView.Designer.cs` `_txtInput/_btnSend` | `app.js:4477-4490` | 一致 | |
| PP-04 | `/complain` 提示 + 空内容告警 + 转发 Loop 会话 | `PuppetView.cs:215-230` | `app.js:4430-4446,4488` | 一致 | |
| PP-05 | 输入框命令弹出补全 | `PuppetView.Designer.cs` `_cmdPopup` | 无 | 仅WinForms | P2 |
| PP-06 | 无可用留言板/发送失败提示 | `PuppetView.cs:230` | `app.js:4451,4463` | 一致 | |
| PP-07 | 留言板会话列表（左侧 [Puppet] 页，历史/已结束标记） | `SessionOverview` Puppet 分支 | `app.js:1181-1193,1309` | 一致 | |

## 12. 逐项复核办法（修复时用）

1. **先修正本清单**：每修完一项（或确认一项无需改），回填证据（截图路径或控件/DOM 路径）与结论；新发现的差异按前缀追加新 ID（例如 `SP-25`），不重排已有 ID。
2. **WinForms 侧**：经 Puppet 的 `MainForm` 实例调用 `Test` 动作——`tree`（导出全部控件：路径、类型、名称、文本、位置、可见/可用）、`click`/`clicknowait`/`select`/`tabs`/`menu`/`settext`/`prop`/`call`（见 `src/OpenLoop.App/PuppetTestSurface.cs:36-55`）；模态窗用 `clicknowait` 后 `close`。禁止 UIAutomation/SendKeys/系统截屏（`AGENTS.md` 构建与调试）。
3. **Web 侧**：在壳的内嵌浏览器里用 `EvalBrowserScript` 读 DOM/点按填值、`BrowserScreenshot` 截网页（`MainForm.cs:916-936`）；仓内已有现成脚本模板 `.openloop/tmp/webcheck/eval.ps1`。独立浏览器可直接访问壳的 Web 端点（`runtime/web.endpoint` + `?key=`）。
4. **同一状态对照**：两侧使用同一工作区与同一会话数据；每个区域至少取「空态」「有数据」「运行中/待审批」三种状态。
5. **结构差异自动化（按需再做）**：对同一状态下 WinForms `Test tree` 的文本列与 Web DOM 可见控件文本做集合对比，只把「一侧有、另一侧无」与文案不一致的项捞出来人工核对；视觉布局与交互时序仍以截图/实机为准。

## 13. 备注

- `仅Web` 项为 0：当前 Web 是 WinForms 的子集。
- `docs/AUDIT-PARITY.md` 已说明的双壳允许差异（角色差异、桌面专属入口等）仍以该文为准；本清单里标「桌面专属」的项可长期保留为仅 WinForms。
- 本轮只新增本文件，未改任何源码、未提交。
