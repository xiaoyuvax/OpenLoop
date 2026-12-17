# 设计：状态存档（独立本地 git 仓库）

> 状态：**P1–P4 已落盘（未换版验证）**，P5（壳内恢复页面）未做。日期：2026-12-17。
> 关联：`docs/ARCHITECTURE.md`（当前结构）、`docs/CONFORMANCE.md` §4（`.openloop/` 数据契约）、
> `docs/DESIGN-VERSIONING.md`（源码快照与换版，是另一件事）、`docs/DESIGN-MEMORY.md`（会话正文的老化口径）。

## 1. 问题

现状（2026-12-17 核对）：

| 状态 | 位置 | 有没有版本保护 |
|---|---|---|
| 源码 | `src/openloop` 等仓库 | 有（各自 `.git`） |
| 工作区账本 | `<workspace>/.openloop/` | **没有**：源码仓库 `.gitignore:6` 忽略整个 `.openloop/` |
| 部署/全局状态 | `%APPDATA%\OpenLoop`（`settings.json`、`loops.json`、`chats/index.json`、`chats/lineage.json`、`runtime/*`） | **没有**：不在任何仓库里 |
| 部署安装根 | `<InstallRoot>/.openloop/` | **没有** |

两次真实损失都落在这片空白里：

- `loops.json` 被并发读改写覆盖（F-2fc11012）→ Loop 会话列表整体丢失，12-13 那批正文已确认删除、不可恢复。
- `chats/index.json` 一旦被覆盖成空表，`ChatHistory.Index()` 读不到就直接返回空表、**不重建**（`ChatHistory.cs:577-610`）：1700+ 正文文件仍在磁盘上，界面里却全部消失；这些正文同时失去「受保护文件名」资格（`ProtectedFileNames` 取自 index/lineage/loops），一旦孤儿清理启用就会被判成孤儿。

用户结论（2026-12-17）：**扫描自愈的不确定性太高，宁可要确定性的存档**。所以本设计不做「丢了自己扫回来」，而是让状态写入进一份独立的本地 git 历史，出事按版本取回。

## 2. 目标与非目标

**目标**

1. 全局状态与每个工作区的 `.openloop` 各有一份本地 git 历史：可 diff、可回滚到任意一次提交。
2. 与源码仓库**物理隔离**：不同 gitdir、不同对象库、不同索引；不污染源码 `git status`，不被 `Snapshots.Create` 的 `git add -A` 收进去。
3. 只有白名单文件入库：密钥、日志、trace、会话正文、临时文件一律不进去。
4. 失败不阻塞业务：git 缺失或执行失败只记日志。

**非目标**

- 不做远端、不 push、不共享（`settings.json` 含 DPAPI 密文，离机即失效）。
- 不用 git 管理会话正文（理由见 §3.3）。
- 不做索引扫描重建（方案 A，理由见 §3.4）。
- 不替代 `Snapshots`：那是任务轮次的工作树快照（`Core/Safety/Snapshots.cs`），用途是「把源码还原到该轮开始前」。
- 不自动回滚：恢复是显式动作（§6）。

## 3. 决策与理由

### 3.1 独立 gitdir，不借用源码仓库

把 `.openloop` 塞进源码仓库只有两条路，都不行：

- 取消忽略、直接跟踪：每轮 checkpoint 都往源码仓库写提交，开发历史被状态噪声淹没；`Snapshots` 用临时索引 `git add -A`，两者会互相看见对方的写入。
- 写 `refs/openloop/state/*`：对象库共享，`git gc`、仓库迁移、`filter` 时互相牵连。

独立 gitdir 让两边彻底无关：源码仓库完全不知道状态仓库存在。

### 3.2 gitdir 放 `%LOCALAPPDATA%\OpenLoop\state-git\`

- `%APPDATA%` 在域环境是漫游目录，git 对象库（几十 MB 起、只增不减）放进去会随漫游同步，慢，且两台机器的 `state-git` 会互相覆盖。
- 历史是「这台机器上的状态」，`%LOCALAPPDATA%` 语义正确。
- 另一个必须分开的原因：全局仓库的 worktree 就是 `%APPDATA%\OpenLoop`，gitdir 放进去会落在自己 worktree 内部（git 不推荐的形态）。

### 3.3 会话正文不入库，只入索引与血缘

1. **「清理会话时同时清理 git 存档」在 git 里做不到**：`git rm` 只是新提交里没有这个文件，旧 blob 仍在对象库；只有 `filter-repo` 重写全部历史才能真删，那会改掉所有提交的 sha、把整条历史打断。延迟老化只是把同一件事推后，届时对象已打包、和其他文件交织，代价更大。
2. **体积与频率**：正文按轮 checkpoint 写（`ChatHistory.DefaultCheckpointInterval` 默认 1 分钟），上千文件；索引/血缘/loops 只有几十 KB。
3. **正文的命脉是索引**：索引在，正文能列出来；索引丢，正文就等于不存在（§1）。所以入库的是 `chats/index.json` + `chats/lineage.json`，不是正文。
4. **正文删除已有软删除**：`PruneOrphans` 把文件移进 `chats/pruned-backup/<时间戳>/`（`ChatHistory.cs:1005-1013`），恢复路径不依赖 git。

