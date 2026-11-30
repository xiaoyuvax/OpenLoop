# 工具钩子（hooks）示例

在工具调用前后插一层外部进程。这里是**最小可跑**的版本，做两件事：

- **before**：`Grep` 的 `path` 含 `..` 一律拒绝，空则钉成 `.`；
- **after**：结果超过 200 字符就折成「头 100 + 尾 100」，模拟 context-mode 那类大输出折叠。

## 安装

整个目录复制到 `<工作区>/.openloop/plugins/fold-hooks/` 或 `%APPDATA%\OpenLoop\plugins\fold-hooks/`，
需要 Node（`node` 在 PATH 里）。下次 Worker 开轮时自动生效，日志里能看到 `[hook:fold-hooks]`。

## 协议

一个常驻子进程，stdin/stdout 各一行 JSON：

```
→ {"jsonrpc":"2.0","id":1,"params":{"event":"before","tool":"Grep","args":{"pattern":"x","path":".."}}}
← {"jsonrpc":"2.0","id":1,"result":{"deny":"理由"}}

→ {"jsonrpc":"2.0","id":2,"params":{"event":"after","tool":"ReadFile","args":{…},"ok":true,"data":"……"}}
← {"jsonrpc":"2.0","id":2,"result":{"data":"折叠后的文本"}}
```

| `result` | 含义 |
|---|---|
| `{}` | 放行，不改任何东西 |
| `{"args":{…}}` | 换参数（`before`）；后续钩子与真正的调用都用它 |
| `{"deny":"…"}` | 不执行，理由作为失败结果回给模型（`before`） |
| `{"data":"…"}` | 换回填给模型的文本（`after`） |
| 顶层 `{"error":…}` | 当放行，日志里留一条 |

## 边界（钩子只能收紧）

- **不许换工具名**：钩子拿到的 `tool` 是只读的，改不了。否则一个插件就能把只读调用改写成写调用，绕开按工具名做的只读判定与审批提示。
- **换过的参数照样进读写边界与审批**：`WorkspaceScope` 与 `ApprovalHandler` 在工具内部，钩子改参数不能跳过它们。
- **换过的文本照样过输出上限**：`after` 的返回值仍要经 `ToolText.Clip`，折叠不了「超上限之后再说」。
- **改不了「算不算完成」**：`Pending` / `PendingLabel` / `Attachments` 原样保留，钩子不能把「已受理、未完成」改成「已完成」。
- **失败一律放行**：进程起不来、超时、回错、抛异常，都当没有这一层；崩一次下次重起，再崩就摘掉这个钩子。
- **不进 Loop**：与插件工具同一口径，钩子只注入 Worker 运行，避免影响 Gate 判分。

## 开销

每个工具调用两次往返（`before` + `after`），常驻进程省掉启动开销。`timeoutMs` 默认 5000，
超时当放行——别把慢逻辑放进钩子里。
