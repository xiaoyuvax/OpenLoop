# A/I 与 WinForms/Web 双侧对齐审计（2026-11-27）

> 背景：用户裁决「以 Web 壳为底线，Web 壳对齐 WinForms 壳；能剥离的服务剥离到 agent 进程（A/I）；A、I 对称对齐；Worker 与 Loop 尽量共用同一份代码」。本文件记录本轮合并的结果与剩余差异，作为后续迭代的对齐基线。

## 本轮已完成的合并

### 1. 会话运行时服务侧化（壳剥离的第一步）

- **I 进程**新增 `LoopSessionHost`（`src/OpenLoop.Service/Loop/LoopSessionHost*.cs`）：会话表、轮次循环、快照投影、prompts 审批、协作宿主（含探活接管），结构逐件对齐 A 的 `WorkerSessionHost`。
- **API 面**：`/api/loop/sessions/*`（`LoopApiHandler.cs`）逐条镜像 `/api/sessions/*`（`WorkerApiHandler.cs`）。
- **壳**：`LoopView` 的运行时入口分流到远端（`LoopView.Remote.cs`），I 可达时不再本地跑 Agent。

### 2. 壳视图共享基类（消灭两套重复代码）

- **`src/OpenLoop.App/RemoteSessionView.cs`**（`OpenLoop.App.Remote` 命名空间）：Worker/Loop 视图共用的流程逻辑——快照→ChatTurn 映射（含正文清洗缓存、transcript/checkpoint 挂载、宿主消息跳位）、since-revision 轮询循环（304 短路）、审批 prompts 非阻塞回填。**这是唯一一份实现**；`SessionView`（Worker 视图）的对应私有方法后续迁入（见「遗留」）。
- **`src/OpenLoop.App/RemoteAdapters.cs`**：`WorkerSessionSnapshot`/`LoopSessionSnapshot` → 共享接口（`IRemoteSnapshot`/`IRemoteTurn`/`IRemotePrompt`）的零拷贝适配器。
- **`src/OpenLoop.App/LoopView.Remote.cs`**：Loop 视图只留角色差异（I 的 HTTP 调用、LoopIndex 落盘、LoopApp 收尾、审批弹框），其余调基类。
- 两个 HTTP 客户端（`WorkerApiClient`/`LoopApiClient` 的会话段）同形同语义，路径不同、方法一一对应。

### 3. A/I 服务侧共享

- 运行管线复用同一份 `WorkerSessionService.RunAsync`（Loop 的 `RunLoopAsync` 只换 LoopScope/Loop 工具面/LoopPrompt 三个角色件）。
- 落盘同用 `ChatHistory`/`ChatStore` 格式（kind 区分）；协作 sidecar（`CollabWatch`/`CollabSidecar`）两侧同一份；`SessionLineage` 登记同一份。

## 两套并存与切换

- **壳内本地运行时已退役**（AUDIT-PARITY 遗留 2 已做完）：`LoopView.SendAsync` 不再回落本地 AgentLoop，`LoopCollab.cs` 只剩文本投影（`LoopCollabHost` 的 `StateText`/`Listing`/`Describe`，ReadSession 与 @ 引用用）。I 不可达时发送会明确报「I 进程未就绪」并把消息留在队列里，不再在壳里跑一份轮次。`/compact` 也改为调 I 的 `/api/loop/sessions/{id}/compact`（`LoopSessionHost.Compact`），壳不再自己调模型压缩。
- Worker 视图（SessionView）本来就是纯远端，没有本地运行时。
- 运行中的 A/I/壳仍是旧二进制；以上改动全部要**迭代换版**后生效。

## 剩余差异（角色造成，允许保留）

| 差异点 | Worker（A） | Loop（I） |
|---|---|---|
| 权限边界 | `WorkspaceScope`（单工作区 + 完全许可） | `LoopScope`（源码树读写分离、二进制只读） |
| 系统提示词 | 无 role（纯任务） | `LoopRolePrompt`（源码负责人角色） |
| 工具面 | 另有 `RecordFinding`/`RecordRegression`/`ReportHost`、工作区技能库 `ManageSkill` | 另有 `ReadEvidence`/`MarkFinding`/`SelfHealSources`、全局技能库 `ManageSkill` |
| 会话 id 前缀 | `A-` | `I-`（会话 id `loop-` 前缀） |
| 落盘索引 | `chats/index.json` | `loops.json`（Service 侧维护同一形状） |

## 遗留（后续迭代派单）

1. ~~**SessionView 迁入共享基类**~~：已做（2026-12-22）——新增 `src/OpenLoop.App/RemoteSessionView.cs`（`IRemoteTurn`/`IRemoteSnapshot`/`IRemotePrompt`/`IRemoteViewHost`/`IBypassRevisionSnapshot`、`RemoteTurnAligner.Plan`），`SessionView.cs` 的 `WorkerSessionView` 继承 `RemoteSessionView`，`RemoteAdapters.cs` 增 `WorkerRemoteSnapshot`；删 `_rawAnswers`/`_attachedTranscripts`/`_answeredPrompts` 镜像状态。
2. ~~**壳内本地运行时退役**~~：已做（2026-11-29）——`LoopView` 的本地 AgentLoop 主体（约 600 行）与壳内协作宿主已删，`LoopCollab.cs` 只留文本投影；`/compact` 移到 I（`LoopSessionHost.Compact` + `/api/loop/sessions/{id}/compact`）。
3. ~~**Web 壳补 Loop 会话页**~~：已做（2026-12-22）——`app.js` 的 `LoopPage` 右栏新增「新建会话」入口（`onNew` → `newLoopSession`），点击会话走既有 `SessionPage` 分支（`base: activeBase`、`role: 'loop'`），聊天复用 `/api/loop/sessions/*` 渲染件。
4. ~~**PeerDelivery 路由**~~：已做（2026-12-21）——私信不走 HTTP：`PeerInbox` 每 2 秒从 @I 板取信，经 `HeadlessStartup` 的 `_deliver` → `LoopSessionHost.EnqueueAuto` 推进队列；`/api/loop/sessions/{id}/notice` 路由也已就绪（`LoopApiHandler.cs:522`）。
5. ~~**A 侧 `ResumeCollab` 与 Loop 侧同语义核对**~~：已做（2026-12-22）——新增 `src/OpenLoop.Service/Sessions/CollabHostBase.cs`（`CollabHostBase<TTurn>`），`WorkerSessionHost` 与 `LoopSessionHost` 继承它，两个 `*.Collab.cs` 的镜像段落已删。