注意现状：`PruneOrphans` 目前**没有生产调用点**（只有测试用它）；`MainForm.cs:2841` 启动时调的是 `PruneIndex`，清的是「正文已不存在」的索引幽灵，方向相反。也就是说当前正文不会被动删，但索引丢了也没有任何自动通路能找回来。

### 3.4 不做索引扫描重建（方案 A）

索引文件缺失/损坏时从目录扫一遍重建，看起来能兜底，但重建出来的登记会丢标题、步数、置顶、`manual` 标记，与真实索引不一致；两套兜底（扫描 + git）互相干扰，还得判断「哪些字段算可信」。既然 git 里存的就是原样索引，恢复是确定性的——就用 git 兜底，不再加扫描。

### 3.5 老化不作用于 git 历史

git 历史不删（对象库自动压缩）。老化只作用于 `chats/pruned-backup/`：保留 N 天（默认 30）或最近 3 个批次，超出删除。纯目录删除，随时可加、可调、可关，与 git 无关。

### 3.6 工作区仓库用 `state-id` guid 命名

`<workspace>/.openloop/state-id` 存一个 guid，gitdir 叫 `<guid>.git`。工作区被移动/改名后历史跟着走。

被否：按工作区绝对路径 hash 命名——移动即断，旧库成孤儿，只能靠映射表清理。

`state-id` 只在**第一次需要建仓库**时写（读写分离：只读路径不建文件、不写盘）。

## 4. 布局与数据契约

| 范围 | worktree | gitdir |
|---|---|---|
| 全局/部署态 | `%APPDATA%\OpenLoop` | `%LOCALAPPDATA%\OpenLoop\state-git\global.git` |
| 工作区 | `<workspace>\.openloop` | `%LOCALAPPDATA%\OpenLoop\state-git\workspaces\<guid>.git` |

- `<worktree>\.git` 是 `git init --separate-git-dir` 生成的**指针文件**（内容 `gitdir: <绝对路径>`），不是目录。
- `%LOCALAPPDATA%\OpenLoop\state-git\workspaces.json`：`{ "<guid>": "<workspace 绝对路径>" }`，用于排查孤儿库（工作区已删除）。不自动删库。
- 部署安装根 `<InstallRoot>\.openloop` 按「工作区」处理，路径取自实际 workspace，不写死。

**全局白名单**（只收这些）

| 文件 | 说明 |
|---|---|
| `settings.json` | 含 DPAPI 密文，仅本机可用 |
| `loops.json` | Loop 会话小账本 |
| `skills.json` | 全局技能启用开关 |
| `AGENTS.md` | 全局约定 |
| `chats/index.json`、`chats/lineage.json` | 会话索引与衍生关系 |
| `runtime/update-*.json` | 换版请求/结果 |

**工作区白名单**

`settings.json`、`permissions.json`、`ledger.jsonl`、`defs/`、`prompts/`、`skills/`、
`loop/findings.jsonl`、`loop/triage.jsonl`、`loop/harness.json`、`loop/dispatch/`、
`eval/cases/`、`eval/candidates/`、`eval/reports/`。

**明确排除**（默认忽略一切，下面是写清楚给人看的）

`*.key`、`puppet.endpoint`、`logs/`、`versions/`、`backups/`、`plugins/`、`runtime/plugin-*`、
`chats/<会话>.json`、`chats/pruned-backup/`、`chats/collab/`、`traces/`、`tmp/`、`spool/`、`tcf/`、
`eval/sandboxes/`、`*.lock`、`*.tmp`、`.git`。

## 5. 实现要点

新增 `src/OpenLoop.Service/Storage/StateHistory.cs`：

```
enum StateScope { Global, Workspace }

EnsureId(workspace)                        // 首次需要时写 .openloop/state-id
Notify(scope, workspace, reason)           // 落盘后调用：入队 + debounce
SnapshotNow(scope, workspace, reason)      // 同步提交（启动 / 退出）
```

**初始化（第一次 `Notify` 时惰性做）**

```
git init --separate-git-dir=<gitdir> <worktree>
git -C <worktree> config core.autocrlf false
git -C <worktree> config user.name OpenLoop
git -C <worktree> config user.email openloop@local
git -C <worktree> config commit.gpgsign false
<gitdir>/info/exclude   ← "*"          # 默认忽略一切，靠 add -f 白名单
<worktree>/.gitattributes ← "* -text"  # 不做换行转换，恢复要字节级一致
```

**提交**

```
git -C <worktree> add -A -f --ignore-errors -- <白名单路径...>
git -C <worktree> commit --no-verify -m "state: <reason> <timestamp> <role> <version>"
```

