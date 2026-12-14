---
name: openui
description: 用 OpenUI 在壳的内嵌浏览器里即时生成图形界面（LoopApp）：需要表单、表格、看板、图表、对比、向导等原生对话框做不出的交互时用它；改一次就能立刻看到。
---

# OpenUI：即时生成界面

需要用户**填东西、挑东西、比对东西**，而 `AskUser` 那种一问一答撑不住时，用一个 LoopApp：单页 HTML+JS，在壳的内嵌浏览器里跑，改完立刻刷新可见。

## 什么时候用

| 场景 | 做法 |
|---|---|
| 一个明确的选择、一个短问题 | `AskUser`，不要开 LoopApp |
| 结构化输入（多字段表单、批量编辑） | LoopApp |
| 需要看数据（表格、图表、时间线） | LoopApp |
| 需要反复迭代视觉（「再紧凑点」「换个布局」） | LoopApp |
| 操作流程（向导、多步确认） | LoopApp |
| 对某个文件多轮雕塑性编辑 | LoopApp 可以做；宿主消息启用了左栏编辑器（TCF）时交给它 |
| 一次定值（用户已给具体数值/方案，只是要落地） | **直接用**，不要开 LoopApp |
| 只是回答 / 解释 | 直接说 |

判断标准：**如果用户要盯着它点十下以上，就用 LoopApp；只点一下，别用。**
成本要说清：开一次 LoopApp 至少值一轮往返（建页面 → 开 → 用户点 → 提交 → 你读），反复调参还会更多轮。**需要用户连续调参（预计 ≥3 次往返）才值得开**；一次定值用 `AskUser` 问一句、或直接按用户给的数值改代码。
LoopApp 通常用于一次性任务，但多轮迭代雕塑同一个页面正是它的本职。同一个文件的多轮雕塑性编辑
两种都能做：壳内建的目标编辑器（TCF，见系统提示词「进程与 Puppet」一节）要用户先执行 `/tcf <路径>`
打开面板、宿主注入动作清单后才可用；没看到那份启用提示就走 LoopApp 或直接改文件。

## 应用命名

`create` 时给的名字会变成目录名（`.openloop/tmp/LoopApps/<会话>/<slug>/`，同一工作区的不同会话各自一个目录，互不覆盖）和默认窗口标题，**一个应用只用一个名字**：

- 同一件事的多轮迭代**不要 create 新名字**——继续改原来那个目录，用 `LoopApp(list)` 找回路径。
- 名字要能让人一眼认出是什么（`隔线参数`、`订单核对`），不要用 `bridge-check` 这类只有你自己懂的名字给用户看。
- 临时自检页（桥接线探针之类）单独起名，用完 `LoopApp(close)` 收起，别和正式页面混用同一个 slug。
- 标题与目录名保持一致，别让用户在标题栏看到一个名字、你在回复里叫另一个名字。

## 五步

```
1. LoopApp(create, "订单核对")     → 建目录 + 复制运行时，返回路径
2. WriteFile index.html / app.js   → 只写结构 + 逻辑
3. LoopApp(open, "订单核对")       → 壳右侧弹出
4. 改 app.js → LoopApp(reload) → 看效果
5. 用户点「提交」→ 数据作为一条消息进本会话 → 你下一轮读到
```

`create` 只在第一次用；后续迭代就是第 4 步。任务确实做完时调 `LoopApp(close)` 收起页面；但页面只要 `ui.submit` 过，壳自己就会收（见下），不必你手动收。

## 停靠还是独立窗口

壳会按页面内容自己决定：小表单、单列列表留在右侧栏（竖版），表格列多、有宽栅格、一屏读不完的整页数据搬进独立窗口。你**不用管**，内容变窄了下次打开会自动回到侧栏。

想自己定就在 `LoopApp(open, ...)` 时传：

- `window: "float"` / `"dock"`：本次显式指定，优先于内容判定与 app.json
- `closeKey: "Ctrl+W"`：可选。独立窗口的关闭键，壳把监听注入页面（捕获阶段，焦点在输入框里也收得到），页面自己不用写代码；按下即关窗并销毁页面，下次 open 重建。**默认不设，也别挑 Esc**——表单里太容易误触

关窗的默认入口是独立窗口右上角的 X：点它就是结束这个 LoopApp，窗口与 WebView2 一起销毁（普通网页的独立窗口点 X 只会搬回侧栏）。所以别把「还要再看」的页面放在独立窗口里指望用户自己收。

判断标准：横版、内容多（宽表格、多列、整页数据）→ `float`；纵向表单、单列小列表 → `dock`；拿不准就省略，交给自动判定。`LoopApp(undock)` 也可以补 `closeKey`。

要固定下来就在 `app.json` 里写：

```json
{ "window": "float", "size": [1200, 820] }
```

`dock` 强制留在侧栏，`float` 强制独立窗口；`size` 是独立窗口的尺寸（缺省 1100×800）。

## 收尾：close

