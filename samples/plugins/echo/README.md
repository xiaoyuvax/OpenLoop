# Echo 插件（示例）

最小的 OpenLoop 插件：一个工具 + 一个提供商贡献，入口是 Node 子进程，协议是 stdio 一行 JSON。

## 安装

把整个目录拷到下面任一位置（同名插件工作区优先）：

- `<工作区>/.openloop/plugins/echo/`
- `%APPDATA%\OpenLoop\plugins\echo/`（Linux：`~/.config/OpenLoop/plugins/echo/`）

需要 Node ≥ 18 在 `PATH` 里。

## 工具

`Echo(text)` 原样返回文本。特殊值：

- `__crash__`：进程退出 1，用来验证「插件崩溃宿主不倒」；
- `__sleep__`：5 秒后才回，用来验证超时。

## 提供商

清单里的 `providers[0]` 是一个占位：把 `baseUrl` 改成本机的 OpenAI 兼容端点，
`models` 改成该端点 `GET /v1/models` 里的模型 id，`keyEnv` 指向存密钥的环境变量名即可，
OpenLoop 不需要改代码。dsh-our-free-model 的 standalone 网关默认监听
`http://127.0.0.1:18900/v1`，模型列表从 `/v1/models` 取。

provider 贡献还有两个可选字段：

- `keyFile`：密钥放本地文件（支持 `%USERPROFILE%` 与 `~/`），省掉设环境变量；`keyEnv` 优先。
- `modelsUrl`：模型 id 由上游目录决定时，让 OpenLoop 自己去拉 `data[].id`（5 分钟缓存），
  清单里就不用写死会腐坏的 id。真实例子见 `samples/plugins/dsh-free/`。

只有 provider 贡献、没有工具贡献的清单可以不写 `entry.command`——这种插件不会起子进程。

### MCP 服务端

MCP 不再写在插件清单里：它有自己的全局清单 `%APPDATA%\OpenLoop\mcp\<id>\mcp.json`，
工具在每次会话开始时 `tools/list` 动态发现：

```json
{ "id": "puppet-mcp", "url": "http://127.0.0.1:19190/mcp", "keyEnv": "PUPPET_CHANTOOL_KEY", "timeoutMs": 60000 }
```

- 只支持 Streamable HTTP（POST JSON-RPC，无会话头）与本地 stdio 子进程（写 `command` + `args`）；
- `keyEnv` / `keyFile` 写法与 provider 相同，密钥走 `Authorization: Bearer`；
- 服务端不可达时只是「没有这些工具」，不打断会话。样例见 `samples/mcp/puppet-mcp/`；
- 旧清单里写 `mcp` 段仍能被读到（只读兼容、按 url/command 去重），但不再出现在插件页。

## 协议

请求（宿主 → 插件）：

```json
{"jsonrpc":"2.0","id":1,"method":"tool.call","params":{"tool":"Echo","args":{"text":"hi"},"workspace":"/path"}}
```

成功应答：

```json
{"jsonrpc":"2.0","id":1,"result":{"ok":true,"data":"hi"}}
```

失败可以走 `result.ok=false` + `result.error`，也可以走 JSON-RPC 的 `error`。
输出里没有 `id` 的行会被宿主当日志，不会当成应答。
