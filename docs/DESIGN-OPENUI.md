# 设计：OpenUI —— agent 即时生成的 Web 界面（LoopApp）

> 状态：**已实现（功能完成、持续迭代中）**。本文写的是设计意图与约束；凡与代码细节冲突，以代码为准。
> 目标读者：实现者；也用于判断改动是否越界。
> 桌面壳（WinForms）的 LoopApp 已完整落地；Web 壳目前只有「最小可用」页（见 §11），本节多处按桌面壳现状陈述。

## 1. 问题

agent 与用户的图形交互目前只有两条路：

1. 预先设计好的原生对话框（`AskUser`、审批卡、设置页），形态固定，复杂界面（表格编辑、看板、图表、3D）做不出来；
2. 生成一个网页让用户自己去系统浏览器打开，脱离了会话，改一次就要重新描述一次。

壳里已经有一个 WebView2（右侧栏「网页」页，可独立成窗口），但它现在被当作「看外部网页」的工具：只能整段注入 JS 或导航到远程 URL。缺的是把本地文件当成真正 web 应用加载的能力、一个页面能反向驱动会话的通道，以及一套让 agent 低成本写出好看界面的经验性资产。

**目标**：agent 在会话中按需生成一个单页应用（LoopApp），在壳的内嵌浏览器里即时渲染、即时迭代；界面能反向调用 OpenLoop（Puppet 接口），把用户操作送回会话。

**非目标**：

- 不做「JSON 描述界面」的 DSL。模型最擅长直接写 HTML/JS，DSL 只会多一层要学、且永远覆盖不全的东西。
- 不做跨会话共享的应用市场；暂不做 Web 壳（浏览器是用户的，没有内嵌 WebView）。
- 不替换现有对话框机制；OpenUI 是复杂交互的补充。

## 2. 已有基础（不重写）

| 能力 | 落点 | 状态 |
|---|---|---|
| 导航到 http/https 与 `file:`（LoopApp 另走虚拟域） | `BrowserView.cs:270`、`:428` | 已有 |
| 执行 JS 并取回 JSON 结果 | `BrowserView.cs:295` | 已有 |
| 截图（PNG base64） | `BrowserView.Capture` | 已有 |
| 解锁后用户可直接操作页面 | `BrowserView.cs:126` `SetInteract` | 已有 |
| 独立窗口（同一个 WebView2 搬进顶层 `Form`） | `BrowserView.cs:206` `Undock` | 已有 |
| Puppet A/B 面 + 进程内 Hub | `App/PuppetHost.cs`、`Service/Web/PuppetBridge.cs` | 已有 |
| A/I 跨进程驱动浏览器 | `Service/Web/PuppetTool.cs` + `MainForm` | 已有 |
| 技能机制（`SKILL.md` + `references/` + `scripts/`，渐进披露） | `Core/Skills/SkillCatalog.cs`、`ReadSkillTool.cs` | 已有 |
| 每会话虚拟域映射（`openui.local` → 会话 LoopApps 目录） | `BrowserView.OpenUi.cs:414` `SetVirtualHostNameToFolderMapping` | 已实现 |
| WebView2 消息桥（`window.openui.call` / `ui.call`） | `OpenUiBridge.cs`、`BrowserView.OpenUi.cs:439`、`:381`、`:459` | 已实现 |
| 会话级 Puppet 实例（`LoopApp-<sessionId>`） | `BrowserView.OpenUi.cs:23/44` `Configure`、`:70` | 已实现 |
| Worker 可写 `.openloop/tmp` | `Worker/WorkerScopeRules.cs:17` `Allowed = { ".openloop/tmp" }` | 已实现 |
| `LoopApp` 工具（create/open/eval/reload/shot/drain/state/list/close/undock/dock/interact/table） | `Service/OpenUI/LoopAppTool.cs`、`ILoopAppHost.cs`、`ShellLoopAppHost.cs` | 已实现 |
| `ui.submit` 回传 + 提交后自动收起 | `OpenUiBridge.cs:52`、`BrowserView.OpenUi.cs:91`、`:109` | 已实现 |
| 仿用户消息入队（协作监测用的那套） | `Worker/WorkerSessionHost.Collab.cs`、`LoopView.cs` | 已有 |

`Undock()` 已经把「agent 生成的桌面程序」这件事做完了：同一个浏览器实例搬进原生窗口，不需要另造宿主。这一判断仍然成立，LoopApp 的独立窗口直接复用它。

## 3. 缺口（初版设计，现已全部落地）

下表是立项时的缺口清单；四行在桌面壳里都已闭合，保留作设计依据。

| # | 缺口（初版） | 后果 | 改法 | 落地情况 |
|---|---|---|---|---|
| 1 | 没有 `SetVirtualHostNameToFolderMapping` | 只能 `file://`（fetch / ES module 被 CORS 挡死）或 `data:`（Chromium 禁止顶层导航） | 把 `https://openui.local` 映射到**该会话的** `.openloop/tmp/LoopApps` | 已实现：`BrowserView.OpenUi.cs:414`；映射根按会话隔离（§9.4） |
| 2 | 没有 `WebMessageReceived`，也没有会话级 Puppet 实例 | 页面无法主动叫醒会话；壳只注册了跨会话的 `MainForm` 实例 | 每个 `BrowserView` 挂消息桥 + 会话级 Puppet 实例（§9） | 已实现：`OpenUiBridge.cs`、`BrowserView.OpenUi.cs:44/70/459` |
| 3 | Worker 写边界默认封了 `.openloop` | Worker 写不了自己的 LoopApp | 放行 `.openloop/tmp` | 已实现：`WorkerScopeRules.cs:17` |
| 4 | agent 没有浏览器工具 | 只能 `Puppet(invoke, EvalBrowserScript, [js])` | 新增 `LoopApp` 工具 | 已实现：`Service/OpenUI/LoopAppTool.cs`，动作见 §5 |