**页面 `ui.submit` 一成功，壳立刻收**：约 250 ms 后隐藏页面 → 关掉独立窗口 → 收起「网页」标签（不是等这一轮跑完）。实例留着，闲置 30 分钟（账本 `limit.browser_idle`，按工作区可配）才销毁。所以你**不需要**在提交后再补一个 `LoopApp(close)`——提交成功即等于收尾。

`LoopApp(close)` 用在另一种情形：这一轮的任务确实做完了、但页面从没提交过（纯展示页），并且你确认用户不需要再点。

三种「结束」不要混：

| 动作 | 结果 | 什么时候用 |
|---|---|---|
| 页面 `ui.submit` | 数据入队 + 自动收起，实例留着 | 用户填完/选完，正常收尾 |
| `LoopApp(close)` | 收起标签、关窗口，实例留着 | 纯展示页做完，用户不必再点 |
| 独立窗口右上角 X（或 `closeKey`） | **销毁页面与 WebView2**，下次 open 重建 | 用户自己关，不需要你管 |

别把「用户还在看」的页面收掉：只有在确认这一轮就是它的任务、且不需要用户继续点时才 close。

**验证视觉不要靠反复 `open`。** 窗口每弹一次都是打断用户：读数用 `LoopApp(eval, ...)`，看画面用 `LoopApp(shot)`，改文件后 `LoopApp(reload)` 生效即可——页面已经开着的时候，`reload`/`eval`/`shot` 都会自动把它显示出来，不需要再 open 一次。需要用户看效果时开一次、说清「请看这个窗口」，别在每轮开头都重开一遍。

## 最小可用应用

`index.html`：

```html
<!doctype html>
<html lang="zh-CN">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>订单核对</title>
<link rel="stylesheet" href="./runtime/openui.css">
</head>
<body class="ui">
<div class="page" id="app"></div>
<script src="./runtime/openui.js"></script>
<script src="./app.js"></script>
</body>
</html>
```

`app.js`：

```js
ui.ready(() => {
  ui.mount('#app', [
    ui.h('div.row.between', [
      ui.h('h1', { text: '订单核对' }),
      ui.h('span.badge.accent', { text: '3 项待确认' })
    ]),
    ui.h('div.card', [
      ui.h('div.card-title', { text: '明细' }),
      ui.h('div.table-wrap', [
        ui.h('table.table', [
          ui.h('thead', ui.h('tr', [ui.h('th', { text: '商品' }), ui.h('th.num', { text: '数量' })])),
          ui.h('tbody', rows.map(r => ui.h('tr', [
            ui.h('td', { text: r.name }),
            ui.h('td.num', { text: ui.fmt.num(r.qty) })
          ])))
        ])
      ])
    ]),
    ui.h('div.row.end', [
      ui.h('button.btn.primary', { text: '提交', onclick: submit })
    ])
  ]);
});

async function submit(e) {
  const btn = e.currentTarget;
  btn.disabled = true;
  try {
    await ui.submit({ action: 'confirm', orderId: 'A-1029' });
    ui.toast('已提交', 'ok');
  } catch (err) {
    // 失败必须让用户看见：没有这段，提交失败的表现就是「点了没反应」
    ui.toast('提交失败：' + (err && err.message ? err.message : err), 'err');
    btn.disabled = false;
  }
}
```

`<script src="./runtime/openui.js"></script>` 这一行不能省，顺序也要在 `app.js` 之前：漏了它，`ui.mount`/`ui.h`/`ui.ready` 全是 `undefined`，页面空白、点按钮抛 `TypeError`，页面上看不出异常。
提交按钮一律配 `try/catch` + `ui.toast(..., 'err')`：`ui.submit` 被壳拒绝（正文为空、action 不存在、队列拒绝）时是 reject，不写这段就等于静默失败。

这就是一个完整应用。**没有构建、没有依赖、没有网络。**

## 运行时提供什么

- `ui.h(tag, props, children)` — 建元素。`tag` 支持 `'div.card.flat'`、`'#id'`；`props` 里 `style` 收对象、`on*` 收函数、`text`/`html` 设内容。
- `ui.mount(sel, children)` — 全量替换容器内容。
- `ui.patch(sel, children)` — 局部替换，不丢滚动/输入状态（微调用）。
- `ui.$(sel)` / `ui.$$(sel)` — querySelector 简写。
- `ui.state(initial)` — `{get, set, on}`，`set` 后自动通知。
- `ui.persist(key, fallback)` — 同 `state`，落 localStorage。
- `ui.toast(msg, kind)` — `kind` = `ok` / `err` / `warn`。
- `ui.modal({title, body, buttons})` / `ui.confirm(msg)` — 弹层，`confirm` 返回 Promise&lt;boolean&gt;。
- `ui.copy(text)` — 复制并提示。
- `ui.fmt.num|pct|bytes|dur|date|time|ago|esc` — 格式化。
- `ui.chart.spark(values)` / `.bars(values)` / `.ring(ratio)` — 内联 SVG，返回字符串，塞进 `html`。
- `ui.icon(name)` — 内联 SVG 图标，返回字符串。
- `ui.emit(type, payload)` / `ui.drain()` — 本地事件，不唤醒会话。
- `ui.submit(payload, text?)` — **唯一会唤醒 agent 的动作**。

