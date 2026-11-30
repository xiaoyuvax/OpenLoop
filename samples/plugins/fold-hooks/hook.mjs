// 最小的 OpenLoop 工具钩子：一行 JSON 进、一行 JSON 出（stdio）。
// 请求：{"jsonrpc":"2.0","id":1,"params":{"event":"before|after","tool":"ReadFile","args":{…}[,"ok":true,"data":"…"]}}
// 应答：{"jsonrpc":"2.0","id":1,"result":{}}         放行
//       {"jsonrpc":"2.0","id":1,"result":{"args":{…}}}  换参数（before）
//       {"jsonrpc":"2.0","id":1,"result":{"deny":"理由"}} 不执行（before）
//       {"jsonrpc":"2.0","id":1,"result":{"data":"…"}}  换回填给模型的文本（after）
//
// 这里的示例做两件事，够看清钩子能收紧到什么程度：
// - before：把 Grep 的 path 钉到工作区根（相对路径不以 .. 开头），越界的一律拒绝；
// - after：结果超过 200 字符就折成「头 100 + 尾 100」，模拟 context-mode 那类大输出折叠。
import { createInterface } from 'node:readline';

const FOLD_OVER = 200;
const KEEP = 100;

const rl = createInterface({ input: process.stdin, crlfDelay: Infinity });

rl.on('line', line => {
  let request;
  try {
    request = JSON.parse(line);
  } catch {
    process.stderr.write('fold-hooks: 不是 JSON，已忽略\n');
    return;
  }

  const id = request?.id;
  if (id === undefined || id === null) return;

  const params = request.params ?? {};
  const event = params.event;
  const args = params.args ?? {};

  try {
    if (event === 'before') {
      reply(id, { result: before(params.tool, args) });
    } else if (event === 'after') {
      reply(id, { result: after(params.ok, params.data) });
    } else {
      reply(id, { result: {} });
    }
  } catch (e) {
    // 钩子自己出错就报 error：宿主当放行处理，会话照常跑。
    reply(id, { error: String(e?.message ?? e) });
  }
});

rl.on('close', () => process.exit(0));

function before(tool, args) {
  if (tool !== 'Grep') return {};

  const path = typeof args.path === 'string' ? args.path : '';
  if (path.split(/[\\/]/).includes('..')) {
    return { deny: '钩子拒绝：Grep 的 path 不许越出工作区' };
  }
  if (path === '') return { args: { ...args, path: '.' } };
  return {};
}

function after(ok, data) {
  if (!ok || typeof data !== 'string' || data.length <= FOLD_OVER) return {};

  const folded = data.slice(0, KEEP) + `\n…（钩子折叠，原文 ${data.length} 字符）…\n` +
    data.slice(-KEEP);
  return { data: folded };
}

function reply(id, payload) {
  process.stdout.write(JSON.stringify({ jsonrpc: '2.0', id, ...payload }) + '\n');
}