第 1 条是成败点：有映射后 `index.html` / `app.js` / `data.json` / `.wasm` / `.gltf` 全部按相对路径正常工作，页面是 secure context，无 CORS，无体积上限。映射根**按会话**设置（见 §9.4），不是全局一个目录；实际 URL 形如 `https://openui.local/<会话>/<应用>/...`（`LoopAppPaths.Url`、`BrowserView.OpenUi.cs:393` `SlugOf`）。

## 4. 目录

实际资产与工具的组织（与设计初稿不同，以代码为准）：

```
src/OpenLoop.Assets/openui/        ← 技能与运行时资产（作为内嵌资源随程序集分发）
  SKILL.md                         ← 技能正文：决策表 + 五步法 + 停靠/收尾/陷阱（~13KB）
  references/
    runtime/openui.css             ← 设计令牌 + 工具类 + 组件（实际 ~16KB）
    runtime/openui.js              ← 运行时（实际 ~22KB；mount/state/on/call/submit/emit/drain/toast/modal/assert* 等）
    runtime/icons.svg              ← 图标 sprite（~4.8KB）
    quickstart.md  components.md  pitfalls.md   ← 按需读的手册（无 events.md）
  LoopAppPaths.cs                  ← 落盘根、URL、create/adopt/sync/list 的唯一实现
src/OpenUI/README.md               ← 组件摘要（指向本文）
src/OpenLoop.Service/OpenUI/       ← agent 侧工具与宿主抽象
  LoopAppTool.cs  ILoopAppHost.cs  ShellLoopAppHost.cs  ShellPuppet.cs
  LoopAppLayout.cs（停靠判定）  LoopAppTableRender.cs（表格快渲）  LoopAppKey.cs（关闭键）
src/OpenLoop.App/                  ← 壳侧实现
  BrowserView.OpenUi.cs（虚拟域映射 + 消息桥 + 会话级 Puppet 实例）
  OpenUiBridge.cs（注入垫片）  MainForm.OpenUi.cs（LoopApp*For）
  SessionView.OpenUi.cs / LoopView.OpenUi.cs（接线）
```

运行时放在**技能资产目录里**是关键决定：装技能 = 装框架，`LoopApp(create)` 从 `SkillInfo.Directory` 复制 `references/runtime/`，不依赖安装布局的路径解析（实现：`LoopAppPaths.FindSkill` / `Create`，`LoopAppTool.cs:111/116`）。找不到技能时会明确提示安装或设 `OPENLOOP_OPENUI_SKILL`，不会静默失败（`LoopAppTool.cs:112-114`）。设计初稿设想的 `src/openui/` 顶层目录并不存在；技能也不在仓库根 `skills/` 下（该目录不存在）。现成应用只有技能手册里的代码片段，没有初稿设想的 `examples/` 四个完整应用目录。

> 初稿目录（已作废，留档对照）：
> `src/openui/{README.md, skills/openui/SKILL.md, references/{runtime/*, quickstart/components/patterns/events/pitfalls}.md, examples/{kanban,form,dashboard,3d-viewer}}`
> 其中 `patterns.md` / `events.md` / `examples/` / `runtime/vendor/three.module.js` 均未实现。

生成物：

```
<workspace>/.openloop/tmp/LoopApps/<会话>/<slug>/
  app.json          {name,title,window:"dock"|"float",size:[w,h]}
  index.html        ← 只写结构，引 ./runtime/openui.css、./app.js
  app.js            ← agent 唯一频繁改的文件
  data.json / assets/ / *.gltf
  runtime/          ← create 时复制进来，应用自包含
```

自包含而非跨域共享：多占 ~34KB 磁盘，换掉一整类 origin 问题，应用还能整目录搬走。落盘根实现在 `LoopAppPaths.cs:16-18`，按会话分目录在 `:21`；旧布局（`LoopApps/<slug>`）在首次 create/open 时由 `:43` `AdoptLegacy` 迁进会话目录。owner 由路径与宿主绑定，不写进 `app.json`（初稿的 `owner` 字段未实现，也不需要）。

## 5. 工具 API

一个工具，两种宿主：

一个工具，两种宿主。以 `LoopAppTool.ParamsSchema`（`LoopAppTool.cs:39-45`）为准：

```
LoopApp(action, name?, title?, window?, closeKey?, js?, enabled?, markdown?)
  create   name, title?  → 建目录 + 复制 runtime + 返回路径与 URL
  open     name, window?=dock|float|auto, closeKey? → 建页并导航（auto 按布局判定）
  eval     js            → 在页面执行并回 JSON
  reload                 → 重新加载（改完文件用这个；不要用 location.reload()，见 SKILL.md:203）
  shot                   → PNG 截图，落盘 .openloop/tmp/loopapp-shots 并回路径（ShellLoopAppHost.SaveArtifact）
  drain                  → 取走 window.__openui.events（实现为一次 eval，LoopAppTool.cs:68-70）
  state                  → 锁定/浮动/当前地址等状态
  list                   → 列本会话已有应用（绝对路径 + app.js 路径）
  table    markdown      → 把 markdown 表格直接渲染进浏览器（不写盘，LoopAppTableRender）
  close                  → 隐藏页面 → 关独立窗口 → 收起「网页」标签（实例留着）
  undock   closeKey? / dock / interact(bool)
```

设计初稿的动作表里没有 `reload` 与 `table`，这两项是后来补上的；`open` 也不会「页面不存在时自动创建」——必须 `create` 过，否则明确回「还没有这个 LoopApp」（`LoopAppTool.cs:151-152`）。`window` 默认 `auto`（按布局判定），不是初稿的默认停靠。