CSS 里有：`page / row / stack / grid.c2..c4 / card / stat / btn(.primary .ghost .danger .sm .lg .block) / input / textarea / select / check / table(.compact) / table-wrap / badge(.ok .warn .err .accent) / seg / tabs / list / list-item / bar / empty / skeleton`。

## 通信只有两个方向

**页面 → agent**：

- `ui.submit(payload)` — 把数据作为一条用户消息放进本会话队列，agent 下一轮读到。用于「用户填完了」。
- `ui.emit(type, payload)` — 只攒在页面里；agent 调 `LoopApp(drain)` 取走。用于记录操作轨迹这类不必立刻唤醒的事。

**不要用 `ui.submit` 做自测。** 它会起一轮真实的模型请求（真花钱、真占轮次）。想验证桥通不通，用 `ui.call('SessionState')` 读一下状态就够；真要端到端验证提交，明确知道会多一轮，并在提交内容里写清「这是探针」，别让用户以为是自己的输入。

**agent → 页面**：改文件 + `LoopApp(reload)`。

## 视觉规范（跟着做就好看）

- 浅色优先（默认浅色、深色自动跟随系统 `prefers-color-scheme`，默认即 elev-tuning 风格），颜色**只用 CSS 变量**：`--ui-bg / --ui-surface / --ui-text / --ui-muted / --ui-accent / --ui-ok / --ui-warn / --ui-err`。不要写 `#333` 这类硬编码色，深色主题会崩。
- 页头横幅用 `.hero`（渐变底 + 白字），章节标题用 `h2.accent-bar`（竖条装饰）。
- 间距用 4 的倍数；一屏内区块间距 `12px`，区块内 `6px`。
- 一页一个 `<h1>`；数字用 `.num`（等宽对齐）。
- 主操作只放一个 `.btn.primary`；破坏性操作用 `.danger` 并配 `ui.confirm`。
- 空列表必须给 `.empty`，别留白板。
- 装饰图形用内联 SVG，不要引入图片文件。

## 性能与体积

- 单文件 `app.js` 控制在 **400 行内**；超过就说明该拆成多文件（`app.js` + `views/*.js`，用 `<script type="module">`）。
- 列表超过 200 行不要一次渲染全部，用 `slice` 分页或虚拟滚动。
- 不要在 `oninput` 里重画整页；用 `ui.patch` 只换那一块。

## 陷阱

1. **别把整页 HTML 塞进 `eval`。** `eval` 只用来读状态或调 `ui.*`；渲页面靠改文件 + `LoopApp(reload)`。**也别用 `location.reload()`**——脚本触发的 reload 在 WebView2 里会被静默丢弃（页面时间戳不动，你会以为改了没生效）。
2. **`ui.submit` 会唤醒 agent。** 用户点一次提交就会起一轮；别在 `mousemove`、滚动这类高频事件里调。重复提交要自己禁用按钮。
3. **页面看不到工作区文件。** 它只能读自己目录下的东西（`data.json`、`assets/`）。需要数据就由 agent 写进 `data.json`。
4. **`index.html` 必须引 `./runtime/openui.js`（且在 `app.js` 之前）。** 漏了它 `ui.h`/`ui.mount` 全是 `undefined`，页面空白、点按钮抛 `TypeError`；壳只兜底 `ui.call`/`ui.submit`，不补渲染函数。写完先 `LoopApp(eval, "typeof ui.submit + '/' + typeof ui.h")` 核一眼。
5. **没有网络。** 不要引 CDN、Google Fonts、外部图片；一切内联或放 `assets/`。
6. **`document.write` / `location.href=` 会毁掉页面上下文。** 用 `ui.mount` 重建。
7. **看不清自己画的东西。** agent 只有 DOM 断言：用 `ui.assertVisible(sel)`、`ui.assertNoOverflow(sel)`、`ui.assertText(sel, 'x')` 写进 `app.js` 末尾，再 `LoopApp(eval, "JSON.stringify(ui.report())")` 读结果。

## 迭代节奏

```
改 app.js（WriteFile 或局部替换）
→ LoopApp(reload)          ← 不要用 location.reload()，会被静默丢弃
→ 需要确认结构：LoopApp(eval, "JSON.stringify(ui.report())")
→ 需要给用户看：LoopApp(shot)
```

页面已经开着时 `reload`/`eval`/`shot` 都会自动把它显示出来，**不要每轮再 open 一次**——窗口反复弹出会打断用户。

视觉类改动（间距、颜色、布局）一轮改到位再看；交互类改动一轮只改一处，否则出错时定位不到。
