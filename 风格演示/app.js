// openui 新默认风格演示（elev-tuning 浅色风）
const RAW = [
  { name: '断档判定',     ms: 42,  owner: 'track', state: 'ok' },
  { name: '单点跳变过滤', ms: 84,  owner: 'track', state: 'ok' },
  { name: '中值滤波',     ms: 126, owner: 'filter', state: 'warn' },
  { name: '水平位移门槛', ms: 38,  owner: 'filter', state: 'ok' },
  { name: '滞后阈值结算', ms: 210, owner: 'settle', state: 'warn' },
  { name: '极值封顶',     ms: 66,  owner: 'settle', state: 'ok' },
];
let view = ui.persist('demo-view', { owner: 'all', q: '' });

function rows() {
  return RAW.filter(r =>
    (view.get().owner === 'all' || r.owner === view.get().owner) &&
    (!view.get().q || r.name.includes(view.get().q)));
}

function render() {
  const list = rows();
  const total = list.reduce((s, r) => s + r.ms, 0);
  const bad = list.filter(r => r.state !== 'ok').length;

  ui.patch('#app', [
    ui.h('div.hero', [
      ui.h('h1', { text: 'openui 新默认风格演示' }),
      ui.h('p', { text: '浅色优先、深色跟随系统——elev-tuning 风格已内置进运行时。筛选、搜索、勾选、提交都可以点。' }),
    ]),

    ui.h('div.row', [
      ui.h('div.stat.grow', [ui.h('span.k', { text: '步骤数' }), ui.h('span.v', { text: list.length })]),
      ui.h('div.stat.grow', [ui.h('span.k', { text: '总耗时' }), ui.h('span.v', { text: ui.fmt.dur(total) })]),
      ui.h('div.stat.grow', [ui.h('span.k', { text: '待调' }), ui.h('span.v.warn', { text: bad })]),
      ui.h('div.spacer'),
      ui.h('input.input', {
        style: { width: '180px' }, placeholder: '搜索步骤…', value: view.get().q,
        oninput: e => { view.set({ ...view.get(), q: e.target.value }); render(); },
      }),
      ui.h('div.seg', ['all', 'track', 'filter', 'settle'].map(o =>
        ui.h('button' + (view.get().owner === o ? '.active' : ''), {
          text: o === 'all' ? '全部' : o, onclick: () => { view.set({ ...view.get(), owner: o }); render(); },
        }))),
    ]),

    ui.h('div.table-wrap', [
      ui.h('table.table', [
        ui.h('thead', ui.h('tr', [
          ui.h('th', { text: '步骤' }), ui.h('th', { text: '归属' }),
          ui.h('th.num', { text: '耗时' }), ui.h('th', { text: '状态' }),
        ])),
        ui.h('tbody', list.length ? list.map(r => ui.h('tr', [
          ui.h('td.strong', { text: r.name }),
          ui.h('td.muted', { text: r.owner }),
          ui.h('td.num', { text: r.ms + ' ms' }),
          ui.h('td', ui.h('span.badge' + (r.state === 'ok' ? '.ok' : '.warn'), { text: r.state === 'ok' ? '通过' : '待调' })),
        ])) : [ui.h('tr', ui.h('td', { colspan: 4 }, [ui.h('div.empty', { text: '没有匹配的步骤' })]))],
      ]),
    ]),

    ui.h('div.bar', [ui.h('i', { style: { width: Math.round(list.length / RAW.length * 100) + '%' } })]),

    ui.h('div.row.end', [
      ui.h('button.btn', { text: '重置筛选', onclick: () => { view.set({ owner: 'all', q: '' }); render(); } }),
      ui.h('button.btn.primary', { text: '提交当前视图', onclick: async () => {
        await ui.submit({ action: 'demo-submit', owner: view.get().owner, count: list.length, totalMs: total });
        ui.toast('已提交 ' + list.length + ' 条', 'ok');
      }}),
    ]),
  ]);
}

ui.ready(render);