**不设 `write` 动作**：`WriteFile` / `EditFile` / `Grep` 直接作用于 `app.js` 更好（可 diff、可局部改）。`create` 只做文件工具做不到的事——复制一份已知的资产树。

宿主抽象：

public interface ILoopAppHost {
  OpenAsync; EvalAsync; TableAsync; ReloadAsync; ShotAsync;
  StateAsync; UndockAsync; DockAsync; InteractAsync; CloseAsync;   // 全部 async + CancellationToken
}
```

实现只有一份 `ShellLoopAppHost`（`ShellLoopAppHost.cs:16`）：它把动作发到壳的 `MainForm.LoopApp*For(sessionId, ...)`（壳侧落在 `MainForm.OpenUi.cs:34-72`）。壳进程内（Loop 会话）可走进程内直调，A 进程里的 Worker 会话走 HTTP 到壳的 Puppet 端口（`ShellPuppet.InvokeAsync`）；实际代码统一经 `PuppetBridge.ShellInstance` 寻址（`ShellLoopAppHost.cs:28-96`），不按角色分叉。

工具暴露有前置条件（`LoopAppTools.For`，`LoopAppTool.cs:164-176`）：owner 为空不出工具；连不上壳且不在壳进程里时出一个 `LoopAppUnavailableTool`（明确报「未知工具」原因，不让模型反复撞墙）。截图不设关闭键时走默认；`undock` 可补 `closeKey`，由 `LoopAppKey.Script` 注入捕获阶段 keydown（`LoopAppKey.cs:43-69`）回调 `LoopAppKeyClose` 关窗。

为什么不是直接调会话级实例 `LoopApp-<id>`：那个实例只在「网页」页建出来之后才存在，而 agent 的第一次 `open` 恰恰发生在页面还不存在的时候——先有实例才能建页，鸡生蛋。所以壳上多一层 `LoopApp*For`：按 id 找到会话 → 建页（`SessionView.ShowBrowser` 顺手接线）→ 转给那个会话自己的 `BrowserView`。`sessionId` 由工具构造时注入，不是模型参数（§9.2）。

与 `CollabTools.For(host)` 同一模式，不新增架构概念。

## 5.1 停靠还是独立窗口（按内容判定）

右侧栏是竖版窄栏，只适合小表单/单列列表；把一张宽表塞进去只会挤成一条缝。所以 `open` 之后由壳决定放哪：

- 导航完成（`NavigationCompleted`）时量一次 DOM：元素数、表格最大列数、宽块（`.grid.c3/.c4`、`table.wide`）、正文高度、横向溢出。
- 任一条超阈值 → 搬进独立窗口；都没超 → 留在右侧栏。
- `app.json` 的 `window: float|dock` 与 `size: [w,h]` 优先于实测：agent 明确要求就照办，关窗尺寸也用它。
- 用户自己关掉独立窗口 = 他要停靠：本次 LoopApp 期间不再自动浮出（再 `open` 时重置）。

阈值与判定收在 `OpenLoop.Service/OpenUI/LoopAppLayout.cs`（纯函数 + 单测 `tests/OpenLoop.Service.Tests/LoopAppLayoutTests.cs`），壳只负责量（`LoopAppLayout.MeasureScript`，`:38-47`）。"量不到内容就不弹窗"是有意的：`ui.ready` 可能晚于导航完成，宁可留在侧栏也不要莫名抢焦点。表格另有快渲路径 `LoopAppTableRender`（`table` 动作），按 max-content 量自然宽高决定是否浮窗（度量解析在 `LoopAppTests.cs:152`）。

## 5.2 收尾与闲置回收

任务做完（用户点提交 → `ui.submit`）页面会**立即**收起，而不是等这一轮 agent 跑完：

- `SessionSubmit(text, tag, collapse=true)` 在提交成功后调 `CollapseAfterSubmit`（`BrowserView.OpenUi.cs:91/109`）：约 250 ms 后 `HideAndCollapse()` → 关掉独立窗口 → 收起「网页」标签。这是实测修正——长轮次里等轮次收尾再收，用户点完会看到"窗口不关、会话没动静"，以为接线坏了（`:104-107` 注释）。需要页面常开的场景（如记忆账本人工核验）传 `collapse:false`，壳不会自动收（`LedgerForm.cs:1379`）。
- 收起的实例由 `BrowserView.Layout` 的计时器盯着：看不见（且不在独立窗口）超过限定分钟就 `IdleExpired` → 宿主走与右键「关闭网页」同一条路销毁（`BrowserView.cs:251`、`BrowserView.Layout.cs`）。
- 限定分钟数优先取设置页「闲置对象回收」（`AppSettings.IdleRecycleMinutes`，5/15/30/0=不回收；未设置才看本工作区账本的 `limit.browser_idle`，默认 30，可配可演化；`LoopAppLayout.IdleMinutes`），Web 壳快照里也有 `browserIdleMinutes`（`wwwroot/app.js:1754`）。
- `LoopApp(close)` 用于纯展示页（从没提交过）主动走同一条收起路径。提交过就不必再 `close`——提交即收尾（SKILL.md:72）。

## 6. 迭代循环


```
首版   create → open                          ~300ms
迭代   改 app.js → LoopApp(reload)             确定性重载（调用宿主 ReloadAsync）
微调   eval("ui.patch('#sel', html)")          不丢状态
快渲   LoopApp(table, markdown)                不写盘，直接注入浏览器
```

不要每次把整页 HTML 注入进去：`ExecuteScriptAsync` 传大字符串要处理转义、有体积风险、还丢文档状态。落盘 + reload 又快又稳。**注意** `location.reload()` 在 WebView2 里会被静默丢弃（页面时间戳不动），必须用 `LoopApp(reload)` 走宿主重载（`SKILL.md:203`）——这是初稿写成 `eval("location.reload()")` 之后的实际修正。

## 7. 运行时

只提供三样，不提供抽象层。以 `references/runtime/openui.js`（实际约 22KB / ~496 行）与 `openui.css`（约 16KB）为准：

1. `openui.css`：令牌（浅色优先、深色跟随系统、单一强调色、系统字体）+ 工具类 + 组件类。实际含 `.table`/`.table-wrap`/`.badge.accent` 等，被 `LoopAppTableRender.TemplateCss` 提炼复用（`LoopAppTableRender.cs:13-24`）。初稿说的 "~20 个工具类 / 12 个组件类"是设计期估算。
2. `openui.js`：DOM 助手（`h/mount/patch/$/$$`）、`state/persist`、`call/submit/emit/drain`、`toast/modal/confirm/copy`、`icon/svg`、`fmt`、`chart.spark`/`chart.bars`（内联 SVG）、以及自检用的 `check/assertVisible/assertNoOverflow/assertText/report`（`openui.js:417-449,483-490`）。页面通信：桌面走 WebView2 消息桥，Web 走 `/t/<token>/api/<Action>`（`:106-144`）。初稿列的 `on` 没有独立导出（事件用 DOM 助手的直接绑定）。
3. `icons.svg`：sprite，`ui.icon("name")`。

零构建、零网络、首屏 <100ms。可选外部依赖 three.js 未随技能预置：`openui.js` 有 svg/3D 相关助手，但初稿说的 `runtime/vendor/three.module.js` 并不存在；§14 的 3D 待定项仍然有效。`ui.assert*` 已实现（推翻初稿 §12 "最大的体验缺口、要配一组 ui.assert*"）：agent 把断言写进 `app.js`，再 `LoopApp(eval, "JSON.stringify(ui.report())")` 读回（SKILL.md:209）。

## 8. 后端：Puppet 就是 LoopApp 的接口层

LoopApp 的「后端」不是另起一套服务，就是 Puppet：A 面（`/agent/*`，反射调试）与 B 面（`/appagent/*`，具名 Action）支撑页面对 OpenLoop 的全部调用。分发走的是**同一个 Puppet Hub**——和 `/agent/*`、`/appagent/*` 端口请求完全同一条代码路径（`PuppetHub.ProcessWebRequest`，`BusHost.cs:87`、`PuppetHost.cs:68`）。差别只在传输这一段。

### 8.1 为什么不直接 `fetch` 端口

页面源是 `https://openui.local`，Puppet 在 `http://127.0.0.1:9090`（壳）或 `:19180/19181`（A/I）。Wima 确实提供了开关，且 `PuppetWebServer` 构造里已经默认打开（`PuppetWebServer.cs:28` 的 `UseCrossDomain()`），但实测这个开关只负责给响应加头，不管预检：

```text
OPTIONS /agent/invoke            -> 404
OPTIONS /appagent/actions/*      -> 401
Access-Control-Allow-Origin      : *
Access-Control-Allow-Credentials : true
Access-Control-Allow-req.Methods : GET,POST,PUT,DELETE,OPTIONS   ← 头名拼错
```

三条都是硬伤：

| 问题 | 后果 |
|---|---|
| 预检不短路（OPTIONS 落到业务路由 → 404/401） | 浏览器要求预检返回 2xx，直接判 CORS 失败 |
| 方法头写成 `Access-Control-Allow-req.Methods` | 浏览器只认 `Access-Control-Allow-Methods`，等于没声明方法 |
| `Allow-Origin: *` 配 `Allow-Credentials: true` | 规范禁止；带 `credentials: 'include'` 的请求必被拒 |

要走 CORS，得改 Wima（第三方库）或给每个 handler 补 OPTIONS 分支，然后页面还必须持有 Bearer key。为一条本地通道付这个代价不划算——而且即使修好，下面两件事仍然成立：

1. **key 必须进页面**：`/agent/*` 只认 Bearer。key 一旦写进 `app.js`，agent 生成的任意页面代码、任意被 XSS 的输入渲染，都能拿到全量 A 面（含 `MainForm.StopSession(title)` 这类跨会话方法）。
2. **CORS 的粒度是「源」，不是「会话」**：它只能决定「这个源能不能调这个端口」，不能表达「只能动自己那个会话」。跨会话边界又退回服务端运行时判断，正是 §9 要避开的。

消息桥把这两件事同时解决：页面没有 key，通道按浏览器实例绑定 owner，且能调的 action 里根本没有会话参数。

PNA（Private Network Access）那一层未实测：`openui.local` 经 virtual host 映射落在 loopback，页面与目标同属 local 地址空间，按 Chromium 现行规则可能不触发额外预检。不依赖它——消息桥完全不经过 HTTP。

### 8.2 传输：WebView2 消息桥（默认）

`BrowserView` 在 `EnsureCore` 时挂三件事（实际代码，见 `BrowserView.cs:380-383`、`BrowserView.OpenUi.cs:414/439`）：

```csharp
core.AddScriptToExecuteOnDocumentCreatedAsync(OpenUiBridge.Shim);   // 注入 window.ui.call 兜底
core.AddScriptToExecuteOnDocumentCreatedAsync(BrowserInputLock.Script(locked));  // 输入锁
core.WebMessageReceived += (s, e) => OpenUiBridge.Dispatch(this, e.Source, e.WebMessageAsJson);
```

其中虚拟域映射在 `BrowserView.OpenUi.cs:426-427`：`SetVirtualHostNameToFolderMapping(VirtualHost, _loopAppsRoot, CoreWebView2HostResourceAccessKind.Allow)`，失败只 warn 不崩。页面侧有两层写法：`openui.js` 加载后用它自己的 `ui.call/postMessage`（`openui.js:114-139`），没加载时由 shim 兜底（`OpenUiBridge.cs:50-55`）。

```js
const r = await ui.call("SessionSubmit", { text: JSON.stringify(form) });   // 走 postMessage
await ui.submit({ ok: true, ... });   // 常用写法：submit 兜底只发 SessionSubmit
```

桥收到 `{id, action, args}` 后经 `OnWebMessage`（`BrowserView.OpenUi.cs:459`）调**本浏览器自己的那个 Puppet 实例**（§9；实例名由实例绑定，页面无法指定），把结果通过 `PostWebMessageAsJson` 回给页面。没有 TCP、没有 CORS、没有 key 落地，延迟是一次消息往返（<1ms）。`ui.call` 有 20 秒超时（`OpenUiBridge.cs:41-43`）。

桥只接受来源是 `https://openui.local/` 的消息（`CoreWebView2WebMessageReceivedEventArgs.Source`，`BrowserView.cs:383`、`BrowserView.OpenUi.cs:464`）；同一份 shim 会注入到该 WebView2 的每个新文档，若不校验来源，任何被导航到的远程站点都能拿到 `ui.call`。shim 自己也判 `location.origin`（`OpenUiBridge.cs:17-18`）。

选消息桥而不是 `AddHostObjectToScript`：前者只传 JSON，不把 .NET 对象暴露进页面 JS，且天然可审计（每条消息都能记一行日志）。

### 8.3 身份跟着浏览器走

桥是 `BrowserView` 的成员，而 `BrowserView` 属于某个 `SessionView` 或 `LoopView`（接线见 `SessionView.OpenUi.cs`、`LoopView.OpenUi.cs:19`）。所以：

- **页面不需要、也无法声明自己是哪个会话**——宿主在转发时注入 owner session id；
- 页面参数里出现 `sessionId` / `title` 一律丢弃，不参与寻址；
- 两个会话的 LoopApp 在两个独立 `BrowserView` 里，连 `openui.local` 的映射根都不同（§9）。

### 8.4 能力面：两层，各自没有会话参数

**第一层：页面 → 宿主**（`BrowserView` 上的会话级实例 `LoopApp-<sessionId>`）

页面能调的 action 就是这个实例上带 `[PuppetAction]` 的方法（清单以 `OpenUiBridge.ActionList`，`OpenUiBridge.cs:64-67` 为准）；其余一律 `unknown action`：

| action | 语义 |
|---|---|
| `SessionState` | 读 owner 会话的 `busy / model / title / queueLen`（`BrowserView.OpenUi.cs:77`） |
| `SessionSubmit` | 把页面数据作为一条用户消息入队 owner 会话；`text` 必填，`tag` 默认 `task`，`collapse` 默认 `true`（提交后自动收起；常开页面传 `false`，见 `:91-101`） |
| `SessionStop` | 硬停 owner 会话当前轮（`:144`） |
| `LoopAppOpen` / `LoopAppEval` / `LoopAppShot` | 打开 / 执行 JS / 截图（`Open` 也接受页面 URL，不只是目录名，`:154`） |
| `LoopAppTable` | 把 markdown 表格直接渲染（`:179`，供 table 快渲路径） |
| `LoopAppReload` | 重新加载当前页面 |
| `LoopAppUndock` / `LoopAppDock` / `LoopAppInteract` | 独立窗口 / 搬回 / 锁定解锁（`:373-384`） |
| `LoopAppKeyClose` | 独立窗口关闭键触发，关窗并销毁页面（`LoopAppKey.cs:66`） |

初稿把 `SessionSubmit` 写成默认「等本轮、不打断」——实际入队语义由 `SubmitHandler`（宿主注入）决定，`collapse` 才是本实例的参数；不在本层承诺 immediate 语义。初稿还列了 `LoopAppState`，页面层实际没有这个 action（状态读走 `SessionState`；`LoopAppStateFor` 只在 agent→壳层，`MainForm.OpenUi.cs:72`）。

Loop 侧是同一形状的另一个实例（`LoopView` 的 `BrowserView`），`SessionSubmit` 落到 `Send`。

关键在于这些方法**签名里没有会话参数**（§9.2）：页面不是「被允许只能操作自己」，而是「没有语法能指向别人」。

**第二层：agent → 宿主**（`MainForm` 上的 `LoopApp*For`）

agent 侧工具要能在「网页」页还不存在时就把页面建出来，所以它调的是 `MainForm.LoopApp*For(sessionId, ...)`：
按 id 找到会话 → 建页（`SessionView.ShowBrowser` 顺手接线）→ 转给那个会话自己的 `BrowserView`。
`sessionId` 由 `LoopAppTool` 构造时注入（本会话 id），不是模型给的参数；找不到会话就拒绝，绝不新建。

### 8.5 事件方向

- **页面 → agent（主）**：`ui.submit(payload)` = `SessionSubmit`，直接进会话队列，跑完一轮的 agent 下一轮就看到用户填的表。这是 LoopApp 从「预览」变成「应用」的那一步。
- **页面 → agent（兜底）**：`ui.emit(type, payload)` 只入队 `window.__openui.events`，agent 调 `LoopApp(drain)` 取走。用于 agent 不方便被唤醒的场合（例如它正在长工具里）。
- **agent → 页面**：`eval`，或改文件 + `reload`。

### 8.6 什么时候仍走真实端口

| 场景 | 做法 |
|---|---|
| 页面在系统浏览器打开 | 只能 HTTP：`http://127.0.0.1:<port>/appagent/...`，key 由用户自己给（`?k=` 或页面里粘），明确标注「调试用」 |
| Web 壳（`wwwroot`） | 设计走**独立 origin + 路径令牌**，不是同源 `fetch`（Cookie 是全权的，会破 §9）；现状只做到同源 iframe 静态展示，回传通道未接，见 §11 |
| 页面需要流式/长轮询 | P2 再考虑，届时优先补桥的双向推送，不是开 CORS |

## 9. 会话边界：用结构堵死，不靠校验

LoopApp 与 OpenLoop 同机同源、代码全部由 agent 生成，调内部状态本身没有信任问题。唯一要硬守的是：**一个会话的 LoopApp 不能借 Puppet 干涉另一个会话**。

### 9.1 为什么「桥里做白名单」不算硬限制

白名单若写在桥里，就是运行时字符串比较：最终仍要落到 `MainForm.StopSession(title)` 这类**带会话参数**的方法上，于是 `if (args.title != owner) reject` 成了唯一防线——改个参数就能试，漏一个分支就破。要硬，就得让「指向别的会话」这件事**无法被表达**。

### 9.2 机制：每个浏览器一个会话级 Puppet 实例

给每个 `BrowserView` 注册一个实例（`Configure(owner, root)` 时绑定 owner，方法签名里没有任何会话参数，`BrowserView.OpenUi.cs:63/70`）：

```csharp
// BrowserView.OpenUi.cs：一个浏览器一份，Configure(owner, root) 时绑定，之后无法更换
public partial class BrowserView : IPuppet
{
    private string _owner = "";                                   // Configure 时绑定
    string IPuppet.AgentInstanceName => "LoopApp-" + _owner;      // 完整 session id，不是 8 位

    [PuppetAction] public string SessionState() => ...;           // busy/model/title/queueLen
    [PuppetAction] public OperationResult SessionSubmit(string text, string tag = "task", bool collapse = true) => ...;
    [PuppetAction] public OperationResult SessionStop() => ...;
    [PuppetAction] public OperationResult LoopAppOpen(string target, string window = null, string closeKey = null) => ...;
    [PuppetAction] public OperationResult LoopAppEval(string js) => ...;
}
```

桥调用时不拼实例名——消息直接交给当前 `BrowserView.OnWebMessage`（`BrowserView.cs:381-383` → `OpenUiBridge.Dispatch` → `BrowserView.OpenUi.cs:459`），由**这个已经在页面里的实例**自己处理；实例名只是给外部 Puppet 客户端按名寻址用的（`BrowserView.OpenUi.cs:44`），页面侧没有 key、也不经 HTTP。初稿写的 `LocalHub.PostAsync("/appagent/actions/...?name=LoopApp-abc12345")` 只是示意，实际走的是对象内直调，不是一次 HTTP/Hub 请求。

于是跨会话干涉在这个形状下**不存在可写的表达**：

| 页面想做的事 | 为什么做不到 |
|---|---|
| 指定操作别的会话 | 方法签名里没有会话参数，`SessionSubmit` 只认 `text`/`tag`/`collapse` |
| 改实例名去调 `MainForm.StopSession` | 页面消息交给当前 `BrowserView`，不经名字寻址；页面也拿不到 key |
| 伪造 `{action:"invoke", args:[...]}` | `invoke` 不是该实例的 action，`unknown action` |
| 直连端口 `POST /appagent/actions/StopSession` | 无 Bearer key → 401；`probe` / `help` 免凭证但读不到会话状态 |

**agent 侧的第二层**（§8.4）：`LoopAppTool` 调的是 `MainForm.LoopApp*For(sessionId, ...)`，`sessionId` 在工具构造时注入，同样不是模型参数。它按 id 找会话、建页、转给那个会话自己的实例——找不到会话就拒绝，不会新建。两条链上都没有「模型指定别的会话」的位置。

### 9.3 其余口子逐条封

| 口子 | 处理 |
|---|---|
| shim 注入到每个新文档，远程站点也能拿到 `ui.call` | 桥校验消息来源必须是 `https://openui.local/`，shim 自身也判断 `location.origin` |
| `https://openui.local/../../<别的目录>` | WebView2 的文件夹映射不解析越界路径；映射根就是该会话的 LoopApps |
| 页面导航到别处后 shim 仍存在 | 来源校验拦住；导航本身不拦（它就是个浏览器） |
| 页面读工作区其他文件 | 映射根之外的路径取不到；工作区文件本来也只能经 agent 工具读 |
| 页面加载任意远程资源 | 与既有 WebView 行为一致，不新增权限，不收紧 |

### 9.4 工作区范围

- 生成物只落在 **owner 会话的工作区** `.openloop/tmp/LoopApps/<会话>/<slug>/`；跨工作区天然不同根，互不可见。
- 同一工作区的两个会话**各自一个子目录**（`LoopApps/<会话>/`）：同名应用不再互相覆盖（F-b214241c）。旧布局的应用在首次 create/open 时迁进该会话目录。虚拟域映射根仍是 `LoopApps`，页面 URL 带上会话段。
- 需要外部资料时与 session 一样走 shell / WebFetch，受同一套审批约束。

### 9.5 明确不防的

- agent 自己用 `Puppet` 工具 `target=a|i|shell` 本来就能跨会话操作——既有能力，与本方案无关，不因 LoopApp 收紧。
- 用户解锁后手点页面，等于能触发上述 action；这与用户自己点界面按钮同权，符合预期。
- 页面可以把自己渲染崩、可以占满 CPU——它是浏览器，不是沙箱里的插件。

### 9.6 为什么不用别的机制

- **不用 origin / 独立 profile 隔离**：跨会话的问题不在源，而在「有没有可寻址的会话参数」。
- **不给 Puppet 加 ACL / scope 字段**：那要维护「调用方是谁」的映射表，正是想避开的运行时判断。
- **不用 `AddHostObjectToScript` 暴露 .NET 对象**：那才是真把能力开给页面；消息桥只过 JSON。
- **不做 Puppet 全量透传**：透传要把任意参数里的会话标识清洗干净，漏一个就破；实例化后连清洗都不需要。

生成物仍在 `.openloop/tmp` 下，不进账本；`ReadEvidence` 之外的工具照旧读不到 `.openloop`（Worker 侧新增的放行只到 `.openloop/tmp`）。

## 10. 两个 agent 的差异

| | Worker (A) | Loop（壳内） |
|---|---|---|
| 浏览器归属 | 该会话自己的 `SessionView.Browser` | `LoopView.Browser` |
| 目标定位 | 必须按 session id 取，不能靠「当前可见标签页」 | 直接引用 |
| 工作区 | 用户工作区 | 源码工作区 |
| 桥的能力面 | 该 Worker 会话的 `LoopApp-<sessionId>` 实例 | 该 Loop 会话的 `LoopApp-<sessionId>` 实例 |
| 实例名 | `LoopApp-<完整 worker sessionId>` | `LoopApp-<完整 loop sessionId>` |

`LoopAppTool` 始终按 owner（本会话 id）经 `MainForm.LoopApp*For` 定位会话（`ShellLoopAppHost.cs:28-96`、`MainForm.OpenUi.cs`），不靠「当前可见标签页」——Worker 后台调工具不会打到别的窗口。实例名用完整 session id（`BrowserView.OpenUi.cs:44`），不是初稿说的 8 位前缀。

## 11. Web 壳（只有浏览器时）

**现状（以代码为准）**：Web 壳只做到「最小可用」——右侧有 `LoopApp` 页，列出工作区的 LoopApp，点开用 iframe 渲染 `index.html`（`wwwroot/app.js:1726-1754,2580-2594`，服务端 `/api/loopapps?ws=` 与 `/api/loopapps/file?ws=&t=` 代理本地文件）。iframe 走**同源 bus + HttpOnly Cookie**，页面能拿到全权凭证，因此**没有实现** §11.1-11.3 设计的独立 origin/token 隔离；页面 → agent 的 `ui.submit`/`ui.call` 在 iframe 里不可用（openui.js 的 `call` 在非 bridged 环境会走 `/t/<token>/api/`，但该端点服务端未实现）。下表是设计目标，不是现状。

不变式（设计目标）：**LoopApp 永远跑在自己的 origin 上，永远不持有 API 凭证。**

| | 桌面壳（已实现） | Web 壳（设计目标；仅最小可用页落地） |
|---|---|---|
| 页面 origin | `https://openui.local`（虚拟域 → 该会话的 LoopApps 目录） | `http://127.0.0.1:<loopapp 端口>`（独立监听，不是 bus 端口）——**未实现** |
| 页面 → 后端 | `postMessage` → `WebMessageReceived` → 当前 `BrowserView` | `POST /t/<token>/api/<Action>`——openui.js 有客户端（`openui.js:125-138`），服务端未实现 |
| 身份从哪来 | 桥绑定的那个 `BrowserView` | 路径里的 `<token>`——未实现 |
| 凭证 | 无（进程内直调） | 无（token 只对这一个应用有效）——目标 |
| agent → 页面 | `Puppet(target=shell, invoke=EvalBrowserScript/…)` 或 `LoopApp` 工具 | 改文件 + 页面轮询版本戳自动刷新——未实现 |

### 11.1 为什么不能直接用同源 iframe（设计理由，现状尚未消除）

Web 壳页面鉴权是 HttpOnly Cookie（`Path=/`）。同源 iframe 里的 LoopApp 会自动带上这枚 Cookie，于是它能直接 `fetch('/api/sessions/<别的 id>/stop')`。这是两个壳最大的结构差异：

- 桌面壳：页面没有 key；
- Web 壳：页面**天生带 key**，而且这枚 key 是全权的。

靠 `Sec-Fetch-Site` / `Referer` 判断是运行时校验，正是 §9 要避开的东西。设计上必须换 origin。**现状**：当前 Web 壳 iframe（`/api/loopapps/file` 代理）就是同源的，这条风险尚未消除——所以 Web 壳的 LoopApp 页面只做静态展示，没有接 `ui.call`/`ui.submit` 回传通道。

### 11.2 机制：独立端口 + 路径令牌（设计，未实现）

A/I 启动时多监听一个 loopback 端口（写进 `AppPaths` 供壳页面与 agent 查），只做两件事（代码里未见该端口的监听与 `AppPaths` 项；`openui.js:125-138` 只有客户端调用）：

```
GET  /t/<token>/...            静态文件：owner 会话工作区的 .openloop/tmp/LoopApps/<slug>/
POST /t/<token>/api/<Action>   action 白名单（与桌面 LoopAppPuppet 同一份实现）
```

- `<token>` 在 `LoopApp(create|open)` 时铸出（32 字节随机），内存里记 `token → (sessionId, slug)`；会话结束或页面关闭即失效。
- 页面 URL 里只有 token，没有 sessionId；不同 origin 也拿不到 Cookie。
- `<Action>` 与桌面完全同一份：`SessionState / SessionSubmit / SessionStop / AppClose`，签名里没有会话参数。
- 页面够不到 bus 端口的 `/api/*`：跨源、无凭证、无 CORS。

token 与 Cookie 的区别正是要害：Cookie 回答「这个人是谁」（全权），token 回答「这个页面被允许做什么」（一个会话）。

### 11.3 壳页面这一侧（现状 vs 设计）

**现状**（`wwwroot/app.js`，实际在 `src/OpenLoop.Assets/wwwroot`）：

- 右侧 Segmented 在 `loopAppOpen` 时多出「LoopApp」一项（`:2613/2619/2625`）；`/loopapp` 命令打开该页（`:2021-2027`）。iframe 的 src 是 `/api/loopapps/file?ws=&t=<slug>`，服务端代理本地文件（`:2591-2594`），不是设计的 `http://127.0.0.1:<loopapp>/t/<token>/`。
- 闲置回收沿用 `browserIdleMinutes`（`:1740-1754`），不是设计的 800ms 快照轮询切「应用」页。
- 没有 `activeLoopApp { slug, token, title }` 快照字段，也没有「在新窗口打开」按钮（这两处是初稿设想，未实现）。

**设计目标**（留档）：打开时机由 `LoopApp(open)` 把 `activeLoopApp` 写进会话快照、壳页面轮询取到就自动切页；工具栏「关闭」清掉它，「在新窗口打开」用 `window.open`（需用户手势）。

### 11.4 能力降级（实际）

| 动作 | 桌面（已实现） | Web（现状） | 说明 |
|---|---|---|---|
| `create` / `list` | ✓ | 部分 | Web 壳有列出/iframe 打开页，但 `LoopApp` 工具的 `create` 等仍走壳 Puppet；Web 页本身不提供这些动作 |
| 改文件 + 刷新 | ✓ | 手动 | 用户点 iframe 页「刷新」；无版本戳轮询 |
| `eval` | ✓ | ✗ | 浏览器里没有远程执行入口 |
| `shot` | ✓ | ✗ | 不纳入 Web 默认路径 |
| `undock` | ✓ | ✗ | 无 `window.open` 入口 |
| 页面 → agent（`ui.submit`） | ✓ | ✗ | iframe 无回传通道（同源风险未消除，`/t/<token>/api` 未实现） |

初稿这张表假设 Web 壳已实现独立 origin + token 后的「诚实降级」，现状比它更靠前：只有静态展示与 iframe，页面 → agent 尚不可用。

### 11.5 迭代循环的差别

- 桌面：`改 app.js → LoopApp(reload)`，确定性重载。
- Web（设计）：`改 app.js → 页面下次轮询发现 mtime 变了 → location.reload`——未实现，现状是手动刷新 iframe。

`ui.patch` 这类不重载的微调在桌面可用（`eval`），Web 侧两者都没有。`location.reload()` 在 WebView2 里会被静默丢弃，桌面侧必须用 `LoopApp(reload)`（§6）。

### 11.6 两侧共用什么（设计目标）

- 生成物布局、`openui.*` 运行时、技能正文：桌面与 Web 共用同一份资产，不按壳分叉（这点成立）。
- action 清单：初稿设想 Web 实现与桌面同一份 `ILoopAppHost`；实际 `ILoopAppHost` 只有一个实现 `ShellLoopAppHost`（打壳 Puppet），Web 侧没有对应实现，页面 → agent 通道也未接。

## 12. 成本与风险

- 单应用 token：简单表单 ~1.5–3k，富交互 ~8–15k。迭代一轮只改 `app.js` 的 diff。
- **agent 看不见自己画的东西**：`shot()` 只给用户看。DOM 断言已实现：`ui.assertVisible/assertNoOverflow/assertText/report`（`openui.js:417-449/483-490`），写进 `app.js` 后 `LoopApp(eval, "JSON.stringify(ui.report())")` 读回（SKILL.md:209）。初稿把它列为"最大的体验缺口、要配一组 ui.assert*"，这组断言现已补齐；但截图本身仍只给用户看，模型侧靠断言自检。
- 桥是新的攻击面：页面消息进 `OnWebMessage` 前校验来源 `https://openui.local/`（`BrowserView.cs:383`、`BrowserView.OpenUi.cs:464`），shim 自身也判 `location.origin`（`OpenUiBridge.cs:17-18`），action 名必须是本实例的 `[PuppetAction]`；不做参数清洗（实例方法签名已无会话参数，§9.2）。初稿说的"只接受 JSON 基本类型"未单独做类型白名单，靠 action 签名约束。

## 13. 分期与验收

| 阶段 | 内容 | 落地状态 / 验收 |
|---|---|---|
| **P0** | 按会话映射 + `LoopApp` 工具 + 技能与运行时 + 消息桥 + 会话级 Puppet 实例（§9） | **已落地**（桌面壳）。验收：agent 从零生成带表格/表单的页面；用户点「提交」，数据作为消息进入该会话并触发下一轮；两个会话各开一个 LoopApp，A 的页面调 action 不影响 B 的 `busy/queueLen` |
| **P1** | `app.json` 控制浮动/尺寸；`drain` 兜底通道；closeKey；表格快渲；Loop 侧对齐 | **已落地**：`LoopAppLayout`/`LoopAppKey`/`LoopAppTableRender`/`LoopApp*For`；`drain` 实为一次 eval（`LoopAppTool.cs:68`）；Loop 侧与 Worker 共用同一套工具 |
| **P2** | examples 精选、Web 壳（独立端口 + token + 右侧「应用」页，§11） | **部分**：Web 壳只有最小可用页（列应用 + iframe 代理），token/独立端口/回传通道未实现；examples 目录未建，只有技能手册里的片段 |

## 14. 待定

1. **默认停靠还是默认浮动**：已实现为「`open` 默认 `auto`，按页面内容实测决定；`app.json`/`window` 可显式指定」（§5.1）。需求原文「默认弹出」与"抢焦点"的取舍仍可再调，但默认浮动已不是待定实现，只是策略可选。
2. **3D**：`runtime/vendor/three.module.js` 未预置；`openui.js` 有 svg 助手但不是 three.js。是否预置（~700KB 磁盘、不进上下文）仍未定，倾向按需再补。
3. **`SessionSubmit` 的入队语义**：本层不再决定——`SessionSubmit(text, tag, collapse)` 把 `text` 交给宿主 `SubmitHandler` 入队，immediate 语义由会话侧决定；页面层只保留 `collapse`（提交后是否自动收起）。初稿把它列为待定的排队策略问题，现已下沉到会话层。
4. **Web 壳的优先级**：现状只做到最小可用页（§11），独立 origin + token + 回传通道未实现。若日常主用 Web 壳，需把它从 P2 提前并补完 §11 的设计；WinForms 壳的 LoopApp 已完整可用。