- `info/exclude` 写 `*` 后，只有 `add -f` 显式点名的路径能进索引；将来新出现的文件（密钥、垃圾）默认不会误入。
- `add -A` 才能记录白名单文件的删除（否则删掉的账本会一直留在工作树快照里）。

**调用规范**

- 一律 `git -C <worktree>`，不切 CWD。
- 起子进程前清 `GIT_DIR` / `GIT_WORK_TREE` / `GIT_INDEX_FILE` / `GIT_CONFIG_GLOBAL` 等环境变量，避免被父进程的 git 环境带偏。
- 不设 remote，不做 push。

**触发点**

- 写入口落盘后 `Notify`：`AppSettings.Save`、`LoopLedger.Mutate`、`ChatHistory`（`Touch`/`Forget`/`PruneIndex`/索引写入）、`SessionLineage.Link`、`FindingsLog.Add`、`FindingTriage`、`Ledger`（feature/verdict/activation）、`VersionStore`（`update-*.json`）、工作区 `--init`。
- 壳启动后一次、优雅退出前一次，各对「全局 + 当前工作区」`SnapshotNow`（补 debounce 窗口）。
- debounce：同范围 **30 秒静默**后提交一次，最长 **5 分钟**强制一次；队列在后台线程串行执行，不占 UI 与请求线程。

**并发**

每仓库一个命名 mutex（`OpenLoop.state.git.<global|guid>`），超时 5 秒就放弃本次提交并记日志——下一个触发点会再试，丢的是「这一次的中间态」，不是文件本身。

**失败降级**

`git` 不在 PATH、仓库被锁、磁盘满 → `AppLog.Warn` 后返回，不影响业务写入。提交要么成功要么不存在（git 自己的 `index.lock` + 唯一提交），不会留下半份历史。

**原子写是前提**

快照读的是当前文件内容。写入口已改成「唯一临时名 + rename」（本轮并发加固），所以不会读到半截 JSON。若某处仍是直接覆盖写，最坏情况是这次提交里多一个坏版本——历史里上一个好版本仍在，这正是要 git 的意义。

## 6. 恢复

**先停壳**（壳会带走 A/I），否则内存里的旧副本会在下次保存时覆盖恢复结果。

```
git -C "%APPDATA%\OpenLoop" log --oneline -- settings.json
git -C "%APPDATA%\OpenLoop" show <rev>:settings.json
git -C "%APPDATA%\OpenLoop" checkout <rev> -- settings.json
```

工作区把 `-C` 换成 `<workspace>\.openloop`，路径换成 `.openloop` 内的相对路径。

恢复会改文件 mtime，下次启动读到的就是恢复版。P5 可做壳内「状态历史」页（列表 + 预览 + 一键恢复），恢复动作走 Puppet/CLI，不用 UI 自动化。

## 7. 老化

只作用于 `chats/pruned-backup/<时间戳>/`：保留最近 3 个批次或 30 天（先到为准），超出删除。在启动快照之后跑一次，失败只记日志。

## 8. 测试

1. 临时目录两次提交 → 改文件 → `checkout` 旧版 → 内容一致。
2. 白名单外文件（`*.key`、`chats/<id>.json`、`traces/x`）永不出现在 `git ls-files`。
3. 在工作区里建状态仓库后，父级源码仓库 `git status` 不变（含 `Snapshots.Create` 后仍不出现 `.openloop` 条目）。
4. 并发：两个进程同时 `Notify` 同一范围 → 串行提交，历史完整、无 `index.lock` 残留。
5. `git` 不在 PATH → `Notify` 不抛，业务写入照常成功。
6. `state-id` 只写一次；工作区移动后新路径仍用同一个 gitdir。

## 9. 落地顺序

| 阶段 | 内容 | 交付 |
|---|---|---|
| P1 | 全局仓库 + 白名单 + 启动/退出快照 | 覆盖本次两次事故（settings / loops / index / lineage） |
| P2 | 工作区仓库 + `state-id` | `.openloop` 账本可回滚 |
| P3 | 触发点铺满（账本 / findings / triage / lineage） | 每次改动一次提交 |
| P4 | `pruned-backup` 老化 | 磁盘不无限增长 |
| P5 | 恢复入口（壳内页面或 CLI） | 不用手敲 git |

每阶段独立可交付；P1 就能止血。

## 10. 已知限制

- `.openloop/.git` 是指针文件不是目录，用户在它上面手工跑 git 会困惑；正确入口是 `git -C <worktree>`。
- 提交粒度是「一次快照」而不是逐次写盘：debounce 窗口内崩溃丢的是中间态，最后状态由启动快照补上。
- `settings.json` 里的密钥是 DPAPI 密文，换机器/换用户不可解；仓库只在本机有意义，**绝不可加 remote**。
- 不自动 `git gc`：白名单小，体积增长慢；出现异常增长时启动跑一次 `git gc --auto`。
- 状态仓库只解决「有历史可取回」，不解决「谁写坏了」——那仍然靠并发加固（唯一临时名 + 跨进程锁 + 读失败不覆盖）。
