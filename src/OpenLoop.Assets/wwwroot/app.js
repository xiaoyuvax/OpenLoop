// OpenLoop 浏览器壳：React + Ant Design 5（vendor 本地引入）。
// 布局对齐 WinForms：顶栏（菜单/标题/设置）→ 卡片标签页（会话 + 每个会话）→
// 会话页 = 头部（标题 + 选择/操作/上下文/侧栏）+ 聊天|侧栏 + 输入区（输入框 + 工具条）。
const { createElement: h, useCallback, useEffect, useMemo, useRef, useState } = React;
const {
  ConfigProvider, Dropdown, Tabs, Button, Input, Select, Space, Typography, Tag,
  Progress, Modal, Switch, Segmented, Tooltip, Empty, Popconfirm, Table, Checkbox, theme, message
} = antd;
const { Text } = Typography;
// 界面语言：settings.language（"" 跟随系统；只有系统语言是英文才显示英文，与 WinForms 一致）。
// 中文是源语言，直接写在代码里；英文查 EN 表，查不到就原样显示。
let LANG = 'zh';
// 「思考与过程」折叠区默认展开（settings.thinkingExpandedByDefault，与 WinForms 同一设置）；
// 用户手动点过的按用户的选择，轮询重绘不覆盖。
let THINK_OPEN = false;
const THINK_STATE = new Map();
function thinkOpen(key) {
  const v = THINK_STATE.get(key);
  return v === undefined ? THINK_OPEN : v;
}
function applyLanguage(value) {
  LANG = String(value || navigator.language || '').toLowerCase().startsWith('en') ? 'en' : 'zh';
  document.documentElement.lang = LANG === 'en' ? 'en' : 'zh-CN';
  return LANG;
}

// 带 ${} 插值的句子：整句进表，用 {name} 占位，避免把一句话拆成几段各翻各的。
const TPL = {
  '已压缩上下文：{before} → {after} tokens': 'Context compacted: {before} → {after} tokens',
  '上下文压缩': 'Context compacted',
  '{command} 是 WinForms 壳的命令，Web 壳暂不支持；请在 WinForms 壳里用': '{command} is a WinForms shell command, not supported in the web shell; use it in the WinForms shell',
  '已选 {n}/8': 'Selected {n}/8',
  '移除附件「{name}」？': 'Remove attachment "{name}"?',
  'v{version} · {features} 特征 · {rules} 规则': 'v{version} · {features} features · {rules} rules',
  '题目 {n}': '{n} tasks',
  '候选 {cp}/{n}，基线 {bp}/{n}': 'candidate {cp}/{n}, baseline {bp}/{n}',
  '删除提供商「{name}」？': 'Delete provider "{name}"?',
  '拉取到 {n} 个模型': 'Fetched {n} models',
  '确定卸载技能「{name}」？\n\n会删除整个目录，不可恢复：\n{dir}': 'Uninstall skill "{name}"?\n\nThis deletes the whole directory and cannot be undone:\n{dir}',
  '卸载{where}插件 {id}？\n\n整个目录会移进 OpenLoop 的插件回收目录，需要时能捞回来。\n{dir}': 'Uninstall the {where} plugin {id}?\n\nThe whole directory moves into OpenLoop\'s plugin recycle folder and can be restored.\n{dir}',
  '清单声明了 {n} 个模型，这里不改 models 与工具/MCP 字段。': 'The manifest declares {n} models; models and tool/MCP fields are not changed here.',
  '本地限流：该模型每分钟最多 {n} 次（60 秒滑动窗口）': 'Local throttle: at most {n} calls per minute for this model (60-second sliding window)',
  '剩余配额：{r}/{n}/分钟': 'Remaining quota: {r}/{n} per minute',
  '已跳过限流，剩余 {d}': 'Throttle bypassed, {d} left',
  '跳过限流 {n} 分钟': 'Bypass throttle for {n} min',
  ' · 后台 {n}': ' · {n} background',
  ' · 协作 {n}': ' · {n} collaborating',
  '后台 {n} 条命令在跑': '{n} background command(s) running',
  '协作 {n} 个会话在跑': '{n} collab session(s) running',
  '{h} 小时 {m} 分': '{h} h {m} min',
  '{m} 分 {s} 秒': '{m} min {s} s',
  '{s} 秒': '{s} s',
  '可清理 {n} 条 · 回收 {size} · 账本共 {total}': '{n} cleanable · frees {size} · ledger {total}',
  '彻底删除 {n} 条标记删除（dropped）的账本条目，回收约 {size}？删的是 findings.jsonl 与 triage.jsonl 的原文，不可恢复。': 'Permanently delete {n} dropped ledger entry/entries, freeing about {size}? The originals in findings.jsonl and triage.jsonl are removed and cannot be restored.',
  '已清理 {n} 条，回收 {size}': 'Removed {n} entry/entries, freed {size}',
  '共 {n} 类 · 合计 {size} · {files} 个文件': '{n} categories · {size} total · {files} files',
  '删除选中的 {n} 个类目（约 {size}）？对应 .openloop/tmp 下的目录会整目录删除，不可恢复。': 'Delete the {n} selected categories (~{size})? Their folders under .openloop/tmp are deleted recursively; this cannot be undone.',
  '已清理 {n} 个类目，回收 {size}': 'Removed {n} categories, freed {size}',
  '{n} / {total} 个会话': '{n} / {total} sessions',
  '历史已收起到磁盘（{n} 轮），发消息或打开时自动恢复': 'History is offloaded to disk ({n} turns); send a message or reopen to restore',
  '账本里找不到 {id}': 'Ledger has no entry {id}',
};
function tf(fmt, vars) {
  let s = LANG === 'en' ? (TPL[fmt] ?? fmt) : fmt;
  for (const k in vars) s = s.split('{' + k + '}').join(String(vars[k]));
  return s;
}

// 字节数的展示（设置页账本、会话详情「清理临时产物」同一套）
function bytesText(n) {
  const bytes = Number(n) || 0;
  if (bytes < 1024) return bytes + ' B';
  if (bytes < 1048576) return (bytes / 1024).toFixed(1) + ' KB';
  if (bytes < 1073741824) return (bytes / 1048576).toFixed(1) + ' MB';
  return (bytes / 1073741824).toFixed(2) + ' GB';
}

const EN = {
  "已允许 Puppet 截图": "Puppet screenshots allowed",
  "已关闭 Puppet 截图": "Puppet screenshots off",
  "允许 Puppet 截图": "Allow Puppet screenshots",
  "一个可自我迭代的开放式Harness": "A self-iterating open Harness",
  "设置": "Settings",
  "项目": "Project",
  "（空工作区）": "(empty workspace)",
  "新建会话": "New session",
  "搜索会话": "Search sessions",
  "删除选中的 ": "Delete selected ",
  " 个会话？": " sessions?",
  "对话历史会一起删除，不可恢复。": "Chat history is deleted with them. This cannot be undone.",
  "删除": "Delete",
  "取消": "Cancel",
  "删除选中": "Delete selected",
  "等待 ": "Waiting ",
  "运行中 · 后台 ": "Running · background ",
  "运行中 · 协作 ": "Running · collaborating ",
  "协作 ": "Collaborating ",
  "后台": "Background",
  "没有后台命令": "No background commands",
  "协作监测": "Collab monitor",
  "运行中": "Running",
  "已超时仍在运行": "Timed out, still running",
  "复制日志路径": "Copy log path",
  "已复制日志路径": "Log path copied",
  "这些命令由宿主盯着：结束或超时会把结果送回本会话。": "The host watches these commands: the result returns to this session when they finish or time out.",
  "强制结束": "Force terminate",
  "强制结束失败：": "Force terminate failed: ",
  "已强制结束 ": "Force terminated: ",
  "全部项目": "All projects",
  "暂无会话": "No sessions",
  "会话": "Sessions",
  "状态": "Status",
  "工作区": "Workspace",
  "历史": "History",
  "等待回调": "Awaiting callback",
  "睡眠": "Sleeping",
  "长时间没有输出，宿主将自动断开并继续": "No output for a while; the host will disconnect and continue",
  "等待后台回调": "Waiting for a background command to call back",
  "会话私信": "Session DM",
  "会话 ID": "Session ID",
  "会话ID已复制": "Session ID copied",
  "Puppet 动作": "Puppet action",
  "宿主提示": "Host note",
  "协作提示": "Collab notice",
  "输出中…": "Streaming…",
  "思考": "Reasoning",
  "思考与工具过程": "Reasoning & tool steps",
  "（点击展开）": " (click to expand)",
  "步": "step",
  "最近使用": "Recent",
  "全部模型": "All models",
  "附件最多 8 个": "At most 8 attachments",
  "请先停止当前任务，再压缩上下文": "Stop the current task before compacting context",
  "正在压缩上下文，最长约 2 分钟…": "Compacting context, up to ~2 minutes…",
  "没有可压缩的上下文": "Nothing to compact",
  "压缩失败：": "Compaction failed: ",
  "继续": "Continue",
  "发送失败：": "Send failed: ",
  "输入框为空": "The composer is empty",
  "停止失败：": "Stop failed: ",
  "已插队，本轮收尾后立刻发送": "Jumped the queue: sends right after this turn wraps up",
  "已入队，本轮结束后发送": "Queued: sends when this turn ends",
  "失败：": "Failed: ",
  "已切换模型": "Model switched",
  "切换失败：": "Switch failed: ",
  "选择": "Select",
  "删除这个会话？": "Delete this session?",
  "停止当前轮": "Stop this turn",
  "打断（下一 step 前收尾）": "Interrupt (wrap up before the next step)",
  "压缩上下文": "Compact context",
  "复制工作区": "Copy workspace path",
  "已复制工作区": "Workspace path copied",
  "转给 Loop": "Transfer to Loop",
  "转给 Worker": "Transfer to Worker",
  "复制选中轮次": "Copy selected turns",
  "已复制选中轮次": "Selected turns copied",
  "删除选中轮次": "Delete selected turns",
  "删除选中的 {n} 轮？": "Delete {n} selected turns?",
  "已转交 {n} 轮": "{n} turns transferred",
  "已选 ": "Selected ",
  "轮": " turns",
  "转交失败": "Transfer failed",
  "转交失败：": "Transfer failed: ",
  "已删除 {n} 轮": "Deleted {n} turns",
  "新建会话…": "New session…",
  "设置…": "Settings…",
  "主题": "Theme",
  "改进此页": "Improve this page",
  "主题在重启 OpenLoop 后生效": "Theme applies after restarting OpenLoop",
  "当前已是该主题。": "Already using this theme.",
  "复制本条对话": "Copy this exchange",
  "已复制": "Copied",
  "撤回失败": "Retract failed",
  "撤回失败：": "Retract failed: ",
  "请先停止当前任务，再撤回对话。": "Stop the current task before retracting the conversation.",
  "将撤回从所选对话到最新一条的全部 {n} 组对话，并恢复这些对话写入过的文件。确定？": "Retract all {n} exchange(s) from the selected one to the latest and restore the files they wrote. Continue?",
  "已撤回 {n} 组对话": "Retracted {n} exchange(s)",
  "，工作区已还原（.gitignore 除外）": ", workspace restored (except .gitignore)",
  "（该轮没有快照或还原失败，文件未还原）": " (no snapshot for this turn or restore failed; files not restored)",
  "LoopApp 应用（本工作区 .openloop/tmp/LoopApps）": "LoopApp apps (this workspace's .openloop/tmp/LoopApps)",
  "还没有 LoopApp": "No LoopApp yet",
  "已执行": "Done",
  "操作 ▾": "Actions ▾",
  "上下文占用：": "Context usage: ",
  "暂无对话": "No messages",
  "历史已收起到磁盘（{n} 轮），发消息或打开时自动恢复": "History is offloaded to disk ({n} turns); send a message or reopen to restore",
  "：": ": ",
  "已允许": "Allowed",
  "允许一次": "Allow once",
  "已允许同类": "Allowed for this kind",
  "同类都允许": "Allow this kind",
  "已拒绝": "Denied",
  "拒绝": "Deny",
  "已调整": "Rate updated",
  "调整": "Adjust",
  "已开始处理": "Handling started",
  "已暂不处理": "Left for later",
  "[安全审查] ": "[Security review] ",
  "安全审查": "Security review",
  "安全回顾": "Security review",
  "处理": "Handle",
  "暂不处理": "Not now",
  "是": "Yes",
  "否": "No",
  "已取消": "Cancelled",
  "排队": "Queued",
  "自动：agent 插入（立即发送）": "Auto: inserted by the agent (sent immediately)",
  "立即": "Now",
  "撤回": "Retract",
  "全部提供商": "All providers",
  "模型": "Model",
  "生图参数": "Image parameters",
  "生图模型 / 参数": "Image model / parameters",
  "应用": "Apply",
  "服务": "Provider",
  "只看免费": "Free only",
  "发送": "Send",
  "停止": "Stop",
  "打开": "Open",
  "关闭页面": "Close page",
  "上传或粘贴文本/图片附件（最多 8 个）": "Upload or paste text/image attachments (up to 8)",
  "📎 附件": "📎 Attach",
  "添加附件…": "Add attachment…",
  "移除附件": "Remove attachment",
  "移除": "Remove",
  "可上传或粘贴文本/图片": "Text or image files",
  "描述任务（Enter=本步后发送，Ctrl+Enter=本轮后发送，Shift+Enter=软换行）": "Describe the task (Enter=send after this step, Ctrl+Enter=send after this turn, Shift+Enter=soft newline)",
  "待答 ": "Surveys ",
  "考核点: —": "Eval: —",
  "版本: ": "Version: ",
  " 特征 · ": " features · ",
  " 规则": " rules",
  "Loop 会话": "Loop sessions",
  "Puppet 会话": "Puppet sessions",
  "在线 ": "Online ",
  " 条留言": " messages",
  "没有可用的留言板": "No board available",
  "Puppet 留言板：各会话的 agent 在这里自行对话；你也可以输入参与。": "Puppet board: agents from each session talk here; you can join in too.",
  "把 Puppet 交谈中的问题发给 Loop（不附上下文）": "Send a problem from this Puppet chat to the Loop (no context attached)",
  "/complain 后面要写具体问题。": "Write the actual problem after /complain.",
  "（广播）": "(broadcast)",
  "（状态）": "(status)",
  "努力": "Effort",
  "上下文": "Context",
  "成本": "Cost",
  "开始": "Start",
  "轮次": "Rounds",
  " 步": " steps",
  " 模型步": " model steps",
  " 工具步": " tool steps",
  "打开工作区": "Open workspace",
  "已打开工作区": "Workspace opened",
  "已设置上下文上限": "Context limit updated",
  "自动": "Auto",
  "读不到清单：": "Cannot read the list: ",
  "Puppet Action 清单 · 实例 ": "Puppet actions · instance ",
  " 个 action": " actions",
  "Puppet Action 清单 · 读取中…": "Puppet actions · loading…",
  "筛选 action / 参数 / 说明": "Filter by action / params / description",
  "刷新": "Refresh",
  "读取中…": "Loading…",
  "没有可用的 action": "No actions available",
  "参数": "Params",
  "说明": "Description",
  "壳启用 Puppet（B 面）后才能列出 action；清单来自壳的 /appagent/manifest。": "Actions are listed once the shell enables Puppet (B face); the list comes from the shell's /appagent/manifest.",
  "双击一行把这条命令填进输入框：/puppet <action> <参数…>（参数用自然语言写，模型自己对应）": "Double-click a row to put the command into the composer: /puppet <action> <params…> (write params in natural language; the model maps them)",
  "详情": "Detail",
  "旁路": "Side work",
  "旁路未接入浏览器": "Side work is not wired into the browser",
  "先填工作目录": "Set the working directory first",
  "账本未初始化（先跑一次或新建会话）": "Ledger not initialized (run once or create a session)",
  "读账本失败：": "Cannot read the ledger: ",
  "已采纳 v": "Adopted v",
  "成功": "OK",
  "已回滚": "Rolled back",
  "绝对路径": "Absolute path",
  "演进": "Evolve",
  "Harness 管当前工作区的五类对象：Prompt（系统提示词模板 + AGENTS.md）、Skill、Rule、Limit、Guard（含连接重试、免费额度恢复等自愈参数）；": "The Harness page manages this workspace's five object kinds: Prompt (system-prompt template + AGENTS.md), Skill, Rule, Limit and Guard (the guards carry connect retry, free-quota recovery and other self-healing parameters);",
  "改提示词与 AGENTS.md 在桌面壳里用 /sysprompt、/agentsmd 让模型改，用户不直接编辑文本。": "to change the system prompt or AGENTS.md, use /sysprompt or /agentsmd in the desktop shell and let the model edit it — you never edit the text yourself.",
  "演进是攒够证据后的一次集中分诊：harness 类出候选并过考核题，源码类写派单，未知留到下一批。": "Evolution is one batched triage once enough evidence accumulated: harness items become candidates judged by the eval tasks, source items become a work order, unknown items wait for the next batch.",
  "观察用 /report [工作区名|host] <内容> 记入 findings，只落账、不立即处理。": "Record an observation with /report [workspace|host] <text>; it only lands in findings and is not handled immediately.",
  "模型（留空用默认）": "Model (blank = default)",
  "演进启动失败：": "Evolve failed to start: ",
  "自动演进已开启": "Auto-evolve on",
  "自动演进已关闭": "Auto-evolve off",
  "设置失败：": "Setting failed: ",
  "自动演进": "Auto-evolve",
  "规则与回滚": "Rules and rollback",
  "规则 id，如 rule.style": "Rule id, e.g. rule.style",
  "规则内容": "Rule content",
  "工作目录和规则 id 都要填": "Both the working directory and the rule id are required",
  "已登记 ": "Registered ",
  "登记失败：": "Register failed: ",
  "登记规则": "Register rule",
  "回滚到上一版？": "Roll back to the previous version?",
  "会写成新版本，旧版本文件不动。": "This writes a new version; older version files stay untouched.",
  "回滚": "Roll back",
  "已回滚，当前 v": "Rolled back, now v",
  "回滚失败：": "Rollback failed: ",
  "回滚上一版": "Roll back one version",
  "迭代": "Iterate",
  "迭代启动失败：": "Iteration failed to start: ",
  "开始迭代": "Start iteration",
  "（跳过）": " (skipped)",
  "生成计划失败：": "Plan generation failed: ",
  "没有找到 git：编译、提交与换版都依赖它，先装 git 并加进 PATH。": "git not found: building, committing and swapping versions all need it. Install git and add it to PATH.",
  "源码过旧：": "Source is older than the running binary: ",
  "源码拉不下来（二进制照常运行）：": "Source cannot be fetched (the binary keeps running): ",
  "推送无效（仓库只有本地副本）：": "Push unavailable (local copy only): ",
  "生成计划": "Generate plan",
  "连壳": "Shell",
  "形态": "Form",
  "设为默认": "Set as default",
  "框架依赖（需装 .NET）": "Framework-dependent (needs .NET)",
  "自带框架": "Self-contained",
  "壳自带框架 + A/I 本机代码（AOT）": "Self-contained shell + native AOT for A/I",
  "账本": "Ledger",
  "技能": "Skills",
  " 个启用": " enabled",
  "（无）": "(none)",
  "svg 渲染失败": "svg render failed",
  "截图区域为空": "The screenshot area is empty",
  "读取设置失败：": "Cannot read settings: ",
  "读取技能失败：": "Cannot read skills: ",
  "读取插件失败：": "Cannot read plugins: ",
  "完全许可会关闭路径边界、命令审批与环境变量隔离，子进程可能拿到密钥，也可以直接访问网络与任意路径。确定启用？": "Full access turns off path boundaries, command approval and env isolation: child processes may see keys and can reach the network and any path. Enable it?",
  "已保存": "Saved",
  "保存失败：": "Save failed: ",
  "正在拉取模型…": "Fetching models…",
  "拉取失败": "Fetch failed",
  "拉取失败：": "Fetch failed: ",
  "该提供商不支持拉取模型": "This provider does not support fetching models",
  "这个地址没有返回可用的 /models 模型列表，请手动添加模型 id。原因：": "The endpoint did not return a usable /models list; add model ids manually. Reason: ",
  "通知记录": "Notifications",
  "打开来源会话": "Open source session",
  "还没有通知": "No notifications yet",
  "先拉取或添加一个模型": "Fetch or add a model first",
  "正在测试连接…": "Testing connection…",
  "连接正常：": "Connected: ",
  "连接失败": "Connection failed",
  "连接失败：": "Connection failed: ",
  "已卸载 ": "Uninstalled ",
  "卸载失败：": "Uninstall failed: ",
  "先填技能目录的绝对路径": "Enter the absolute path of the skill directory first",
  "已安装到 ": "Installed to ",
  "安装失败：": "Install failed: ",
  "插件 id 不能为空": "Plugin id is required",
  "已保存，会话里的提供商下拉重开一次就能看到新模型": "Saved. Reopen the provider dropdown in a session to see the new models",
  "全局": "Global",
  "当前工作区": "This workspace",
  "正在读取设置…": "Loading settings…",
  "语言": "Language",
  "跟随系统": "Follow system",
  "中文": "中文",
  "主题色": "Theme",
  "浅色": "Light",
  "深色": "Dark",
  "灰蓝": "Gray blue",
  "完全许可": "Full access",
  "关闭路径边界、命令审批与环境隔离，可直连网络": "Turns off path boundaries, command approval and env isolation; direct network access",
  "自动审批": "Auto-approve",
  "一切工具调用都无需审批（含工作区外访问与风险操作；打开后下面的「工作区外访问」一并生效）": "No approval for any tool call (including outside-workspace access and risky operations; the outside-workspace access switch below turns on with it)",
  "工作区外访问": "Outside-workspace access",
  "工作区外的读/写/执行都不再弹审批；被「完全许可」「自动审批」包含时自动勾选并禁用": "Reads/writes/executions outside the workspace are approved silently; auto-checked and disabled when covered by Full access / Auto-approve",
  "安全回顾": "Security review",
  "会话收尾时若本轮有写文件、执行命令或访问网络等动作，插入一轮安全回顾；每个工作区可在会话详情页覆盖": "When a round touches files, runs commands or reaches the network, insert a review round at the end of the session; each workspace can override it on its detail page",
  "把全局与项目 AGENTS.md 注入系统提示词": "Inject global and project AGENTS.md into the system prompt",
  "思考过程": "Reasoning",
  "新会话默认展开「思考与工具过程」": "New sessions expand \"reasoning and tool steps\" by default",
  "Markdown 渲染": "Markdown rendering",
  "正文自动按 Markdown 渲染；关闭后正文全部按纯文本渲染": "Render message bodies as Markdown; when off, all bodies render as plain text",
  "宽模式": "Wide mode",
  "聊天区铺满整个宽度，不居中留白；关闭则收窄到工具条排满的宽度并居中留白": "Chat spans the full width without margins; turn off to center it at the toolbar width",
  "改行为版本：护栏、阈值、规则与技能顺序": "Changes the behavior version: guardrails, thresholds, rules and skill order",
  "演进的对象是 Harness 的行为版本：只改当前工作区的护栏、阈值、规则与技能顺序（.openloop 激活集），": "Evolution targets the harness's behavior version: only this workspace's guardrails, thresholds, rules and skill order (the .openloop activation set);",
  "不编译、不换二进制；攒够新证据就自动跑一轮 A/B 考核，候选更好才采纳。": "no compile, no binary swap; with enough new evidence an A/B eval runs and the candidate is adopted only if better.",
  "自动迭代": "Auto-iterate",
  "自动核验": "Auto-verify",
  "可 Puppet 核验的回归项攒够 16 条自动起核验会话": "Auto-starts a verification session once 16 Puppet-verifiable regression items accumulate",
  "可 Puppet 核验的回归项攒够 16 条时自动起一个核验会话：用户可见、可中止；与自动迭代互斥排队，默认关。": "Once 16 Puppet-verifiable regression items accumulate, a verification session auto-starts: visible and stoppable; queued exclusively from auto-iterate; off by default.",
  "改程序版本：工作树源码构建升版，换掉 A/I": "Changes the program version: build the worktree sources, bump and swap A/I",
  "迭代的对象是 OpenLoop 程序本身：把工作树里的源码改动构建、升版并替换 A/I（不连壳，壳仍由 Loop 页「迭代」换）。": "Iteration targets OpenLoop itself: build the source changes in the worktree, bump and replace A/I (the shell is not included; the shell is still swapped by \"Iterate\" on the Loop page).",
  "演进采纳后自动跑一次，会重启 A、中断正在跑的会话；工作树有未提交改动时跳过。": "Runs once right after an evolution is adopted; it restarts A and interrupts running sessions, and is skipped while the worktree has uncommitted changes.",
  "主题与语言在重启 OpenLoop 后生效；完全许可、自动审批、自动演进与自动迭代立即生效。": "Theme and language apply after restarting OpenLoop; full access, auto-approve, auto-evolve and auto-iterate apply immediately.",
  "启用协作": "Enable collab",
  "给 Worker 与 Loop 会话挂 CollabStart / CollabMonitor / ReadSession": "Gives Worker and Loop sessions CollabStart / CollabMonitor / ReadSession",
  "监测间隔": "Poll interval",
  "10 秒": "10 s",
  "30 秒": "30 s",
  "1 分钟": "1 min",
  "2 分钟": "2 min",
  "5 分钟": "5 min",
  "沿用上下文": "Reuse context",
  "协作会话带上发起方已完成的对话，复用前缀缓存（同模型才生效）": "Collab sessions carry the initiator's finished turns to reuse the prefix cache (same model only)",
  "协作会话是平级的独立会话，不是子 agent：它们不共享发起方的工具调用栈，只在同一工作区各干一段。": "Collab sessions are peer sessions, not sub-agents: they share no tool-call stack with the initiator and each works a slice of the same workspace.",
  "发起方启动后不再自己动手，只做监测与协调；监测汇报以仿用户消息进入它的队列（队列里用特殊底色标出），": "Once started the initiator stops doing the work itself and only monitors and coordinates; progress reports enter its queue as user-like messages (highlighted in the queue),",
  "全部会话结束或不可恢复地中止后自动停止。暂不支持跨工作区协作。": "and stop automatically once every session ends or aborts unrecoverably. Cross-workspace collaboration is not supported yet.",
  "这两项都是调用 OpenCode 或 dsh 来完成任务，需要对方处于运行中状态才能调用。": "Both call OpenCode or dsh to do the task; the other side must be running before they can be used.",
  "权限审批": "Approval",
  "委派给 OpenCode 时，每个动作都经本应用审批": "Every action is approved here when delegated to OpenCode",
  "服务通过 ~/.local/state/opencode/service.json 自动发现；未就绪时不会出现在模型列表里。": "The service is discovered via ~/.local/state/opencode/service.json; it stays out of the model list until ready.",
  "免审批（默认）": "No approval (default)",
  "每次审批": "Approve every action",
  "关闭": "Close",
  "上一张": "Previous",
  "下一张": "Next",
  "文件": "File",
  "没有打开的文件": "No file open",
  "复制编号": "Copy ID",
  "已复制编号": "ID copied",
  "读取账本失败：": "Cannot read the ledger: ",
  "账本里找不到 {id}": "Ledger has no entry {id}",
  "只读抓取 http/https 网页正文并转纯文本；不执行 JavaScript，内容按不可信数据处理。": "Read-only fetch of http/https page text as plain text; JavaScript is not executed and content is treated as untrusted data.",
  "内网与环回地址一律拒绝；只抓文本/HTML/JSON/XML，单页最多 2MB，结果默认 6000 字符，一轮最多 8 次。Worker 与 Loop 同时生效。": "Private-network and loopback addresses are refused; only text/HTML/JSON/XML up to 2 MB per page is fetched, 6000 characters by default, at most 8 per turn. Applies to Worker and Loop alike.",
  "（插件）": " (plugin)",
  "（内置）": " (built-in)",
  "内置": "Built-in",
  "重新探测": "Re-probe",
  "探测失败：": "Probe failed: ",
  "内置通道由 OpenLoop 直接接入，地址与模型只读；点「重新探测」同步状态。": "Built-in channels are wired in by OpenLoop itself; URL and models are read-only. Click \"Re-probe\" to refresh status.",
  "提供商 ": "Provider ",
  "提供商": "Provider",
  "还没有提供商": "No providers yet",
  "添加": "Add",
  "名称": "Name",
  "接口地址": "Base URL",
  "密钥": "API key",
  "由插件清单管理": "Managed by the plugin manifest",
  "已保存（留空表示不改）": "Saved (blank keeps it unchanged)",
  "粘贴 API Key": "Paste API key",
  "拉取模型": "Fetch models",
  "测试": "Test",
  "插件提供商：模型的增删写回它的 plugin.json": "Plugin provider: model changes are written back to its plugin.json",
  "插件提供商当前不可用（服务未就绪），可以先停用": "This plugin provider is unavailable (service not ready); you can disable it",
  "模型 id，回车加入": "Model id, Enter to add",
  "加入": "Add",
  "这个提供商还没有模型": "This provider has no models yet",
  "取消勾选=停用（不进出模型下拉）": "Unchecking disables it (kept out of the model dropdown)",
  "属性": "Properties",
  "「拉取模型」会请求提供商的 /models；「测试」会真的发一次最小补全。属性可设显示名称与上下文上限。": "\"Fetch models\" requests the provider's /models; \"Test\" really sends one minimal completion. Properties set the display name and context limit.",
  "插件贡献的提供商标着「（插件）」，模型增删写回插件清单，停用状态存在 settings.json。": "Providers contributed by plugins are marked \"(plugin)\"; model changes are written back to the plugin manifest and disabled state lives in settings.json.",
  "范围": "Scope",
  "先在项目里打开一个会话，或切到「全局」管理全局技能": "Open a session in a project first, or switch to \"Global\" to manage global skills",
  "安装": "Install",
  "含 SKILL.md 的目录（绝对路径）": "Directory containing SKILL.md (absolute path)",
  "没有可管理的技能": "No skills to manage",
  "项目 .opencode": "Project .opencode",
  "全局 .agents": "Global .agents",
  "卸载": "Uninstall",
  "项目技能停用/启用走账本（由 I 收敛）；全局技能只改本机开关。.opencode/skills 里的技能由 opencode 管理，.agents/skills 里的技能由其他 agent 管理，这里只能看和开关。": "Enabling/disabling project skills goes through the ledger (converged by I); global skills only flip a local switch. Skills in .opencode/skills are managed by opencode; skills in .agents/skills are managed by other agents and can only be viewed/toggled here.",
  "存放位置": "Locations",
  "工作区 ": "Workspace ",
  "（还没打开工作区，只看全局）": "(no workspace open yet; global only)",
  "全局 ": "Global ",
  "还没有插件": "No plugins yet",
  "编辑": "Edit",
  "插件分三类：模型（provider）型——向会话贡献一个 OpenAI 兼容的模型端点；工具（tool）型——通过一个子进程（stdio 一行 JSON）贡献会话里可调用的工具；服务（service）型——宿主按需拉起一个本地服务子进程，把它贡献为模型 provider（地址写 auto）。点「添加」选类型后填对应的清单字段。": "Plugins come in three kinds: model (provider) plugins contribute an OpenAI-compatible model endpoint to sessions; tool plugins contribute tools callable in a session through a subprocess (stdio, one JSON per line); service plugins start a local service subprocess on demand and contribute it as a model provider (baseUrl set to auto). Click \"Add\", pick a kind, and fill in the matching manifest fields.",
  "模型型（provider）": "Model (provider)",
  "工具型（tool）": "Tool",
  "服务型（service）": "Service",
  "添加工具型插件": "Add tool plugin",
  "添加服务型插件": "Add service plugin",
  "启动命令，例如 node": "Launch command, e.g. node",
  "本地服务启动命令，例如 node": "Local service launch command, e.g. node",
  "会新建目录：{0}。工具型插件靠一个子进程（stdio 一行 JSON）向会话贡献工具；清单写 entry.command 与 contributions.tools[0]。": "Creates a new directory: {0}. A tool plugin contributes tools through a subprocess (stdio, one JSON per line); the manifest writes entry.command and contributions.tools[0].",
  "会新建目录：{0}。服务型插件由宿主按需拉起本地服务子进程（service），provider 的 baseUrl 写 auto 即用它的地址。": "Creates a new directory: {0}. A service plugin is started on demand by the host (service); a provider with baseUrl set to auto uses its address.",
  "清单声明了 {0} 个模型；这里只改这一类字段，密钥留空表示不动现有 key.txt。「{1}」写进清单时会展开成清单所在目录。": "The manifest declares {0} models; this page only changes this kind's fields. A blank key keeps the existing key.txt. \"{1}\" expands to the manifest's directory when written.",
  "地址正则": "URL pattern",
  "从 stdout 每行里提取服务地址的正则": "Regex that extracts the service URL from each stdout line",
  "工具名": "Tool name",
  "工具描述": "Tool description",
  "参数提示": "Param hints",
  "只读工具": "Read-only tool",
  "工具名，例如 Echo": "Tool name, e.g. Echo",
  "给模型看的工具说明": "Tool description shown to the model",
  "参数提示，例如 text: string（要回显的文本）": "Param hints, e.g. text: string (text to echo)",
  "挂钩": "Hooks",
  "安装目录": "Install folder",
  "还没有挂钩": "No hooks yet",
  "还没有 MCP 服务端": "No MCP servers yet",
  "读取扩展失败：": "Cannot read extensions: ",
  "只装在全局目录（挂钩程序与 MCP 端点没有「工作区的版本」）。装好之后去 Harness 配置里按工作区启用或停用——装不等于用。卸载会把目录搬进回收目录，可捞回。": "Installed only in the global folder (a hook program or an MCP endpoint has no per-workspace version). Once installed, enable it per workspace in Harness settings — installed is not the same as enabled. Uninstall moves the folder to the recycle bin and it can be restored.",
  "卸载后目录会移进回收目录，可捞回。确定卸载？": "The folder moves to the recycle bin and can be restored. Uninstall?",
  "编辑挂钩": "Edit hook",
  "新建挂钩": "New hook",
  "编辑 MCP 服务端": "Edit MCP server",
  "新建 MCP 服务端": "New MCP server",
  "id（也是目录名），例如 puppet-mcp": "id (also the folder name), e.g. puppet-mcp",
  "显示名称，留空用 id": "Display name; blank uses the id",
  "Streamable HTTP 地址，例如 http://127.0.0.1:19190/mcp（与命令二选一）": "Streamable HTTP URL, e.g. http://127.0.0.1:19190/mcp (or a command instead)",
  "要跑的挂钩程序，例如 node": "Hook program to run, e.g. node",
  "stdio 启动命令（与地址二选一），例如 node": "stdio command (instead of a URL), e.g. node",
  "参数，空格分隔": "Arguments, space separated",
  "密钥环境变量名，例如 PUPPET_KEY": "Key env var name, e.g. PUPPET_KEY",
  "密钥文件路径，可用 {root} 指本目录": "Key file path; {root} means this folder",
  "超时（毫秒）": "Timeout (ms)",
  "普通": "Plain",
  "安全": "Security",
  "工具": "Tool",
  "插件": "Plugin",
  "协作": "Collab",
  "保存": "Save",
  "编辑插件": "Edit plugin",
  "添加插件": "Add plugin",
  "会写进当前工作区的插件目录（没有工作区就写全局）": "Writes into the current workspace's plugin directory (global when there is no workspace)",
  "插件 id（也是目录名）": "Plugin id (also the directory name)",
  "下拉里显示的名字，留空用 id": "Name shown in the dropdown; blank uses the id",
  "OpenAI 兼容根地址，例如 http://127.0.0.1:3065/v1": "OpenAI-compatible base URL, e.g. http://127.0.0.1:3065/v1",
  "可选：GET 这个地址取 data[].id 当模型清单": "Optional: GET this URL and use data[].id as the model list",
  "可选：界面上的模型前缀，发上游前会去掉，例如 a2a/": "Optional: model prefix shown in the UI, stripped before sending upstream, e.g. a2a/",
  "写入同目录 key.txt；留空表示不改": "Written to key.txt in the same directory; blank keeps it unchanged",
  "写入同目录 key.txt，可留空": "Written to key.txt in the same directory; can be blank",
  "只建 provider 贡献，模型清单靠 ModelsUrl 自动发现。": "Only the provider contribution is created; the model list comes from ModelsUrl discovery.",
  "模型型插件向会话贡献一个 OpenAI 兼容的模型端点；模型清单靠 ModelsUrl 自动发现。": "A model plugin contributes an OpenAI-compatible model endpoint to sessions; the model list comes from ModelsUrl discovery.",
  "工具型插件靠一个子进程（stdio 一行 JSON）向会话贡献工具；清单写 entry.command 与 contributions.tools[0]。": "A tool plugin contributes tools through a subprocess (stdio, one JSON per line); the manifest writes entry.command and contributions.tools[0].",
  "服务型插件由宿主按需拉起本地服务子进程（service），provider 的 baseUrl 写 auto 即用它的地址。": "A service plugin is started on demand by the host (service); a provider with baseUrl set to auto uses its address.",
  "auto：用本插件 service 的地址": "auto: use this plugin's service address",
  "一行一个参数": "One argument per line",
  "模型属性": "Model properties",
  "确定": "OK",
  "显示名称（留空沿用模型 id）": "Display name (blank keeps the model id)",
  "上下文上限（token，0 表示自动）": "Context limit (tokens, 0 = auto)",
  "拿不到能力位：": "Cannot read capabilities: ",
  "会话已删除：": "Session deleted: ",
  "已重连 ": "Reconnected ",
  "会话读取失败：": "Cannot read the session: ",
  "Puppet 截图失败：": "Puppet screenshot failed: ",
  "已删除会话 ": "Deleted session ",
  "删除失败：": "Delete failed: ",
  "新建失败：": "Create failed: ",
  "会话列表": "Session list",
  "关于": "About",
  "没有运行中的会话": "No running sessions",
  "限流中…": "Throttled…",
  "让他收尾": "Wrap it up",
  "催促一下": "Nudge it",
  "正在等待配额释放…": "Waiting for a quota slot…",
  "点击可跳过限流 5 / 10 / 30 分钟（可能触发上游限流）": "Click to bypass the throttle for 5 / 10 / 30 minutes (may trigger upstream rate limiting)",
  "会话列表还没加载完": "The session list is still loading",
  "打开": "Open",
  "当前页面": "Current page",
  "所有活动会话": "All active sessions",
  "所有非活动会话": "All inactive sessions",
  "所有 Worker 会话": "All Worker sessions",
  "所有 Loop 会话": "All Loop sessions",
  "平铺视图": "Tiled view",
  "关系视图": "Lineage view",
  "关系图加载失败：": "Failed to load lineage: ",
  "刷新关系图": "Reload lineage",
  "截断了 {n} 个会话": "Truncated {n} sessions",
  "当前工作区没有会话": "No sessions in this workspace",
  "投诉": "Complain",
  "分叉": "Fork",
  "转交": "Transfer",
  "新建": "New",
  "目标编辑": "Target edit",
  "旁路": "Aside",
  "表格视图": "Table view",
  "加入平铺视图": "Add to tiled view",
  "没有打开的会话": "No open sessions",
  "关系": "Relation",
  "活动时间": "Last active",
  "模型服务商": "Model provider",
  "步数": "Steps",
  "操作": "Actions",
  "前往会话": "Go to session",
  "复制 ID": "Copy ID",
  "全部状态": "All states",
  "全部角色": "All roles",
  "全部服务商": "All providers",
  "Worker 会话": "Worker sessions",
  "空闲": "Idle",
  "已结束": "Done",
  "已中断": "Interrupted",
  "已撤回": "Retracted",
  "协作主控": "Collab lead",
  "协作参与": "Collab member",
  "平铺输入框：Enter=本步后发送，Ctrl+Enter=本轮后发送": "Tile composer: Enter=send after this step, Ctrl+Enter=send after this turn",
  "正在连接…": "Connecting…",
  "创建": "Create",
  "工作目录（绝对路径）": "Working directory (absolute path)",
  "模型，如 opencode/xxx（留空用默认）": "Model, e.g. opencode/xxx (blank = default)",
  "OpenLoop 浏览器壳": "OpenLoop browser shell",
  "角色：": "Roles: ",
  "默认工作区：": "Default workspace: ",
  "模型目录：": "Model catalog: ",
  " 个": "",
  "未就绪": "not ready",
  "会话：": "Sessions: ",
  "缺少内容": "Nothing to record",
  "记录失败：": "Report failed: ",
  "立即发送：这条消息立刻发出并打断当前轮": "Send now: this message goes out immediately and interrupts the current turn",
  "立即：插到下一步（当前轮在下一个 step 前收尾）": "Now: send at the next step (this turn wraps before the next step)",
  "等本轮：等这一轮返回（Ctrl+Enter 发送）": "After this turn: wait for it to return (Ctrl+Enter to send)",
  "编辑排队项：把文本放回输入框，保存后更新": "Edit queued item: load the text into the composer, save to update",
  "编辑排队项：Enter 保存，Esc 取消，清空后 Enter 撤回": "Editing queued item: Enter saves, Esc cancels, empty + Enter retracts",
  "请先保存正在编辑的排队项": "Save the queued item you are editing first",
  "这条排队项已变化或已被发出，未保存": "That queued item changed or was already sent; nothing was saved",
  "已切到 A/B 评测模式：Prompt 与 AGENTS.md 的改动先暂存为候选包": "Switched to A/B evaluation mode: changes to Prompt and AGENTS.md are staged as a candidate package",
  "已切到用户直配模式：Prompt 与 AGENTS.md 的改动下一个会话直接生效": "Switched to direct mode: changes to Prompt and AGENTS.md take effect in the next session",
  "模式：A/B 评测": "Mode: A/B evaluation",
  "模式：用户直配": "Mode: direct",
  "候选包待评估：": "Candidate pending evaluation: ",
  "评测模式：在记忆账本 Harness 页「处理并生成候选集」出候选 → 在 Worker 会话的合格轮次点马形图标选候选「开始评测」→ 在评估报告页对比后采纳。": "Eval mode: generate a candidate via \"Process and create candidate\" in the ledger's Harness tab; on a qualifying Worker turn click the horse icon and pick a candidate to start the eval; compare and adopt in the eval reports.",
  "系统提示词": "System prompt",
  "没有待评估的候选包": "No candidate pending evaluation",
  "账本目录": "Ledger folder",
  "重新扫描": "Rescan",
  "清理账本": "Clean ledger",
  "正在扫描账本…": "Scanning the ledger…",
  "没有标记删除的条目，无需清理": "No dropped entries; nothing to clean up",
  "切到本页时自动扫描": "Scans automatically when this tab opens",
  "扫描范围": "Scan scope",
  "全部已知工作区": "All known workspaces",
  "全部已知工作区 · 已扫 {n} 个 · {m} 个有账本": "All known workspaces · {n} scanned · {m} with a ledger",
  "已扫 {n} 个工作区（{m} 个有账本），没有标记删除的条目": "Scanned {n} workspace(s), {m} with a ledger: no dropped entries",
  "扫描账本失败：": "Cannot scan the ledger: ",
  "清理账本失败：": "Cannot clean the ledger: ",
  "清理临时产物": "Clean temp artifacts",
  "清理选中": "Remove selected",
  "请先勾选要清理的类目": "Pick at least one category first",
  "扫描中…": "Scanning…",
  "没有临时产物（.openloop/tmp 为空或不存在）": "No temp artifacts (.openloop/tmp is empty or missing)",
  "扫描临时产物失败：": "Failed to scan temp artifacts: ",
  "清理失败": "Cleanup failed",
  "清理失败：": "Cleanup failed: ",
  "部分类目未清理：": "Some categories were not removed: ",
  "记忆账本里的「删除」与「清理已处理」只把条目标记为已放弃（dropped）并从列表隐去，findings.jsonl 与 triage.jsonl 的原文仍在增长。": "Delete and clean up done in the problem ledger only mark entries as dropped and hide them; the originals in findings.jsonl and triage.jsonl keep growing.",
  "这里的清理会把 dropped 条目的原文整行删掉，账本文件同步变小；删掉不可恢复。": "Cleaning here removes the dropped lines entirely, so the ledger files actually shrink; this cannot be undone.",
  "改进此页（点目标控件；再点本按钮 = 改进整页）": "Improve this page (click a control; click this button again = whole page)",
  "打开 [Loop] 页：全部项目中关于 OpenLoop 自身迭代与演进的 Loop 会话（右键：打开活动会话 / 迭代 / 记忆账本）": "Open the [Loop] page: Loop sessions about OpenLoop's own iteration and evolution across all projects (right-click: active sessions / iterate / memory ledger)",
  "打开 [Puppet] 页：各工作区的 Puppet 留言板，A(Worker) 与 I(Loop) 的 agent 在这里交流": "Open the [Puppet] page: the Puppet message board of each workspace, where agents of A (Worker) and I (Loop) talk",
  "点击要改进的控件；不需要指定控件时，再次点击「改进此页」按钮 = 改进整个页面；Esc 取消": "Click the control to improve; to improve the whole page instead, click the Improve button again; Esc cancels",
  "已起改进会话，接下来描述你的意见即可": "Improve session started; describe what you want changed",
  "改进此页失败：": "Improve this page failed: ",
  "没有可用的会话": "No session available",
  "新建会话失败": "Failed to create session",
  "新建会话失败：": "Failed to create session: ",
  "已新建会话": "Session created",
  "已新建审查会话": "Review session created",
  "已转给 Loop": "Forwarded to Loop",
  "转发失败：": "Forward failed: ",
  "发起失败：": "Failed to start: ",
  "已交给会话执行": "Handed to the session",
  "未执行：": "Not executed: ",
  "/review、/optimize 只对 Loop 会话有效": "/review and /optimize only work in Loop sessions",
  "/complain 后面要写具体不满，例如：/complain 它没查调用点就改了方法签名。": "Add a concrete complaint after /complain, e.g. /complain it changed a method signature without checking call sites.",
  "Bot 模式不支持这个命令：Bot 只有一个固定会话，不能派生别的会话或拉起 Loop。": "This command is not available in Bot mode: Bot has one fixed session and cannot spawn other sessions or Loop.",
  "/init 只对 Worker 会话有效": "/init only works in Worker sessions",
  "/init 需要当前会话有工作区": "/init needs a workspace on this session",
  "可用：/init（初始化工作区）、/init bot（初始化 Bot）": "Available: /init (initialize workspace), /init bot (initialize Bot)",
  "Bot 体检完成": "Bot check passed",
  "Bot 体检未通过": "Bot check failed",
  "工作区已初始化": "Workspace initialized",
  "初始化未完全成功": "Initialization incomplete",
  "执行失败：": "Failed: ",
  "没有可复制的已收尾轮次": "No completed turns to copy",
  "已分叉会话": "Session forked",
  "分叉失败：": "Fork failed: ",
  "用当前模型重新总结会话标题": "Regenerate the session title with the current model",
  "正在重新总结标题…": "Regenerating title…",
  "已重新总结标题": "Title regenerated",
  "总结标题失败": "Failed to regenerate title",
  "总结标题失败：": "Failed to regenerate title: ",
  "目标面板": "Target panel",
  "目标面板已打开": "Target panel opened",
  "打开目标失败：": "Failed to open target: ",
  "打开工作区外的路径？": "Open a path outside the workspace?",
  "这个路径在工作区外：": "This path is outside the workspace: ",
  "打开后可以查看和编辑它。": "You can view and edit it after opening.",
  "读取中…": "Loading…",
  "读取失败：": "Read failed: ",
  "保存失败": "Save failed",
  "保存失败：": "Save failed: ",
  "保存": "Save",
  "放弃": "Discard",
  "取消": "Cancel",
  "确定": "OK",
  "打开": "Open",
  "关闭": "Close",
  "已保存": "Saved",
  "有未保存的修改": "Unsaved changes",
  "目标「{title}」还有未保存的修改，{action}前要先保存吗？": "The target \"{title}\" has unsaved changes. Save before {action}?",
  "切换目标": "switching targets",
  "（文件不存在）": " (file missing)",
  "模板": "Template",
  "实际": "Actual",
  "查看源码": "View source",
  "查看预览": "View preview",
  "渲染 Markdown": "Render Markdown",
  "后退": "Back",
  "前进": "Forward",
  "磁盘已被外部改动：保存会被拒绝，先重新加载": "The file changed on disk: saving will be rejected; reload first",
  "有未保存的修改，点保存写盘": "Unsaved changes; click Save to write them",
  "已标记待保存：点保存才写盘": "Marked pending save; click Save to write",
  "没有未保存的修改": "No unsaved changes",
  "停靠回左栏": "Dock back to the left panel",
  "独立窗口": "Pop out",
  "重新加载": "Reload",
  "文件夹目标：增删改直接落盘，没有「保存」这一步；双击文件可打开为文件目标。": "Folder target: changes are written directly, with no Save step; double-click a file to open it as a file target.",
  "Bot 历史是运行记录，只读；点一条在下面看轮次。": "Bot history is a read-only run log; click an entry below to view its turns.",
  "这是文件目标：改动只进内存缓冲，点保存按钮才写盘；预览按已保存版本刷新。": "File target: edits stay in memory until you click Save; preview refreshes from the saved version.",
  "目标可逐条修订，确认后点保存；也可以直接在会话里让 agent 帮忙修改。": "Edit the target as needed and click Save; you can also ask the agent in the session to modify it.",
  "（A/B 评测候选包：未过考核不生效）": " (A/B eval candidate: inactive until it passes gating)",
  "新建文件夹": "New folder",
  "新建文件": "New file",
  "重命名": "Rename",
  "打开文件": "Open file",
  "打开路径": "Open path",
  "刷新": "Refresh",
  "已跟踪": "Tracked",
  "未跟踪": "Untracked",
  "已忽略": "Ignored",
  "已修改": "Modified",
  "新增": "Added",
  "已删除": "Deleted",
  "已重命名": "Renamed",
  "冲突": "Conflict",
  "还没有 Bot 会话历史": "No Bot session history yet",
  "步": "steps",
  "读": "read",
  "删除": "Delete",
  "会把整个文件夹连同里面内容一起删除，不可恢复。": "The whole folder and everything inside it will be deleted; this cannot be undone.",
  "文件会被直接删除，不可恢复。": "The file will be deleted; this cannot be undone.",
  "操作失败：": "Operation failed: ",
  "A/B 评测模式下 /sysprompt、/agentsmd 只读：先切回用户直配": "/sysprompt and /agentsmd are read-only in A/B eval mode; switch back to direct mode first",
  "目标面板已打开": "Target panel opened",
  "记忆账本": "Problem ledger",
  "未分诊": "Untriaged",
  "源码": "Source",
  "Harness 方案": "Harness proposal",
  "安全审查": "Security review",
  "人工核验": "Manual verification",
  "Puppet 核验": "Puppet verification",
  "记忆": "Memory",
  "待处置": "Open",
  "已分诊": "Triaged",
  "已派单": "Dispatched",
  "处理中": "Processing",
  "已处理": "Done",
  "已删除": "Deleted",
  "已核验": "Verified",
  "已过期": "Expired",
  "未通过": "Failed",
  "有效": "Active",
  "（自报）": " (self-reported)",
  "时间: ": "Time: ",
  "来源: ": "Source: ",
  "状态: ": "Status: ",
  "类型: ": "Type: ",
  "级别: ": "Level: ",
  "方向: ": "Direction: ",
  "核验: ": "Verification: ",
  "核验类型: ": "Verify kind: ",
  "视觉核验": "Visual verification",
  "核验门槛: ": "Verify gate: ",
  "换版后核验": "After version change",
  "换版目标版本号: ": "Target version: ",
  "批次: ": "Batch: ",
  "类别: ": "Category: ",
  "备注: ": "Note: ",
  "摘要": "Summary",
  "证据": "Evidence",
  "建议": "Suggestion",
  "编号": "ID",
  "时间": "Time",
  "来源": "From",
  "方向": "Target",
  "类型": "Type",
  "类别": "Kind",
  "级别": "Severity",
  "核验": "Check",
  "核验类型": "Check kind",
  "核验门槛": "Release gate",
  "换版目标": "Target version",
  "批次": "Batch",
  "备注": "Note",
  "读取账本失败：": "Cannot read ledger: ",
  "没有勾选条目": "Nothing selected",
  "跳过被冻结的 {n} 条（换版目标未达标）": "Skipped {n} frozen entries (target version not reached)",
  "本栏没有已处理条目": "No done entries in this tab",
  "清理已处理": "Clean done",
  "清理": "Clean",
  "把「{tab}」栏的 {n} 条已处理条目清理（标记删除并隐去）？": "Clean up {n} done entries in the \"{tab}\" tab (mark dropped and hide them)?",
  "已清理 {n} 条已处理": "Cleaned up {n} done entries",
  "删除选中的 {n} 条 findings？（只记为已删除并从列表隐去，账本原文保留）": "Delete the selected {n} findings? (Marked dropped and hidden; ledger originals remain)",
  "已删除 {n} 条": "Deleted {n} entries",
  "重置为未分诊": "Reset to untriaged",
  "把选中的 {n} 条重置为未分诊（回到未分诊栏重新分诊）？": "Reset the selected {n} entries to untriaged?",
  "已重置 {n} 条为未分诊": "Reset {n} entries to untriaged",
  "已调整 {n} 条分类": "Retargeted {n} entries",
  "已手动分诊 {n} 条": "Manually triaged {n} entries",
  "没有勾选要核验的条目": "Select entries to verify",
  "核验通过 {n} 条": "Passed verification for {n} entries",
  "核验未通过": "Verification failed",
  "核验未通过原因": "Reason verification failed",
  "核验未通过 {n} 条，已为每条新建源码问题": "Failed verification for {n} entries; created a new source issue for each",
  "没有勾选要分类的条目": "Select entries to classify",
  "已分类 {n} 条核验项": "Classified {n} verification entries",
  "设置换版目标版本号": "Set target version",
  "换版目标版本号占位": "Target version, e.g. 1.2.3",
  "已设置换版目标版本号 {v}": "Target version set to {v}",
  "已清除换版目标版本号": "Target version cleared",
  "没有勾选记忆条目": "Select memory entries",
  "已标记过期 {n} 条": "Marked {n} entries expired",
  "已恢复有效 {n} 条": "Restored {n} entries",
  "没有可看详情的条目": "No entries to show details for",
  "已刷新": "Refreshed",
  "全部类型": "All types",
  "全部状态": "All statuses",
  "全部级别": "All levels",
  "全部等级": "All grades",
  "高": "High",
  "中": "Medium",
  "低": "Low",
  "隐藏已处理": "Hide done",
  "隐藏已核验": "Hide verified",
  "转为源码类": "To source",
  "转为Harness方案类": "To Harness proposal",
  "核验通过": "Pass verification",
  "分类为人工核验": "Classify as manual",
  "分类为 Puppet 核验": "Classify as Puppet",
  "标记过期": "Mark expired",
  "恢复有效": "Restore",
  "详情": "Details",
  "刷新状态": "Refresh",
  "当前候选集：": "Current candidate: ",
  "无": "none",
  "搜索编号 / 摘要 / 证据": "Search ID / summary / evidence",
  "全部分类": "All classes",
  "非视觉核验": "Non-visual verification",
  "可即刻核验": "Verifiable now",
  "设了换版目标版本号": "Has target version",
  "显示 {n} / {pool} 条": "Showing {n} / {pool}",
  "没有条目": "No entries",
  "工作区：": "Workspace: ",
  "当前运行版本 ": "Running version ",
  "冻结": "frozen",
  "无": "none",
  "打开记忆账本": "Open problem ledger",
  "全选": "Select all",
  "取消全选": "Clear selection",
  "详情": "Details",
  "配置": "Configure",
  "OpenCode 通道配置": "OpenCode channel",
  "外部 ACP agent 条目": "External ACP agent entries",
  "三项都可留空：空着走默认发现链。只对内置 OpenCode 通道（含 OpenCode 任务）生效，通常无需修改。": "Leave all three blank for the default discovery chain. Applies only to the built-in OpenCode channel (including the OpenCode task); usually no change needed.",
  "兼容端点：http://127.0.0.1:4873（留空 = 按发现链找 service.json）": "Endpoint: http://127.0.0.1:4873 (blank = discover via service.json)",
  "Basic 密码（可留空；DPAPI 保护保存）": "Basic password (optional; stored with DPAPI)",
  "清除已保存的密码": "Clear saved password",
  "发现文件：留空 = 默认发现链（~/.local/state/opencode/service.json 等）": "Discovery file: blank = default chain (~/.local/state/opencode/service.json etc.)",
  "每行一条：name | command args | modelPrefix（前缀可省，缺省 <name>/；参数含空格用双引号包住；# 开头为注释）。留空 = 沿用旧 dsh 配置折算的默认条目，通常无需修改。": "One per line: name | command args | modelPrefix (prefix optional, default <name>/; quote args containing spaces; # starts a comment). Blank = derived default dsh entry; usually no change needed."
};
const t = s => (LANG === 'en' ? (EN[s] ?? s) : s);


async function api(path, options = {}) {
  const res = await fetch(path, { headers: { 'Content-Type': 'application/json' }, ...options });
  const text = await res.text();
  if (!res.ok) {
    let msg = text;
    let payload = null;
    try {
      payload = JSON.parse(text);
      msg = payload.error || payload.message || text;
    } catch { /* 非 JSON 错误体 */ }
    const err = new Error(msg || ('HTTP ' + res.status));
    err.status = res.status;
    err.code = payload?.code || '';
    err.payload = payload;
    throw err;
  }
  return text ? JSON.parse(text) : null;
}
const post = (path, body) => api(path, { method: 'POST', body: JSON.stringify(body ?? {}) });

// 带版本号轮询：带上 since 时服务端在版本没变时回 304（整份轮次正文不序列化、不传输）。
// 与 WinForms 的 GetIfChangedAsync 同一口径；这里要多认一个状态码，所以不走 api()。
async function apiSince(path, since) {
  const res = await fetch(since ? path + '?since=' + since : path, { headers: { 'Content-Type': 'application/json' } });
  if (res.status === 304) return { changed: false, data: null };
  const text = await res.text();
  if (!res.ok) {
    let msg = text;
    try { const j = JSON.parse(text); msg = j.error || j.message || text; } catch { /* 非 JSON 错误体 */ }
    throw new Error(msg || ('HTTP ' + res.status));
  }
  return { changed: true, data: text ? JSON.parse(text) : null };
}

// 轮询节拍：页面在后台时放慢（省 CPU/请求），切回前台立刻补一拍（与 WinForms 窗口失活暂停渲染同一口径）。
function usePoll(run, delay, enabled, deps = []) {
  const runRef = useRef(run);
  useEffect(() => { runRef.current = run; });
  useEffect(() => {
    if (!enabled) return;
    let alive = true;
    let timer = null;
    let busy = false;
    const schedule = () => {
      if (alive) timer = setTimeout(fire, document.hidden ? Math.max(delay, 5000) : delay);
    };
    const fire = async () => {
      timer = null;
      if (busy) return;
      busy = true;
      try { await runRef.current(); } catch { /* 忽略瞬时失败，下一拍再来 */ }
      finally { busy = false; }
      schedule();
    };
    const onVisible = () => {
      if (document.hidden || !alive || busy) return;
      if (timer) clearTimeout(timer);
      fire();
    };
    document.addEventListener('visibilitychange', onVisible);
    fire();
    return () => {
      alive = false;
      if (timer) clearTimeout(timer);
      document.removeEventListener('visibilitychange', onVisible);
    };
  }, [enabled, delay, ...deps]);
}

// 与 WinForms 的 SessionView.TryRunCommand 同一组命令：Web 能真正执行的由 SessionPage 分流，
// 其余（旁路 / 分叉 / 工作区初始化 / 编辑器类）明确回绝，别把「/命令」当正文发给模型
const SHELL_COMMANDS = ['/btw', '/sysprompt', '/agentsmd', '/tcf', '/.', '/dir', '/ls'];
const commandOf = text => {
  const m = /^(\S+)(?:\s|$)/.exec(text || '');
  return m ? m[1].toLowerCase() : '';
};

function composeComplaint(role, title, complaint, workspace, sessionId) {
  const lines = [];
  lines.push('[用户反馈] 对 ' + (role === 'loop' ? 'Loop' : 'Worker') + ' 表现不满（会话「' + (title || '') + '」）：' + (complaint || ''));
  lines.push('需要轮次与工具细节时用 ReadSession 工具读源会话（session="' + (title || '') + '"，offset/count/step/steps/query 可选；query 以 re: 开头按正则检索，按需读取避免浪费 token）。');
  if (sessionId) lines.push('源会话 id：' + sessionId + '（ReadSession 认这个 id）');
  if (workspace) lines.push('来源会话工作区：' + workspace);
  return lines.join('\n');
}

function composeReview(title, workspace, implement, hint) {
  const lines = [];
  lines.push('[审查] 先盘点 Loop 会话「' + (title || '') + '」里的问题与需求，再决定改动。');
  lines.push('来源会话记录：先用 ReadSession 读源会话（session="' + (title || '') + '"，offset/count/step/steps/query 可选）。');
  if (workspace) lines.push('来源会话工作区：' + workspace);
  if (hint) lines.push('用户补充的关注点：' + hint);
  lines.push('汇总两类内容：');
  lines.push('- 避坑经验：来源会话里走过的弯路、被用户纠正的地方、重复出现的失败模式。');
  lines.push('- OpenLoop 各组件的优化点：Core/Service、Worker（A）、Loop（I）、壳（App）、Web 壳与可迭代组件。');
  lines.push('每条写清：现象、复现条件（哪一轮、哪个工具调用）、影响面、证据位置（文件:行号或 trace 路径）。没有证据的、凑数的不提。');
  lines.push(implement
    ? '只写问题与需求，不写解法；盘点完直接按优先级实施，改完跑构建与测试，最后交代改了什么、验证结果。'
    : '这一轮只输出问题与需求清单，不要写解法也不要改代码；等我确认后再实施。');
  return lines.join('\n');
}

function loopAppInstruction(request) {
  return [
    '[LoopApp 生成] 请用 LoopApp 工具生成一个界面：',
    '需求：' + (request || ''),
    '按以下步骤执行：',
    '1. LoopApp(create, "<应用名>") 建目录并复制运行时；',
    '2. WriteFile 写 index.html 与 app.js：index.html 引用 ./runtime/openui.css 与 ./runtime/openui.js，app.js 用 ui.mount 渲染，无构建、无网络依赖；',
    '3. LoopApp(open, "<应用名>") 打开给用户看；',
    '4. 需要调整时改文件后用 LoopApp(reload, "<应用名>") 重新加载，不要用 location.reload()；',
    '5. 页面用 ui.submit 提交，提交后壳会立即收起（无需再调 LoopApp(close)）；不想再让用户看时再 close。',
    '要求：中文文案；视觉遵循 openui 运行时既有样式（page/card/btn/table 等），不要自造一套皮肤。'
  ].join('\n');
}

function puppetNoticeText(sheet, request, target) {
  let action = request || '';
  let args = '';
  const sp = action.search(/[ \t]/);
  if (sp > 0) { args = action.slice(sp + 1).trim(); action = action.slice(0, sp).trim(); }
  const list = (sheet && sheet.actions) || [];
  const hit = list.find(a => (a.name || '').toLowerCase() === action.toLowerCase());
  const instance = (sheet && sheet.instance) || 'MainForm';
  const lines = [];
  lines.push('[PuppetAction] 用户要求直接执行 Puppet action，不要改代码、不要自己发明参数。');
  lines.push('实例：' + instance);
  if (hit) {
    lines.push('Action：' + hit.name);
    lines.push('说明：');
    lines.push(hit.desc || '');
    const params = (hit.parameters || []).slice()
      .sort((x, y) => (x.required ? 0 : 1) - (y.required ? 0 : 1))
      .map(p => p.name + (p.required ? '' : '?'));
    lines.push('参数：' + (params.length ? params.join(', ') : '—'));
    if (hit.risk) lines.push('风险：' + hit.risk);
  } else {
    lines.push('Action：' + action);
    if (list.length) lines.push('（清单里没有这个名字，先用 /puppet 打开右侧清单核对；也可能是可用的别名）');
  }
  if (args) lines.push('用户给的参数（自然语言，自行对应到参数名）：' + args);
  else lines.push('用户没给参数：需要的参数按清单补齐，拿不准就先问，不要猜。');
  lines.push('');
  lines.push('执行方式：调用 Puppet 工具 target=' + target + '、action=invoke、instance=' + instance + '、method=' + action + '、args=[按 A 面位置顺序传参]；args 是 JSON 数组，不要包成对象。');
  lines.push('清单与参数类型：Puppet 工具 target=' + target + '、action=describe、instance=' + instance + '（或右侧「Puppet」页）。');
  lines.push('执行完把结果一句话回报给用户；失败就原文给出错误，不要重试超过两次。');
  return lines.join('\n');
}

function baseName(path) {
  const s = (path || '').replace(/[\\/]+$/, '');
  const name = s.split(/[\\/]/).pop() || s || '—';
  return /^openloop$/i.test(name) ? 'OpenLoop' : name;
}

const stateDot = state => ({
  running: 'var(--ol-accent)', done: 'var(--ol-success)', interrupted: 'var(--ol-error)', idle: 'var(--ol-muted)'
}[state] || 'var(--ol-muted)');

// 状态点：运行中呼吸、正常/中断/空闲取色。还有后台命令或协作会话在等回调（waiting/collab>0）时换成「等待」图标：
// 橙色圆环 + 状态色指针，运行中也照样标出（等回调的是宿主后台命令/协作会话，与这一轮状态无关）。
// 运行中长时间没有真实输出（sleeping）：换 zzZ，橙色系、比等待更重一档，提醒用户查看（宿主随后会断开并继续）。
const Dot = ({ state, waiting, collab, sleeping, tip, purpose, isLoop, isBot }) => {
  const n = Number(waiting) || 0;
  const c = Number(collab) || 0;
  // tip：会话 id，悬停图标时一并显示（状态说明保留在前）
  const withTip = text => [text, tip].filter(Boolean).join('\n');
  if (sleeping && n === 0 && c === 0) {
    return h('span', {
      title: withTip(t('长时间没有输出，宿主将自动断开并继续')),
      style: { display: 'inline-flex', alignItems: 'center', justifyContent: 'center', width: 12, height: 12, marginRight: 6, flex: 'none' }
    },
      h('svg', { width: 12, height: 12, viewBox: '0 0 24 24' },
        h('g', { fill: 'none', stroke: '#e67e22', strokeWidth: 2.2, strokeLinecap: 'round', strokeLinejoin: 'round' },
          h('path', { d: 'M3 6h5.5L3 11.5h5.5' }),
          h('path', { d: 'M10 10h7l-7 7h7' }),
          h('path', { d: 'M17 3h4.5L17 7.5h4.5' }))));
  }
  if (n > 0 || c > 0) {
    return h('span', {
        title: withTip(n > 0 ? tf('后台 {n} 条命令在跑', { n }) : tf('协作 {n} 个会话在跑', { n: c })),
        style: { display: 'inline-flex', alignItems: 'center', justifyContent: 'center', width: 10, height: 10, marginRight: 6, flex: 'none' }
      },
        h('svg', { width: 10, height: 10, viewBox: '0 0 24 24' },
          h('circle', { cx: 12, cy: 12, r: 9, fill: 'none', stroke: '#faad14', strokeWidth: 3 }),
          h('path', { d: 'M12 6v7l5 3', fill: 'none', stroke: stateDot(state), strokeWidth: 3, strokeLinecap: 'round' })));
  }
  const ink = stateDot(state);
  const shape = purpose === 'fork' ? 'fork' : purpose === 'btw' ? 'btw' : isBot ? 'bot' : isLoop ? 'loop' : '';
  if (shape) {
    // 与 WinForms 的 UiIcons.Branch / Btw / Bot / Loop 同形；运行中呼吸、结束/空闲/中断取状态色
    const svg = shape === 'fork'
      ? h('path', { d: 'M4 3h2v18H4zM8 6h2.4c3.1 0 5.2 1.8 5.2 5v2c0 1.7 1 2.8 2.6 2.8H20v2h-1.8c-2.9 0-4.6-1.6-4.6-4.6v-2.2C13.6 8.8 12.4 8 10.4 8H8z' })
      : shape === 'btw'
        ? h('path', { d: 'M4 4h2v6h2.2c2.3 0 3.6 1.3 3.6 3.6V14h2.4c2.1 0 3.6 1.5 3.6 3.6V20h-2v-2.4c0-1.1-.7-1.8-1.8-1.8h-4.2v-2.2c0-1.1-.7-1.8-1.8-1.8H6V20H4z' })
        : shape === 'bot'
          ? h('path', { d: 'M11 2h2v2h2.5A3.5 3.5 0 0119 7.5V9h1a1 1 0 011 1v5a1 1 0 01-1 1h-1v1.5a3.5 3.5 0 01-3.5 3.5h-7A3.5 3.5 0 015 17.5V16H4a1 1 0 01-1-1v-5a1 1 0 011-1h1V7.5A3.5 3.5 0 018.5 4H11zM8.5 6A1.5 1.5 0 007 7.5v10A1.5 1.5 0 008.5 19h7a1.5 1.5 0 001.5-1.5v-10A1.5 1.5 0 0015.5 6zM9 10h2v2H9zm4 0h2v2h-2zM9.5 14h5v1.5h-5z' })
          : h('path', { d: 'M12 2a10 10 0 110 20 10 10 0 010-20zm0 3a7 7 0 100 14 7 7 0 000-14zm0 4a3 3 0 110 6 3 3 0 010-6z' });
    return h('span', {
        className: state === 'running' ? 'ol-dot-running' : undefined,
        title: tip,
        style: { display: 'inline-flex', alignItems: 'center', justifyContent: 'center', width: 12, height: 12, marginRight: 6, flex: 'none' }
      },
      h('svg', { width: 12, height: 12, viewBox: '0 0 24 24' }, h('g', { fill: ink }, svg)));
  }
  return h('span', {
      className: state === 'running' ? 'ol-dot-running' : undefined,
      title: tip,
      style: {
        display: 'inline-block', width: 8, height: 8, borderRadius: 4,
        background: ink, marginRight: 6, flex: 'none'
      }
    });
};

// 后台命令已跑时长：按开始时刻现算（快照只带开始时刻，跨进程也有效）
const elapsedText = b => {
  const ms = b?.startedAtMs > 0 ? Date.now() - b.startedAtMs : (b?.elapsedMs || 0);
  const s = Math.max(0, Math.floor(ms / 1000));
  if (s >= 3600) return tf('{h} 小时 {m} 分', { h: Math.floor(s / 3600), m: Math.floor(s % 3600 / 60) });
  if (s >= 60) return tf('{m} 分 {s} 秒', { m: Math.floor(s / 60), s: s % 60 });
  return tf('{s} 秒', { s });
};

const Muted = ({ children, style }) => h(Text, { type: 'secondary', style: { fontSize: 12, ...style } }, children);

// Puppet 页面截图开关：只有人能勾（Puppet 自己关不掉），放「关于」里随时可达
const PuppetRow = ({ shot, setShot }) => h('div', { style: { display: 'flex', alignItems: 'center', gap: 8, marginTop: 12 } },
  h(Switch, {
    size: 'small', checked: shot,
    onChange: v => {
      setShot(v);
      localStorage.setItem('openloop.shot', v ? '1' : '0');
      message.success(v ? t('已允许 Puppet 截图') : t('已关闭 Puppet 截图'));
    }
  }),
  h(Muted, null, t('允许 Puppet 截图')));

// ---------------- 「改进此页」控件拾取（对齐 WinForms 的 ImprovePick 两段式） ----------------

// 与 WinForms ImprovePick.Enter 同一语义：点「改进此页」进入拾取模式（扳手光标 + 描边高亮 + 说明气泡），
// 再点目标控件落定；拾取中再点同一个按钮 = 改进整页；Esc / 右键 / 切走窗口 = 取消。
// 高亮层与气泡都 pointer-events:none，elementFromPoint 命中不到它们。
const IMPROVE_HINT = '点击要改进的控件；不需要指定控件时，再次点击「改进此页」按钮 = 改进整个页面；Esc 取消';
const WEB_ROOT = 'src/OpenLoop.Assets/wwwroot';
const APP_ROOT = 'src/OpenLoop.App';
const SHARED_ROOT = 'src/OpenLoop.Service / src/OpenLoop.Core';

const improveHeadline = name => !name || !name.trim() ? '改进此页' : '改进此页（' + name.trim() + '）';

// 双端分野：与 WinForms ImprovePick.Scope 的 Web 分支同一口径（通用功能落共用层，纯壳交互分端生效）
const webScope = () => '该控件属 Web 壳（' + WEB_ROOT + '）。'
  + '通用功能（业务逻辑、协议、状态、提示文案、两端行为一致的部分）应落在共用层（' + SHARED_ROOT + '），改完两端同源生效；'
  + '纯壳交互与布局（DOM 结构、React 组件、CSS）只对 Web 端生效；'
  + '若该行为在 WinForms 壳（' + APP_ROOT + '）也有对应实现，需回填另一侧保持一致。';

// 落进改进会话的宿主提示（与 WinForms MainForm.UiImprovePrompt 同口径）：先只读定位输出源码、再等用户提需求
function improvePrompt(page, note) {
  const name = (page && page.name || '').trim() || t('新会话');
  const lines = [
    improveHeadline(name) + '：请先只读定位并输出下面的界面元素对应的源码位置（文件:行号），然后等待用户提出具体的改进需求；定位未完成前不要空回复收尾。',
    '',
    '- 类型：' + ((page && page.kind) || '页'),
    '- 名称：' + name,
    '- 归属：' + ((page && page.owner) || 'Web 壳'),
    '- 界面层次路径：' + ((page && page.path) || '')
  ];
  if (note && note.trim()) lines.push('', '- 说明：' + note.trim());
  lines.push('', '用户接下来会描述对当前区域的改进意见，请逐条答复并落盘。');
  return lines.join('\n');
}

const cssEscape = v => (window.CSS && CSS.escape)
  ? CSS.escape(String(v))
  : String(v).replace(/[^A-Za-z0-9_-]/g, c => '\\' + c);

// 稳定选择器：id 优先（祖先有 id 就到此为止），其次 data-*，再 tag.class，同级并列时补 :nth-of-type
function pickSelector(el) {
  if (!el || el.nodeType !== 1) return '';
  const parts = [];
  for (let cur = el; cur && cur.nodeType === 1 && parts.length < 12; cur = cur.parentElement) {
    if (cur.id) { parts.unshift('#' + cssEscape(cur.id)); break; }
    const tag = cur.tagName.toLowerCase();
    if (tag === 'html' || tag === 'body') { parts.unshift(tag); break; }
    const data = [...cur.attributes].find(a => a.name.startsWith('data-') && a.name.length > 5
      && !a.name.startsWith('data-ol') && a.value && a.value.length <= 48);
    let piece = tag;
    if (data) piece += '[' + data.name + '="' + data.value.replace(/"/g, '\\"') + '"]';
    else {
      const cls = [...cur.classList].find(c => c && c.length <= 40);
      if (cls) piece += '.' + cssEscape(cls);
      const parent = cur.parentElement;
      if (parent) {
        const same = [...parent.children].filter(x => x.tagName === cur.tagName);
        if (same.length > 1) piece += ':nth-of-type(' + (same.indexOf(cur) + 1) + ')';
      }
    }
    parts.unshift(piece);
  }
  return parts.join(' > ');
}

// 命中的控件文本：可见文本优先，空则退回 aria-label / title / placeholder（都压成一行、40 字封顶）
function pickLabel(el) {
  const raw = (el.innerText || '') || el.getAttribute('aria-label') || el.getAttribute('title')
    || el.getAttribute('placeholder') || el.getAttribute('alt') || '';
  const one = String(raw).replace(/\s+/g, ' ').trim();
  return one.length > 40 ? one.slice(0, 40) + '…' : one;
}

// 命中控件的定位指导（用户不必描述控件名，agent 照这段直接落到源码）
function pickNote(el) {
  const tag = el.tagName.toLowerCase();
  const role = el.getAttribute('role') || '';
  const label = pickLabel(el);
  const selector = pickSelector(el);
  const r = el.getBoundingClientRect();
  const bounds = Math.round(r.width) + '×' + Math.round(r.height)
    + ' @ (' + Math.round(r.left) + ', ' + Math.round(r.top) + ')';
  const lines = [
    '用户把「改进此页」切到控件拾取模式后直接点选了这个控件（无需口头描述控件名）：',
    '',
    '- 控件：<' + tag + '>' + (role ? ' · role=' + role : '') + (label ? ' · 文本「' + label + '」' : '')
  ];
  if (selector) lines.push('- DOM 定位：' + selector);
  lines.push(
    '- 视口位置：' + bounds,
    '- 代码线索：' + WEB_ROOT + '/app.js（React 组件渲染）、' + WEB_ROOT + '/style.css（样式类）',
    '',
    '- 端适用范围：' + webScope());
  return lines.join('\n');
}

// 拾取会话：闭包持有状态与监听器（监听器注册在 document 上，不能靠 this）
function createImprovePick() {
  let live = false;
  let page = null, done = null, after = null;
  let box = null, tag = null, bubble = null;

  const clear = () => {
    document.body.classList.remove('ol-picking');
    [box, tag, bubble].forEach(n => n && n.remove());
    box = tag = bubble = null;
    document.removeEventListener('mousemove', move, true);
    document.removeEventListener('mousedown', down, true);
    document.removeEventListener('click', click, true);
    document.removeEventListener('contextmenu', ctx, true);
    document.removeEventListener('keydown', key, true);
    window.removeEventListener('blur', blur);
  };

  function cancel() {
    if (!live) return;
    live = false;
    clear();
    const cb = after;
    page = done = after = null;
    if (cb) cb();
  }

  function enter(target, onPick, onStop) {
    if (live) cancel();
    page = target;
    done = onPick;
    after = onStop || null;
    live = true;
    document.body.classList.add('ol-picking');
    const mk = cls => {
      const d = document.createElement('div');
      d.className = cls;
      d.style.display = 'none';
      document.body.appendChild(d);
      return d;
    };
    box = mk('ol-pick-hl');
    tag = mk('ol-pick-tag');
    bubble = mk('ol-pick-bubble');
    bubble.textContent = t(IMPROVE_HINT);
    bubble.style.display = 'block';
    document.addEventListener('mousemove', move, true);
    document.addEventListener('mousedown', down, true);
    document.addEventListener('click', click, true);
    document.addEventListener('contextmenu', ctx, true);
    document.addEventListener('keydown', key, true);
    window.addEventListener('blur', blur);
  }

  // 鼠标划过：用命中的元素矩形摆高亮框，左上角标签显示 tag · 文本
  function move(e) {
    if (!live || !box) return;
    const el = document.elementFromPoint(e.clientX, e.clientY);
    if (!el || el === box || el === tag || el === bubble) {
      box.style.display = 'none';
      tag.style.display = 'none';
      return;
    }
    const r = el.getBoundingClientRect();
    box.style.display = 'block';
    box.style.left = r.left + 'px';
    box.style.top = r.top + 'px';
    box.style.width = r.width + 'px';
    box.style.height = r.height + 'px';
    const label = pickLabel(el);
    tag.textContent = el.tagName.toLowerCase() + (label ? ' · ' + label : '');
    tag.style.display = 'block';
    tag.style.left = Math.max(2, r.left) + 'px';
    tag.style.top = Math.max(2, r.top - 20) + 'px';
  }

  // 先吞掉 mousedown：antd 的按钮/下拉来不及响应这次点击，落定只走拾取层
  function down(e) {
    if (!live) return;
    e.preventDefault();
    e.stopPropagation();
  }

  function click(e) {
    if (!live) return;
    e.preventDefault();
    e.stopPropagation();
    const el = document.elementFromPoint(e.clientX, e.clientY);
    const p = page;
    const cb = done;
    // 再点「改进此页」按钮 = 改进整个页面（不进拾取）
    if (el && el.closest && el.closest('[data-ol-improve]')) {
      cancel();
      if (cb) cb(p, '');
      return;
    }
    if (!el) { cancel(); return; }
    const note = pickNote(el);
    cancel();
    if (cb) cb(p, note);
  }

  function ctx(e) {
    if (!live) return;
    e.preventDefault();
    e.stopPropagation();
    cancel();
  }

  function key(e) {
    if (!live || e.key !== 'Escape') return;
    e.preventDefault();
    e.stopPropagation();
    cancel();
  }

  function blur() { if (live) cancel(); }

  return {
    get live() { return live; },
    enter,
    cancel,
    // 拾取中再点入口按钮：停掉拾取，返回那次拾取针对的页面对象
    wholePage() { const p = page; cancel(); return p; }
  };
}

const ImprovePick = createImprovePick();

// ---------------- 顶栏 ----------------

// 与 WinForms UiIcons 同一套矢量图标，避免 emoji 在深浅主题下颜色/字形漂移。
const ICON_SVG = {
  menu: "<path fill='currentColor' d='M3 5h18v2H3zM3 11h18v2H3zM3 17h18v2H3z'/>",
  plus: "<path fill='currentColor' d='M11 4h2v7h7v2h-7v7h-2v-7H4v-2h7z'/>",
  trash: "<path fill='currentColor' d='M9 3h6l1 2h4v2H4V5h4zM6 8h12l-1 12a1 1 0 01-1 1H8a1 1 0 01-1-1zm3 2v9h2v-9zm4 0v9h2v-9z'/>",
  search: "<path fill='currentColor' d='M10 3a7 7 0 015.6 11.2l5.6 5.6-1.4 1.4-5.6-5.6A7 7 0 1110 3zm0 2a5 5 0 100 10 5 5 0 000-10z'/>",
  fulltext: "<g fill='none' stroke='currentColor' stroke-width='1.8' stroke-linecap='round'><circle cx='9.6' cy='8' r='4.4'/><path d='M12.9 11.3L16 14.4'/><path d='M3.4 16h10.2M3.4 18.6h10.2M3.4 21.2h6.4'/></g>",
  folder: "<path fill='currentColor' d='M3 6a2 2 0 012-2h5l2 2h7a2 2 0 012 2v10a2 2 0 01-2 2H5a2 2 0 01-2-2z'/>",
  list: "<path fill='currentColor' d='M4 5h3v3H4zM9 5h11v3H9zM4 10.5h3v3H4zM9 10.5h11v3H9zM4 16h3v3H4zM9 16h11v3H9z'/>",
  edit: "<path fill='currentColor' d='M4 20h4l10.5-10.5-4-4L4 16v4zm12.7-12.7l1.6-1.6a1 1 0 000-1.4l-2.6-2.6a1 1 0 00-1.4 0l-1.6 1.6z'/>",
  bell: "<path fill='currentColor' d='M12 2a6 6 0 016 6v3.5l1.8 3.6a1 1 0 01-.9 1.4H5.1a1 1 0 01-.9-1.4L6 11.5V8a6 6 0 016-6zm-3 16h6a3 3 0 01-6 0z'/>",
  settings: "<path fill='currentColor' d='M3 5h18v2H3zM3 17h18v2H3z'/><circle fill='currentColor' cx='8' cy='6' r='3'/><circle fill='currentColor' cx='16' cy='18' r='3'/>",
  improve: "<path fill='currentColor' d='M4 18.5l.8-3.2L14.2 5.9a1.4 1.4 0 012 2L6.8 17.3z'/><path fill='currentColor' d='M4 21h16v1.6H4zM15.6 4.7l1.4-1.4a1.5 1.5 0 012.1 0l1.6 1.6a1.5 1.5 0 010 2.1l-1.4 1.4z'/>",
  close: "<path fill='currentColor' d='M6.4 5L12 10.6 17.6 5 19 6.4 13.4 12 19 17.6 17.6 19 12 13.4 6.4 19 5 17.6 10.6 12 5 6.4z'/>",
  refresh: "<path fill='currentColor' d='M12 5a7 7 0 016.7 5H21l-3.5 4L14 10h2.4A5 5 0 007 12H5a7 7 0 017-7zm-6.7 9H3l3.5-4L10 14H7.6A5 5 0 0017 12h2a7 7 0 01-13.7 2z'/>",
  panelopen: "<path fill='currentColor' d='M14.4 5L16 6.6 10.6 12 16 17.4 14.4 19 7.4 12z'/>",
  panelclose: "<path fill='currentColor' d='M9.6 5L8 6.6 13.4 12 8 17.4 9.6 19 16.6 12z'/>",
  attach: "<path fill='currentColor' d='M16.5 6.5l-7.8 7.8a2.5 2.5 0 003.5 3.5l8-8a4.5 4.5 0 00-6.4-6.4l-8.3 8.3a6.5 6.5 0 009.2 9.2l6.6-6.6-1.4-1.4-6.6 6.6a4.5 4.5 0 01-6.4-6.4l8.3-8.3a2.5 2.5 0 013.5 3.5l-8 8a.5.5 0 01-.7-.7l7.8-7.8-1.3-1.3z'/>",
  loop: "<path fill='currentColor' d='M12 2a10 10 0 110 20 10 10 0 010-20zm0 3a7 7 0 100 14 7 7 0 000-14zm0 4a3 3 0 110 6 3 3 0 010-6z'/>",
  theme: "<path fill='currentColor' d='M12 3a9 9 0 000 18c1.1 0 2-.9 2-2 0-.5-.2-.9-.5-1.3-.3-.4-.5-.8-.5-1.2 0-1.1.9-2 2-2h1.5A4.5 4.5 0 0021 10c0-3.9-4-7-9-7zM7.5 12a1.5 1.5 0 110-3 1.5 1.5 0 010 3zm3-4a1.5 1.5 0 110-3 1.5 1.5 0 010 3zm5 0a1.5 1.5 0 110-3 1.5 1.5 0 010 3z'/>",
  language: "<g fill='none' stroke='currentColor' stroke-width='1.8'><circle cx='12' cy='12' r='9'/><ellipse cx='12' cy='12' rx='4' ry='9'/><path d='M3 12h18M4.5 7h15M4.5 17h15'/></g>",
  info: "<path fill='currentColor' d='M12 2a10 10 0 110 20 10 10 0 010-20zm0 2a8 8 0 100 16 8 8 0 000-16zm-1 5h2v2h-2zm0 3h2v6h-2z'/>",
  save: "<path fill='currentColor' d='M5 3h11l4 4v14H4V3zm2 2v5h8V5zm5 8a3.5 3.5 0 100 7 3.5 3.5 0 000-7zm0 2a1.5 1.5 0 110 3 1.5 1.5 0 010-3z'/>",
  eye: "<path fill='currentColor' d='M12 5c5 0 9 4.2 10 7-1 2.8-5 7-10 7S3 14.8 2 12c1-2.8 5-7 10-7zm0 2.5A4.5 4.5 0 1012 16.5 4.5 4.5 0 0012 7.5zm0 2A2.5 2.5 0 1112 14.5 2.5 2.5 0 0012 9.5z'/>",
  undock: "<path fill='currentColor' d='M14 3h7v7h-2V6.4l-7.3 7.3-1.4-1.4L17.6 5H14zM5 5h5v2H7v10h10v-3h2v5H5z'/>",
  clock: "<path fill='currentColor' d='M12 2a10 10 0 110 20 10 10 0 010-20zm1 5h-2v6l5 3 1-1.7-4-2.3z'/>",
  warn: "<path fill='currentColor' d='M12 2L1 21h22zm-1 6h2v7h-2zm0 9h2v2h-2z'/>",
  send: "<path fill='currentColor' d='M3 20.5l18-8.5L3 3.5v6.2L15 12 3 14.3z'/>",
  stop: "<rect fill='currentColor' x='6' y='6' width='12' height='12' rx='2'/>",
  model: "<path fill='currentColor' d='M8 3h2v3h4V3h2v3h3v3h3v2h-3v4h3v2h-3v3h-3v3h-2v-3h-4v3H8v-3H5v-3H2v-2h3v-4H2V9h3V6h3zm0 6v8h8V9z'/>",
  effort: "<path fill='currentColor' d='M13 2L4 14h6l-1 8 9-12h-6z'/>",
  image: "<path fill='currentColor' d='M5 4h14a2 2 0 012 2v12a2 2 0 01-2 2H5a2 2 0 0 1-2-2V6a2 2 0 012-2zm0 2v9.6l4.2-4.2 3.3 3.3 3.1-4.1L19 14V6z'/><circle fill='currentColor' cx='15.5' cy='9' r='1.5'/>"
};
function Icon({ name, size = 16, color = 'currentColor', style }) {
  return h('span', {
    style: { display: 'inline-flex', alignItems: 'center', justifyContent: 'center', width: size, height: size, color, flex: 'none', ...style },
    dangerouslySetInnerHTML: { __html: "<svg width='" + size + "' height='" + size + "' viewBox='0 0 24 24'>" + (ICON_SVG[name] || '') + "</svg>" }
  });
}

function TopBar({ menu, onSettings, onNotifications, onImprove, picking }) {
  const topBtn = (content, props) => h(Button, {
    type: 'text', style: { width: 38, height: 34, borderRadius: 8, padding: 0 }, ...props
  }, content);
  return h('div', {
    style: {
      height: 54, flex: 'none', display: 'flex', alignItems: 'center', gap: 10,
      padding: '0 10px', background: 'var(--ol-surface)', borderBottom: '1px solid var(--ol-border)'
    }
  },
    h(Dropdown, { menu, trigger: ['click'] },
      topBtn(h(Icon, { name: 'menu', size: 18, color: 'var(--ol-text)' }))),
    h('div', { style: { display: 'flex', alignItems: 'baseline', gap: 10, minWidth: 0 } },
      h('span', { style: { fontSize: 17, fontWeight: 700 } }, 'OpenLoop'),
      h('span', { style: { fontSize: 12, color: 'var(--ol-muted)' } }, t('一个可自我迭代的开放式Harness'))),
    h('div', { style: { flex: 1 } }),
    h(Tooltip, { title: t('通知记录') },
      topBtn(h(Icon, { name: 'bell', size: 17, color: 'var(--ol-text)' }), { onClick: onNotifications })),
    h(Tooltip, { title: t('设置') },
      topBtn(h(Icon, { name: 'settings', size: 17, color: 'var(--ol-text)' }), { onClick: onSettings })),
    onImprove
      ? h(Tooltip, { title: t('改进此页（点目标控件；再点本按钮 = 改进整页）') },
          topBtn(h(Icon, { name: 'improve', size: 17, color: picking ? '#fff' : 'var(--ol-muted)' }), {
            // data-ol-improve：拾取模式下靠它认出「再点同一个按钮 = 改进整页」
            'data-ol-improve': '1',
            type: picking ? 'primary' : 'text',
            style: { width: 38, height: 34, borderRadius: 8, padding: 0 },
            onClick: onImprove
          }))
      : null);
}

// 通知记录：包一层 antd message，弹过的通知留档，顶栏铃铛随时回看。
// 来源会话由会话页挂载时登记（其它页面留空），回看时才知道通知来自哪个会话。
const notifyLog = [];
let notifyOrigin = { id: '', title: '' };
const messageRaw = {};
message.config({ top: 16 });
// origin 显式给来源会话（别的标签页在等确认时用），省略就按当前会话
const notify = (kind, args, origin, duration) => {
  const from = origin || notifyOrigin;
  const text = typeof args === 'string' ? args : args?.content ?? '';
  notifyLog.push({ at: new Date(), kind, text: String(text), session: from.id || '', source: from.title || '' });
  if (notifyLog.length > 500) notifyLog.splice(0, notifyLog.length - 500);
  // 通知带上会话标题，多会话并发时能看出是哪一条（与 WinForms 壳同口径）
  const shown = from.title && text ? from.title + ' · ' + text : text;
  return messageRaw[kind](typeof args === 'string' ? shown : { ...args, content: shown }, duration);
};
['info', 'success', 'warning', 'error'].forEach(kind => {
  messageRaw[kind] = message[kind].bind(message);
  message[kind] = (args, duration) => notify(kind, args, null, duration);
});

// ---------------- 会话列表（Tab0） ----------------

// 左侧固定入口的筛选哨兵：与 WinForms SessionOverview 的 LoopTag / PuppetTag 同语义
const LOOP_TAG = '\u0001loop';
const PUPPET_TAG = '\u0001puppet';

function sessionDisplayTitle(s, loop = false) {
  const folder = baseName(s.workspace || '');
  const shown = /^openloop$/i.test(folder) ? 'OpenLoop' : folder;
  const body = (s.title || (loop ? s.model : '') || '').trim();
  if (loop) return [t('Loop'), shown, body].filter(Boolean).join(' · ') || s.id;
  return [shown, body].filter(Boolean).join(' · ') || t('新会话');
}
function fmtStarted(value) {
  if (!value) return '';
  const d = new Date(value);
  if (isNaN(d.getTime())) return '';
  const p = n => String(n).padStart(2, '0');
  return p(d.getMonth() + 1) + '-' + p(d.getDate()) + ' ' + p(d.getHours()) + ':' + p(d.getMinutes());
}
const AVATAR_COLORS = ['#5B7C99', '#6E9A7A', '#C08A5E', '#5E8C8A', '#85749E', '#B0738B', '#6E80A8', '#A8894F'];
function projectColor(seed) {
  let hash = 17;
  for (const c of String(seed || '').toLowerCase()) hash = (Math.imul(hash, 31) + c.charCodeAt(0)) | 0;
  return AVATAR_COLORS[Math.abs(hash) % AVATAR_COLORS.length];
}
const StepUp = () => h('span', { style: { fontSize: 9, lineHeight: 1, color: 'var(--ol-muted)', marginLeft: 4 } }, '▲');

function OverviewPage({ sessions, loopSessions = [], puppetSessions = [], project, setProject,
  onOpen, onOpenLoop, onOpenPuppet, onNew, onNewLoop, onDelete, onImprove, picking, caps, onOpenLoopPage, onOpenLedger }) {
  const [q, setQ] = useState('');
  const [picked, setPicked] = useState([]);
  const [fullText, setFullText] = useState(false);
  const [sort, setSort] = useState({ key: '', desc: false });
  const toggleSort = key => setSort(prev =>
    prev.key !== key ? { key, desc: false }
      : !prev.desc ? { key, desc: true }
        : { key: '', desc: false });
  const sortMark = key => sort.key !== key ? h('span', { style: { fontSize: 9, lineHeight: 1, color: 'var(--ol-muted)', marginLeft: 4, opacity: .7 } }, '⇅')
    : h('span', { style: { fontSize: 9, lineHeight: 1, color: 'var(--ol-accent)', marginLeft: 4 } }, sort.desc ? '▼' : '▲');
  const isLoop = project === LOOP_TAG;
  const isPuppet = project === PUPPET_TAG;
  const puppetLive = useRef(new Set());
  useEffect(() => {
    (puppetSessions || []).forEach(s => { if (s.live) puppetLive.current.add(s.workspace || s.host); });
  }, [puppetSessions]);

  const projects = useMemo(() => {
    const map = new Map();
    for (const s of sessions) {
      const ws = s.workspace || '';
      const p = map.get(ws) || { ws, name: baseName(ws), count: 0 };
      p.count++;
      map.set(ws, p);
    }
    return [...map.values()].sort((a, b) => a.name.localeCompare(b.name));
  }, [sessions]);

  useEffect(() => {
    if (project == null && projects.length) setProject(projects[0].ws);
  }, [project, projects]);

  const rows = useMemo(() => {
    const key = q.trim().toLowerCase();
    let found;
    if (isPuppet) {
      found = (puppetSessions || []).map(s => {
        const rawTitle = s.lastText || s.title || s.host || '—';
        return {
          id: 'puppet:' + (s.workspace || '') + '|' + (s.host || ''),
          host: s.host || '', workspace: s.workspace || '', agent: s.workspace || '',
          title: rawTitle,
          state: s.live ? 'running' : (puppetLive.current.has(s.workspace || s.host) ? 'done' : 'idle'),
          purpose: s.title || '', isPuppet: true,
          lastActiveAt: s.lastAt || '',
          steps: Number(s.sessionCount) || 0
        };
      }).filter(s => !key || (s.title || '').toLowerCase().includes(key)
        || (s.host || '').toLowerCase().includes(key) || (s.workspace || '').toLowerCase().includes(key));
    } else if (isLoop) {
      found = (loopSessions || []).map(s => ({
        ...s, loop: true,
        title: s.title || s.model || s.id,
        displayTitle: sessionDisplayTitle({ ...s, title: s.title || s.model || '' }, true),
        workspace: s.workspace || '',
        state: s.state || 'idle',
        lastActiveAt: s.lastActiveAt || s.updatedAt || s.lastAt || '',
        steps: Number(s.steps) || 0
      })).filter(s => !key || (s.displayTitle || '').toLowerCase().includes(key)
        || (s.id || '').toLowerCase().includes(key) || (s.workspace || '').toLowerCase().includes(key));
    } else {
      found = sessions.filter(s =>
        (project == null || (s.workspace || '') === project) &&
        (!key || sessionDisplayTitle(s).toLowerCase().includes(key) || (s.id || '').toLowerCase().includes(key)))
        .map(s => ({
          ...s,
          displayTitle: sessionDisplayTitle(s),
          lastActiveAt: s.lastActiveAt || '',
          steps: Number(s.steps) || 0
        }));
    }
    const val = {
      title: s => s.displayTitle || s.title || '',
      state: s => (s.state || 'idle') + (s.waiting > 0 ? ' w' + s.waiting : '') + (s.collabWaiting > 0 ? ' c' + s.collabWaiting : ''),
      started: s => String(s.lastActiveAt || ''),
      steps: s => Number(s.steps) || 0
    }[sort.key];
    const time = s => { const n = Date.parse(s.lastActiveAt || ''); return isNaN(n) ? 0 : n; };
    return [...found].sort((a, b) => {
      let c;
      if (sort.key === 'started') c = time(a) - time(b);
      else if (sort.key === 'steps') c = (Number(a.steps) || 0) - (Number(b.steps) || 0);
      else if (!sort.key) c = time(a) - time(b);
      else c = String(val(a)).localeCompare(String(val(b)), undefined, { numeric: true, sensitivity: 'base' });
      return (sort.key && sort.desc) || (!sort.key) ? -c : c;
    });
  }, [sessions, loopSessions, puppetSessions, project, q, sort, isLoop, isPuppet]);

  const allPicked = rows.length > 0 && rows.every(r => picked.includes(r.id));
  const somePicked = picked.length > 0 && !allPicked;
  const toggle = id => setPicked(p => p.includes(id) ? p.filter(x => x !== id) : [...p, id]);

  const removePicked = async () => {
    for (const id of picked) {
      const row = rows.find(r => r.id === id);
      if (row?.isPuppet) continue;
      if (row?.loop) await onDelete(id, 'loop');
      else await onDelete(id);
    }
    setPicked([]);
  };
  const removeProject = async () => {
    if (!project || isLoop || isPuppet) return;
    for (const s of sessions.filter(x => (x.workspace || '') === project)) await onDelete(s.id);
  };
  const openPath = p => post('/api/open-path', { path: p }).catch(e => message.error(t('打开路径失败：') + e.message));
  const removeProjectOf = ws => {
    if (!ws) return;
    const n = sessions.filter(x => (x.workspace || '') === ws).length;
    Modal.confirm({
      title: tf('移除项目“{name}”？', { name: baseName(ws) }),
      content: n ? tf('该项目下 {n} 个会话及其对话记录会一并删除，不能恢复。', { n }) : '',
      okText: t('删除'), cancelText: t('取消'), okButtonProps: { danger: true },
      onOk: async () => {
        for (const x of sessions.filter(y => (y.workspace || '') === ws)) await onDelete(x.id);
        if (project === ws) setProject('');
      }
    });
  };
  const projectRow = p => h('div', {
    key: p.ws || '∅',
    className: 'ol-item ol-project' + (project === p.ws ? ' active' : ''),
    onClick: () => setProject(p.ws),
    title: p.ws || t('（空工作区）')
  },
    h('span', { className: 'ol-avatar', style: { background: projectColor(p.ws) } }, (p.name || '?').slice(0, 1).toUpperCase()),
    h('span', { style: { flex: 1, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } }, p.name));
  const projectMenu = p => ({
    items: [
      { key: 'openactive', label: t('打开活动会话') },
      { key: 'iterate', label: t('迭代') },
      { type: 'divider' },
      { key: 'openpath', label: t('打开路径'), disabled: !p.ws },
      { key: 'copypath', label: t('复制路径'), disabled: !p.ws },
      { type: 'divider' },
      { key: 'new', label: t('新建会话') },
      { type: 'divider' },
      { key: 'ledger', label: t('记忆账本'), disabled: !p.ws },
      { type: 'divider' },
      { key: 'remove', label: t('删除项目'), danger: true, disabled: !p.ws }
    ],
    onClick: ({ key }) => {
      if (key === 'openactive') {
        const running = sessions.filter(x => (x.workspace || '') === p.ws && x.state === 'running');
        setProject(p.ws);
        running.forEach(x => onOpen(x.id));
      } else if (key === 'iterate') {
        onOpenLoopPage && onOpenLoopPage();
      } else if (key === 'openpath') openPath(p.ws);
      else if (key === 'copypath') { navigator.clipboard?.writeText(p.ws || ''); message.success(t('已复制')); }
      else if (key === 'new') onNew(p.ws);
      else if (key === 'ledger') onOpenLedger && onOpenLedger(p.ws, 'unknown');
      else if (key === 'remove') removeProjectOf(p.ws);
    }
  });
  const loopMenu = {
    items: [
      { key: 'openactive', label: t('打开活动会话') },
      { type: 'divider' },
      { key: 'iterate', label: t('迭代') },
      { key: 'ledger', label: t('记忆账本') }
    ],
    onClick: ({ key }) => {
      if (key === 'openactive') {
        setProject(LOOP_TAG);
        loopSessions.filter(x => x.state === 'running').forEach(x => onOpen(x.id));
      } else if (key === 'iterate') onOpenLoopPage && onOpenLoopPage();
      else if (key === 'ledger') onOpenLedger && onOpenLedger(caps?.workspace || '', 'unknown');
    }
  };

  const pathText = isLoop
    ? t('Loop 会话（全部项目）· 关于OpenLoop自身迭代和演进的所有会话')
    : isPuppet
      ? t('Puppet 是 OpenLoop 各组件内嵌自调试机制。OpenLoop 的主驱动服务：A(Worker) 和 I(Loop) 两个实例各有一个 Puppet 实例，均允许 Agent 连接交流。Puppet 留言板分两块：Worker 会话登记在 @A、Loop 会话登记在 @I，同工作区的会话互相可见；私信只有发送方与目标可见。没有主 Agent 驱动')
      : (project || t('全部项目'));
  const iconBtn = (name, title, props = {}, color = 'var(--ol-muted)') => h(Tooltip, { title },
    h(Button, {
      type: 'text', style: { width: 38, height: 38, padding: 0, borderRadius: 8 }, ...props
    }, h(Icon, { name, size: 17, color })));

  return h('div', { style: { display: 'flex', height: '100%', minHeight: 0, background: 'var(--ol-page)' } },
    h('div', {
      style: {
        width: 300, flex: 'none', background: 'var(--ol-surface)',
        padding: '12px 10px 10px', display: 'flex', flexDirection: 'column', minHeight: 0, boxSizing: 'border-box'
      }
    },
      h('div', { style: { height: 36, flex: 'none', display: 'flex', alignItems: 'center' } },
        h('span', { style: { flex: 1, marginLeft: 6, fontSize: 13, fontWeight: 700, color: 'var(--ol-muted)' } }, t('工作区')),
        iconBtn('plus', t('新建会话'), { onClick: () => onNew('') }, 'var(--ol-text)'),
        project && !isLoop && !isPuppet
          ? h(Popconfirm, {
              title: tf('移除项目“{name}”？', { name: baseName(project) }),
              description: sessions.some(s => (s.workspace || '') === project)
                ? tf('该项目下 {n} 个会话及其对话记录会一并删除，不能恢复。', { n: sessions.filter(s => (s.workspace || '') === project).length })
                : '',
              okText: t('删除'), cancelText: t('取消'), okButtonProps: { danger: true },
              onConfirm: removeProject
            }, iconBtn('trash', t('删除项目'), { onClick: e => e.preventDefault() }))
          : iconBtn('trash', t('删除项目'), { disabled: true }, 'var(--ol-muted)')),
      h('div', { className: 'ol-scroll', style: { flex: 1, minHeight: 0, paddingTop: 6 } },
        projects.map(p => {
          const row = projectRow(p);
          return (p.ws && p.ws !== LOOP_TAG && p.ws !== PUPPET_TAG)
            ? h(Dropdown, { key: p.ws, trigger: ['contextMenu'], menu: projectMenu(p) }, row)
            : row;
        })),
      h('div', { style: { flex: 'none', display: 'flex', flexDirection: 'column', gap: 2, paddingTop: 4 } },
        h(Dropdown, { trigger: ['contextMenu'], menu: loopMenu },
          h(Button, {
            block: true, type: 'text', className: 'ol-foot-btn',
            title: t('打开 [Loop] 页：全部项目中关于 OpenLoop 自身迭代与演进的 Loop 会话（右键：打开活动会话 / 迭代 / 记忆账本）'),
            style: { height: 34, padding: '0 12px', justifyContent: 'flex-start', textAlign: 'left', color: 'var(--ol-muted)' },
            onClick: () => setProject(LOOP_TAG)
          }, h('span', { style: { display: 'inline-flex', alignItems: 'center', gap: 8 } },
            h('span', { style: { width: 8, height: 8, borderRadius: '50%', background: 'var(--ol-loop)', flex: 'none' } }), '[Loop]'))),
        h(Button, {
          block: true, type: 'text', className: 'ol-foot-btn',
          title: t('打开 [Puppet] 页：各工作区的 Puppet 留言板，A(Worker) 与 I(Loop) 的 agent 在这里交流'),
          style: { height: 34, padding: '0 12px', justifyContent: 'flex-start', textAlign: 'left', color: 'var(--ol-muted)' },
          onClick: () => setProject(PUPPET_TAG)
        }, h('span', { style: { display: 'inline-flex', alignItems: 'center', gap: 8 } },
          h('span', { style: { width: 8, height: 8, borderRadius: '50%', background: 'var(--ol-puppet)', flex: 'none' } }), '[Puppet]')))),

    h('div', { style: { flex: 1, minWidth: 0, display: 'flex', flexDirection: 'column', minHeight: 0, padding: '14px 16px 0 24px' } },
      h('div', { style: { height: 56, flex: 'none', display: 'flex', alignItems: 'center', gap: 8, marginBottom: 8 } },
        h(Input, {
          value: q, onChange: e => { setQ(e.target.value); if (!e.target.value) setFullText(false); },
          placeholder: t('搜索会话'),
          prefix: h(Icon, { name: 'search', size: 15, color: 'var(--ol-muted)' }),
          style: { flex: 1, height: 38, borderRadius: 8 }
        }),
        h('span', { style: { width: 38, height: 38, flex: 'none', display: 'inline-flex' } },
          fullText ? iconBtn('close', t('清除搜索'), { onClick: () => { setQ(''); setFullText(false); } }) : null),
        iconBtn('fulltext', t('全文搜索'), {
          onClick: () => { if (!q.trim()) return; setFullText(true); message.info(t('Web 壳暂不支持全文搜索')); }
        }, fullText ? 'var(--ol-accent)' : 'var(--ol-muted)'),
        h(Popconfirm, {
          title: t('删除选中的 ') + picked.length + t(' 个会话？'),
          description: t('对话历史会一起删除，不可恢复。'),
          okText: t('删除'), cancelText: t('取消'), okButtonProps: { danger: true },
          onConfirm: removePicked,
          disabled: isPuppet || !picked.length
        }, h(Button, {
          type: 'text', disabled: isPuppet,
          style: { width: 110, height: 38, padding: 0, borderRadius: 8, color: 'var(--ol-error)' },
          onClick: () => { if (!picked.length) return; }
        }, h('span', { style: { display: 'inline-flex', alignItems: 'center', gap: 6 } },
          h(Icon, { name: 'trash', size: 15, color: isPuppet ? 'var(--ol-muted)' : 'var(--ol-error)' }), t('删除选中')))),
        h(Button, {
          type: 'primary', disabled: isPuppet || (!isLoop && !project),
          style: { width: 130, height: 38, padding: 0, borderRadius: 8 },
          onClick: isLoop ? onNewLoop : () => onNew()
        }, h('span', { style: { display: 'inline-flex', alignItems: 'center', gap: 6 } },
          h(Icon, { name: 'edit', size: 15, color: '#fff' }), t('新建会话'))),
        onImprove ? h(Tooltip, { title: t('改进此页') },
          h(Button, {
            type: picking ? 'primary' : 'text', 'data-ol-improve': '1',
            style: { width: 38, height: 38, padding: 0, borderRadius: 8 },
            onClick: onImprove
          }, h(Icon, { name: 'improve', size: 17, color: picking ? '#fff' : 'var(--ol-muted)' }))) : null),
      h('div', { style: { height: 26, flex: 'none', display: 'flex', alignItems: 'center', gap: 6, marginBottom: 8, minWidth: 0 } },
        h('span', { style: { display: 'inline-flex', alignItems: 'center', justifyContent: 'center', width: 26, height: 26, flex: 'none', opacity: isLoop || isPuppet ? .4 : 1 } },
          h(Icon, { name: 'folder', size: 16, color: 'var(--ol-muted)' })),
        h('span', { title: pathText, style: { flex: 1, minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap', fontSize: 12, color: 'var(--ol-muted)' } }, pathText),
        (project && project !== LOOP_TAG && project !== PUPPET_TAG)
          ? h(Tooltip, { title: t('打开路径') },
            h(Button, {
              type: 'text', style: { width: 28, height: 26, padding: 0, flex: 'none', borderRadius: 6 },
              onClick: () => openPath(project)
            }, h(Icon, { name: 'folder', size: 14, color: 'var(--ol-muted)' }))) : null),
      h('div', { className: 'ol-scroll', style: { flex: 1, minHeight: 0 } },
        rows.length === 0
          ? h(Empty, { image: Empty.PRESENTED_IMAGE_SIMPLE, description: t('暂无会话') })
          : h('div', { className: 'ol-table ol-table-flat' },
            h('div', { className: 'ol-thead' },
              h('span', { style: { width: 22, flex: 'none', display: 'inline-flex' } },
                h('input', {
                  type: 'checkbox', checked: allPicked, disabled: isPuppet,
                  ref: el => { if (el) el.indeterminate = somePicked; },
                  onChange: () => setPicked(allPicked ? [] : rows.map(r => r.id))
                })),
              h('span', { className: 'ol-sortable ol-col-state', onClick: () => toggleSort('state') }, t('状态'), sortMark('state')),
              h('span', { className: 'ol-sortable ol-col-title', onClick: () => toggleSort('title') }, t('会话'), sortMark('title')),
              h('span', { className: 'ol-sortable ol-col-started', onClick: () => toggleSort('started') }, t('活动时间'), sortMark('started')),
              h('span', { className: 'ol-sortable ol-col-steps', onClick: () => toggleSort('steps') }, t('步数'), sortMark('steps'))),
            rows.map(s => h('div', {
              key: s.id, className: 'ol-trow',
              onClick: e => {
                if (e.ctrlKey || e.shiftKey || e.metaKey) return;
                s.isPuppet ? onOpenPuppet(s.host, s.agent) : s.loop ? onOpenLoop(s.id) : onOpen(s.id);
              }
            },
              h('span', { style: { width: 22, flex: 'none', display: 'inline-flex', alignItems: 'center' }, onClick: e => e.stopPropagation() },
                h('input', { type: 'checkbox', checked: picked.includes(s.id), disabled: isPuppet, onChange: () => toggle(s.id) })),
              h('span', { className: 'ol-col-state', style: { display: 'flex', alignItems: 'center' } },
                h(Dot, { state: s.state, waiting: s.waiting, collab: s.collabWaiting, sleeping: s.sleeping, tip: s.id,
                  purpose: s.purpose, isLoop: !!s.loop, isBot: s.mode === 'bot' })),
              h('span', { className: 'ol-col-title', style: { minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap', color: s.isPuppet ? 'var(--ol-puppet)' : undefined } },
                s.displayTitle || s.title || baseName(s.workspace) || s.id),
              h('span', { className: 'ol-col-started' }, fmtStarted(s.lastActiveAt) || '—'),
              h('span', { className: 'ol-col-steps' }, (Number(s.steps) || 0) > 0 ? String(s.steps) : '—')))))));
}

// ---------------- 表格视图 / 平铺视图（与 WinForms 的 SessionGrid / TiledView 同一口径） ----------------

// 状态列文字：睡眠 > 后台/协作等待 > 会话状态（与 SessionGrid.Badge 同一优先级）
const rowStateText = row => row.sleeping ? t('睡眠')
  : row.waiting > 0 ? (row.state === 'running' ? t('运行中 · 后台 ') : t('等待 ')) + row.waiting
    : row.collabWaiting > 0 ? (row.state === 'running' ? t('运行中 · 协作 ') : t('协作 ')) + row.collabWaiting
      : stateText(row.state);

function stateText(state) {
  return state === 'running' ? t('运行中') : state === 'waiting' ? t('等待回调')
    : state === 'done' ? t('已结束') : state === 'interrupted' ? t('已中断') : t('空闲');
}

// 状态排序次序：运行中 → 睡眠 → 等待 → 空闲 → 已结束 → 已中断（与 SessionGrid.StateRank 一致）
const stateRank = row => row.sleeping ? 1 : ({ running: 0, waiting: 2, idle: 3, done: 4, interrupted: 5 }[row.state] ?? 6);
const contextPct = row => row.contextLimit > 0 && row.contextTokens != null
  ? Math.min(999, Math.round(row.contextTokens * 100 / row.contextLimit)) : 0;

function GridPage({ rows, onOpen, onStop, onWorkspace, onClose }) {
  const [q, setQ] = useState('');
  const [state, setState] = useState('');
  const [series, setSeries] = useState('');
  const [provider, setProvider] = useState('');
  const [model, setModel] = useState('');
  const [picked, setPicked] = useState([]);
  const [pinned, setPinned] = useState([]);
  const [closed, setClosed] = useState([]);
  const providers = useMemo(() => [...new Set(rows.map(r => r.provider).filter(Boolean))].sort(), [rows]);
  const models = useMemo(() => [...new Set(rows.map(r => r.model).filter(Boolean))].sort(), [rows]);
  const shown = useMemo(() => {
    const key = q.trim().toLowerCase();
    const list = rows.filter(r =>
      !closed.includes(r.key)
      && (!state || r.stateKey === state)
      && (!series || r.series === series)
      && (!provider || r.provider === provider)
      && (!model || r.model === model)
      && (!key || [r.id, r.title, r.relation, r.provider, r.model, r.workspace]
        .join(' ').toLowerCase().includes(key)));
    if (pinned.length === 0) return list;
    const rank = k => { const i = pinned.indexOf(k); return i < 0 ? Number.MAX_SAFE_INTEGER : i; };
    return [...list].sort((a, b) => rank(a.key) - rank(b.key));
  }, [rows, q, state, series, provider, model, closed, pinned]);
  const pickedRows = shown.filter(r => picked.includes(r.key));
  const togglePick = (k, on) => setPicked(p => on ? [...new Set([...p, k])] : p.filter(x => x !== k));
  const togglePin = k => setPinned(p => p.includes(k) ? p.filter(x => x !== k) : [...p, k]);
  const closePicked = () => {
    pickedRows.forEach(r => onClose && onClose(r.key));
    setClosed(c => [...new Set([...c, ...picked])]);
    setPicked([]);
  };

  // 行 = 标签栏上开着的会话（标签页 / 平铺视图里的方块）：关掉标签页行就随之消失。
  const columns = [
    {
      title: h(Checkbox, {
        checked: shown.length > 0 && shown.every(r => picked.includes(r.key)),
        indeterminate: shown.some(r => picked.includes(r.key)) && !shown.every(r => picked.includes(r.key)),
        onChange: e => setPicked(e.target.checked ? shown.map(r => r.key) : [])
      }),
      key: 'check', width: 44,
      render: (_, r) => h(Checkbox, {
        checked: picked.includes(r.key),
        onChange: e => { e.stopPropagation(); togglePick(r.key, e.target.checked); }
      })
    },
    {
      title: t('状态'), key: 'state', width: 150,
      sorter: (a, b) => stateRank(a) - stateRank(b),
      render: (_, r) => h('span', { style: { display: 'inline-flex', alignItems: 'center' } },
        h(Dot, { state: r.state, waiting: r.waiting, collab: r.collabWaiting, sleeping: r.sleeping, tip: r.id,
          purpose: r.purpose, isLoop: r.series === 'loop', isBot: r.mode === 'bot' }),
        rowStateText(r))
    },
    {
      title: t('会话'), dataIndex: 'title', ellipsis: true,
      render: (v, r) => h(Button, {
        type: 'link', size: 'small', title: v,
        style: { padding: 0, color: r.series === 'loop' ? 'var(--ol-loop)' : undefined },
        onClick: e => { e.stopPropagation(); onOpen(r.key); }
      }, v)
    },
    { title: t('会话 ID'), dataIndex: 'id', width: 130, ellipsis: true },
    { title: t('关系'), dataIndex: 'relation', width: 150, ellipsis: true, render: v => v || '—' },
    {
      title: t('模型服务商'), dataIndex: 'provider', width: 120, ellipsis: true,
      sorter: (a, b) => String(a.provider).localeCompare(String(b.provider), undefined, { sensitivity: 'base' }),
      render: v => v || '—'
    },
    {
      title: t('模型'), dataIndex: 'model', width: 180, ellipsis: true,
      sorter: (a, b) => String(a.model).localeCompare(String(b.model), undefined, { sensitivity: 'base' }),
      render: v => v || '—'
    },
    {
      // 与 WinForms SessionGrid 的「活动时间」列同一口径：MM-dd HH:mm，按真实时刻排序
      title: t('活动时间'), dataIndex: 'lastActiveAt', width: 120, ellipsis: true,
      sorter: (a, b) => String(a.lastActiveAt || '').localeCompare(String(b.lastActiveAt || '')),
      render: v => {
        if (!v) return '—';
        const d = new Date(v);
        if (isNaN(d)) return '—';
        const p = n => String(n).padStart(2, '0');
        return p(d.getMonth() + 1) + '-' + p(d.getDate()) + ' ' + p(d.getHours()) + ':' + p(d.getMinutes());
      }
    },
    { title: t('步数'), dataIndex: 'steps', width: 80, sorter: (a, b) => a.steps - b.steps, render: v => v > 0 ? v : '—' },
    {
      title: t('上下文'), key: 'context', width: 90,
      sorter: (a, b) => contextPct(a) - contextPct(b),
      render: (_, r) => r.contextLimit > 0 && r.contextTokens != null ? contextPct(r) + '%' : '—'
    },
    {
      title: t('操作'), key: 'actions', width: 120,
      render: (_, r) => h(Space, { size: 2 },
        h(Button, {
          size: 'small', type: 'text', title: t('打开工作区'),
          onClick: e => { e.stopPropagation(); onWorkspace(r); }
        }, '📂'),
        h(Button, {
          size: 'small', type: 'text', title: t('停止'), disabled: r.state !== 'running',
          onClick: e => { e.stopPropagation(); onStop(r); }
        }, '⏹'),
        h(Button, {
          size: 'small', type: 'text', title: pinned.includes(r.key) ? t('取消固定') : t('固定到首位'),
          onClick: e => { e.stopPropagation(); togglePin(r.key); }
        }, pinned.includes(r.key) ? '📌' : '📍'),
        h(Button, {
          size: 'small', type: 'text', title: t('前往会话'),
          onClick: e => { e.stopPropagation(); onOpen(r.key); }
        }, '→'))
    }
  ];

  return h('div', { style: { height: '100%', display: 'flex', flexDirection: 'column', padding: 12, gap: 8, minHeight: 0 } },
    h('div', { style: { display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'center' } },
      h(Input, {
        value: q, onChange: e => setQ(e.target.value), allowClear: true,
        placeholder: t('搜索会话'), style: { width: 280 }
      }),
      h(Select, {
        value: state, onChange: setState, style: { width: 132 },
        options: [{ value: '', label: t('全部状态') }, ...[['run', t('运行中')], ['sleep', t('睡眠')],
          ['wait', t('等待回调')], ['idle', t('空闲')], ['done', t('已结束')], ['fail', t('已中断')]]
          .map(([value, label]) => ({ value, label }))]
      }),
      h(Select, {
        value: series, onChange: setSeries, style: { width: 132 },
        options: [{ value: '', label: t('全部角色') }, { value: 'worker', label: t('Worker 会话') },
          { value: 'loop', label: t('Loop 会话') }]
      }),
      h(Select, {
        value: provider, onChange: setProvider, style: { width: 148 },
        options: [{ value: '', label: t('全部服务商') }, ...providers.map(p => ({ value: p, label: p }))]
      }),
      h(Select, {
        value: model, onChange: setModel, style: { width: 176 }, showSearch: true, optionFilterProp: 'label',
        options: [{ value: '', label: t('全部模型') }, ...models.map(m => ({ value: m, label: m }))]
      }),
      h('div', { style: { flex: 1 } }),
      picked.length > 0 ? h(Space, { size: 4, wrap: true },
        h(Muted, null, tf('已选 {n} 项', { n: picked.length })),
        h(Button, { size: 'small', onClick: () => pickedRows.forEach(r => onWorkspace(r)) }, t('打开工作区')),
        h(Button, { size: 'small', disabled: !pickedRows.some(r => r.state === 'running'), onClick: () => pickedRows.forEach(r => { if (r.state === 'running') onStop(r); }) }, t('停止')),
        h(Button, { size: 'small', onClick: () => pickedRows.forEach(r => onOpen(r.key)) }, t('打开')),
        h(Button, { size: 'small', danger: true, onClick: closePicked }, t('关闭页面'))) : null,
      h(Muted, null, tf('{n} / {total} 个会话', { n: shown.length, total: rows.length }))),
    h('div', { style: { flex: 1, minHeight: 0 } },
      h(Table, {
        size: 'small', bordered: false, pagination: false, rowKey: 'key',
        columns, dataSource: shown, scroll: { x: 1140 },
        locale: { emptyText: t('没有打开的会话') },
        onRow: r => ({ onClick: e => { if (e.target?.closest && e.target.closest('.ant-checkbox-wrapper, button')) return; onOpen(r.key); } })
      })));
}

// 平铺视图里的一个方块：标题行 + 最新一轮正文 + 排队栏 + 单行输入框，与 WinForms TiledView 的方块同构。
// 数据按自己的节拍轮询（带 revision，未变化时服务端回 304），不依赖当前激活的会话。
function Tile({ row, drafts, onClose, onOpen, markdownEnabled }) {
  const base = row.loop ? '/api/loop/sessions' : '/api/sessions';
  const [snap, setSnap] = useState(null);
  const revision = useRef(null);
  const [text, setTextState] = useState(() => drafts.current[row.key] || '');
  const [editIndex, setEditIndex] = useState(null);
  const hold = useRef(null);   // 正在编辑的那条：{ index, text }，退出编辑时按它解冻
  const setText = value => { setTextState(value); drafts.current[row.key] = value; };

  useEffect(() => {
    let alive = true;
    const tick = async () => {
      try {
        const r = await apiSince(base + '/' + row.id, revision.current);
        if (alive && r.changed && r.data) { revision.current = r.data.revision ?? 0; setSnap(r.data); }
      } catch { /* 会话已删或宿主正在重启：下一拍再试 */ }
      if (alive) setTimeout(tick, 1500);
    };
    tick();
    return () => { alive = false; };
  }, [base, row.id]);

  const refresh = async () => {
    try {
      const data = await api(base + '/' + row.id);
      if (data) { revision.current = data.revision ?? 0; setSnap(data); }
    } catch { /* 忽略瞬时失败 */ }
  };

  const queueAct = async (index, action) => {
    try { await post(base + '/' + row.id + '/pending', { index, action }); await refresh(); }
    catch (e) { message.error(t('失败：') + e.message); }
  };

  // 编辑排队项：先冻结这一条，确认成功才放回输入框（与主输入框同一口径）
  const beginEdit = async (index, item) => {
    if (editIndex != null) return message.warning(t('请先保存正在编辑的排队项'));
    try { await post(base + '/' + row.id + '/pending', { index, action: 'hold', text: item }); }
    catch { return message.warning(t('这条排队项已变化或已被发出，未保存')); }
    hold.current = { index, text: item };
    setEditIndex(index);
    setText(item);
  };

  const cancelEdit = () => {
    const held = hold.current;
    hold.current = null;
    setEditIndex(null);
    setText('');
    if (held) post(base + '/' + row.id + '/pending', { index: held.index, action: 'release', text: held.text }).catch(() => {});
  };

  const send = async immediate => {
    const value = text.trim();
    if (editIndex != null) {
      const held = hold.current;
      setEditIndex(null);
      hold.current = null;
      try {
        await post(base + '/' + row.id + '/pending',
          { index: held.index, action: 'edit', text: value, expected: held.text });
        message.success(value ? t('已保存') : t('已撤回'));
      } catch (e) {
        setEditIndex(held.index);
        hold.current = held;
        message.error(t('保存失败：') + e.message);
      }
      setText('');
      return;
    }
    if (!value) return;
    try {
      await post(base + '/' + row.id + '/messages', { text: value, tag: 'task', immediate, attachments: [] });
      setText('');
      if (row.state === 'running') message.success(immediate ? t('已插队，本轮收尾后立刻发送') : t('已入队，本轮结束后发送'));
    } catch (e) { message.error(t('发送失败：') + e.message); }
  };

  const running = (snap?.state || row.state) === 'running';
  const turns = snap?.turns || [];
  const turn = turns[turns.length - 1];

  return h('div', {
    style: {
      display: 'flex', flexDirection: 'column', minHeight: 0, overflow: 'hidden',
      background: 'var(--ol-surface)', border: '1px solid var(--ol-border)', borderRadius: 8
    }
  },
    h('div', {
      style: {
        height: 34, flex: 'none', display: 'flex', alignItems: 'center', gap: 6,
        padding: '0 4px 0 10px', background: 'var(--ol-secondary)', borderBottom: '1px solid var(--ol-border)'
      }
    },
      h(Dot, {
        state: snap?.state || row.state, waiting: snap?.waiting ?? row.waiting,
        collab: snap?.collabWaiting ?? row.collabWaiting, sleeping: snap?.sleeping ?? row.sleeping, tip: row.id,
        purpose: row.purpose, isLoop: row.series === 'loop', isBot: row.mode === 'bot'
      }),
      h('span', {
        title: row.title + '（' + row.workspace + '）',
        onClick: () => onOpen(row.key),
        style: {
          flex: 1, minWidth: 0, fontWeight: 600, cursor: 'pointer',
          overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap',
          color: row.series === 'loop' ? 'var(--ol-loop)' : undefined
        }
      }, row.title),
      h(Button, { size: 'small', type: 'text', title: t('关闭'), onClick: () => onClose(row.key) }, '✕')),
    h('div', { className: 'ol-scroll', style: { flex: 1, minHeight: 0, padding: '8px 10px' } },
      turn ? h(TurnRow, {
        turn, thinkKey: row.key,
        workspace: snap?.workspace || '',
        markdownEnabled,
        // 「工作中…」胶囊：进度（步数·耗时）、催促/收尾菜单与限流跳过，与普通会话页同一口径
        stepsHint: snap?.stepsHint ?? 100,
        roundSeconds: running ? (snap?.roundSeconds || 0) : 0,
        throttle: snap?.throttleWaiting
          ? {
              waiting: true, perMinute: snap.throttlePerMinute || 0,
              remaining: snap.throttleRemaining || 0, skipSeconds: snap.throttleSkipSeconds || 0
            }
          : null,
        onSkip: minutes => post(base + '/' + row.id + '/throttle', { minutes }).then(refresh).catch(e => message.error(t('失败：') + e.message)),
        onFinish: () => post(base + '/' + row.id + '/messages',
          { text: '请保留已完成的工作，直接给出结论（已完成 / 还缺什么），不要继续侦察。', tag: 'task', immediate: true, attachments: [] })
          .then(refresh).catch(e => message.error(t('失败：') + e.message)),
        onHurry: () => post(base + '/' + row.id + '/messages',
          { text: '请先报一句进度：现在做到哪一步、还剩什么，然后继续。', tag: 'task', immediate: true, attachments: [] })
          .then(refresh).catch(e => message.error(t('失败：') + e.message))
      })
        : h(Empty, { image: Empty.PRESENTED_IMAGE_SIMPLE, description: t('暂无对话') })),
    (snap?.pending || []).length
      ? h('div', { className: 'ol-pending' },
          h(Muted, { style: { flex: 'none' } }, t('排队')),
          (snap.pending || []).map((item, i) => {
            const auto = (snap.pendingAuto || [])[i] === true || !!((snap.pendingNotice || [])[i] || '').trim();
            const immediate = (snap.pendingImmediate || [])[i] === true;
            return h('div', { key: i, className: 'ol-pending-row' + (auto ? ' ol-pending-auto' : '') },
              auto ? h('span', { className: 'ol-pending-icon', title: t('自动：agent 插入（立即发送）') }, '🤖') : null,
              h('span', { title: item, style: { flex: 1, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } }, item),
              editIndex === i
                ? h('span', { title: t('编辑中：保存或取消后才能发送'), style: { color: 'var(--ol-muted)' } }, '✈')
                : h(Button, {
                    size: 'small', type: 'link',
                    title: t('立即发送：这条消息立刻发出并打断当前轮'),
                    onClick: () => queueAct(i, 'send')
                  }, '✈'),
              ...(auto ? [] : [
                h(Button, {
                  size: 'small', type: 'link',
                  title: immediate ? t('立即：插到下一步（当前轮在下一个 step 前收尾）') : t('等本轮：等这一轮返回（Ctrl+Enter 发送）'),
                  onClick: () => queueAct(i, 'toggle')
                }, immediate ? '⚡' : '⏰'),
                h(Button, {
                  size: 'small', type: 'link', title: t('编辑排队项：把文本放回输入框，保存后更新'),
                  onClick: () => beginEdit(i, item)
                }, '✎')
              ]),
              h(Button, {
                size: 'small', type: 'link', title: t('撤回'),
                onClick: () => { if (editIndex === i) cancelEdit(); else queueAct(i, 'remove'); }
              }, '✕'));
          }))
      : null,
    h('div', { style: { flex: 'none', padding: 6, borderTop: '1px solid var(--ol-border)' } },
      h(Input, {
        value: text, size: 'small',
        placeholder: editIndex != null
          ? t('编辑排队项：Enter 保存，Esc 取消，清空后 Enter 撤回')
          : t('平铺输入框：Enter=本步后发送，Ctrl+Enter=本轮后发送'),
        onChange: e => setText(e.target.value),
        onPressEnter: e => {
          if (e.shiftKey) return;
          e.preventDefault();
          send(!e.ctrlKey);
        },
        onKeyDown: e => {
          if (e.key !== 'Escape' || editIndex == null) return;
          e.preventDefault();
          cancelEdit();
        }
      })));
}

function TiledPage({ rows, drafts, onClose, onOpen, markdownEnabled }) {
  if (!rows.length) {
    return h('div', { style: { height: '100%', display: 'flex', alignItems: 'center', justifyContent: 'center' } },
      h(Empty, { image: Empty.PRESENTED_IMAGE_SIMPLE, description: t('没有打开的会话') }));
  }
  return h('div', { style: { height: '100%', minHeight: 0, padding: 8, background: 'var(--ol-page)' } },
    h('div', {
      style: {
        height: '100%', display: 'grid', gap: 8, minHeight: 0,
        gridTemplateColumns: 'repeat(auto-fill, minmax(380px, 1fr))',
        gridAutoRows: 'minmax(240px, 1fr)', overflow: 'auto'
      }
    },
      rows.map(row => h(Tile, { key: row.key, row, drafts, onClose, onOpen, markdownEnabled }))));
}

// ---------------- 关系视图（与 WinForms 的 SessionGraphView 同一数据与布局规则） ----------------

// 用途常量 → 界面文案：连线上标衍生原因（与 SessionLineage 的 Purpose 常量对齐）
const LINEAGE_PURPOSE = {
  complain: () => t('投诉'),
  fork: () => t('分叉'),
  transfer: () => t('转交'),
  collab: () => t('协作'),
  'target-edit': () => t('目标编辑'),
  btw: () => t('旁路'),
  candidate: () => t('生成候选')
};

// lineage 按「根在左、子往右」分列，同列纵向堆叠、整列按最宽节点等宽、各列垂直居中。
// 与 WinForms SessionLineageLayout.Build 同一套规则（gapX=190/gapY=18/margin=28），
// 差别只在节点尺寸用固定宽高估算（浏览器里量文本要挂载后才准，这里直接给保守值）。
function layoutLineage(nodes, edges) {
  const GAP_X = 190, GAP_Y = 18, MARGIN = 28;
  const W = 220, H = 64;
  const byId = new Map();
  const order = [];
  for (const n of nodes || []) {
    if (!n || !n.id || byId.has(n.id)) continue;
    byId.set(n.id, n);
    order.push(n);
  }
  const index = new Map(order.map((n, i) => [n.id, i]));
  const count = order.length;
  const children = Array.from({ length: count }, () => []);
  const neighbours = Array.from({ length: count }, () => []);
  const incoming = new Array(count).fill(0);
  for (const e of edges || []) {
    if (!e) continue;
    const from = index.get(e.from), to = index.get(e.to);
    if (from == null || to == null || from === to) continue;
    incoming[to]++;
    children[from].push(to);
    neighbours[from].push(to);
    neighbours[to].push(from);
  }
  // 先排根（无入边），再排环里剩下的（各自当根，保证每个节点都有位置）
  const visited = new Array(count).fill(false);
  const columns = [];
  const pending = [];
  for (let i = 0; i < count; i++) if (incoming[i] === 0) pending.push(i);
  for (let i = 0; i < count; i++) if (incoming[i] !== 0) pending.push(i);
  for (const root of pending) {
    if (visited[root]) continue;
    const stack = [[root, 0]];
    while (stack.length) {
      const [node, depth] = stack.pop();
      if (visited[node]) continue;
      visited[node] = true;
      (columns[depth] = columns[depth] || []).push(node);
      for (let k = children[node].length - 1; k >= 0; k--) {
        const kid = children[node][k];
        if (!visited[kid]) stack.push([kid, depth + 1]);
      }
    }
  }
  // 衍生关系 = 无向连通分量：同一条 lineage 同色，孤立会话各自一色
  const branch = new Array(count).fill(-1);
  let branchCount = 0;
  for (let i = 0; i < count; i++) {
    if (branch[i] >= 0) continue;
    const queue = [i];
    branch[i] = branchCount;
    for (let q = 0; q < queue.length; q++) {
      const cur = queue[q];
      for (const next of neighbours[cur]) {
        if (branch[next] >= 0) continue;
        branch[next] = branchCount;
        queue.push(next);
      }
    }
    branchCount++;
  }
  // 列尺寸：同列等宽（取最宽）、高 = 节点高之和 + 间隔
  const colWidth = columns.map(col => Math.max(...col.map(i => W)));
  const colHeight = columns.map(col => H * col.length + GAP_Y * (col.length - 1));
  const canvasHeight = Math.max(0, ...colHeight);
  const placements = [];
  let x = MARGIN;
  for (let d = 0; d < columns.length; d++) {
    let y = MARGIN + (canvasHeight - colHeight[d]) / 2; // 各列垂直居中，像横着长的树
    for (const node of columns[d]) {
      placements.push({ id: order[node].id, x, y, w: colWidth[d], h: H, branch: branch[node] });
      y += H + GAP_Y;
    }
    x += colWidth[d] + GAP_X;
  }
  return {
    nodes: placements,
    width: columns.length === 0 ? 0 : x - GAP_X + MARGIN,
    height: canvasHeight + MARGIN * 2,
    branchCount
  };
}

// 按 lineage（分支号）取色：像 SessionLineageColors 那样每条 lineage 固定一色，子会话继承
const LINEAGE_PALETTE = ['#1677ff', '#52c41a', '#faad14', '#eb2f96', '#722ed1', '#13c2c2', '#fa541c', '#2f54eb'];

// 关系图节点的展示状态（与 WinForms 的 SessionVisuals.KindOf 同一优先级）：
// 异常 > 睡眠 > 协作 > 置顶 > 运行中 > 等待 > 停止 > 结束 > 空闲
function stateKindOf(n) {
  if (!n) return 'idle';
  if (n.failed) return 'abnormal';
  if (n.sleeping) return 'sleeping';
  if (Number(n.collabWaiting) > 0) return 'collab';
  if (n.pinned) return 'pinned';
  if (n.state === 'running') return 'running';
  if (Number(n.waiting) > 0 || n.state === 'waiting') return 'waiting';
  if (n.state === 'interrupted') return 'stopped';
  if (n.state === 'done') return 'done';
  return 'idle';
}

function RelationView({ nodes, onOpen, onMenu, roleOf }) {
  const [err, setErr] = useState('');
  const [loading, setLoading] = useState(false);
  const [graph, setGraph] = useState(null);

  // 可见会话 = 传进来的节点（宿主按标签栏开着的会话给，与表格视图 openRows 同一口径），已关掉的会话不上图。
  const visible = useMemo(() => {
    const seen = new Set();
    const out = [];
    for (const n of nodes || []) {
      if (!n || !n.id || seen.has(n.id)) continue;
      seen.add(n.id);
      out.push({
        id: n.id, title: n.title || n.id, role: roleOf(n), workspace: n.workspace || '',
        state: n.state || 'idle', model: n.model || '', steps: n.steps || 0,
        waiting: n.waiting || 0, collabWaiting: n.collabWaiting || 0,
        sleeping: !!n.sleeping, failed: !!n.failed, pinned: !!n.pinned,
        kind: n.kind || '', purpose: n.purpose || ''
      });
    }
    return out;
  }, [nodes, roleOf]);

  // 可见集合（id / 标题 / 角色）签名：标签页开关、改标题都会变，变了就重拉，保证与 Tab 页头同步
  const signature = visible.map(n => n.id + '\u0001' + n.title + '\u0001' + n.role).join('\u0002');

  const load = async () => {
    setLoading(true);
    setErr('');
    try {
      const res = await post('/api/sessions/lineage', { nodes: visible });
      if (!res || !res.nodes) throw new Error(res?.error || t('关系图加载失败：') + 'empty');
      setGraph(res);
    } catch (e) {
      setErr(t('关系图加载失败：') + e.message);
      setGraph(null);
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => { setGraph(null); load(); /* eslint-disable-next-line */ }, [signature]); // 集合变了自动重拉；刷新按钮可手动重拉

  const colored = useMemo(() => {
    if (!graph || !graph.nodes) return null;
    const laid = layoutLineage(graph.nodes, graph.edges || []);
    const colorOf = id => LINEAGE_PALETTE[(laid.nodes.find(p => p.id === id) || {}).branch % LINEAGE_PALETTE.length];
    return { laid, colorOf };
  }, [graph]);

  if (err) return h('div', { style: { height: '100%', display: 'flex', alignItems: 'center', justifyContent: 'center' } },
    h(Empty, { description: err }));
  if (!visible.length) return h('div', { style: { height: '100%', display: 'flex', alignItems: 'center', justifyContent: 'center' } },
    h(Empty, { image: Empty.PRESENTED_IMAGE_SIMPLE, description: t('没有打开的会话') }));
  // 首帧 graph 还没拉回来（loading 仍是 false）也必须走「读取中」：否则下面直接取 colored.laid 会整页白屏
  if (!colored) return h('div', { style: { height: '100%', display: 'flex', alignItems: 'center', justifyContent: 'center' } },
    h(Muted, null, t('读取中…')));

  const edgeLines = [];
  for (const e of graph?.edges || []) {
    const a = colored.laid.nodes.find(p => p.id === e.from);
    const b = colored.laid.nodes.find(p => p.id === e.to);
    if (!a || !b) continue;
    const label = LINEAGE_PURPOSE[e.purpose] ? LINEAGE_PURPOSE[e.purpose]() : (e.purpose || '');
    edgeLines.push({ a, b, label, color: colored.colorOf(e.from) });
  }
  const W = colored.laid.width, H = colored.laid.height;

  return h('div', { style: { height: '100%', display: 'flex', flexDirection: 'column', minHeight: 0 } },
    h('div', { style: { flex: 'none', padding: '8px 16px', display: 'flex', gap: 8, alignItems: 'center' } },
      h(Button, { size: 'small', loading, onClick: load }, t('刷新关系图')),
      graph ? h(Muted, null, tf('关系图节点数 {n}', { n: (graph.nodes || []).length })) : null,
      graph && graph.dropped > 0
        ? h(Muted, null, tf('截断了 {n} 个会话', { n: graph.dropped }))
        : null),
    h('div', { className: 'ol-scroll', style: { flex: 1, minHeight: 0 } },
      h('svg', {
        width: W, height: H, viewBox: '0 0 ' + W + ' ' + H,
        style: { display: 'block', minWidth: W, minHeight: H }
      },
        edgeLines.map((e, i) => h('g', { key: 'e' + i },
          h('line', {
            x1: e.a.x + e.a.w, y1: e.a.y + e.a.h / 2,
            x2: e.b.x, y2: e.b.y + e.b.h / 2,
            stroke: e.color, strokeWidth: 1.5
          }),
          e.label
            ? h('text', {
              x: (e.a.x + e.a.w + e.b.x) / 2,
              y: (e.a.y + e.a.h / 2 + e.b.y + e.b.h / 2) / 2 - 4,
              fontSize: 11, fill: 'var(--ol-muted)', textAnchor: 'middle'
            }, e.label)
            : null)),
        colored.laid.nodes.map(p => {
          const n = (graph?.nodes || []).find(x => x.id === p.id) || {};
          const color = colored.colorOf(p.id);
          const vr = visible.find(x => x.id === p.id) || {};
          const isLoop = !!vr.loop;
          const pin = '#06b6d4';
          const kind = stateKindOf(n);
          const stateInk = kind === 'abnormal' || kind === 'stopped' ? '#ff4d4f'
            : kind === 'sleeping' ? '#e67e22'
            : kind === 'waiting' ? '#faad14'
            : kind === 'collab' ? '#1677ff'
            : kind === 'done' ? '#52c41a'
            : n.state === 'running' ? '#1677ff'
            : n.state === 'done' ? '#52c41a'
            : n.state === 'interrupted' ? '#ff4d4f' : '#bfbfbf';
          const shape = n.purpose === 'fork' ? 'fork' : n.purpose === 'btw' ? 'btw'
            : n.kind === 'bot' ? 'bot'
            : n.role === 'loop' ? 'loop' : 'dot';
          const bx = p.x + 14, by = p.y + 22;
          const badge = shape === 'loop'
            ? h('g', { fill: 'none', stroke: stateInk, strokeWidth: 1.4 },
                h('circle', { cx: bx, cy: by, r: 5 }),
                h('circle', { cx: bx, cy: by, r: 2.6 }))
            : shape === 'fork'
              ? h('path', { fill: stateInk, d: `M${bx - 4} ${by - 6}h2v12h-2zM${bx} ${by - 4}h1.6c2 0 3.4 1.2 3.4 3.3v1.3c0 1.1.7 1.8 1.7 1.8h1v1.6h-1.2c-1.9 0-3.1-1.1-3.1-3.1v-1.4c0-1.1-.8-1.8-2.1-1.8h-1.3z` })
              : shape === 'btw'
                ? h('path', { fill: stateInk, d: `M${bx - 5} ${by - 5}h1.6v4h1.4c1.5 0 2.4.9 2.4 2.4v1h1.6c1.4 0 2.4 1 2.4 2.4v1.2h-1.6v-1.2c0-.7-.5-1.2-1.2-1.2h-2.8v-1.5c0-.7-.5-1.2-1.2-1.2h-1.2v3.9h-1.6z` })
                : shape === 'bot'
                  ? h('path', { fill: stateInk, d: `M${bx} ${by - 6}h2v2h1.5a2 2 0 012 2v.8h.5a.6.6 0 01.6.6v3a.6.6 0 01-.6.6h-.5v.9a2 2 0 01-2 2h-4a2 2 0 01-2-2v-.9h-.5a.6.6 0 01-.6-.6v-3a.6.6 0 01.6-.6h.5v-.8a2 2 0 012-2h1.5zM${bx - 2.4} ${by - 1.8}a.9.9 0 00-.9.9v6a.9.9 0 00.9.9h4.8a.9.9 0 00.9-.9v-6a.9.9 0 00-.9-.9zm.5 2.4h1.2v1.2h-1.2zm2.8 0h1.2v1.2h-1.2zm-2.7 2.6h3.6v1h-3.6z` })
                  : h('circle', { cx: bx, cy: by, r: 4.5, fill: stateInk });
          const stateText = kind === 'sleeping' ? t('睡眠') : kind === 'abnormal' || kind === 'stopped' ? t('已中断')
            : kind === 'waiting' ? t('等待回调') : kind === 'collab' ? t('协作')
            : n.state === 'running' ? t('运行中') : n.state === 'done' ? t('已结束')
            : n.state === 'interrupted' ? t('已中断') : t('空闲');
          const meta = [n.model, n.steps > 0 ? n.steps + ' ' + t('Steps') : ''].filter(Boolean).join(' · ');
          const menu = {
            items: [
              { key: 'open', label: t('打开'), style: { color: pin } },
              { key: 'workspace', label: t('打开工作区'), style: { color: pin } },
              { type: 'divider' },
              { key: 'close', label: t('关闭页面') },
              { key: 'stop', label: t('停止') },
            ],
            onClick: e => onMenu(p.id, isLoop, e.key)
          };
          return h(Dropdown, { key: p.id, menu, trigger: ['contextMenu'] },
            h('g', {
              onClick: () => onOpen(p.id),
              style: { cursor: 'pointer' },
              title: n.id + (n.workspace ? ' · ' + n.workspace : '')
            },
              h('rect', {
                x: p.x, y: p.y, width: p.w, height: p.h, rx: 8,
                fill: color + '1a', stroke: color, strokeWidth: 1.5
              }),
              badge,
              h('text', { x: p.x + 26, y: p.y + 24, fontSize: 13, fontWeight: 600, fill: 'var(--ol-text)' },
                (n.title || n.id || '').slice(0, 26)),
              h('text', { x: p.x + 26, y: p.y + 40, fontSize: 11, fill: 'var(--ol-muted)' }, p.id),
              h('text', { x: p.x + 26, y: p.y + 56, fontSize: 11, fill: stateInk },
                stateText + (meta ? ' · ' + meta : ''))));
        }))));
}

// ---------------- 会话页 ----------------

// 宿主声明的首句（与 WinForms ChatFlow 同一套锚点）：预算/上限、空正文/拦截、停止/中断、压缩进度。
const HOST_NOTICE_HEADS = [
  /^已达单次任务[^（\n]*（[^）\n]*）。?/,
  /^（(?:模型没有返回正文|上游以内容策略拦截了本次回答|模型只返回了安全判定)[^）\n]*）/,
  /^模型这次(?:没有返回正文|被安全策略拦下了)[^\n]*?(?:。|$)/,
  /^（(?:已停止|进程中断|本轮没有产出正文)[^）\n]*）/,
  /^正在压缩上下文…（最长约 2 分钟）/,
  /^(?:压缩失败|未压缩|已压缩上下文)：[^\n]*/,
];

function hostNoticeHead(text) {
  if (!text) return null;
  for (const re of HOST_NOTICE_HEADS) {
    const m = re.exec(text);
    if (m) return { head: m[0], rest: text.slice(m[0].length) };
  }
  return null;
}

// 限流标签的悬停说明：规则、剩余配额、是否已跳过（与 WinForms 的 ThrottleStatus.Hint 同一套说法）。
function throttleHint(x) {
  const lines = [
    tf('本地限流：该模型每分钟最多 {n} 次（60 秒滑动窗口）', { n: x.perMinute }),
    tf('剩余配额：{r}/{n}/分钟', { r: x.remaining, n: x.perMinute })
  ];
  if (x.waiting) lines.push(t('正在等待配额释放…'));
  else if (x.skipSeconds > 0) {
    const d = x.skipSeconds >= 60
      ? Math.floor(x.skipSeconds / 60) + ' 分 ' + (x.skipSeconds % 60) + ' 秒'
      : x.skipSeconds + ' 秒';
    lines.push(tf('已跳过限流，剩余 {d}', { d }));
  }
  lines.push(t('点击可跳过限流 5 / 10 / 30 分钟（可能触发上游限流）'));
  return lines.join('\n');
}

// ---- 正文 markdown 渲染 + 可点击项识别 ----
// 链接判据对齐 WinForms 的 MarkdownLinkScanner / ChatTextStyler.CollectLinks：
// URL、会话 id（A-/I-）、账本编号（F-/V-/S-/M-）、本地路径、@会话标题。
function mdCells(line) {
  let s = String(line || '').trim();
  if (s.startsWith('|')) s = s.slice(1);
  if (s.endsWith('|')) s = s.slice(0, -1);
  return s.split('|').map(c => c.trim());
}
function mdTableSep(line) {
  const cells = mdCells(line);
  return cells.length >= 2 && cells.every(c => /^:?-{3,}:?$/.test(c));
}

function MdTable({ part }) {
  const columns = part.head.map((c, i) => ({
    title: mdInline(c || ' ', 'th' + i),
    dataIndex: 'c' + i, key: 'c' + i, ellipsis: true,
    render: v => mdInline(v, 'td' + i)
  }));
  const data = part.rows.map((row, i) => {
    const item = { key: i };
    row.forEach((v, j) => { item['c' + j] = v; });
    return item;
  });
  return h('div', { className: 'ol-md-table' },
    h(Table, { size: 'small', bordered: true, pagination: false, columns, dataSource: data, scroll: { x: 'max-content' } }));
}

// @标题 → 会话 id：App 每次渲染前按会话列表重建（重名不认，与 WinForms SessionMentionMap 同口径）
let MENTION_MAP = new Map();
function resolveMention(title) {
  const key = String(title || '').trim().toLowerCase();
  return key ? (MENTION_MAP.get(key) || '') : '';
}
function normalizeBoardId(role, id) {
  let s = String(id || '');
  if (role === 'I' && /^loop-/i.test(s)) s = s.slice(5);
  return s.toLowerCase().startsWith(role.toLowerCase() + '-') ? s : role + '-' + s;
}
function setMentionSources(sessions, loopSessions) {
  const map = new Map();
  const dup = new Set();
  const add = (id, text) => {
    if (!id || !text || !String(text).trim()) return;
    const k = String(text).trim().toLowerCase();
    if (dup.has(k)) return;
    const prev = map.get(k);
    if (prev && prev !== id) { map.delete(k); dup.add(k); return; }
    map.set(k, id);
  };
  for (const s of sessions || []) add(normalizeBoardId('A', s.id), s.title || s.customTitle || '');
  for (const s of loopSessions || []) add(normalizeBoardId('I', s.id), s.title || s.customTitle || '');
  MENTION_MAP = map;
}

const MD_FENCE_LINE = /^ {0,3}(?:`{3,}|~{3,})/;
const MD_SESSION_RE = /(?<![A-Za-z0-9_-])[AI]-[0-9a-fA-F]{8}(?![A-Za-z0-9])/g;
const MD_FINDING_RE = /(?<![A-Za-z0-9_-])[FVSM]-[0-9a-fA-F]{8}(?![A-Za-z0-9])/g;
const MD_URL_RE = /(?<![A-Za-z0-9_])https?:\/\/[^\s<>"'`{}|\\^（）()【】「」『』《》〈〉，。；：、！？…]+/g;
const MD_FENCED_PATH_RE = /["'`（(【「『《〈{“‘<](?<p>(?:[A-Za-z]:[\\/]|\\\\)[^"'`）)】」』》〉}”’<>\r\n]+?)["'`）)】」』》〉}”’>]/g;
const MD_FILE_PATH_RE = /(?<![A-Za-z0-9])(?:[A-Za-z]:[\\/]|\\\\)[^\s<>|:*?"`(),;\r\n]+(?:\([^()\r\n]*\)(?=[\\/])[^\s<>|:*?"`(),;\r\n]+| (?:(?:\([^()\r\n]*\)(?=[\\/]))?[^\s<>|:*?"`(),;\r\n]+))*\.[A-Za-z0-9]{1,8}(?![A-Za-z0-9])/g;
const MD_PATH_RE = /(?<![A-Za-z0-9])(?:[A-Za-z]:[\\/]|\\\\)(?:[^\s<>|:*?"`(),;\r\n\u3000-\u303F\u3400-\u4DBF\u4E00-\u9FFF\uFF00-\uFFEF]+|\([^()\r\n]*\)(?=[\\/]))(?: ?(?:[^\s<>|:*?"`(),;\r\n\u3000-\u303F\u3400-\u4DBF\u4E00-\u9FFF\uFF00-\uFFEF]+|\([^()\r\n]*\)(?=[\\/])))*/g;

function mdHasExtension(path) {
  const s = String(path || '');
  const slash = Math.max(s.lastIndexOf('/'), s.lastIndexOf('\\'));
  const dot = s.lastIndexOf('.');
  return dot > slash && dot < s.length - 1;
}
function mdLocalPath(url) {
  let s = String(url || '');
  if (/^file:\/\//i.test(s)) {
    s = s.replace(/^file:\/\//i, '');
    if (/^\/[A-Za-z]:/.test(s)) s = s.slice(1);
    try { s = decodeURIComponent(s); } catch { /* 保留原样 */ }
  }
  return s;
}
function mdTrimUrlEnd(value) {
  let len = value.length;
  const bracketed = value.indexOf('[') >= 0;
  while (len > 0) {
    const tail = value[len - 1];
    if ('.,;:!?\'"*'.includes(tail) || (tail === ']' && !bracketed)) len--;
    else break;
  }
  return len;
}
function mdIsPlaceholder(url) {
  const sep = url.indexOf('://');
  if (sep < 0) return false;
  for (let i = sep + 3; i < url.length; i++) if (url[i] !== '.') return false;
  return true;
}
function mdTrimEndSpaces(s, start, end) {
  while (end > start && /\s/.test(s[end - 1])) end--;
  return end;
}
function mdLooksLikeFileTail(tail) {
  const dot = tail.lastIndexOf('.');
  if (dot <= 0 || tail.length - dot - 1 < 1 || tail.length - dot - 1 > 8) return false;
  for (let i = dot + 1; i < tail.length; i++) if (!/[A-Za-z0-9]/.test(tail[i])) return false;
  return true;
}
function mdTrimPathEnd(s, start, end) {
  end = mdTrimEndSpaces(s, start, end);
  while (end > start) {
    const sp = s.lastIndexOf(' ', end - 1);
    if (sp < start) break;
    const tail = s.slice(sp + 1, end);
    if (tail.includes('\\') || tail.includes('/') || mdLooksLikeFileTail(tail)) break;
    end = mdTrimEndSpaces(s, start, sp);
  }
  return end;
}

function mdScanLinks(line) {
  const links = [];
  const add = (start, len, kind, target) => {
    if (len <= 0 || start < 0 || start + len > line.length) return;
    if (kind === 'file' && !mdHasExtension(target)) return;
    for (const l of links) if (start < l.start + l.len && l.start < start + len) return;
    links.push({ start, len, kind, target });
  };
  const each = (re, fn) => {
    re.lastIndex = 0;
    let m;
    while ((m = re.exec(line)) !== null) {
      fn(m);
      if (m[0].length === 0) re.lastIndex++;
    }
  };
  each(MD_SESSION_RE, m => add(m.index, m[0].length, 'session', m[0]));
  each(MD_FINDING_RE, m => add(m.index, m[0].length, 'finding', m[0]));
  each(MD_URL_RE, m => {
    const len = mdTrimUrlEnd(m[0]);
    if (len === 0) return;
    const url = m[0].slice(0, len);
    if (mdIsPlaceholder(url)) return;
    if (m.index + len < line.length && line[m.index + len] === '\u2026') return;
    add(m.index, len, 'url', url);
  });
  each(MD_FENCED_PATH_RE, m => {
    const g = m.groups.p;
    const start = m.index + 1;
    const end = mdTrimEndSpaces(line, start, start + g.length);
    add(start, end - start, 'file', line.slice(start, end));
  });
  each(MD_FILE_PATH_RE, m => {
    const end = mdTrimPathEnd(line, m.index, m.index + m[0].length);
    add(m.index, end - m.index, 'file', line.slice(m.index, end));
  });
  each(MD_PATH_RE, m => {
    const end = mdTrimPathEnd(line, m.index, m.index + m[0].length);
    add(m.index, end - m.index, 'file', line.slice(m.index, end));
  });
  for (let at = line.indexOf('@'); at >= 0; at = line.indexOf('@', at + 1)) {
    if (at > 0 && /[A-Za-z0-9_]/.test(line[at - 1])) continue;
    const max = Math.min(120, line.length - at - 1);
    for (let len = max; len >= 1; len--) {
      if (/\s/.test(line[at + len])) continue;
      const target = resolveMention(line.slice(at + 1, at + 1 + len));
      if (!target) continue;
      add(at, len + 1, 'session', target);
      break;
    }
  }
  links.sort((a, b) => a.start - b.start);
  return links;
}

function mdLinkClick(kind, target) {
  const evt = kind === 'session' ? 'ol-open-session' : kind === 'finding' ? 'ol-open-finding' : 'ol-open-file';
  const detail = kind === 'session' ? { id: target } : kind === 'finding' ? { id: target } : { path: target };
  window.dispatchEvent(new CustomEvent(evt, { detail }));
}
const MD_LINK_STYLE = { color: 'var(--ol-accent)', textDecoration: 'underline', cursor: 'pointer' };

function mdRenderSegments(text, key) {
  const s = String(text || '');
  if (!s) return s;
  const links = mdScanLinks(s);
  if (!links.length) return s;
  const out = [];
  let last = 0;
  links.forEach((l, i) => {
    if (l.start > last) out.push(s.slice(last, l.start));
    const label = s.slice(l.start, l.start + l.len);
    if (l.kind === 'url') {
      out.push(h('a', {
        key: key + 'u' + i, href: l.target, target: '_blank', rel: 'noreferrer noopener',
        style: MD_LINK_STYLE, title: l.target
      }, label));
    } else {
      out.push(h('a', {
        key: key + 'l' + i, href: '#', style: MD_LINK_STYLE,
        title: l.kind === 'session' ? t('打开会话') + ' ' + l.target
          : l.kind === 'finding' ? undefined : l.target,
        onClick: e => { e.preventDefault(); mdLinkClick(l.kind, l.target); }
      }, label));
    }
    last = l.start + l.len;
  });
  if (last < s.length) out.push(s.slice(last));
  return out;
}

function mdKindOfTarget(url) {
  const s = String(url || '');
  if (/^(https?:|mailto:)/i.test(s)) return 'url';
  if (/^file:\/\//i.test(s) || /^(?:[A-Za-z]:[\\/]|\\\\)/.test(s)) return 'file';
  if (!/^[a-z][a-z0-9+.-]*:/i.test(s) && !s.startsWith('#') && mdHasExtension(s)) return 'file';
  return '';
}
function mdLink(label, url, key) {
  const kind = mdKindOfTarget(url);
  const target = kind === 'file' ? mdLocalPath(url) : url;
  const labelNode = mdInline(label, key + 't');
  if (kind === 'url') {
    const external = /^https?:/i.test(target);
    return h('a', {
      key, href: target, target: external ? '_blank' : undefined,
      rel: external ? 'noreferrer noopener' : undefined, style: MD_LINK_STYLE, title: target
    }, labelNode);
  }
  if (kind === 'file' && mdHasExtension(target)) {
    return h('a', {
      key, href: '#', style: MD_LINK_STYLE, title: target,
      onClick: e => { e.preventDefault(); mdLinkClick('file', target); }
    }, labelNode);
  }
  return h('span', { key }, labelNode);
}
// 只把本地文件当图片内联（经 /api/file 读）；远程图片不加载，避免正文把浏览者的 IP 送给任意站点
function mdImage(alt, src, key) {
  if (mdKindOfTarget(src) === 'file') {
    return h('img', { key, src: '/api/file?path=' + encodeURIComponent(mdLocalPath(src)), alt: alt || '', className: 'ol-md-img', loading: 'lazy' });
  }
  return mdLink(alt || src, src, key);
}

function mdInline(text, key) {
  const s = String(text || '');
  if (!s) return null;
  const out = [];
  let buf = '';
  let k = 0;
  const flush = () => {
    if (!buf) return;
    const segs = mdRenderSegments(buf, key + 'x' + (k++));
    if (Array.isArray(segs)) out.push(...segs); else out.push(segs);
    buf = '';
  };
  let i = 0;
  while (i < s.length) {
    const ch = s[i];
    if (ch === '\\' && i + 1 < s.length && /[\\`*_{}\[\]()#+\-.!~|<>]/.test(s[i + 1])) { buf += s[i + 1]; i += 2; continue; }
    if (ch === '<') {
      const m = /^<((?:[a-z][a-z0-9+.-]*:\/\/|mailto:)[^>\s]+)>/i.exec(s.slice(i));
      if (m) { flush(); out.push(mdLink(m[1], m[1], key + 'al' + (k++))); i += m[0].length; continue; }
    }
    if (ch === '`') {
      const end = s.indexOf('`', i + 1);
      if (end > i + 1) {
        flush();
        out.push(h('code', { key: key + 'c' + (k++), className: 'ol-md-code-inline' }, s.slice(i + 1, end)));
        i = end + 1;
        continue;
      }
    }
    if (ch === '!' && s[i + 1] === '[') {
      const m = /^!\[((?:\\.|[^\]\\\n])*)\]\(([^)\n]*)\)/.exec(s.slice(i));
      if (m) { flush(); out.push(mdImage(m[1], m[2].trim(), key + 'i' + (k++))); i += m[0].length; continue; }
    }
    if (ch === '[') {
      const m = /^\[((?:\\.|[^\]\\\n])+)\]\(([^)\n]*)\)/.exec(s.slice(i));
      if (m) { flush(); out.push(mdLink(m[1], m[2].trim(), key + 'a' + (k++))); i += m[0].length; continue; }
    }
    if (ch === '*' && s[i + 1] === '*') {
      const end = s.indexOf('**', i + 2);
      if (end > i + 2) {
        flush();
        out.push(h('strong', { key: key + 'b' + (k++) }, mdInline(s.slice(i + 2, end), key + 'b' + k)));
        i = end + 2;
        continue;
      }
    }
    if (ch === '~' && s[i + 1] === '~') {
      const end = s.indexOf('~~', i + 2);
      if (end > i + 2) {
        flush();
        out.push(h('del', { key: key + 's' + (k++) }, mdInline(s.slice(i + 2, end), key + 's' + k)));
        i = end + 2;
        continue;
      }
    }
    if (ch === '*') {
      const end = s.indexOf('*', i + 1);
      if (end > i + 1 && !/\s/.test(s[i + 1])) {
        flush();
        out.push(h('em', { key: key + 'e' + (k++) }, mdInline(s.slice(i + 1, end), key + 'e' + k)));
        i = end + 1;
        continue;
      }
    }
    if (ch === '_' && (i === 0 || !/[A-Za-z0-9_]/.test(s[i - 1]))) {
      const end = s.indexOf('_', i + 1);
      if (end > i + 1 && !/\s/.test(s[i + 1]) && (end + 1 >= s.length || !/[A-Za-z0-9_]/.test(s[end + 1]))) {
        flush();
        out.push(h('em', { key: key + 'e' + (k++) }, mdInline(s.slice(i + 1, end), key + 'e' + k)));
        i = end + 1;
        continue;
      }
    }
    buf += ch;
    i++;
  }
  flush();
  return out;
}

function mdInlineLines(text, key) {
  const lines = String(text || '').split('\n');
  const out = [];
  lines.forEach((line, i) => {
    if (i) out.push(h('br', { key: key + 'br' + i }));
    const parts = mdInline(line, key + 'l' + i);
    if (parts) out.push(...(Array.isArray(parts) ? parts : [parts]));
  });
  return out;
}

function mdIsBlockStart(lines, i) {
  const line = lines[i];
  if (MD_FENCE_LINE.test(line)) return true;
  if (/^ {0,3}#{1,6}\s+/.test(line)) return true;
  if (/^ {0,3}([-*_])(?:\s*\1){2,}\s*$/.test(line)) return true;
  if (/^ {0,3}>\s?/.test(line)) return true;
  if (/^ {0,3}([-*+]|\d+[.)])\s+/.test(line)) return true;
  if (line.includes('|') && i + 1 < lines.length && mdTableSep(lines[i + 1])) return true;
  return false;
}

function renderMarkdown(text) {
  const src = String(text || '').replace(/\r\n?/g, '\n');
  if (!src) return null;
  const lines = src.split('\n');
  const out = [];
  let i = 0;
  let n = 0;
  while (i < lines.length) {
    const line = lines[i];
    if (!line.trim()) { i++; continue; }
    const fence = /^ {0,3}(`{3,}|~{3,})\s*([^\s`]*)/.exec(line);
    if (fence) {
      const ch = fence[1][0], len = fence[1].length, lang = fence[2] || '';
      const close = new RegExp('^ {0,3}' + (ch === '`' ? '`' : '~') + '{' + len + ',}\\s*$');
      const buf = [];
      i++;
      while (i < lines.length && !close.test(lines[i])) { buf.push(lines[i]); i++; }
      if (i < lines.length) i++;
      out.push(h('pre', { key: 'md' + (n++), className: 'ol-md-code' },
        h('code', { 'data-lang': lang || undefined }, buf.join('\n'))));
      continue;
    }
    const hd = /^ {0,3}(#{1,6})\s+(.*?)\s*#*\s*$/.exec(line);
    if (hd) {
      out.push(h('h' + hd[1].length, { key: 'md' + (n++), className: 'ol-md-h' }, mdInline(hd[2], 'h' + n)));
      i++;
      continue;
    }
    if (/^ {0,3}([-*_])(?:\s*\1){2,}\s*$/.test(line)) {
      out.push(h('hr', { key: 'md' + (n++), className: 'ol-md-hr' }));
      i++;
      continue;
    }
    if (/^ {0,3}>\s?/.test(line)) {
      const buf = [];
      while (i < lines.length && /^ {0,3}>\s?/.test(lines[i])) {
        buf.push(lines[i].replace(/^ {0,3}>\s?/, ''));
        i++;
      }
      out.push(h('blockquote', { key: 'md' + (n++), className: 'ol-md-quote' }, mdInlineLines(buf.join('\n'), 'q' + n)));
      continue;
    }
    const li = /^ {0,3}([-*+]|\d+[.)])\s+(.*)$/.exec(line);
    if (li) {
      const ordered = /\d/.test(li[1][0]);
      const start = ordered ? parseInt(li[1], 10) : 1;
      const items = [];
      while (i < lines.length) {
        const m = /^ {0,3}([-*+]|\d+[.)])\s+(.*)$/.exec(lines[i]);
        if (m) { items.push([m[2]]); i++; }
        else if (lines[i].trim() && /^\s+/.test(lines[i]) && items.length) {
          items[items.length - 1].push(lines[i].trim());
          i++;
        } else break;
      }
      out.push(h(ordered ? 'ol' : 'ul', {
        key: 'md' + (n++), className: 'ol-md-list',
        ...(ordered && start !== 1 ? { start } : {})
      }, items.map((item, idx) => h('li', { key: idx }, mdInlineLines(item.join('\n'), 'li' + n + '_' + idx)))));
      continue;
    }
    if (line.includes('|') && i + 1 < lines.length && mdTableSep(lines[i + 1])) {
      const head = mdCells(line);
      const rows = [];
      let j = i + 2;
      for (; j < lines.length && lines[j].includes('|'); j++) {
        const row = mdCells(lines[j]);
        if (row.length !== head.length) break;
        rows.push(row);
      }
      if (head.length >= 2) {
        out.push(h(MdTable, { key: 'md' + (n++), part: { head, rows } }));
        i = j;
        continue;
      }
    }
    const buf = [];
    while (i < lines.length && lines[i].trim() && (buf.length === 0 || !mdIsBlockStart(lines, i))) {
      buf.push(lines[i]);
      i++;
    }
    if (buf.length) out.push(h('p', { key: 'md' + (n++), className: 'ol-md-p' }, mdInlineLines(buf.join('\n'), 'p' + n)));
  }
  return out;
}

// 思考区文本渲染：与 WinForms ChatTextStyler.ApplyThinking 同一口径（浅色主题）——工具行只染名字与方括号
// （琥珀粗体），「→ 成功 / → 失败 / · 失败」只染标记本身，其余（前缀、参数、耗时、正文）保持思考区字色。
// FCTB 专属的折叠标记、围栏代码高亮不在 Web 复刻。
const THINK_TOOL_LINE = /^(\s*>>\s+(?:>\s+)?)([A-Za-z_][\w\-.]*)(\[.*)$/;
const THINK_TOOL_OLD = /^(\s*»\s*(?:#\d+\s+)?\S+\s*\(.*)$/;
const THINK_STATUS = /(→\s*成功|→\s*失败|·\s*失败)/;
function renderThinkingText(text) {
  const out = [];
  const pushStatus = (s, key) => {
    s.split(THINK_STATUS).forEach((part, j) => {
      if (!part) return;
      out.push(j % 2
        ? h('span', { key: key + '_' + j, className: part.includes('成功') ? 'ol-think-ok' : 'ol-think-fail' }, part)
        : part);
    });
  };
  (text || '').split('\n').forEach((line, i) => {
    if (i) out.push('\n');
    const old = THINK_TOOL_OLD.exec(line);
    if (old) { out.push(h('span', { key: 'o' + i, className: 'ol-think-tool' }, old[1])); return; }
    const m = THINK_TOOL_LINE.exec(line);
    if (!m) { pushStatus(line, 'l' + i); return; }
    const tail = m[3];
    const close = tail.lastIndexOf(']');
    out.push(m[1], h('span', { key: 'n' + i, className: 'ol-think-tool' }, m[2] + '['));
    pushStatus(tail.slice(1, close < 0 ? tail.length : close), 'a' + i);
    if (close >= 0) {
      out.push(h('span', { key: 'b' + i, className: 'ol-think-tool' }, ']'));
      pushStatus(tail.slice(close + 1), 'p' + i);
    }
  });
  return out;
}

// 「让他收尾」图标（与 WinForms 的 ChatThinkingIcons 同一造型）：机器人头像 + 右上角徽章（红环叉 / 橙叹号）。
function botIcon(done) {
  return h('svg', { width: 16, height: 16, viewBox: '0 0 24 24', style: { display: 'block' } },
    h('rect', { x: 9.4, y: 3.8, width: 1.4, height: 4.6, rx: 0.7, fill: '#1677ff' }),
    h('circle', { cx: 10.1, cy: 2.9, r: 1.35, fill: '#1677ff' }),
    h('rect', { x: 2.6, y: 8, width: 15, height: 12.6, rx: 4, fill: '#1677ff' }),
    h('circle', { cx: 7, cy: 12.2, r: 1.3, fill: '#fff' }),
    h('circle', { cx: 13.2, cy: 12.2, r: 1.3, fill: '#fff' }),
    h('rect', { x: 6.4, y: 14.4, width: 7.4, height: 4.6, rx: 1.3, fill: '#fff' }),
    h('circle', { cx: 19.4, cy: 5.6, r: 4.8, fill: '#fff' }),
    done
      ? h('circle', { cx: 19.4, cy: 5.6, r: 3.5, fill: 'none', stroke: '#e5484d', strokeWidth: 1.7 })
      : h('rect', { x: 18.5, y: 2.9, width: 1.8, height: 3.3, rx: 0.9, fill: '#c2410c' }),
    done
      ? h('line', { x1: 17.1, y1: 7.9, x2: 21.7, y2: 3.3, stroke: '#e5484d', strokeWidth: 1.7, strokeLinecap: 'round' })
      : h('circle', { cx: 19.4, cy: 7.9, r: 1, fill: '#c2410c' }));
}

// 马形 eval 角标（与 WinForms 的 EvalTagIcon 同造型）：只在合格评测轮的用户气泡 gutter 上出现（§6.3）。
function EvalTagIcon() {
  return h('svg', { width: 14, height: 14, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor',
      strokeWidth: 1.8, strokeLinecap: 'round', strokeLinejoin: 'round', 'aria-hidden': 'true' },
    h('path', { d: 'M4 19c2-1.4 4-2 6-2 3.2 0 5.6-1.2 7.4-3.4 1.2-1.4 1.8-3 2.6-5.6l-2.8 1.6c-1.2.6-2.2.4-3-.6L12 6.8c-.6-.8-1.6-1-2.6-.6-1.6.6-2.8 2-3.4 4-.6 1.8-.8 3.8-.8 5.6 0 1.2-.4 2-1.2 3.2z' }),
    h('circle', { cx: 11.6, cy: 7.4, r: 0.9, fill: 'currentColor', stroke: 'none' }));
}

// 行尾悬停操作按钮的图标（与 WinForms ChatActionButton 同造型）：撤回 = 带缺口的圆弧 + 端头箭头；复制 = 两张叠放的方框。
function UndoIcon() {
  return h('svg', { width: 16, height: 16, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor',
      strokeWidth: 1.6, strokeLinecap: 'round', strokeLinejoin: 'round', 'aria-hidden': 'true' },
    h('path', { d: 'M5.2 9.5a7.2 7.2 0 1 1-.6 6.2' }),
    h('path', { d: 'M4.6 5.2v4.6h4.6' }));
}
function CopyIcon() {
  return h('svg', { width: 16, height: 16, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor',
      strokeWidth: 1.6, strokeLinecap: 'round', strokeLinejoin: 'round', 'aria-hidden': 'true' },
    h('rect', { x: 5, y: 3.5, width: 9, height: 12 }),
    h('rect', { x: 10, y: 8.5, width: 9, height: 12 }));
}

function imgFileSrc(path, workspace) {
  const p = String(path || '');
  if (!p) return '';
  const relative = !/^(?:[A-Za-z]:[\\/]|\\\\|\/)/.test(p);
  return '/api/file?path=' + encodeURIComponent(p)
    + (relative && workspace ? '&workspace=' + encodeURIComponent(workspace) : '');
}

// 正文图片行：多图网格（模型给了行列就沿用，否则按宽度自动排），点击打开大图预览。
function ImageGrid({ row, workspace, onOpen }) {
  const paths = (row?.paths || []).filter(Boolean);
  if (!paths.length) return null;
  const count = paths.length;
  let rows = Math.max(0, Number(row.rows) || 0);
  let cols = Math.max(0, Number(row.cols) || 0);
  if (cols > 0) {
    cols = Math.max(1, cols);
    rows = Math.max(rows, Math.ceil(count / cols));
  } else if (rows > 0) {
    rows = Math.max(1, rows);
    cols = Math.ceil(count / rows);
  }
  const style = cols > 0
    ? { gridTemplateColumns: `repeat(${cols}, minmax(0, 1fr))` }
    : { gridTemplateColumns: 'repeat(auto-fit, minmax(min(140px, 100%), 1fr))' };
  return h('div', { className: 'ol-imgrow' },
    row.caption ? h('div', { className: 'ol-imgcaption' }, row.caption) : null,
    h('div', { className: 'ol-imggrid', style },
      paths.map((p, i) => h('button', {
        key: i, type: 'button', className: 'ol-imgcell', title: p,
        onClick: () => onOpen(paths, i)
      }, h('img', { src: imgFileSrc(p, workspace), alt: '', loading: 'lazy' })))));
}

// 图片预览浮层：滚轮/上下键缩放，左右键只在本行图片间切换，拖动平移，ESC/点背景关闭。
function ImageViewer({ paths, index, workspace, onIndex, onClose }) {
  const safeIndex = Math.max(0, Math.min(paths.length - 1, index));
  const current = paths[safeIndex] || '';
  const [scale, setScale] = useState(1);
  const [offset, setOffset] = useState({ x: 0, y: 0 });
  const scaleRef = useRef(1);
  const viewerRef = useRef(null);
  const drag = useRef(null);
  const applyScale = v => {
    scaleRef.current = v;
    setScale(v);
    if (v <= 1) setOffset({ x: 0, y: 0 });
  };
  const zoomBy = factor => applyScale(Math.max(0.2, Math.min(8, scaleRef.current * factor)));
  useEffect(() => {
    scaleRef.current = 1;
    setScale(1);
    setOffset({ x: 0, y: 0 });
  }, [safeIndex, current]);
  useEffect(() => {
    const onKey = e => {
      if (e.key === 'Escape') { e.preventDefault(); onClose(); }
      else if (e.key === 'ArrowLeft') { if (safeIndex > 0) { e.preventDefault(); onIndex(safeIndex - 1); } }
      else if (e.key === 'ArrowRight') { if (safeIndex < paths.length - 1) { e.preventDefault(); onIndex(safeIndex + 1); } }
      else if (e.key === 'ArrowUp') { e.preventDefault(); zoomBy(1.1); }
      else if (e.key === 'ArrowDown') { e.preventDefault(); zoomBy(0.9); }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [safeIndex, current, paths.length, onIndex, onClose]);
  useEffect(() => {
    const el = viewerRef.current;
    if (!el) return;
    const onWheel = e => {
      e.preventDefault();
      zoomBy(e.deltaY < 0 ? 1.1 : 0.9);
    };
    el.addEventListener('wheel', onWheel, { passive: false });
    return () => el.removeEventListener('wheel', onWheel);
  }, []);
  const onMouseDown = e => {
    if (e.button !== 0 || scaleRef.current <= 1) return;
    e.preventDefault();
    const start = { x: e.clientX, y: e.clientY, ox: offset.x, oy: offset.y };
    drag.current = start;
    const move = ev => {
      if (!drag.current) return;
      setOffset({ x: drag.current.ox + (ev.clientX - drag.current.x), y: drag.current.oy + (ev.clientY - drag.current.y) });
    };
    const up = () => {
      drag.current = null;
      window.removeEventListener('mousemove', move);
      window.removeEventListener('mouseup', up);
    };
    window.addEventListener('mousemove', move);
    window.addEventListener('mouseup', up);
  };
  const step = delta => {
    const next = safeIndex + delta;
    if (next >= 0 && next < paths.length) onIndex(next);
  };
  return h('div', {
    className: 'ol-imgviewer', ref: viewerRef,
    onClick: e => { if (e.target === e.currentTarget) onClose(); }
  },
    h('img', {
      className: 'ol-imgviewer-img', src: imgFileSrc(current, workspace), alt: '', title: current,
      draggable: false, onMouseDown,
      style: { transform: `translate(${offset.x}px, ${offset.y}px) scale(${scale})` }
    }),
    h('button', {
      type: 'button', className: 'ol-imgviewer-close', title: t('关闭'),
      onClick: e => { e.stopPropagation(); onClose(); }
    }, '✕'),
    h('div', { className: 'ol-imgviewer-bar', onClick: e => e.stopPropagation() },
      h('button', { type: 'button', disabled: safeIndex <= 0, title: t('上一张'), onClick: () => step(-1) }, '‹'),
      h('span', null, (safeIndex + 1) + ' / ' + paths.length + ' · ' + Math.round(scale * 100) + '%'),
      h('button', { type: 'button', disabled: safeIndex >= paths.length - 1, title: t('下一张'), onClick: () => step(1) }, '›')));
}

function Turn({ turn, turnIndex, thinkKey, bodyRef, throttle, onSkip, onFinish, onHurry, onEvalTag, onUndo, onCopy, stepsHint, roundSeconds, workspace, markdownEnabled = true }) {
  // 角色靠左右位置区分（用户靠右、宽度封顶一半；助手贴左占满），不再显示「你 / OpenLoop」标注。
  const imageRows = (turn.imageRows || []).filter(r => r && (r.paths || []).length);
  const [preview, setPreview] = useState(null);
  const hasAi = !!(turn.assistant || turn.reasoning || turn.timeline || turn.toolLines || (turn.phases || []).length || imageRows.length);
  // 宿主拼在用户消息前面的说明块（技能展开 / TCF 启用提示）：与桌面壳同一口径，
  // 单独一条淡黄底、默认收起，用户气泡里只留用户自己写的那段。
  const host = turn.hostPrefix || '';
  const user = turn.user || '';
  const userBody = host && user.startsWith(host) ? user.slice(host.length).replace(/^[\r\n]+/, '') : user;
  // 回调轮（suppressUi）：回调全文已回挂发起轮 Notes，用户行不单独显示（模型回应照常）
  const hideUser = turn.suppressUi;
  // 「工作中…」胶囊的进度（N 步 · M 分钟）：与 WinForms 同一条信息，用户据此判断是不是在空转。
  // 步数取「模型请求数」（与折叠头「第 N 步」同口径）；turn.steps 是工具调用数，并行/原生调用时会大得多。
  const progressSteps = (turn.modelSteps || 0) > 0 ? turn.modelSteps : (turn.steps || 0);
  const progress = turn.streaming
    ? (progressSteps > 0 ? ' · ' + progressSteps + ' 步' : '')
      + (roundSeconds >= 60 ? ' · ' + Math.floor(roundSeconds / 60) + ' 分钟' : '')
    : '';
  const noticeLabel = turn.noticeKind === 'mention' ? t('会话私信')
    : turn.noticeKind === 'puppet' ? t('Puppet 动作')
    : turn.noticeKind === 'security' ? t('安全回顾')
    : turn.noticeKind === 'host' ? t('宿主提示') : t('协作提示');
  // 轮内插进来的宿主消息（后台回调等）：与 WinForms 同一套宿主提示折行，紧跟用户消息
  const notes = turn.notes || [];
  const noteSummary = (n) => {
    const label = n.kind === 'collab' ? t('协作提示') : n.kind === 'host' ? t('宿主提示')
      : n.kind === 'security' ? t('安全回顾')
      : n.kind === 'compact' ? t('上下文压缩') : '';
    const first = (n.text || '').split('\n')[0];
    return label ? label + ' · ' + first : first;
  };
  // 失败说明（A 侧拼的「执行失败：…」）不是模型正文：整段弱化、前缀深红，与 WinForms ChatFlow 同一口径
  const failPrefix = '执行失败：';
  const failed = (turn.assistant || '').startsWith(failPrefix);
  // 护栏「柔性收尾」正文：整段用强调色（与 WinForms ChatFlow 同一口径）
  const guardStop = (turn.assistant || '').startsWith('（本轮提前收尾）');
  // 宿主声明的首句（预算/上限、空正文/拦截、停止/中断、压缩进度）：强调色加粗，其余保持正文色
  const notice = failed ? null : hostNoticeHead(turn.assistant);
  const mdCls = markdownEnabled ? ' ol-md' : '';
  const bodyChildren = failed
    ? [h('span', { key: 'fail', className: 'ol-fail-mark' }, failPrefix), turn.assistant.slice(failPrefix.length)]
    : notice
      ? [h('span', { key: 'head', className: 'ol-notice-head' }, notice.head), notice.rest]
      : markdownEnabled ? renderMarkdown(turn.assistant) : (turn.assistant || null);
  // 分段 Phases（与 WinForms 三档「流式输出样式」对齐）：每段 = 折叠思考（Thinking）+ 该段正文（Answer）。
  // 段带 step 锚点，流式时每步快照只在对应段内更新，不整块重建；无 phases（旧会话）回退整轮两块。
  const phases = (turn.phases || []).filter(p => p && (p.thinking || p.answer));
  const phased = phases.length > 0;
  // 轮内宿主消息（后台回调）按到达时的步号插在对应分段之后：全堆到整轮末尾会与发生顺序错位
  const noteAnchor = (n) => {
    // null = 没有锚点（手动 /compact、旧记录）：仍跟在整轮答复之后；自动压缩带步号，插在压缩那一步之后
    if (n.step === null || n.step === undefined) return -1;
    if (!phased) return -1;
    const step = n.step;
    let index = -2;   // 开轮就插进来的：排在第一段之前
    for (let i = 0; i < phases.length; i++) {
      const s = phases[i].step || 0;
      if (!s) return -1;
      if (s > step) break;
      index = i;
    }
    return index;
  };
  const noteNode = (n, i) => h('details', { key: 'note' + i, className: 'ol-details ol-notice' },
    h('summary', null, noteSummary(n)),
    h('pre', null, n.text || ''));
  const notesAt = (index) => notes.map((n, i) => noteAnchor(n) === index ? noteNode(n, i) : null);
  // 没有步锚点的（上下文压缩摘要 / 旧记录）：仍跟在整轮答复之后，摘要落在被压缩的内容下方
  const looseNotes = notes.map((n, i) => noteAnchor(n) === -1 ? noteNode(n, i) : null);
  const leadingNotes = notes.map((n, i) => noteAnchor(n) === -2 ? noteNode(n, i) : null);
  // 折叠头摘要：首行（≤60 字符），与 WinForms ChatFlowItem.ThinkingHeaderText 同一口径
  const headLine = s => {
    const first = (s || '').split('\n')[0].trim();
    if (!first) return '';
    return first.length <= 60 ? first : first.slice(0, 60) + '…';
  };
  const answerBlock = phased
    ? [
        // 开轮就插进来的宿主消息排在第一段之前
        leadingNotes,
        ...phases.map((p, i) => h('div', { key: 'ph' + (p.step || i), className: 'ol-phase' },
        p.thinking ? h('details', {
          className: 'ol-details',
          open: thinkOpen(thinkKey + ':' + i) || undefined,
          onToggle: e => THINK_STATE.set(thinkKey + ':' + i, e.currentTarget.open)
        },
          h('summary', null, t('思考与工具过程') + (p.step ? ' · ' + tf('第 {n} 步', { n: p.step }) : '') + (headLine(p.thinking) ? ' · ' + headLine(p.thinking) : ''), h('span', { className: 'ol-expand-hint' }, t('（点击展开）'))),
          h('pre', null, renderThinkingText(p.thinking))) : null,
        p.answer ? h('div', { ref: i === phases.length - 1 ? bodyRef : undefined, className: 'ol-body' + mdCls + (failed ? ' ol-failed' : guardStop ? ' ol-accent' : '') },
          markdownEnabled ? renderMarkdown(p.answer) : p.answer) : null,
        // 这一步期间到达的宿主消息（后台回调）紧跟在这一段之后，不堆到整轮末尾
        notesAt(i)))
      ]
    : turn.assistant
      ? h('div', { ref: bodyRef, className: 'ol-body' + (failed ? ' ol-failed' : guardStop ? ' ol-accent' + mdCls : notice ? '' : mdCls) },
          bodyChildren)
      : null;
  return h('div', { className: 'ol-turn' },
    // 协作提示（agent 自动插入的仿用户消息）：折叠成一行标题 + 淡黄底，详情点开看。
    // 回调轮/安全回顾轮（suppressUi）整条提示不显示：前者全文已回挂到发起轮的 Notes 里，
    // 后者那段的统计清单只是给模型的输入（结论就是这一轮的正文），与 WinForms 把 User 置空同一口径。
    (turn.notice && !hideUser) ? h('details', { className: 'ol-details ol-notice' },
        h('summary', null, noticeLabel + ' · ' + user.split('\n')[0]),
        h('pre', null, user)) : null,
    (!turn.notice && host) ? h('details', { className: 'ol-details ol-notice' },
        h('summary', null, t('宿主提示') + ' · ' + host.split('\n')[0]),
        h('pre', null, host)) : null,
    // 回调轮（suppressUi）：用户行不显示——回调全文已回挂到发起轮的 Notes 里
    // 合格评测轮：用户气泡左侧 gutter 画马形角标（与 WinForms ChatFlow 的 EvalTag 同一口径，docs/DESIGN-HARNESS-EVOLUTION.md §6.3），
    // 点角标弹候选浮层开始评测（F-b3395994/F-c2cadff4：Web 壳补上）。
    (!turn.notice && userBody && !hideUser) ? h('div', { className: 'ol-msg ol-msg-user' },
      turn.evalEligible ? h('button', {
        type: 'button', className: 'ol-eval-tag', title: t('真实任务评测：点此选候选开始评测'),
        onClick: () => onEvalTag && onEvalTag(turn)
      }, EvalTagIcon()) : null,
      h('div', { className: 'ol-body' }, userBody)) : null,
    // 空助手轮（被「立即」消息顶替、正文没产出）不画空泡泡：下一轮就是用户的新消息
    (hasAi || turn.streaming) ? h('div', { className: 'ol-msg ol-msg-ai' + (turn.user && !turn.notice && !hideUser ? ' ol-msg-next' : '') },
      answerBlock,
      imageRows.map((r, i) => h(ImageGrid, {
        key: 'imgrow' + i, row: r, workspace,
        onOpen: (paths, idx) => setPreview({ paths, index: idx })
      })),
      preview ? h(ImageViewer, {
        paths: preview.paths, index: preview.index, workspace,
        onIndex: idx => setPreview(p => (p ? { ...p, index: idx } : p)),
        onClose: () => setPreview(null)
      }) : null,
      turn.streaming ? h('div', { style: { display: 'flex', alignItems: 'center', gap: 8 } },
        // 胶囊右键（限流时单击也开）：催促 / 让他收尾，限流再追加跳过限流；与 WinForms 同一套菜单
        h(Dropdown, {
          trigger: throttle ? ['click', 'contextMenu'] : ['contextMenu'],
          menu: {
            items: [
              { key: 'hurry', label: t('催促一下'), icon: botIcon(false) },
              { key: 'finish', label: t('让他收尾'), icon: botIcon(true) },
              ...(throttle
                ? [{ type: 'divider' }, ...[5, 10, 30].map(m => ({ key: 'skip' + m, label: tf('跳过限流 {n} 分钟', { n: m }) }))]
                : [])
            ],
            onClick: ({ key }) => {
              if (key === 'hurry') onHurry && onHurry();
              else if (key === 'finish') onFinish && onFinish();
              else if (key.startsWith('skip')) onSkip && onSkip(Number(key.slice(4)));
            }
          }
        }, throttle
          ? h('div', { className: 'ol-streaming ol-throttled', title: throttleHint(throttle) }, t('限流中…') + progress)
          : h('div', { className: 'ol-streaming' }, (turn.status || t('输出中…')) + progress)),
        // 步数超阈值才给「让他收尾」入口（宿主按步数判定；阈值读工作区账本 limit.steps_hint，0 = 关闭）
        stepsHint > 0 && progressSteps >= stepsHint && onFinish
          ? h(Button, { size: 'small', title: t('让他收尾'), style: { padding: '0 6px' }, onClick: () => onFinish() }, botIcon(true))
          : null) : null,
      // 无 phases 的旧会话退回整轮两块：整轮一个思考折叠区 + 一块原始工具轨迹（分段版思维已含在各段 Thinking 里）
      phased ? null
        : turn.reasoning ? h('details', {
            className: 'ol-details',
            open: thinkOpen(thinkKey + ':r') || undefined,
            onToggle: e => THINK_STATE.set(thinkKey + ':r', e.currentTarget.open)
          },
            h('summary', null, t('思考')),
            h('pre', null, renderThinkingText(turn.reasoning))) : null,
      phased ? null
        : (turn.timeline || turn.toolLines) ? h('details', {
            className: 'ol-details',
            open: thinkOpen(thinkKey + ':t') || undefined,
            onToggle: e => THINK_STATE.set(thinkKey + ':t', e.currentTarget.open)
          },
            h('summary', null, t('思考与工具过程') + (headLine(turn.timeline || turn.toolLines) ? ' · ' + headLine(turn.timeline || turn.toolLines) : ''), h('span', { className: 'ol-expand-hint' }, t('（点击展开）'))),
            h('pre', null, renderThinkingText(turn.timeline || turn.toolLines))) : null)
      : null,
    // 没有步锚点的轮内宿主消息（上下文压缩摘要 / 旧记录）：跟在整轮答复之后，
    // 摘要落在被压缩的正文下方
    looseNotes,
    // 行尾悬停操作（与 WinForms ChatFlowItem 的 btnUndo / btnCopy 同一套）：撤回 / 复制本条对话
    (onUndo || onCopy) ? h('div', { className: 'ol-actions' },
      onUndo ? h('button', { type: 'button', className: 'ol-action', title: t('撤回'),
        onClick: () => onUndo(turnIndex) }, UndoIcon()) : null,
      onCopy ? h('button', { type: 'button', className: 'ol-action', title: t('复制本条对话'),
        onClick: () => onCopy(turnIndex) }, CopyIcon()) : null) : null);
}

// 轮次按显示内容比较：快照每 800ms 一拍时只有正在跑的那一轮变，历史轮跳过重解析与重渲染。
function sameList(a, b, eq) {
  const x = a || [], y = b || [];
  if (x === y) return true;
  if (x.length !== y.length) return false;
  for (let i = 0; i < x.length; i++) if (!eq(x[i], y[i])) return false;
  return true;
}
function sameTurn(a, b) {
  if (a === b) return true;
  if (!a || !b) return false;
  return a.user === b.user && a.assistant === b.assistant
    && a.reasoning === b.reasoning && a.timeline === b.timeline && a.toolLines === b.toolLines
    && a.hostPrefix === b.hostPrefix && a.notice === b.notice && a.noticeKind === b.noticeKind
    && a.suppressUi === b.suppressUi && a.streaming === b.streaming
    && a.evalEligible === b.evalEligible && a.evalTurnIndex === b.evalTurnIndex && a.status === b.status
    && a.steps === b.steps && a.modelSteps === b.modelSteps
    && sameList(a.notes, b.notes, (x, y) => (!x || !y) ? x === y
      : x.text === y.text && x.kind === y.kind && x.step === y.step)
    && sameList(a.imageRows, b.imageRows, (x, y) => (!x || !y) ? x === y
      : x.caption === y.caption && x.rows === y.rows && x.cols === y.cols
        && sameList(x.paths, y.paths, (p, q) => p === q))
    && sameList(a.phases, b.phases, (x, y) => (!x || !y) ? x === y
      : x.step === y.step && x.thinking === y.thinking && x.answer === y.answer);
}
function sameThrottle(a, b) {
  if (a === b) return true;
  if (!a || !b) return false;
  return a.waiting === b.waiting && a.perMinute === b.perMinute
    && a.remaining === b.remaining && a.skipSeconds === b.skipSeconds;
}
function turnPropsEqual(a, b) {
  return a.thinkKey === b.thinkKey && a.turnIndex === b.turnIndex && a.stepsHint === b.stepsHint && a.roundSeconds === b.roundSeconds
    && a.markdownEnabled === b.markdownEnabled
    && a.onSkip === b.onSkip && a.onFinish === b.onFinish && a.onHurry === b.onHurry
    && a.onEvalTag === b.onEvalTag && a.onUndo === b.onUndo && a.onCopy === b.onCopy && a.bodyRef === b.bodyRef
    && a.workspace === b.workspace
    && sameThrottle(a.throttle, b.throttle) && sameTurn(a.turn, b.turn);
}
const TurnRow = React.memo(Turn, turnPropsEqual);

const GIT_STATE_TAG = {
  tracked: { label: '已跟踪', color: '#52c41a' },
  untracked: { label: '未跟踪', color: '#8c8c8c' },
  ignored: { label: '已忽略', color: '#8c8c8c' },
  modified: { label: '已修改', color: '#faad14' },
  added: { label: '新增', color: '#52c41a' },
  deleted: { label: '已删除', color: '#ff4d4f' },
  renamed: { label: '已重命名', color: '#1677ff' },
  conflict: { label: '冲突', color: '#ff4d4f' }
};

function TargetTreeDir({ root, dir, depth, nonce, onOpenFile, onMenu }) {
  const [data, setData] = useState(null);
  const [expanded, setExpanded] = useState({});
  useEffect(() => {
    let alive = true;
    api('/api/target/folder?root=' + encodeURIComponent(root) + '&dir=' + encodeURIComponent(dir))
      .then(r => { if (alive) setData(r); })
      .catch(e => { if (alive) setData({ children: [], error: e.message }); });
    return () => { alive = false; };
  }, [root, dir, nonce]);
  if (!data) return h('div', { style: { padding: '6px 12px' } }, h(Muted, null, t('读取中…')));
  if (data.error) return h('div', { style: { padding: '6px 12px' } }, h(Muted, null, data.error));
  if (!data.children?.length) return null;
  const parentDir = dir;
  return h('div', null, data.children.map(entry => {
    const tag = GIT_STATE_TAG[entry.state];
    const opened = !!expanded[entry.path];
    const rowStyle = {
      display: 'flex', alignItems: 'center', gap: 4, height: 24, paddingLeft: 6 + depth * 14,
      paddingRight: 8, fontSize: 12, cursor: 'pointer', whiteSpace: 'nowrap', userSelect: 'none'
    };
    const row = h('div', {
      className: 'ol-item', style: rowStyle, title: entry.path,
      onClick: e => { e.stopPropagation(); if (entry.folder) setExpanded(v => ({ ...v, [entry.path]: !v[entry.path] })); },
      onDoubleClick: e => { e.stopPropagation(); if (!entry.folder) onOpenFile(entry); }
    },
      entry.folder
        ? h('span', { style: { width: 12, color: 'var(--ol-muted)', fontSize: 10, flex: 'none' } }, opened ? '▾' : '▸')
        : h('span', { style: { width: 12, flex: 'none' } }),
      h(Icon, { name: entry.folder ? 'folder' : 'list', size: 13, color: entry.folder ? 'var(--ol-muted)' : 'var(--ol-text)' }),
      h('span', { style: { flex: 1, minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis' } }, entry.name),
      tag ? h('span', { title: t(tag.label), style: { width: 6, height: 6, borderRadius: 3, background: tag.color, flex: 'none' } }) : null);
    const menu = {
      items: [
        ...(tag ? [{ key: 'state', label: t(tag.label), disabled: true }, { type: 'divider' }] : []),
        { key: 'newfolder', label: t('新建文件夹') },
        { key: 'newfile', label: t('新建文件') },
        { type: 'divider' },
        { key: 'rename', label: t('重命名'), disabled: !entry },
        { key: 'delete', label: t('删除'), danger: true, disabled: !entry },
        { type: 'divider' },
        ...(!entry.folder ? [{ key: 'openfile', label: t('打开文件') }] : []),
        { key: 'reveal', label: t('打开路径') },
        { key: 'refresh', label: t('刷新') }
      ],
      onClick: ({ key, domEvent }) => { domEvent?.stopPropagation?.(); onMenu(entry, parentDir, key); }
    };
    return h('div', { key: entry.path },
      h(Dropdown, { trigger: ['contextMenu'], menu }, row),
      entry.folder && opened ? h(TargetTreeDir, {
        root, dir: entry.path, depth: depth + 1, nonce, onOpenFile, onMenu
      }) : null);
  }));
}

function TargetPanel({ workspace, sessionId, request, onClose, onState, onOpened }) {
  const [st, setSt] = useState(null);
  const [buffer, setBuffer] = useState('');
  const [dirty, setDirty] = useState(false);
  const [status, setStatus] = useState('clean');
  const [lastError, setLastError] = useState('');
  const [diskChanged, setDiskChanged] = useState(false);
  const [actual, setActual] = useState(false);
  const [showSource, setShowSource] = useState(false);
  const [mdView, setMdView] = useState(false);
  const [bannerHidden, setBannerHidden] = useState(false);
  const [undocked, setUndocked] = useState(false);
  const [history, setHistory] = useState([]);
  const [histPos, setHistPos] = useState(-1);
  const [outside, setOutside] = useState(false);
  const [treeNonce, setTreeNonce] = useState(0);
  const [botTurns, setBotTurns] = useState('');
  const [botSel, setBotSel] = useState('');
  const [ask, setAsk] = useState(null);
  const [inputAsk, setInputAsk] = useState(null);
  const [opening, setOpening] = useState(false);
  const [error, setError] = useState('');
  const baseTextRef = useRef('');
  const baseHashRef = useRef('');
  const bufRef = useRef('');
  const dirtyRef = useRef(false);
  const stateRef = useRef({});
  const historyRef = useRef([]);
  const histPosRef = useRef(-1);
  const currentRef = useRef(null);
  const lastNonceRef = useRef(-1);
  const outsideRef = useRef(false);
  const actualRef = useRef(false);
  const stRef = useRef(null);

  bufRef.current = buffer;
  dirtyRef.current = dirty;
  actualRef.current = actual;
  stRef.current = st;
  stateRef.current = { st, buffer, dirty, status, actual, showSource, mdView, bannerHidden, outside, history, histPos, baseHash: baseHashRef.current };

  const askChoice = opts => new Promise(resolve => {
    setAsk({ ...opts, resolve: value => { setAsk(null); resolve(value); } });
  });
  const askInput = (title, initial) => new Promise(resolve => {
    setInputAsk({ title, value: initial || '', resolve: value => { setInputAsk(null); resolve(value); } });
  });

  const saveTarget = async () => {
    const cur = stateRef.current;
    const s = stRef.current;
    if (!s || s.folder || s.bot || actualRef.current) return true;
    try {
      const r = await post('/api/target/save', {
        workspace: s.workspace || workspace, kind: s.kind, path: s.requestPath || '', outside: outsideRef.current,
        text: bufRef.current, baseHash: baseHashRef.current, bom: s.bom, crlf: s.crlf
      });
      baseTextRef.current = r.text || '';
      baseHashRef.current = r.hash || '';
      setSt(r);
      setBuffer(r.text || '');
      setDirty(false);
      setStatus('clean');
      setLastError('');
      setDiskChanged(false);
      message.success(t('已保存'));
      return true;
    } catch (e) {
      const msg = e.message || t('保存失败');
      setLastError(msg);
      setStatus('failed');
      setDirty(true);
      if (e.code === 'disk-changed') setDiskChanged(true);
      message.error(t('保存失败：') + msg);
      return false;
    }
  };

  const resolveDirty = async action => {
    if (!dirtyRef.current) return true;
    const s = stRef.current;
    if (s?.persistent) {
      await saveTarget();
      return true;
    }
    const answer = await askChoice({
      title: t('有未保存的修改'),
      text: tf('目标「{title}」还有未保存的修改，{action}前要先保存吗？', { title: s?.title || '', action }),
      buttons: [
        { key: 'save', label: t('保存'), primary: true },
        { key: 'discard', label: t('放弃') },
        { key: 'cancel', label: t('取消') }
      ]
    });
    if (answer === 'save') return await saveTarget();
    if (answer === 'discard') {
      setBuffer(baseTextRef.current);
      setDirty(false);
      setStatus('clean');
      setDiskChanged(false);
      return true;
    }
    return false;
  };

  const applyState = (r, info, opts = {}) => {
    setSt(r);
    setBuffer(r.text || '');
    baseTextRef.current = r.text || '';
    baseHashRef.current = r.hash || '';
    setDirty(false);
    setStatus('clean');
    setLastError('');
    setDiskChanged(false);
    setActual(false);
    setShowSource(false);
    setMdView(false);
    setBannerHidden(false);
    setError('');
    setOutside(!!info.outside);
    outsideRef.current = !!info.outside;
    currentRef.current = info;
    if (!opts.skipHistory && (r.kind === 'file' || r.kind === 'folder')) {
      const entry = { kind: r.kind, path: r.requestPath || r.path, outside: !!info.outside };
      let h = historyRef.current.slice(0, histPosRef.current + 1);
      const last = h[h.length - 1];
      if (!last || last.kind !== entry.kind || last.path !== entry.path) {
        h = [...h, entry];
        if (h.length > 50) h = h.slice(h.length - 50);
        historyRef.current = h;
        histPosRef.current = h.length - 1;
        setHistory(h);
        setHistPos(histPosRef.current);
      }
    }
    if (r.bot) {
      const first = (r.botEntries || [])[0]?.id || '';
      setBotSel(first);
      setBotTurns('');
      if (first) loadBot(first, r.workspace);
    } else {
      setBotTurns('');
      setBotSel('');
    }
    if (r.folder) setTreeNonce(n => n + 1);
    onOpened && onOpened(true);
  };

  const loadBot = async (id, ws) => {
    if (!id) { setBotTurns(''); return; }
    setBotSel(id);
    try {
      const r = await api('/api/target/bot?workspace=' + encodeURIComponent(ws || workspace) + '&id=' + encodeURIComponent(id));
      setBotTurns(r?.turns || '');
    } catch (e) {
      setBotTurns(t('读取失败：') + e.message);
    }
  };

  const openTarget = async (kind, path, opts = {}) => {
    if (!opts.skipDirty && !(await resolveDirty(opts.action || t('切换目标')))) {
      if (opts.fromRequest) onOpened && onOpened(false);
      return false;
    }
    setOpening(true);
    setError('');
    const tryOpen = async approve => {
      const qs = '?workspace=' + encodeURIComponent(opts.workspace || workspace)
        + '&kind=' + encodeURIComponent(kind || '')
        + '&path=' + encodeURIComponent(path || '')
        + (approve ? '&outside=1' : '');
      return await api('/api/target/open' + qs);
    };
    let approved = !!opts.outside;
    try {
      let r;
      try {
        r = await tryOpen(approved);
      } catch (e) {
        if (e.code === 'outside') {
          const answer = await askChoice({
            title: t('打开工作区外的路径？'),
            text: t('这个路径在工作区外：') + (e.payload?.error || path) + '\n' + t('打开后可以查看和编辑它。'),
            buttons: [
              { key: 'ok', label: t('打开'), primary: true },
              { key: 'cancel', label: t('取消') }
            ]
          });
          if (answer !== 'ok') { if (opts.fromRequest) onOpened && onOpened(false); return false; }
          approved = true;
          r = await tryOpen(true);
        } else {
          throw e;
        }
      }
      const info = {
        kind: kind || r.kind, path: path || '', outside: approved,
        resolvedPath: r.requestPath || r.path
      };
      applyState(r, info, opts);
      return true;
    } catch (e) {
      setError(t('打开目标失败：') + e.message);
      message.error(t('打开目标失败：') + e.message);
      if (opts.fromRequest) onOpened && onOpened(false);
      return false;
    } finally {
      setOpening(false);
    }
  };

  useEffect(() => {
    if (!request || lastNonceRef.current === request.nonce) return;
    lastNonceRef.current = request.nonce;
    openTarget(request.kind, request.path || '', {
      fromRequest: true, outside: !!request.outside, workspace
    });
  }, [request?.nonce, workspace]);

  useEffect(() => {
    onState && onState(st ? { ...st, buffer, dirty, actual, status, diskChanged, bannerHidden, outside } : null);
  }, [st, buffer, dirty, actual, status, diskChanged, bannerHidden, outside]);

  useEffect(() => {
    if (!st || st.folder || st.bot) return;
    const cur = currentRef.current;
    if (!cur) return;
    let alive = true;
    const timer = setInterval(async () => {
      if (document.hidden || opening) return;
      const s = stRef.current;
      const info = currentRef.current;
      if (!s || !info) return;
      try {
        const qs = '?workspace=' + encodeURIComponent(s.workspace || workspace)
          + '&kind=' + encodeURIComponent(info.kind || '')
          + '&path=' + encodeURIComponent(info.path || '')
          + (outsideRef.current ? '&outside=1' : '');
        const r = await api('/api/target/check' + qs);
        if (!alive || !stRef.current) return;
        const changed = (r.hash || '') !== baseHashRef.current;
        if (!changed) return;
        if (dirtyRef.current) {
          setDiskChanged(true);
          return;
        }
        const full = await api('/api/target/open' + qs);
        if (!alive) return;
        setSt(full);
        setBuffer(full.text || '');
        baseTextRef.current = full.text || '';
        baseHashRef.current = full.hash || '';
        setDiskChanged(false);
        setStatus('clean');
        setLastError('');
      } catch { /* 下一拍再试 */ }
    }, 3000);
    return () => { alive = false; clearInterval(timer); };
  }, [st?.kind, st?.folder, st?.bot, st?.workspace, workspace, opening]);

  useEffect(() => {
    if (!st?.persistent || st.folder || st.bot || actual || !dirty) return;
    const timer = setTimeout(() => { saveTarget(); }, 900);
    return () => clearTimeout(timer);
  }, [buffer, dirty, st?.persistent, st?.folder, st?.bot, actual]);

  const handleClose = async () => {
    if (!(await resolveDirty(t('关闭')))) return;
    setUndocked(false);
    onClose && onClose();
  };

  const navigate = async delta => {
    const next = histPosRef.current + delta;
    const list = historyRef.current;
    if (next < 0 || next >= list.length) return;
    const e = list[next];
    const ok = await openTarget(e.kind, e.path, { skipHistory: true, outside: e.outside, action: t('切换目标') });
    if (ok) {
      histPosRef.current = next;
      setHistPos(next);
    }
  };

  const onBufferChange = e => {
    const v = e.target.value;
    setBuffer(v);
    if (st?.persistent) {
      setDirty(v !== baseTextRef.current);
      setStatus(v !== baseTextRef.current ? 'dirty' : 'clean');
    } else {
      const isDirty = v !== baseTextRef.current;
      setDirty(isDirty);
      setStatus(isDirty ? 'dirty' : 'clean');
      if (!isDirty) setLastError('');
    }
  };

  const switchActual = async toActual => {
    if (toActual === actual) return;
    if (toActual && dirtyRef.current && !st?.persistent) {
      if (!(await resolveDirty(t('切换到「实际」')))) return;
    }
    setActual(toActual);
  };

  const folderAction = async (entry, parentDir, key) => {
    const root = st?.path || '';
    try {
      if (key === 'refresh') { setTreeNonce(n => n + 1); return; }
      if (key === 'openfile') { await openTarget('file', entry.path, { action: t('切换目标') }); return; }
      if (key === 'reveal') { await post('/api/open-path', { path: entry?.path || root }); return; }
      if (key === 'newfolder' || key === 'newfile') {
        const folder = key === 'newfolder';
        const name = await askInput(folder ? t('新建文件夹') : t('新建文件'), '');
        if (!name || !name.trim()) return;
        const parent = entry && entry.folder ? entry.path : (entry ? entry.path.replace(/[\\/][^\\/]+$/, '') : parentDir);
        const sep = parent.includes('\\') ? '\\' : '/';
        await post('/api/target/folder', {
          action: 'create', root, path: parent.replace(/[\\/]$/, '') + sep + name.trim(), folder
        });
        setTreeNonce(n => n + 1);
        return;
      }
      if (key === 'rename') {
        const name = await askInput(t('重命名'), entry.name);
        if (!name || !name.trim() || name.trim() === entry.name) return;
        await post('/api/target/folder', { action: 'rename', root, path: entry.path, name: name.trim() });
        setTreeNonce(n => n + 1);
        return;
      }
      if (key === 'delete') {
        const answer = await askChoice({
          title: t('删除') + ' ' + entry.name + '？',
          text: entry.folder ? t('会把整个文件夹连同里面内容一起删除，不可恢复。') : t('文件会被直接删除，不可恢复。'),
          buttons: [
            { key: 'delete', label: t('删除'), danger: true, primary: true },
            { key: 'cancel', label: t('取消') }
          ]
        });
        if (answer !== 'delete') return;
        await post('/api/target/folder', { action: 'delete', root, path: entry.path });
        setTreeNonce(n => n + 1);
      }
    } catch (e) {
      message.error(t('操作失败：') + e.message);
    }
  };

  const panelTitle = st
    ? (st.title || st.kind) + (st.missing ? ' ' + t('（文件不存在）') : '')
    : (opening ? t('读取中…') : '');
  const web = !!st?.web;
  const preview = web && st.editor !== 'gltf' && !showSource;
  const renderMd = !!st?.isMarkdown && mdView && !actual && !preview && st.kind !== 'folder' && !st.bot;
  const readOnly = actual || st?.bot;
  const showSaveBtn = st && st.kind !== 'folder' && !st.bot && !(st.persistent && status !== 'failed');
  const saveIcon = status === 'pendingSave' ? 'clock' : status === 'failed' ? 'warn' : status === 'dirty' ? 'edit' : 'save';
  const saveColor = status === 'failed' ? 'var(--ol-error, #ff4d4f)' : (status === 'dirty' || status === 'pendingSave') ? '#faad14' : 'var(--ol-muted)';

  const bannerText = (() => {
    if (!st) return '';
    if (st.folder) return t('文件夹目标：增删改直接落盘，没有「保存」这一步；双击文件可打开为文件目标。');
    if (st.bot) return t('Bot 历史是运行记录，只读；点一条在下面看轮次。');
    if (st.kind === 'file') return t('这是文件目标：改动只进内存缓冲，点保存按钮才写盘；预览按已保存版本刷新。');
    const candidate = st.candidate ? t('（A/B 评测候选包：未过考核不生效）') : '';
    return t('目标可逐条修订，确认后点保存；也可以直接在会话里让 agent 帮忙修改。') + candidate;
  })();

  const body = (() => {
    if (error && !st) return h('div', { style: { padding: 16 } }, h(Muted, null, error));
    if (!st) return h('div', { style: { padding: 16 } }, h(Muted, null, opening ? t('读取中…') : t('目标面板')));
    if (st.folder) return h('div', { className: 'ol-scroll', style: { flex: 1, minHeight: 0, padding: '4px 0' } },
      h(TargetTreeDir, {
        root: st.path, dir: st.path, depth: 0, nonce: treeNonce,
        onOpenFile: entry => openTarget('file', entry.path, { action: t('切换目标') }),
        onMenu: folderAction
      }));
    if (st.bot) return h('div', { style: { flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column' } },
      h('div', { className: 'ol-scroll', style: { maxHeight: 220, flex: 'none', borderBottom: '1px solid var(--ol-border)', padding: '2px 0' } },
        (st.botEntries || []).length === 0
          ? h('div', { style: { padding: 10 } }, h(Muted, null, t('还没有 Bot 会话历史')))
          : (st.botEntries || []).map(e => h('div', {
              key: e.id, className: 'ol-item', onClick: () => loadBot(e.id, st.workspace),
              style: { padding: '5px 10px', fontSize: 12, cursor: 'pointer', background: botSel === e.id ? 'var(--ol-selected, rgba(22,119,255,.12))' : undefined }
            }, h('div', { style: { overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } }, e.title || e.id),
              h(Muted, null, e.updatedAt + ' · ' + e.steps + ' ' + t('步'))))),
      h('pre', { className: 'ol-tools', style: { flex: 1, minHeight: 0, margin: 0, borderRadius: 0, border: 'none', padding: 12, whiteSpace: 'pre-wrap', overflow: 'auto' } }, botTurns));
    if (preview) {
      return h('iframe', {
        title: panelTitle,
        srcDoc: buffer,
        sandbox: 'allow-scripts allow-same-origin',
        style: { flex: 1, minHeight: 0, width: '100%', border: 'none', background: '#fff' }
      });
    }
    if (renderMd) {
      return h('div', { className: 'ol-scroll', style: { flex: 1, minHeight: 0, padding: '10px 14px', overflow: 'auto', fontSize: 13, lineHeight: 1.6 } },
        h('div', { className: 'ol-md' }, renderMarkdown(buffer)));
    }
    const shown = actual ? (st.actualText || '') : buffer;
    return h('textarea', {
      value: shown,
      readOnly: readOnly,
      spellCheck: false,
      onChange: readOnly ? undefined : onBufferChange,
      onKeyDown: e => {
        if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 's') {
          e.preventDefault();
          if (!readOnly && !st.persistent) saveTarget();
        }
      },
      style: {
        flex: 1, minHeight: 0, width: '100%', resize: 'none', border: 'none', outline: 'none',
        padding: '8px 14px 10px 18px', background: 'var(--ol-surface)', color: 'var(--ol-text)',
        fontFamily: st.isMarkdown || st.editor === 'text' ? 'Consolas, "Microsoft YaHei UI", monospace' : '"Microsoft YaHei UI", sans-serif',
        fontSize: 13, lineHeight: 1.55, whiteSpace: 'pre', overflow: 'auto', boxSizing: 'border-box'
      }
    });
  })();

  const toolbar = h('div', {
    style: {
      height: 36, flex: 'none', display: 'flex', alignItems: 'center', gap: 2, padding: '0 4px',
      borderBottom: '1px solid var(--ol-border)', background: 'var(--ol-surface)'
    }
  },
    st?.isMarkdown && !web && !actual
      ? h(Tooltip, { title: mdView ? t('查看源码') : t('渲染 Markdown') },
          h(Button, { size: 'small', type: 'text', style: { width: 26, height: 26, padding: 0, flex: 'none', marginRight: 4 },
            onClick: () => setMdView(v => !v) }, h(Icon, { name: mdView ? 'edit' : 'eye', size: 14, color: 'var(--ol-text)' })))
      : null,
    h('div', {
      title: st?.path || '', style: { flex: 1, minWidth: 0, fontSize: 13, fontWeight: 600, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap', paddingLeft: 4 }
    }, panelTitle),
    h(Tooltip, { title: t('后退') },
      h(Button, { size: 'small', type: 'text', disabled: histPos <= 0, style: { width: 26, height: 26, padding: 0, flex: 'none' },
        onClick: () => navigate(-1) }, h(Icon, { name: 'panelopen', size: 14, color: 'var(--ol-muted)' }))),
    h(Tooltip, { title: t('前进') },
      h(Button, { size: 'small', type: 'text', disabled: histPos < 0 || histPos >= history.length - 1, style: { width: 26, height: 26, padding: 0, flex: 'none', marginRight: 4 },
        onClick: () => navigate(1) }, h(Icon, { name: 'panelclose', size: 14, color: 'var(--ol-muted)' }))),
    st?.hasActual && !web
      ? h(Segmented, {
          size: 'small', value: actual ? 'actual' : 'template',
          style: { fontSize: 12, flex: 'none', marginRight: 4 },
          onChange: v => switchActual(v === 'actual'),
          options: [{ label: t('模板'), value: 'template' }, { label: t('实际'), value: 'actual' }]
        }) : null,
    web && st.editor !== 'gltf'
      ? h(Tooltip, { title: showSource ? t('查看预览') : t('查看源码') },
          h(Button, { size: 'small', type: 'text', style: { width: 26, height: 26, padding: 0, flex: 'none' },
            onClick: () => setShowSource(v => !v) }, h(Icon, { name: showSource ? 'eye' : 'edit', size: 14, color: 'var(--ol-text)' })))
      : null,
    showSaveBtn ? h(Tooltip, {
        title: (lastError || (diskChanged ? t('磁盘已被外部改动：保存会被拒绝，先重新加载') : status === 'dirty' ? t('有未保存的修改，点保存写盘') : status === 'pendingSave' ? t('已标记待保存：点保存才写盘') : t('没有未保存的修改'))) + '\n' + (st.path || '')
      },
      h(Button, {
        size: 'small', type: 'text', disabled: actual || st.bot,
        style: { width: 26, height: 26, padding: 0, flex: 'none' },
        onClick: () => { if (!dirty) { message.info(t('没有未保存的修改')); return; } saveTarget(); }
      }, h(Icon, { name: saveIcon, size: 14, color: saveColor }))) : null,
    h(Tooltip, { title: undocked ? t('停靠回左栏') : t('独立窗口') },
      h(Button, { size: 'small', type: 'text', style: { width: 26, height: 26, padding: 0, flex: 'none', marginLeft: 4 },
        onClick: () => setUndocked(v => !v) }, h(Icon, { name: 'undock', size: 14, color: 'var(--ol-text)' }))),
    h(Tooltip, { title: t('关闭') },
      h(Button, { size: 'small', type: 'text', style: { width: 26, height: 26, padding: 0, flex: 'none', marginLeft: 4 },
        onClick: handleClose }, h(Icon, { name: 'close', size: 14, color: 'var(--ol-text)' }))));

  const panel = h('div', {
    style: undocked
      ? {
          position: 'fixed', right: 24, top: 70, width: 'min(620px, 92vw)', height: 'min(72vh, 760px)', zIndex: 1000,
          display: 'flex', flexDirection: 'column', minHeight: 0, background: 'var(--ol-surface)',
          border: '1px solid var(--ol-border)', borderRadius: 10, boxShadow: '0 12px 40px rgba(0,0,0,.28)', overflow: 'hidden'
        }
      : {
          width: 420, maxWidth: '46%', minWidth: 280, flex: 'none', display: 'flex', flexDirection: 'column',
          minHeight: 0, background: 'var(--ol-surface)', borderRight: '1px solid var(--ol-border)'
        }
  },
    toolbar,
    st && !bannerHidden && st.kind !== 'bot'
      ? h('div', {
          style: { flex: 'none', display: 'flex', alignItems: 'flex-start', gap: 4, padding: '6px 6px 6px 10px', background: 'rgba(250,173,20,.12)', borderBottom: '1px solid var(--ol-border)', fontSize: 12, lineHeight: 1.5, color: 'var(--ol-text)' }
        },
          h('div', { style: { flex: 1, minWidth: 0, wordBreak: 'break-word' } }, bannerText),
          h(Button, { size: 'small', type: 'text', style: { width: 22, height: 22, padding: 0, flex: 'none' },
            onClick: () => setBannerHidden(true) }, h(Icon, { name: 'close', size: 12, color: 'var(--ol-muted)' })))
      : null,
    diskChanged && dirty ? h('div', { style: { flex: 'none', padding: '4px 10px', fontSize: 12, color: '#faad14', borderBottom: '1px solid var(--ol-border)' } },
      t('磁盘已被外部改动：保存会被拒绝，先重新加载') + ' ',
      h(Button, { size: 'small', type: 'link', style: { padding: 0, height: 'auto' }, onClick: async () => { setBuffer(baseTextRef.current); setDirty(false); setStatus('clean'); setDiskChanged(false); await openTarget(currentRef.current?.kind, currentRef.current?.path, { skipHistory: true, skipDirty: true, outside: outsideRef.current }); } }, t('重新加载'))) : null,
    opening && st ? h('div', { style: { flex: 'none', height: 2, background: 'var(--ol-accent)', opacity: .7 } }) : null,
    body,
    ask ? h(Modal, {
      open: true, title: ask.title, width: 460, closable: false, maskClosable: false,
      onCancel: () => ask.resolve('cancel'),
      footer: (ask.buttons || []).map(b => h(Button, {
        key: b.key, type: b.primary ? 'primary' : 'default', danger: !!b.danger,
        onClick: () => ask.resolve(b.key)
      }, b.label))
    }, h('div', { style: { whiteSpace: 'pre-wrap', lineHeight: 1.6, paddingTop: 8 } }, ask.text || '')) : null,
    inputAsk ? h(Modal, {
      open: true, title: inputAsk.title, width: 420, closable: false, maskClosable: false,
      onCancel: () => inputAsk.resolve(null),
      onOk: () => inputAsk.resolve(inputAsk.value),
      okText: t('确定'), cancelText: t('取消')
    }, h(Input, {
      autoFocus: true, value: inputAsk.value,
      onChange: e => setInputAsk(v => v ? { ...v, value: e.target.value } : v),
      onPressEnter: () => inputAsk.resolve(inputAsk.value)
    })) : null);

  return panel;
}

function SessionPage({ snapshot, models, recent, images, imageProfiles = [], imageProfile = '', onImageProfile, activeId, shot, setShot, onModel, onDelete, reloadModels,
  base = '/api/sessions', role = 'worker', caps, onOpenSession, wide = false, onOpenLedger, markdownEnabled = true }) {
  const loop = role === 'loop';
  const [text, setText] = useState('');
  const [editingIndex, setEditingIndex] = useState(null);   // 正在编辑的排队项下标；null=普通发送态
  const [holdingIndex, setHoldingIndex] = useState(null);   // 点了编辑、等冻结回包：这一行先不给 ✈
  const [sessionTip, setSessionTip] = useState('');          // 详情页会话 ID 点击复制后的强制 tooltip 文案
  const sessionTipTimer = useRef(null);
  const [model, setModel] = useState('');
  const [effort, setEffort] = useState('');
  const [retitling, setRetitling] = useState(false);
  const [freeOnly, setFreeOnly] = useState(true);
  const [provider, setProvider] = useState('');
  const [sideOpen, setSideOpen] = useState(false);
  const [sideTab, setSideTab] = useState('detail');
  const [targetOpen, setTargetOpen] = useState(false);
  const [targetReq, setTargetReq] = useState(null);
  const targetStateRef = useRef(null);
  const targetSentRef = useRef('');
  const targetWaitRef = useRef(null);
  const [puppetSheet, setPuppetSheet] = useState(null);   // Puppet Action 清单：null=未读，{error} 或壳的 manifest
  const [puppetOpen, setPuppetOpen] = useState(false);    // Puppet 页签默认不存在：/puppet 打开过才有，闲置收回
  const [puppetFilter, setPuppetFilter] = useState('');
  const [perm, setPerm] = useState(null);                  // 工作区级权限（详情页三个开关）
  const [tempOpen, setTempOpen] = useState(false);         // 详情页「清理临时产物」弹窗
  const [tempPlan, setTempPlan] = useState(null);          // 盘点结果：类目 + 合计
  const [tempSel, setTempSel] = useState(() => new Set());  // 勾选的类目名
  const [tempBusy, setTempBusy] = useState(false);
  const [selectMode, setSelectMode] = useState(false);
  const [selTurns, setSelTurns] = useState([]);        // 逐轮选择：勾选的轮次下标（selectMode 开启时出现）
  const [files, setFiles] = useState([]);
  const [filePath, setFilePath] = useState('');
  const [findingDetail, setFindingDetail] = useState(null);
  const [imageModel, setImageModel] = useState('');
  const [profile, setProfile] = useState(imageProfile || '');
  useEffect(() => setProfile(imageProfile || ''), [imageProfile]);
  const changeProfile = v => { setProfile(v); onImageProfile?.(v); };
  const chatRef = useRef(null);
  const toolbarRef = useRef(null);            // 底栏工具条：窄模式按它「不换行」时的自然宽度定列宽
  const [narrowWidth, setNarrowWidth] = useState(0);
  const answerRef = useRef(null);
  const liveSnap = useRef(null);   // 撤回/复制回调读最新快照（回调固定引用，历史轮 memo 才跳得过重渲染）
  liveSnap.current = snapshot;
  const inputRef = useRef(null);   // 输入框实例：进入编辑态时聚焦并把光标放到末尾
  const editOriginal = useRef(null); // 进入编辑态时的原文本：保存前核对下标是否仍指向同一条
  const editHold = useRef(null);     // 服务端已冻结的那一条：{base,index,text}，退出编辑时按它解冻
  const prevRun = useRef(null);   // 上一次快照的会话 id 与是否运行中：用来识别「本轮刚正常收尾」
  const fileInput = useRef(null);

  // 提供商：优先用 /api/models 给的归属（设置里登记的提供商、插件分组；
  // 与 WinForms 按 ProviderConfig.Models 反查同一口径），没有再按模型 id 前缀推导
  const providerOwners = useMemo(() => {
    const map = new Map();
    for (const m of models) if (m.provider) map.set(m.id, m.provider);
    return map;
  }, [models]);
  const providerForModel = (id) => {
    const owner = providerOwners.get(id);
    if (owner) return owner;
    const slash = (id || '').indexOf('/');
    return slash > 0 ? id.slice(0, slash) : '';
  };
  // 模型下拉的显示名：已选中某个提供商时隐藏 @提供商 后缀（提供商栏已标明归属），
  // 「全部提供商」时保留后缀（同名模型靠它区分端点）。与 WinForms 的 ModelChoices.DisplayName 同口径。
  const labelFor = (m, cur) => {
    if (!cur) return m.name || m.id || '';
    const bare = m.id.replace(/@[^@]*$/, '');
    if (bare === m.id) return m.name || m.id || '';
    return (m.name || m.id || '').replace(new RegExp('@' + cur + '$', 'i'), '');
  };
  const providerSession = useRef('');
  // 上次为哪个「显示中的模型」反查过提供商：只在显示模型/会话变了才重查，不跟用户的提供商选择打架
  const shownModelRef = useRef('');
  // 会话带过来、还没落实到下拉里的提供商（null=没有待办）
  const [wantProvider, setWantProvider] = useState(null);

  // 底部模型/强度下拉只在开轮/收尾时跟着「正在跑的那一轮实际用的」刷一次（WinForms 同一口径）：
  // 轮内不跟用户抢——中途选的模型留给下一轮。
  useEffect(() => {
    // 只有真的在跑才认「运行轮实际用的模型」：停止/中断收尾那一帧可能与 /stop 赛跑、仍带
    // activeModel，认它会把用户刚选的模型拉回旧值（WinForms 侧同一口径）。
    const active = snapshot?.state === 'running' ? (snapshot?.activeModel || '') : '';
    const shown = active || snapshot?.model || '';
    if (!shown) return;
    // 显示中的模型没变就不重刷（轮内手动选过之后 snapshot.model 跟上也不重刷）
    if (providerSession.current === (snapshot?.id || '') && shownModelRef.current === shown) return;
    providerSession.current = snapshot?.id || '';
    shownModelRef.current = shown;
    setModel(shown);
    setEffort((active ? snapshot?.activeEffort : snapshot?.effort) || '');
    // 提供商按实际显示的模型反查（与 WinForms 程序性选中同一口径）
    setWantProvider(providerForModel(shown));
  }, [snapshot?.id, snapshot?.model, snapshot?.effort, snapshot?.activeModel, snapshot?.activeEffort]);

  // 通知记录里标出来源会话：本页弹的消息都归这个会话，切走时恢复
  useEffect(() => {
    notifyOrigin = {
      id: activeId || '',
      title: (snapshot && snapshot.id === activeId ? snapshot.title : '') || activeId || ''
    };
    return () => { notifyOrigin = { id: '', title: '' }; };
  }, [activeId, snapshot?.id, snapshot?.title]);

  // 正文里的本地路径 / 账本编号链接：本地路径开右侧「文件」页（同 WinForms 文件预览），编号弹账本条目详情
  useEffect(() => {
    const onFile = e => {
      const p = e?.detail?.path;
      if (!p) return;
      setFilePath(p);
      setSideOpen(true);
      setSideTab('file');
    };
    const onFinding = async e => {
      const id = e?.detail?.id;
      if (!id) return;
      try {
        const r = await api('/api/finding?id=' + encodeURIComponent(id)
          + '&workspace=' + encodeURIComponent(snapshot?.workspace || ''));
        if (!r?.found) { message.warning(tf('账本里找不到 {id}', { id })); return; }
        setFindingDetail({ id, text: r.text || '' });
      } catch (err) { message.error(t('读取账本失败：') + err.message); }
    };
    window.addEventListener('ol-open-file', onFile);
    window.addEventListener('ol-open-finding', onFinding);
    return () => {
      window.removeEventListener('ol-open-file', onFile);
      window.removeEventListener('ol-open-finding', onFinding);
    };
  }, [snapshot?.workspace]);

  // 与 WinForms 侧栏「Puppet」页同一个数据源：壳的 /appagent/manifest（Web 侧经 /api/puppet/actions 代理）
  const loadPuppet = async () => {
    setPuppetSheet(prev => ({ ...(prev || {}), loading: true }));
    try { setPuppetSheet({ ...(await api('/api/puppet/actions')), at: new Date() }); }
    catch (e) { setPuppetSheet({ error: e.message }); }
  };
  useEffect(() => { if (sideOpen && sideTab === 'puppet') loadPuppet(); }, [sideTab, sideOpen]);

  // Puppet 页闲置回收：与 WinForms 侧栏同一套（无摆在前台达到「闲置对象回收」分钟数，默认 30 分钟就收回，0=不回收）；
  // 阈值按当前会话工作区（快照带 BrowserIdleMinutes），不能用 /api/capabilities 的默认工作区值（F-49ed4737）
  const puppetSeen = useRef(Date.now());
  useEffect(() => {
    if (sideOpen && sideTab === 'puppet') puppetSeen.current = Date.now();
  }, [sideOpen, sideTab]);
  useEffect(() => {
    if (!puppetOpen) return;
    const idle = snapshot?.browserIdleMinutes ?? caps?.browserIdle ?? 30;
    const limit = idle > 0 ? idle * 60000 : 0;
    const id = setInterval(() => {
      if (limit <= 0) return;
      if (sideOpen && sideTab === 'puppet') { puppetSeen.current = Date.now(); return; }
      if (Date.now() - puppetSeen.current >= limit) {
        setPuppetOpen(false);
        setSideTab(v => v === 'puppet' ? 'detail' : v);
      }
    }, 60000);
    return () => clearInterval(id);
  }, [puppetOpen, sideOpen, sideTab, snapshot?.browserIdleMinutes, caps?.browserIdle]);

  // LoopApp 侧栏页（F-ef81f25b）：/loopapp 无参数打开，列出当前工作区的 LoopApp；
  // 点开在 iframe 里渲染 index.html（服务端 /api/loopapps/file 代理本地文件）。闲置回收同 Puppet 页。
  const loopAppSeen = useRef(Date.now());
  const [loopAppOpen, setLoopAppOpen] = useState(false);
  const [loopApps, setLoopApps] = useState([]);
  const [loopAppOpenName, setLoopAppOpenName] = useState('');
  const loadLoopApps = async () => {
    try {
      const r = await api('/api/loopapps?ws=' + encodeURIComponent(snapshot?.workspace || ''));
      setLoopApps(r?.apps || []);
    } catch { setLoopApps([]); }
  };
  useEffect(() => { if (sideOpen && sideTab === 'loopapp') loadLoopApps(); }, [sideTab, sideOpen, snapshot?.workspace]);
  useEffect(() => {
    if (sideOpen && sideTab === 'loopapp') loopAppSeen.current = Date.now();
  }, [sideOpen, sideTab]);
  useEffect(() => {
    if (!loopAppOpen) return;
    const idle = snapshot?.browserIdleMinutes ?? caps?.browserIdle ?? 30;
    const limit = idle > 0 ? idle * 60000 : 0;
    const id = setInterval(() => {
      if (limit <= 0) return;
      if (sideOpen && sideTab === 'loopapp') { loopAppSeen.current = Date.now(); return; }
      if (Date.now() - loopAppSeen.current >= limit) {
        setLoopAppOpen(false);
        setLoopAppOpenName('');
        setSideTab(v => v === 'loopapp' ? 'detail' : v);
      }
    }, 60000);
    return () => clearInterval(id);
  }, [loopAppOpen, sideOpen, sideTab, snapshot?.browserIdleMinutes, caps?.browserIdle]);

  // 后台页按需出现：有命令在跑才摆出来；开始跑时右侧栏开着就自动切到这一页（不展开收起的侧栏），
  // 全部结束自动收起并切回详情页（与 WinForms 侧栏同一套，0 闲置回收不改变这条）
  const tasksSeen = useRef(Date.now());
  const prevTasksRunning = useRef(false);
  const tasksRunning = (snapshot?.backgroundTasks || []).length > 0;
  const [tasksTab, setTasksTab] = useState(false);
  useEffect(() => {
    const started = tasksRunning && !prevTasksRunning.current;
    const finished = !tasksRunning && prevTasksRunning.current;
    prevTasksRunning.current = tasksRunning;
    if (started) {
      tasksSeen.current = Date.now();
      setTasksTab(true);
      if (sideOpen) setSideTab('tasks');
      return;
    }
    if (tasksRunning) { tasksSeen.current = Date.now(); return; }
    if (finished) {
      setTasksTab(false);
      setSideTab(v => v === 'tasks' ? 'detail' : v);
    }
  }, [tasksRunning, sideOpen]);
  useEffect(() => {
    if (!tasksTab) return;
    const idle = snapshot?.browserIdleMinutes ?? caps?.browserIdle ?? 30;
    const limit = idle > 0 ? idle * 60000 : 0;
    const id = setInterval(() => {
      // 还有命令在跑就不收回（与 WinForms 每次快照刷新 seen 同一口径）
      if (tasksRunning || (sideOpen && sideTab === 'tasks')) { tasksSeen.current = Date.now(); return; }
      if (limit <= 0) return;
      if (Date.now() - tasksSeen.current < limit) return;
      setTasksTab(false);
      setSideTab(v => v === 'tasks' ? 'detail' : v);
    }, 30000);
    return () => clearInterval(id);
  }, [tasksTab, tasksRunning, sideOpen, sideTab, snapshot?.browserIdleMinutes, caps?.browserIdle]);

  // 后台命令还在跑：每秒重画一次，「已跑时长」要看得见在涨（与 WinForms 侧栏同一口径）
  const [, tickTasks] = useState(0);
  useEffect(() => {
    if (!(snapshot?.backgroundTasks || []).length) return;
    const id = setInterval(() => tickTasks(x => x + 1), 1000);
    return () => clearInterval(id);
  }, [snapshot?.backgroundTasks?.length]);

  useEffect(() => {
    const el = chatRef.current;
    if (!el) return;
    const nowRunning = snapshot?.state === 'running';
    const prev = prevRun.current;
    prevRun.current = { id: snapshot?.id, running: nowRunning };
    // 正常收尾：把最后一条正文的开头对齐视口顶部，长回答从头读（流式期间照旧跟随末尾）。
    // 正文不足一屏时浏览器把 scrollTop 钳到上限，仍停在末尾；与 WinForms 的 ScrollToAnswerStart 一致。
    if (prev && prev.id === snapshot?.id && prev.running && !nowRunning
        && snapshot?.outcome === 'ok' && answerRef.current) {
      const box = el.getBoundingClientRect();
      el.scrollTop = Math.max(0,
        answerRef.current.getBoundingClientRect().top - box.top + el.scrollTop - 12);
      return;
    }
    // 收尾之后不再自动跟随：否则下一次轮询又会把刚对齐到开头的正文拽回末尾
    if (!nowRunning) return;
    if (el.scrollTop + el.clientHeight >= el.scrollHeight - 160) el.scrollTop = el.scrollHeight;
  }, [snapshot]);

  const providers = useMemo(() => {
    const set = new Set();
    for (const m of models) {
      const owner = m.provider || '';
      if (owner) set.add(owner);
      else {
        const slash = m.id.indexOf('/');
        if (slash > 0) set.add(m.id.slice(0, slash));
      }
    }
    return [...set].sort();
  }, [models]);

  // 会话带过来的提供商在列表就绪后落实一次；列表里没有（插件/服务未就绪）就留在「全部提供商」
  useEffect(() => {
    if (wantProvider === null || !providers.length) return;
    setWantProvider(null);
    setProvider(providers.includes(wantProvider) ? wantProvider : '');
  }, [providers, wantProvider]);

  useEffect(() => () => clearTimeout(sessionTipTimer.current), []);

  const choices = useMemo(() => {
    const imageIds = new Set((images || []).map(m => m.id));
    const list = models
      .filter(m => !imageIds.has(m.id))
      .filter(m => (!freeOnly || m.free) && (!provider || providerForModel(m.id) === provider))
      .map(m => ({ value: m.id, label: labelFor(m, provider) }));
    // 与 WinForms 一致：最近用过的置顶，用分组标题隔开（各自带一行文字，比纯色块更清楚）
    const rank = new Map(recent.map((id, i) => [id, i]));
    const head = list.filter(o => rank.has(o.value)).sort((a, b) => rank.get(a.value) - rank.get(b.value));
    if (!head.length) return list;
    const tail = list.filter(o => !rank.has(o.value));
    return [
      { label: t('最近使用'), options: head },
      ...(tail.length ? [{ label: t('全部模型'), options: tail }] : [])
    ];
  }, [models, recent, freeOnly, provider, images]);

  // 生图模型与 WinForms 同一口径：只按「只看免费」过滤，不跟提供商走
  // （跟了会出现「切了提供商 → 生图下拉被清空、按钮消失」）
  const imageChoices = useMemo(() => (images || [])
    .filter(m => !freeOnly || m.free)
    .map(m => ({ value: m.id, label: m.name || m.id })), [images, freeOnly]);

  useEffect(() => {
    if (imageChoices.some(m => m.value === imageModel)) return;
    setImageModel(imageChoices[0]?.value || '');
  }, [imageChoices]);

  // 切会话时退出编辑态：下标属于原会话的队列，带到新会话会改错条目；
  // 原会话那条的冻结也要解掉，否则它一直停在服务端队列里不再续发（与 WinForms 的 ReleaseEdit 同口径）
  useEffect(() => {
    setEditingIndex(null);
    editOriginal.current = null;
    releaseEdit();
  }, [activeId]);

  useEffect(() => {
    setTargetOpen(false);
    setTargetReq(null);
    targetStateRef.current = null;
    targetSentRef.current = '';
    if (targetWaitRef.current) { targetWaitRef.current(false); targetWaitRef.current = null; }
  }, [activeId]);

  // 页面卸载（切标签 / 关页）：同样解冻，别让那条一直停在服务端队列里发不出去
  useEffect(() => () => releaseEdit(), []);

  const running = snapshot?.state === 'running';
  const value = text.trim();
  const lastTurn = (snapshot?.turns || [])[(snapshot?.turns || []).length - 1];
  const retry = !running && !value && !!lastTurn && lastTurn.failed
    && /provider\.free-limit|\b429\b|\b402\b|rate limit|too many requests|quota|usage limit|insufficient|credits|payment required|额度|余额/i.test(lastTurn.assistant || '');
  const pct = snapshot?.contextLimit > 0 && snapshot?.contextTokens != null
    ? Math.min(100, Math.round(snapshot.contextTokens / snapshot.contextLimit * 100)) : 0;

  const pickFiles = async (e) => {
    const picked = Array.from(e.target.files || []);
    e.target.value = '';
    await acceptFiles(picked);
  };

  const acceptFiles = async (picked) => {
    const next = [];
    for (const file of picked) {
      if (files.length + next.length >= 8) { message.warning(t('附件最多 8 个')); break; }
      const data = await new Promise((resolve, reject) => {
        const reader = new FileReader();
        reader.onload = () => resolve(String(reader.result || '').split(',')[1] || '');
        reader.onerror = reject;
        reader.readAsDataURL(file);
      });
      next.push({ name: file.name, data });
    }
    if (next.length) setFiles(list => [...list, ...next].slice(0, 8));
  };

  // 手动压缩上下文（/compact 与「操作 ▾ → 压缩上下文」同一条路）
  const compactContext = async () => {
    if (!activeId) return;
    if (running) return message.warning(t('请先停止当前任务，再压缩上下文'));
    const hide = message.loading(t('正在压缩上下文，最长约 2 分钟…'), 0);
    try {
      const r = await post(`${base}/${activeId}/compact`, {});
      hide();
      if (r?.ok) message.success(tf('已压缩上下文：{before} → {after} tokens', { before: r.before, after: r.after }));
      else message.warning(r?.error || t('没有可压缩的上下文'));
    } catch (e) { hide(); message.error(t('压缩失败：') + e.message); }
  };

  // 逐轮选择：勾选轮次拼成 user/assistant 纯文本写剪贴板（浏览器端完成，不落盘）
  const copySelTurns = () => {
    const turns = snapshot?.turns || [];
    const picked = selTurns.slice().sort((a, b) => a - b);
    const text = picked.map(i => {
      const t = turns[i];
      if (!t) return '';
      return (t.user ? '你：' + t.user + '\n' : '') + (t.assistant ? 'OpenLoop：' + t.assistant : '');
    }).join('\n\n');
    if (!text) return message.warning(t('缺少内容'));
    navigator.clipboard?.writeText(text);
    return message.success(t('已复制选中轮次'));
  };

  // 逐轮选择：转给对面角色。Worker 页 → Loop（服务端 I 建 Loop 会话）；Loop 页 → Worker（服务端 A 建 Worker 会话）
  const transferSelTurns = async (target) => {
    if (!activeId || selTurns.length === 0) return;
    const turns = snapshot?.turns || [];
    const picked = selTurns.slice().sort((a, b) => a - b);
    const entries = picked.map(i => {
      const t = turns[i];
      return {
        user: t.user || '', assistant: t.assistant || '',
        reasoning: t.reasoning || '', toolLines: t.toolLines || '', timeline: t.timeline || '',
        phases: t.phases || [], steps: t.steps || 0, ms: t.ms || 0,
        notice: t.notice || false, noticeKind: t.noticeKind || '', notes: t.notes || [],
        suppressUi: t.suppressUi || false
      };
    });
    try {
      const body = target === 'loop' ? { turns: entries } : { workspace: snapshot?.workspace || '', turns: entries };
      const r = await post(`${base}/${activeId}/transfer`, body);
      if (r?.ok) {
        message.success(tf('已转交 {n} 轮', { n: entries.length }));
        setSelTurns([]);
        setSelectMode(false);
      } else message.warning(r?.error || t('转交失败'));
    } catch (e) { message.error(t('转交失败：') + e.message); }
  };

  // 逐轮选择：删除勾选轮次 = truncate 保留到第一个勾选轮之前（服务端语义：丢掉第 keep 轮之后的历史）
  const deleteSelTurns = async () => {
    if (!activeId || selTurns.length === 0) return;
    const first = Math.min(...selTurns);
    try {
      const r = await post(`${base}/${activeId}/truncate`, { keep: first });
      if (r?.id) {
        message.success(tf('已删除 {n} 轮', { n: selTurns.length }));
        setSelTurns([]);
        setSelectMode(false);
      } else message.warning(t('删除失败'));
    } catch (e) { message.error(t('删除失败：') + e.message); }
  };

  // 取消编辑：解除服务端冻结（hold），否则这条排队项一直发不出去
  const releaseEdit = () => {
    const held = editHold.current;
    editHold.current = null;
    if (!held) return;
    post(`${held.base}/pending`, { index: held.index, action: 'release', text: held.text }).catch(() => {});
  };

  // ---- / 命令执行体：与 WinForms SessionView/LoopView.TryRunCommand 同一组语义（只接 Web 走得通的）----
  const sendModel = model || snapshot?.model || '';
  const sendEffort = effort || snapshot?.effort || '';

  const newSessionCommand = async (rest) => {
    const host = /^host(?:\s+|$)/i.exec(rest);
    const request = host ? rest.slice(host[0].length).trim() : rest.trim();
    const toLoop = loop || !!host;
    try {
      const created = toLoop
        ? await post('/api/loop/sessions', { model: sendModel, effort: sendEffort })
        : await post('/api/sessions', {
            workspace: snapshot?.workspace || '', model: sendModel, effort: sendEffort
          });
      if (!created?.id) return message.error(t('新建会话失败'));
      if (request) {
        await post((toLoop ? '/api/loop/sessions' : '/api/sessions') + '/' + created.id + '/messages',
          { text: request, tag: 'task', attachments: [] });
      }
      if (onOpenSession) onOpenSession(created.id, toLoop ? 'loop' : 'worker');
      message.success(t('已新建会话'));
    } catch (e) { message.error(t('新建会话失败：') + e.message); }
  };

  // /fork [请求]：把已收尾轮次复制进新会话（不列起点浮层；带请求就顺手发出），与 WinForms ForkSession 同一语义
  const forkCommand = async (request) => {
    try {
      const r = await post(`${base}/${activeId}/fork`, { turn: -1 });
      const newId = r?.id;
      if (!newId) return message.warning(t('没有可复制的已收尾轮次'));
      const created = await post(base, {
        id: newId, workspace: snapshot?.workspace || '', model: sendModel, effort: sendEffort
      });
      if (!created?.id) return message.error(t('新建会话失败'));
      if (request) {
        await post(`${base}/${newId}/messages`, { text: request, tag: 'task', attachments: [] });
      }
      if (onOpenSession) onOpenSession(newId, loop ? 'loop' : 'worker');
      message.success(t('已分叉会话'));
    } catch (e) { message.error(t('分叉失败：') + e.message); }
  };

  // /init [bot] [--force]：工作区初始化 / Bot 体检（不建会话、不动 harness），与 WinForms RunInit 同一语义
  const initCommand = async (raw) => {
    if (loop) return message.warning(t('/init 只对 Worker 会话有效'));
    const workspace = snapshot?.workspace || '';
    if (!workspace) return message.warning(t('/init 需要当前会话有工作区'));
    const parts = (raw || '').split(/\s+/).filter(Boolean);
    const verb = (parts[0] || '').toLowerCase();
    if (verb && verb !== 'bot' && !verb.startsWith('--')) {
      return message.warning(t('可用：/init（初始化工作区）、/init bot（初始化 Bot）'));
    }
    const body = verb === 'bot'
      ? { workspace, verb: 'bot' }
      : { workspace, verb: '', force: parts.includes('--force') };
    try {
      const r = await post('/api/workspace/init', body);
      const report = r?.report || '';
      if (r?.ok) message.success(t(verb === 'bot' ? 'Bot 体检完成' : '工作区已初始化'), 6);
      else message.error(t(verb === 'bot' ? 'Bot 体检未通过' : '初始化未完全成功') + (report ? '\n' + report : ''), 8);
      if (report) setStatus(report.split('\n').slice(-3).join(' · '));
    } catch (e) { message.error(t('执行失败：') + e.message); }
  };

  const complainCommand = async (complaint) => {
    if (!complaint) return message.warning(t('/complain 后面要写具体不满，例如：/complain 它没查调用点就改了方法签名。'));
    try {
      const text = composeComplaint(role, snapshot?.title || activeId || '', complaint,
        snapshot?.workspace || '', activeId || '');
      const created = await post('/api/loop/sessions', { model: sendModel, effort: sendEffort });
      if (!created?.id) return message.error(t('新建会话失败'));
      await post('/api/loop/sessions/' + created.id + '/messages',
        { text, tag: 'feedback', attachments: [] });
      if (onOpenSession) onOpenSession(created.id, 'loop');
      message.success(t('已转给 Loop'));
    } catch (e) { message.error(t('转发失败：') + e.message); }
  };

  const reviewCommand = async (implement, rawHint) => {
    if (!loop) return message.warning(t('/review、/optimize 只对 Loop 会话有效'));
    const prompt = composeReview(snapshot?.title || activeId || '', snapshot?.workspace || '', implement, rawHint);
    try {
      // /review 新开一个会话只做盘点并切过去等确认；/optimize 留在本会话、盘点完直接改
      if (implement) {
        await post(`${base}/${activeId}/notice`, { text: prompt, tag: 'host' });
        message.success(t('已交给会话执行'));
      } else {
        const created = await post('/api/loop/sessions', { model: sendModel, effort: sendEffort });
        if (!created?.id) return message.error(t('新建会话失败'));
        await post('/api/loop/sessions/' + created.id + '/notice', { text: prompt, tag: 'host' });
        if (onOpenSession) onOpenSession(created.id, 'loop');
        message.success(t('已新建审查会话'));
      }
    } catch (e) { message.error(t('发起失败：') + e.message); }
  };

  const puppetActionCommand = async (request) => {
    try {
      let sheet = puppetSheet && !puppetSheet.error ? puppetSheet : null;
      if (!sheet) sheet = await api('/api/puppet/actions').catch(() => null);
      const notice = puppetNoticeText(sheet, request, loop ? 'self' : 'shell');
      await post(`${base}/${activeId}/notice`, { text: notice, tag: 'puppet' });
      message.success(t('已交给会话执行'));
    } catch (e) { message.error(t('未执行：') + e.message); }
  };

  const loopAppRequestCommand = async (request) => {
    try {
      await post(`${base}/${activeId}/notice`, { text: loopAppInstruction(request), tag: 'loopapp' });
      message.success(t('已交给会话执行'));
    } catch (e) { message.error(t('未执行：') + e.message); }
  };

  const openTargetPanel = (kind, path) => new Promise(resolve => {
    if (targetWaitRef.current) targetWaitRef.current(false);
    targetWaitRef.current = resolve;
    setTargetOpen(true);
    setTargetReq(prev => ({ kind, path: path || '', nonce: (prev?.nonce || 0) + 1, workspace: snapshot?.workspace || '' }));
  });
  const targetOpened = ok => {
    const resolve = targetWaitRef.current;
    targetWaitRef.current = null;
    if (resolve) resolve(!!ok);
  };
  const closeTargetPanel = () => {
    setTargetOpen(false);
    setTargetReq(null);
    targetStateRef.current = null;
    targetSentRef.current = '';
    if (targetWaitRef.current) { targetWaitRef.current(false); targetWaitRef.current = null; }
  };
  const buildTargetDirective = () => {
    const s = targetStateRef.current;
    if (!s) return null;
    const key = [activeId, s.kind, s.path, s.actual ? 'actual' : '', s.diskChanged ? 'changed' : '',
      s.candidate ? 'candidate' : '', s.editor || '', s.persistent ? 'persistent' : ''].join('|');
    if (targetSentRef.current === key) return null;
    const switched = !!targetSentRef.current;
    const lines = ['[目标编辑面] ' + (switched ? '编辑目标已切换：之前那条目标说明作废，以这一条为准。' : '')];
    if (s.bot || s.kind === 'botsessions') {
      lines.push('用户正看着左栏「' + (s.title || '') + '」面板，它是本工作区 Bot 的历史运行记录（只读）。');
      lines.push('不要修改这些历史，也不要对它们调用任何编辑动作；用户问起时按面板中列出的轮次回答即可。');
      lines.push('路径：' + s.path);
      return { key, text: lines.join('\n') };
    }
    const buffer = s.buffer || '';
    const folder = !!s.folder;
    lines.push('用户正看着左栏「' + (s.title || '') + '」面板，' + (folder ? '本会话的编辑目标是这个文件夹：' : '本会话的唯一编辑目标是这个文件：'));
    lines.push('路径：' + s.path);
    if (folder) {
      lines.push('sessionId=' + activeId + '；动作里的路径相对这个文件夹，也接受工作区相对写法与绝对路径。');
    } else {
      lines.push('sessionId=' + activeId + '；行号 1-based 闭区间；面板缓冲 ' + buffer.split('\n').length + ' 行 / ' + buffer.length + ' 字符。');
    }
    if (s.candidate) lines.push('这是 A/B 评测候选包：未过考核不生效。');
    if (s.actual) lines.push('面板现在在「实际」页（只读）：编辑动作会被拒绝，等用户切回编辑页。');
    if (s.diskChanged) lines.push('磁盘已被外部改动：现在保存会被拒绝，先重新加载再改。');
    if (s.web) lines.push(s.editor === 'svg' ? '这是 svg 目标：左栏可切「预览 / 源码」，预览随缓冲实时重绘。'
      : s.editor === 'html' ? '这是 html 目标：预览取当前缓冲，保存后磁盘才更新。'
      : '这是 gltf 目标：面板缓冲是覆盖层 JSON，资产只读，改覆盖层、不要动资产文件。');
    lines.push('动作（Puppet 工具 target=' + (loop ? 'self' : 'shell') + '、action=invoke；第一个参数都传 sessionId）：');
    if (folder) {
      lines.push('- TargetFolderList / TargetFolderCreate / TargetFolderRename / TargetFolderDelete：直接落盘、立即生效，没有「保存」这一步，改完一句话说明改了什么。');
    } else {
      lines.push('- TargetRead / TargetReplace / TargetAppend：改面板缓冲；改动只进内存并实时显示，写盘只由用户点保存按钮触发。');
      lines.push('- TargetReload：丢弃缓冲重读磁盘；TargetRequestSave：只把状态推到待保存，不写盘；TargetDiscard：丢弃未保存编辑（先问用户）。');
      lines.push('规则：只改这个文件，不要动其它文件；不要用 WriteFile 改它。改完一句话说明改了什么。');
    }
    return { key, text: lines.join('\n') };
  };

  const send = async (immediate = true) => {
    if (!activeId) return;
    let sendText = value;
    // 正在编辑排队项：这一下只保存，不发送（与 WinForms 的「保存」按钮同一语义）
    if (editingIndex != null) {
      const idx = editingIndex;
      const original = editOriginal.current;
      const expected = editHold.current?.text ?? original;
      setEditingIndex(null);
      editOriginal.current = null;
      editHold.current = null;
      // 冻结 + expected 都在服务端核对：对不上说明队列已变化（被发出 / 前移），不保存；
      // 清空后保存 = 撤回，同样带 expected，避免下标移了位删错条目
      if (!value) {
        await act('pending', { index: idx, action: 'edit', text: '', expected }, t('已撤回'));
      } else {
        try {
          await post(`${base}/${activeId}/pending`, { index: idx, action: 'edit', text: value, expected });
          message.success(t('已保存'));
        } catch (e) {
          setEditingIndex(idx);
          editOriginal.current = original;
          // 保存失败（条目已变化/已发出）：新条目没被冻结，把原来那条解冻
          post(`${base}/${activeId}/pending`, { index: idx, action: 'release', text: expected }).catch(() => {});
          message.error(t('保存失败：') + e.message);
        }
      }
      setText('');
      return;
    }
    // 命令不走普通对话：与 WinForms 同一组语义（Bot 形态禁用的命令直接回绝）；其余壳命令明确回绝、保留原文
    const command = value.startsWith('/') ? commandOf(value) : '';
    if (command && snapshot?.mode === 'bot'
      && ['/btw', '/complain', '/fork', '/new', '/report', '/init', '/bot-init'].includes(command)) {
      return message.warning(t('Bot 模式不支持这个命令：Bot 只有一个固定会话，不能派生别的会话或拉起 Loop。'));
    }
    // /compact：Worker 与 Loop 会话同一条路（压缩都在服务端做）
    if (command === '/compact') { setText(''); return compactContext(); }
    // /report：只落 findings（A 面同一落账入口），不启动会话、不触发演进
    if (command === '/report') {
      try {
        const r = await post(`${base}/${activeId}/report`, { text: value.slice(7).trim() });
        setText('');
        if (r?.ok) message.success(r.message); else message.warning(r?.message || t('缺少内容'));
      } catch (e) { message.error(t('记录失败：') + e.message); }
      return;
    }
    // /new：开一个沿用当前模型/强度的空会话，带请求就顺手发出；/new host = 新开 Loop 会话
    if (command === '/new') { setText(''); return newSessionCommand(value.slice(4).trim()); }
    // /fork：复制已收尾轮次开新会话（带请求就顺手发出）
    if (command === '/fork') { setText(''); return forkCommand(value.slice(5).trim()); }
    // /init [bot] [--force]：工作区初始化 / Bot 体检
    if (command === '/init') { setText(''); return initCommand(value.slice(5).trim()); }
    if (command === '/bot-init') { setText(''); return initCommand('bot'); }
    // /complain：把不满转给 Loop（每条反馈独立起一个 Loop 会话，Loop 按需读源会话）
    if (command === '/complain') { setText(''); return complainCommand(value.slice(9).trim()); }
    // /review、/optimize 只对 Loop 会话有效
    if (command === '/review') { setText(''); return reviewCommand(false, value.slice(7).trim()); }
    if (command === '/optimize') { setText(''); return reviewCommand(true, value.slice(9).trim()); }
    // /puppet 不带参数 = 打开右侧 Action 清单；带 action 交给本会话的 agent 用 Puppet 工具执行
    if (command === '/puppet') {
      const request = value.slice(7).trim();
      setText('');
      if (!request) {
        setSideOpen(true);
        setPuppetOpen(true);
        setSideTab('puppet');
        return;
      }
      return puppetActionCommand(request);
    }
    // /loopapp 不带参数 = 打开右侧 LoopApp 页；带描述交给本会话的 agent 生成单页界面
    if (command === '/loopapp') {
      const request = value.slice(8).trim();
      setText('');
      if (!request) {
        setSideOpen(true);
        setLoopAppOpen(true);
        setSideTab('loopapp');
        return;
      }
      return loopAppRequestCommand(request);
    }
    // /tcf [路径] [要求]（同义写法 /. /dir /ls）：不带路径=工作区文件夹；命中文件按扩展名开编辑器；/tcf bot（Bot 形态）=Bot 历史
    if (command === '/tcf' || command === '/.' || command === '/dir' || command === '/ls') {
      const rest = value.slice(command.length).trim();
      if (snapshot?.mode === 'bot' && command === '/tcf' && rest.toLowerCase() === 'bot') {
        setText('');
        const ok = await openTargetPanel('botsessions', '');
        if (ok) message.success(t('目标面板已打开'));
        return;
      }
      let pathArg = '';
      let request = '';
      if (rest) {
        if (rest[0] === '"' || rest[0] === "'") {
          const close = rest.indexOf(rest[0], 1);
          if (close > 0) { pathArg = rest.slice(1, close); request = rest.slice(close + 1).trim(); }
          else pathArg = rest;
        } else {
          const m = /^(\S+)(?:\s+([\s\S]*))?$/.exec(rest);
          pathArg = (m?.[1] || '').replace(/^["']|["']$/g, '');
          request = (m?.[2] || '').trim();
        }
      }
      setText('');
      const ok = await openTargetPanel('folder', pathArg);
      if (!ok) { setText(value); return; }
      if (!request) { message.success(t('目标面板已打开')); return; }
      sendText = request;
    }
    // /sysprompt、/agentsmd（/agentsmd 2 细则、/agentsmd global 全局）：打开左栏目标面板；带要求则作为消息发送
    if (command === '/sysprompt' || command === '/agentsmd') {
      let kind = command === '/sysprompt' ? 'prompt' : 'agents';
      let request = value.slice(command.length).trim();
      if (kind === 'agents') {
        const m = /^(\S+)(?:\s+([\s\S]*))?$/.exec(request);
        const token = (m?.[1] || '').toLowerCase();
        if (token === '2') { kind = 'agents2'; request = (m?.[2] || '').trim(); }
        else if (token === 'global') { kind = 'globalagents'; request = (m?.[2] || '').trim(); }
      }
      try {
        const mr = await api('/api/loop/mode?workspace=' + encodeURIComponent(snapshot?.workspace || ''));
        if (mr?.mode === 'eval') return message.warning(t('A/B 评测模式下 /sysprompt、/agentsmd 只读：先切回用户直配'));
      } catch { /* 读不到模式按直配处理 */ }
      setText('');
      const ok = await openTargetPanel(kind, '');
      if (!ok) { setText(value); return; }
      if (!request) { message.success(t('目标面板已打开')); return; }
      sendText = request;
    }
    if (SHELL_COMMANDS.includes(command) && !['/tcf', '/sysprompt', '/agentsmd', '/.', '/dir', '/ls'].includes(command)) {
      return message.warning(tf('{command} 是 WinForms 壳的命令，Web 壳暂不支持；请在 WinForms 壳里用', { command }));
    }
    if (!sendText && !files.length) {
      if (retry) {
        try { await post(`${base}/${activeId}/messages`, { text: t('继续'), tag: 'task' }); }
        catch (e) { message.error(t('发送失败：') + e.message); }
        return;
      }
      if (!running) return message.warning(t('输入框为空'));
      try { await post(`${base}/${activeId}/stop`); } catch (e) { message.error(t('停止失败：') + e.message); }
      return;
    }
    const attachments = files.map(f => ({ name: f.name, data: f.data }));
    setText('');
    setFiles([]);
    const directive = sendText && targetOpen && targetStateRef.current ? buildTargetDirective() : null;
    const finalText = directive ? directive.text + '\n\n' + sendText : sendText;
    try {
      await post(`${base}/${activeId}/messages`,
        { text: finalText, tag: 'task', immediate, imageModel, attachments });
      if (directive) targetSentRef.current = directive.key;
      // 用户主动发送：恢复自动跟随（上一轮正常收尾把最后一条正文对齐到开头、滚动停在半途，
      // 不恢复的话新消息来了页面不动）。host 自动消息走同一条 send，但那种场景本来就在底部附近。
      const el = chatRef.current;
      if (el) el.scrollTop = el.scrollHeight;
      if (running) message.success(immediate ? t('已插队，本轮收尾后立刻发送') : t('已入队，本轮结束后发送'));
    } catch (e) { setText(sendText); setFiles(attachments); message.error(t('发送失败：') + e.message); }
  };

  const act = async (action, body, ok) => {
    if (!activeId) return;
    try { await post(`${base}/${activeId}/${action}`, body); if (ok) message.success(ok); }
    catch (e) { message.error(t('失败：') + e.message); }
  };

  // 轮次操作回调固定引用：Turn 按内容比较（React.memo），回调每拍换新会让整列历史轮重渲染
  const turnSkip = useCallback(minutes => {
    if (!activeId) return;
    post(`${base}/${activeId}/throttle`, { minutes })
      .then(() => message.success(tf('跳过限流 {n} 分钟', { n: minutes })))
      .catch(e => message.error(t('失败：') + e.message));
  }, [activeId, base]);
  const turnFinish = useCallback(async () => {
    if (!activeId) return;
    try {
      await post(`${base}/${activeId}/messages`,
        { text: '请保留已完成的工作，直接给出结论（已完成 / 还缺什么），不要继续侦察。', tag: 'task', immediate: true, attachments: [] });
      message.success(t('已插队，本轮收尾后立刻发送'));
    } catch (e) { message.error(t('失败：') + e.message); }
  }, [activeId, base]);
  const turnHurry = useCallback(async () => {
    if (!activeId) return;
    try {
      await post(`${base}/${activeId}/messages`,
        { text: '请先报一句进度：现在做到哪一步、还剩什么，然后继续。', tag: 'task', immediate: true, attachments: [] });
      message.success(t('已插队，本轮收尾后立刻发送'));
    } catch (e) { message.error(t('失败：') + e.message); }
  }, [activeId, base]);

  // 单轮「撤回 / 复制」（与 WinForms ChatFlow 行尾悬停按钮同一套）：撤回 = 服务端丢历史并把工作区还原到该轮开始前
  const undoTurn = useCallback(async i => {
    if (!activeId) return;
    const snap = liveSnap.current;
    if (snap?.state === 'running') return message.warning(t('请先停止当前任务，再撤回对话。'));
    const turns = snap?.turns || [];
    const target = turns[i];
    if (!target) return;
    const count = turns.length - i;
    if (!window.confirm(tf('将撤回从所选对话到最新一条的全部 {n} 组对话，并恢复这些对话写入过的文件。确定？', { n: count }))) return;
    try {
      const r = await post(`${base}/${activeId}/undo`, { keep: i });
      if (!r?.ok) return message.warning(t('撤回失败'));
      const host = target.hostPrefix || '';
      const raw = target.user || '';
      const undone = host && raw.startsWith(host) ? raw.slice(host.length).replace(/^[\r\n]+/, '') : raw;
      if (undone.trim()) setText(prev => prev.trim().length === 0 ? undone : prev + '\n\n' + undone);
      message.success(tf('已撤回 {n} 组对话', { n: count })
        + (r.restored ? t('，工作区已还原（.gitignore 除外）') : t('（该轮没有快照或还原失败，文件未还原）')));
    } catch (e) { message.error(t('撤回失败：') + e.message); }
  }, [activeId, base]);
  const copyTurn = useCallback(i => {
    const x = (liveSnap.current?.turns || [])[i];
    if (!x) return;
    const text = (x.user ? '你：' + x.user + '\n' : '') + (x.assistant ? 'OpenLoop：' + x.assistant : '');
    if (!text) return message.warning(t('缺少内容'));
    navigator.clipboard?.writeText(text);
    return message.success(t('已复制'));
  }, []);

  // ---- 真实任务评测（F-b3395994/F-c2cadff4）：合格轮 gutter 马形角标 → 候选浮层 → POST /api/eval/start ----
  // 候选按该会话工作区取（GET /api/loop/candidate?workspace=，与 WinForms CandidateStore.List 同源）；
  // 只负责打开浮层、选候选后发起；关闭即隐藏本次（角标仍在，点角标可再开）。
  const [evalPopup, setEvalPopup] = useState(null);   // { turn, candidates }
  const [evalPick, setEvalPick] = useState('');
  const [evalBusy, setEvalBusy] = useState(false);
  const evalOffered = useRef(new Set());               // 已自动弹过一次的轮次下标：忽略后不再弹
  const openEvalPopup = useCallback(async (turn) => {
    const ws = snapshot?.workspace || '';
    if (!ws) return message.warning(t('工作区为空'));
    try {
      const r = await api('/api/loop/candidate?workspace=' + encodeURIComponent(ws));
      const all = (r?.candidates || (r?.meta ? [r.meta] : [])).filter(c => c && c.id
        && c.status !== 'stale' && c.status !== 'dropped' && c.status !== 'adopted' && !c.orphan);
      if (!all.length) { message.warning(t('还没有候选：先在记忆账本 Harness 页生成')); return; }
      setEvalPick(all[all.length - 1].id);
      setEvalPopup({ turn, candidates: all });
    } catch (e) { message.error(t('读取候选失败：') + e.message); }
  }, [snapshot?.workspace]);
  const startEval = async () => {
    if (!evalPopup || !evalPick) return;
    const t0 = evalPopup.turn;
    const idx = (t0.evalTurnIndex >= 0 ? t0.evalTurnIndex : (snapshot?.turns || []).indexOf(t0));
    setEvalBusy(true);
    try {
      const r = await post('/api/eval/start', {
        sourceSession: snapshot?.id || activeId, turn: idx, candidateId: evalPick,
        model: model || snapshot?.model || '', effort: effort || snapshot?.effort || '',
        workspace: snapshot?.workspace || ''
      });
      if (!r?.ok) message.error(t('发起评测失败：') + (r?.error || ''));
      else {
        message.success(tf('已发起评测：case {caseId}，B 会话 {b}', { caseId: r.caseId, b: r.bSessionId }));
        setEvalPopup(null);
      }
    } catch (e) { message.error(t('发起评测失败：') + e.message); }
    finally { setEvalBusy(false); }
  };
  // 首次侦测到合格轮自动弹一次浮窗（§6.3）；按「会话 id + 轮下标」记忆，避免反复弹。
  useEffect(() => {
    const turns = snapshot?.turns || [];
    for (let i = turns.length - 1; i >= 0; i--) {
      const t0 = turns[i];
      if (!t0?.evalEligible) continue;
      const key = (snapshot?.id || '') + '#' + i;
      if (evalOffered.current.has(key)) break;
      evalOffered.current.add(key);
      openEvalPopup(t0);
      break;
    }
  }, [snapshot?.id, snapshot?.turns]);

  // 详情页「清理临时产物」：盘点本会话工作区 .openloop\tmp 的各类目占用，勾选后整目录删除
  const loadTemp = async () => {
    if (!activeId) return;
    try {
      const r = await api(`${base}/${activeId}/temp-artifacts`);
      setTempPlan(r || null);
      // 删除不可恢复，与 WinForms 清理窗同一口径：默认全不勾，由用户自己选
      setTempSel(new Set());
    } catch (e) { message.error(t('扫描临时产物失败：') + e.message); }
  };
  const openTemp = () => { setTempOpen(true); loadTemp(); };
  const toggleTemp = name => setTempSel(prev => {
    const next = new Set(prev);
    if (next.has(name)) next.delete(name); else next.add(name);
    return next;
  });
  const cleanTemp = async () => {
    const names = Array.from(tempSel);
    if (!names.length) return message.warning(t('请先勾选要清理的类目'));
    const picked = ((tempPlan && tempPlan.categories) || []).filter(c => tempSel.has(c.name));
    const bytes = picked.reduce((sum, c) => sum + (c.bytes || 0), 0);
    if (!window.confirm(tf('删除选中的 {n} 个类目（约 {size}）？对应 .openloop/tmp 下的目录会整目录删除，不可恢复。',
      { n: names.length, size: bytesText(bytes) }))) return;
    setTempBusy(true);
    try {
      const r = await post(`${base}/${activeId}/temp-clean`, { categories: names });
      if (!r?.ok) { message.error(t('清理失败')); return; }
      message.success(tf('已清理 {n} 个类目，回收 {size}', { n: r.removed, size: bytesText(r.freedBytes) }));
      if ((r.failed || []).length) message.warning(t('部分类目未清理：') + r.failed.join('；'));
      await loadTemp();
    } catch (e) { message.error(t('清理失败：') + e.message); }
    finally { setTempBusy(false); }
  };

  // 编辑排队项：先让服务端冻结这一条（hold），确认成功才把文本放回输入框——
  // 否则点「编辑」的瞬间它可能正好被发出（2026-12-10 用户反馈，与 WinForms 同一口径）
  const beginEdit = async (i, item) => {
    if (editingIndex != null || editHold.current) return message.warning(t('请先保存正在编辑的排队项'));
    const hold = { base: `${base}/${activeId}`, index: i, text: item };
    editHold.current = hold;
    setHoldingIndex(i);   // 冻结回包到之前就先收掉 ✈：中间态下按下去发的是旧正文
    try {
      await post(`${hold.base}/pending`, { index: i, action: 'hold', text: item });
    } catch (e) {
      editHold.current = null;
      setHoldingIndex(null);
      return message.warning(t('这条排队项已变化或已被发出，未保存'));
    }
    setHoldingIndex(null);
    setEditingIndex(i);
    editOriginal.current = item;
    setText(item);
    setTimeout(() => {
      const el = inputRef.current?.resizableTextArea?.textArea;
      if (el) { el.focus(); el.setSelectionRange(el.value.length, el.value.length); }
    }, 0);
  };

  const pickModel = async (id, nextEffort) => {
    // 运行中改了也照收：服务端记到会话上，下一轮用它（轮内不拉回，与 WinForms 同一口径）
    setModel(id);
    if (nextEffort !== undefined) setEffort(nextEffort);
    if (!activeId) return;
    try {
      await post(`${base}/${activeId}/model`, { model: id, effort: nextEffort !== undefined ? nextEffort : effort });
      message.success(t('已切换模型'));
      if (reloadModels) reloadModels();   // 重拉一次，让「最近使用」跟上
    } catch (e) { message.error(t('切换失败：') + e.message); }
  };

  const retitle = async () => {
    if (!activeId || retitling) return;
    setRetitling(true);
    try {
      // 服务端异步生成标题（成功后会推进 revision，轮询自然刷新）
      const next = await post(`${base}/${activeId}/title`);
      if (next?.id) message.success(t('正在重新总结标题…'));
      else message.warning(t('总结标题失败'));
    } catch (e) { message.error(t('总结标题失败：') + e.message); }
    finally { setRetitling(false); }
  };

  const header = h('div', {
    className: 'ol-session-head',
    style: {
      height: 42, flex: 'none', display: 'flex', alignItems: 'center', gap: 8,
      padding: '0 10px 0 16px', borderBottom: '1px solid var(--ol-border)', background: 'var(--ol-surface)'
    }
  },
    h(Button, {
      size: 'small', type: 'text', title: t('用当前模型重新总结会话标题'),
      loading: retitling, onClick: retitle,
      style: { width: 30, height: 30, padding: 0, borderRadius: 8, flex: 'none' }
    }, retitling ? null : h(Icon, { name: 'refresh', size: 15, color: 'var(--ol-muted)' })),
    h('span', { style: { fontWeight: 700, fontSize: 13, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } },
      snapshot?.title || snapshot?.id || t('会话')),
    snapshot?.sleeping
      ? h(Tag, { color: 'orange', style: { marginInlineEnd: 0 } }, t('睡眠'))
      : null,
    snapshot?.waiting > 0
      ? h(Tag, { color: 'orange', style: { marginInlineEnd: 0 } }, t('后台 ') + snapshot.waiting)
      : null,
    snapshot?.collabWaiting > 0
      ? h(Tag, { color: 'orange', style: { marginInlineEnd: 0 } }, t('协作 ') + snapshot.collabWaiting)
      : null,
    h('div', { style: { flex: 1 } }),
    h('label', { style: { display: 'flex', alignItems: 'center', gap: 6, fontSize: 12, color: 'var(--ol-muted)', flex: 'none' } },
      h('input', { type: 'checkbox', checked: selectMode, onChange: e => { setSelectMode(e.target.checked); if (!e.target.checked) setSelTurns([]); } }), t('选择')),
    // 逐轮选择模式：勾选轮次后可 复制 / 转给对面角色 / 删除（与 WinForms ChatFlow 的 SelectionActions 三项对齐）
    selectMode
      ? h(Space, { size: 4 },
          h(Muted, { style: { fontSize: 12 } }, t('已选 ') + selTurns.length + ' 轮'),
          h(Button, { size: 'small', disabled: selTurns.length === 0, onClick: copySelTurns }, t('复制')),
          role === 'worker'
            ? h(Button, { size: 'small', disabled: selTurns.length === 0, onClick: () => transferSelTurns('loop') }, t('转给 Loop'))
            : h(Button, { size: 'small', disabled: selTurns.length === 0, onClick: () => transferSelTurns('worker') }, t('转给 Worker')),
          h(Popconfirm, {
            title: tf('删除选中的 {n} 轮？', { n: selTurns.length }),
            description: t('对话历史会一起删除，不可恢复。'),
            okText: t('删除'), cancelText: t('取消'), okButtonProps: { danger: true },
            onConfirm: deleteSelTurns
          }, h(Button, { size: 'small', danger: true, disabled: selTurns.length === 0 }, t('删除'))))
      : h(Dropdown, {
          menu: {
            items: [
              { key: 'stop', label: t('停止当前轮'), disabled: !running },
              { key: 'interrupt', label: t('打断（下一 step 前收尾）'), disabled: !running },
              { key: 'resume', label: t('继续'), disabled: running },
              // 压缩在服务端做：Worker 与 Loop 会话都能用（Loop 侧由 I 的 LoopSessionHost.Compact 承担）
              { key: 'compact', label: t('压缩上下文'), disabled: running },
              { type: 'divider' },
              { key: 'copy', label: t('复制工作区') }
            ],
            onClick: ({ key }) => {
              if (key === 'copy') {
                navigator.clipboard?.writeText(snapshot?.workspace || '');
                return message.success(t('已复制工作区'));
              }
              if (key === 'compact') { compactContext(); return; }
              act(key, null, t('已执行'));
            }
          }
        }, h(Button, { size: 'small', type: 'text', style: { height: 30, padding: '0 10px', fontSize: 12, color: 'var(--ol-muted)' } }, t('操作'))),
    h(Tooltip, { title: t('上下文占用：') + (snapshot?.contextTokens ?? '—') + ' / ' + (snapshot?.contextLimit || '—') },
      h(Progress, { type: 'circle', size: 30, percent: pct, showInfo: true, strokeWidth: 8, format: p => p + '%', style: { margin: 0 } })),
    h(Button, {
      size: 'small', type: 'text', title: sideOpen ? t('收起右侧栏') : t('打开右侧栏'),
      onClick: () => setSideOpen(v => !v),
      style: { width: 36, height: 30, padding: 0, borderRadius: 8, flex: 'none' }
    }, h(Icon, { name: sideOpen ? 'panelclose' : 'panelopen', size: 16, color: 'var(--ol-text)' })));

  const chat = h('div', { ref: chatRef, className: 'ol-scroll' + (!wide ? ' ol-noscrollbar' : ''), style: { flex: 1, minHeight: 0, padding: '12px 20px' } },
    !snapshot
      ? h(Empty, { image: Empty.PRESENTED_IMAGE_SIMPLE, description: t('暂无对话') })
      : (snapshot.turns || []).length === 0
        // 宿主把轮次释放到磁盘了（limit.session_idle）：不是「没有对话」，别再拿空 turns 当历史没了（F-37d32f82）。
        ? (snapshot.historyReleased
          ? h(Empty, { image: Empty.PRESENTED_IMAGE_SIMPLE, description: tf('历史已收起到磁盘（{n} 轮），发消息或打开时自动恢复', { n: snapshot.releasedTurns || 0 }) })
          : h(Empty, { image: Empty.PRESENTED_IMAGE_SIMPLE, description: t('暂无对话') }))
        : (snapshot.turns || []).map((t, i) => h('div', { key: 'turnwrap' + i, className: 'ol-turnrow' },
        selectMode ? h('label', { className: 'ol-turncheck', title: t('选择') },
          h('input', { type: 'checkbox', checked: selTurns.includes(i), onChange: e =>
            setSelTurns(list => e.target.checked ? [...list, i] : list.filter(x => x !== i)) })) : null,
        h(TurnRow, {
            turn: t,
            turnIndex: i,
            workspace: snapshot?.workspace || '',
            markdownEnabled,
            // 正在跑的那一轮不给撤回（与 WinForms 同一口径：运行中先提示停止）
            onUndo: t.streaming ? null : undoTurn,
            onCopy: copyTurn,
            // 折叠状态按「会话 id + 轮下标」记：切会话/平铺时不同会话的同号轮不串味
            thinkKey: (snapshot.id || '') + '#' + i,
            bodyRef: i === (snapshot.turns || []).length - 1 ? answerRef : undefined,
            onEvalTag: openEvalPopup,
            // 限流中：只在真的卡在等待里才换标签（等待结束、请求发出后回「输出中…」），
            // 悬停看规则与剩余配额，点开可跳过 N 分钟
            // 只有正在跑的那一轮吃实时状态：历史轮的 props 保持稳定，React.memo 才跳得过重渲染
            throttle: t.streaming && snapshot && snapshot.throttleWaiting
              ? {
                  waiting: !!snapshot.throttleWaiting,
                  perMinute: snapshot.throttlePerMinute || 0,
                  remaining: snapshot.throttleRemaining || 0,
                  skipSeconds: snapshot.throttleSkipSeconds || 0
                }
              : null,
            onSkip: turnSkip,
            // 「让他收尾」：固定请求、立即发送（不跟随输入框；空文本发出去会变成硬停）
            onFinish: turnFinish,
            // 「催促」：只要一句进度，不打断本轮
            onHurry: turnHurry,
            // 收尾按钮的出现阈值：工作区账本 limit.steps_hint（0 = 关闭；老服务没有这个字段时退回默认 100）
            stepsHint: snapshot?.stepsHint ?? 100,
            // 本轮耗时：与 WinForms 同一条信息（胶囊上显示「N 步 · M 分钟」）
            roundSeconds: snapshot?.roundSeconds || 0
          }))),
    (snapshot?.prompts || []).map(p => {
      // 「继续/确认」类问题只要是/否两键；审批类才有「同类都允许」（与 WinForms 的弹框一致）
      const isAsk = p.kind === 'continue';
      // 安全回顾的高等级确认（category=security）：两个键是「处理 / 暂不处理」，不是「允许 / 同类都允许」
      const security = p.category === 'security';
      const rate = p.category === 'rate';
      return h('div', { key: p.id, className: 'ol-prompt' },
      h('div', { style: { flex: 1, minWidth: 0 } },
        h('div', { style: { fontWeight: 600, whiteSpace: 'pre-wrap' } },
          (p.category && !rate && !security ? '[' + p.category + '] ' : security ? t('[安全审查] ') : '')
          + (p.tool ? p.tool + t('：') : '') + (p.text || '')),
        p.reason ? h(Muted, null, p.reason) : null),
      h(Space, { size: 4, style: { flex: 'none' } },
        h(Button, { size: 'small', type: 'primary', onClick: () => act('approval', { id: p.id, decision: 1 }, t(rate ? '已调整' : security ? '已开始处理' : '已允许')) },
          t(rate ? '调整' : security ? '处理' : isAsk ? '继续' : '允许一次')),
        isAsk || security ? null : h(Button, { size: 'small', onClick: () => act('approval', { id: p.id, decision: 2 }, t('已允许同类')) }, t('同类都允许')),
        h(Button, { size: 'small', danger: true, onClick: () => act('approval', { id: p.id, decision: 0 }, t(isAsk ? '已取消' : security ? '已暂不处理' : '已拒绝')) },
          t(isAsk ? '停止' : security ? '暂不处理' : '拒绝'))));
    }));

  const pending = (snapshot?.pending || []).length
    ? h('div', { className: 'ol-pending' },
        h(Muted, { style: { flex: 'none' } }, t('排队')),
        (snapshot.pending || []).map((item, i) => {
          // agent 自动插入 / 宿主提示（协作监测汇报、自愈「继续」…）用特殊底色标出，用户敲的仍是普通底色
          const auto = (snapshot.pendingAuto || [])[i] === true
            || !!((snapshot.pendingNotice || [])[i] || '').trim()
          const immediate = (snapshot.pendingImmediate || [])[i] === true;
          return h('div', { key: i, className: 'ol-pending-row' + (auto ? ' ol-pending-auto' : '') },
            auto ? h('span', { className: 'ol-pending-icon', title: t('自动：agent 插入（立即发送）') }, '🤖') : null,
            h('span', { title: item, style: { flex: 1, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } }, item),
            // 正在编辑（或正在冻结）的这条不给 ✈：按下去发的是编辑前的旧正文（与 WinForms 同一口径）
            editingIndex === i || holdingIndex === i
              ? h('span', { title: t('编辑中：保存或取消后才能发送'), style: { color: 'var(--ol-muted)' } }, '✈')
              : h(Button, { size: 'small', type: 'link', title: t('立即发送：这条消息立刻发出并打断当前轮'), onClick: () => act('pending', { index: i, action: 'send' }) }, '✈'),
            // 自动插入项自带「立即」语义，不给模式切换 / 编辑，与 WinForms 一致只留 ✈/✕
            ...(auto ? [] : [
              h(Button, {
                size: 'small', type: 'link',
                title: immediate ? t('立即：插到下一步（当前轮在下一个 step 前收尾）') : t('等本轮：等这一轮返回（Ctrl+Enter 发送）'),
                onClick: () => act('pending', { index: i, action: 'toggle' })
              }, immediate ? '⚡' : '⏰'),
              h(Button, {
                size: 'small', type: 'link', title: t('编辑排队项：把文本放回输入框，保存后更新'),
                onClick: () => beginEdit(i, item)
              }, '✎')
            ]),
            h(Button, {
              size: 'small', type: 'link', title: t('撤回'),
              onClick: () => {
                if (editingIndex === i) { setEditingIndex(null); editOriginal.current = null; editHold.current = null; setText(''); }
                act('pending', { index: i, action: 'remove' });
              }
            }, '✕'))
        }))
    : null;

  const attachMenu = {
    items: [
      { key: 'add', label: t('添加附件…') },
      ...files.map((file, i) => ({ key: 'f' + i, label: '✕ ' + file.name }))
    ],
    onClick: ({ key }) => {
      if (key === 'add') { fileInput.current?.click(); return; }
      const i = Number(key.slice(1));
      const file = files[i];
      if (!file) return;
      Modal.confirm({
        title: t('移除附件'),
        content: tf('移除附件「{name}」？', { name: file.name }),
        okText: t('移除'), cancelText: t('取消'),
        onOk: () => setFiles(list => list.filter((_, j) => j !== i))
      });
    }
  };
  const attachTrigger = h('span', { style: { display: 'inline-flex', alignItems: 'center', gap: 4, flex: 'none' } },
    h(Dropdown, { menu: attachMenu, trigger: ['click'], placement: 'topLeft' },
      h(Button, {
        size: 'small', type: 'text', title: t('上传或粘贴文本/图片附件（最多 8 个）'),
        style: { width: 30, height: 30, padding: 0, borderRadius: 8, margin: '0 4px' }
      }, h(Icon, { name: 'attach', size: 15, color: 'var(--ol-muted)' }))),
    files.length ? h(Muted, { style: { flex: 'none', fontSize: 12 } }, files.length + '/8') : null,
    h('input', { ref: fileInput, type: 'file', multiple: true, style: { display: 'none' }, onChange: pickFiles }));

  const sending = editingIndex == null && running && !files.length && !(value || '').trim();
  const toolbar = h('div', { ref: toolbarRef, style: { display: 'flex', alignItems: 'center', gap: 6, marginTop: 4, flexWrap: 'nowrap', minWidth: 0 } },
    h('span', {
      title: snapshot?.workspace || '',
      style: { display: 'inline-flex', alignItems: 'center', gap: 6, flex: '0 0 auto', minWidth: 0, maxWidth: 220, minHeight: 30, marginRight: 6, fontSize: 12, color: 'var(--ol-muted)' }
    },
      h(Icon, { name: 'folder', size: 15, color: 'var(--ol-muted)' }),
      h('span', { style: { overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } }, baseName(snapshot?.workspace) || '—')),
    providers.length
      ? h(Select, {
          value: provider || '', onChange: setProvider, style: { width: 160 },
          options: [{ value: '', label: t('全部提供商') }, ...providers.map(p => ({ value: p, label: p }))]
        }) : null,
    models.length
      ? h('span', { className: 'ol-sel-with-icon', style: { flex: '1 1 260px', minWidth: 90, maxWidth: 260 } },
          h(Icon, { name: 'model', size: 15, color: 'var(--ol-muted)' }),
          h(Select, {
            value: model || undefined, onChange: id => pickModel(id), style: { width: '100%' },
            showSearch: true, optionFilterProp: 'label', placeholder: t('模型'),
            options: choices.length ? choices : [{ value: model, label: model }].filter(o => o.value)
          }))
      : h(Input, { value: model, onChange: e => setModel(e.target.value), onBlur: () => pickModel(model), placeholder: t('模型'), style: { width: 200 } }),
    imageChoices.length
      ? h(Dropdown, {
          trigger: ['click'], placement: 'topLeft',
          menu: {
            items: [
              { type: 'group', label: t('生图模型'), children: imageChoices.map(m => ({
                key: 'm:' + m.value, label: m.label, icon: m.value === imageModel ? '✓' : undefined
              })) },
              { type: 'divider' },
              { type: 'group', label: t('生图参数'), children: (imageProfiles.length ? imageProfiles : [{ value: 'auto', label: t('自动（模型默认）') }]).map(p => ({
                key: 'p:' + p.value, label: p.label, icon: p.value === profile ? '✓' : undefined
              })) }
            ],
            onClick: ({ key }) => key.startsWith('m:') ? setImageModel(key.slice(2)) : changeProfile(key.slice(2))
          }
        },
          h(Button, { size: 'small', type: 'text', title: t('生图模型 / 参数'), style: { width: 30, height: 30, padding: 0 } },
            h(Icon, { name: 'image', size: 16, color: 'var(--ol-muted)' })),
        ) : null,
    h('span', { style: { display: 'flex', alignItems: 'center', gap: 6, fontSize: 12, color: 'var(--ol-muted)', flex: 'none' } },
      h(Switch, { size: 'small', checked: freeOnly, onChange: setFreeOnly }),
      t('只看免费')),
    h('span', { className: 'ol-sel-with-icon', style: { width: 78, flex: 'none' } },
      h(Icon, { name: 'effort', size: 14, color: 'var(--ol-muted)' }),
      h(Select, {
        value: effort || '', onChange: v => pickModel(model, v), style: { width: '100%' },
        options: [{ value: '', label: t('自动') }, { value: 'low', label: t('低') },
          { value: 'medium', label: t('中') }, { value: 'high', label: t('高') }]
      })),
    attachTrigger,
    h('div', { style: { flex: 1, minWidth: 8 } }),
    h(Button, {
      type: sending ? 'text' : 'primary', danger: sending, style: { width: 96, height: 30, padding: 0, flex: 'none', borderRadius: 8 },
      onClick: () => send(true)
    }, h('span', { style: { display: 'inline-flex', alignItems: 'center', gap: 6 } },
      h(Icon, { name: sending ? 'stop' : 'send', size: 14, color: sending ? 'var(--ol-error)' : '#fff' }),
      editingIndex != null ? t('保存') : running ? ((value || '').trim() ? t('发送') : t('停止')) : retry ? t('继续') : t('发送'))));

  const composer = h('div', {
    style: { flex: 'none', padding: '4px 16px 2px', background: 'var(--ol-page)' },
    onDragOver: e => e.preventDefault(),
    onDrop: e => { e.preventDefault(); acceptFiles(e.dataTransfer?.files); }
  },
    h(Input.TextArea, {
      ref: inputRef,
      value: text, onChange: e => setText(e.target.value), autoSize: { minRows: 5, maxRows: 10 },
      style: { borderRadius: 10, background: 'var(--ol-surface)', fontSize: 13 },
      placeholder: editingIndex != null ? t('编辑排队项：Enter 保存，Esc 取消，清空后 Enter 撤回') : t('描述任务（Enter=本步后发送，Ctrl+Enter=本轮后发送，Shift+Enter=软换行）'),
      onKeyDown: e => {
        // 编辑态下 Esc = 取消（WinForms 侧靠「保存/取消」按钮，Web 没有独立按钮，用 Esc 兜底）
        if (editingIndex != null && e.key === 'Escape') {
          e.preventDefault();
          setEditingIndex(null); editOriginal.current = null; setText('');
          releaseEdit();
          return;
        }
        // 与 WinForms 一致：Enter 即时发送（运行中=打断本轮），Ctrl+Enter 排队等本轮返回，Shift+Enter 软换行；输入法组字中的 Enter 不算
        if (e.key !== 'Enter' || e.shiftKey || e.nativeEvent?.isComposing) return;
        e.preventDefault();
        send(!e.ctrlKey);
      },
      onPaste: e => {
        // 与 WinForms 一致：剪贴板里是文件/图片就追加成附件，纯文本照常粘贴
        const picked = Array.from(e.clipboardData?.files || []);
        if (!picked.length) return;
        e.preventDefault();
        acceptFiles(picked);
      }
    }),
    toolbar);

  // 窄模式列宽（设置 → 普通 → 宽模式 关，默认）：与 WinForms ChatViewBase.NarrowWidth 同一口径——
  // 取工具条「不换行」时的自然宽度（+ 输入区左右内边距 16×2），容器比它宽就居中留白，比它窄就铺满。
  useEffect(() => {
    const el = toolbarRef.current;
    if (!el) return;
    const { flexWrap, width } = el.style;
    el.style.flexWrap = 'nowrap';
    el.style.width = 'max-content';
    const needed = Math.ceil(el.getBoundingClientRect().width) + 32;
    el.style.flexWrap = flexWrap;
    el.style.width = width;
    setNarrowWidth(needed);
  }, [files.length, models.length, providers.length, imageChoices.length, provider, model, effort, freeOnly, snapshot?.workspace]);

  const loopSide = h('div', { style: { padding: '0 10px 10px 14px', display: 'grid', gap: 8 } },
    h(HarnessModeRow, { workspace: snapshot?.workspace || '' }),
    h(Button, { size: 'small', onClick: () => onOpenLedger && onOpenLedger(snapshot?.workspace || '', 'harness') }, t('打开记忆账本')),
    h(Button, { size: 'small' }, t('待答 ') + ((snapshot?.prompts || []).length)),
    h(Muted, null, snapshot?.activationVersion && snapshot?.activationSummary
      ? 'def: v' + snapshot.activationVersion + ' · ' + snapshot.activationSummary + '  ›' : 'def: —'),
    h(Muted, null, t('考核点: —')),
    h(Muted, { style: { wordBreak: 'break-all' } }, 'trace: ' + (snapshot?.traceDirectory || '—')));

  // 与 WinForms 的 DetailRows 同序：工作区（名 + 打开按钮）/ 模型 / 强度 / 上下文（上限下拉）/ 成本 / 状态
  // 模型/强度/窗口以「正在跑的那一轮实际用的」为准：中途改下拉只影响下一轮（activeModel 空 = 没在跑）。
  // 非 running 帧一律当「没有在跑的那一轮」：停止/中断收尾帧可能仍带 activeModel（与 /stop 赛跑），
  // 认它会压住用户新选的模型（详情页显示旧模型），而此后没有新帧来清。
  const runningNow = snapshot?.state === 'running';
  const activeModel = runningNow ? (snapshot?.activeModel || '') : '';
  const activeEffort = activeModel ? (snapshot?.activeEffort || '') : (snapshot?.effort || '');
  const contextLimit = (activeModel ? snapshot?.activeContextLimit : 0) || snapshot?.contextLimit || 0;
  const contextChoices = [
    { value: 0, label: t('自动') }, { value: 32768, label: '32K' }, { value: 65536, label: '64K' },
    { value: 131072, label: '128K' }, { value: 200000, label: '200K' }, { value: 262144, label: '256K' },
    { value: 524288, label: '512K' }, { value: 1000000, label: '1M' }
  ];
  const contextOptions = (() => {
    // 下拉显示用户保存的档位（0=自动），不是生效窗口：生效值可能是学到的/挂住推出来的猜测
    // （198000 这种），每轮还会变，塞进下拉就成了一个不在选项里的数；真正在用的上限由上面
    // 那行「已用 / 上限」给出。手填进逐模型属性的非档位值补一项，与 WinForms 同一口径。
    const chosen = snapshot?.contextOverride || 0;
    if (contextChoices.some(c => c.value === chosen)) return contextChoices;
    return [...contextChoices, { value: chosen, label: chosen.toLocaleString() }];
  })();
  const contextChoice = snapshot?.contextOverride || 0;

  // 「开始」与「轮次/步数」：与 WinForms 详情页同源——开始时间取 I 快照（I 从 loops.json 首次登账时刻取），
  // 轮数按用户发起的轮次算；模型步与工具步分开显示（协作提示占一轮）。
  const startedAt = snapshot?.startedAt || '';
  const detailTurns = snapshot?.turns || [];
  // 回调轮（suppressUi）不算一轮：与 WinForms 同一口径（那边这种轮次界面上没有用户行）
  const rounds = detailTurns.filter(t => (t.user || '') !== '' && !t.suppressUi).length;
  // 两种步分开数：模型步 = 模型请求数（与折叠头「第 N 步」同源），工具步 = 工具调用数（并行/原生会多得多）。
  const modelStepTotal = detailTurns.filter(t => !t.suppressUi).reduce((sum, t) => sum + (t.modelSteps || 0), 0);
  const stepTotal = detailTurns.filter(t => !t.suppressUi).reduce((sum, t) => sum + (t.steps || 0), 0);

  const effortLabel = v => ({ '': t('自动'), low: t('低'), medium: t('中'), high: t('高') }[v || ''] || v || '—');
  const drow = (label, value, opts = {}) => h('div', {
    style: { display: 'flex', alignItems: 'center', gap: 4, minWidth: 0, height: 26, fontSize: 13 }
  },
    h('span', { style: { color: 'var(--ol-muted)', flex: 'none' } }, label + ':'),
    h('span', {
      title: opts.title,
      style: {
        color: opts.muted ? 'var(--ol-muted)' : 'var(--ol-text)', minWidth: 0,
        overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap'
      }
    }, value));
  const permWs = (snapshot?.workspace || '').trim();
  useEffect(() => {
    if (!permWs) { setPerm(null); return; }
    let alive = true;
    api('/api/workspace-permissions?workspace=' + encodeURIComponent(permWs))
      .then(r => { if (alive && r?.ok) setPerm(r); })
      .catch(() => { if (alive) setPerm(null); });
    return () => { alive = false; };
  }, [permWs]);
  const setPermFlag = async (key, value) => {
    if (!permWs) return;
    setPerm(p => p ? { ...p, [key]: value } : p);
    try {
      const r = await post('/api/workspace-permissions', { workspace: permWs, [key]: value });
      if (r?.ok) setPerm(r);
    } catch (e) {
      message.error(t('保存失败：') + e.message);
      try {
        const r = await api('/api/workspace-permissions?workspace=' + encodeURIComponent(permWs));
        if (r?.ok) setPerm(r);
      } catch { /* 保持界面值 */ }
    }
  };
  const detailSide = h('div', { style: { padding: '0 10px 10px 14px', display: 'grid', gap: 0, alignContent: 'start' } },
    h('div', { style: { display: 'flex', alignItems: 'center', gap: 4, minWidth: 0, height: 30 } },
      h('span', { style: { color: 'var(--ol-muted)', whiteSpace: 'nowrap' } }, t('工作区') + ': '),
      h('span', {
        title: snapshot?.workspace || '',
        style: { color: 'var(--ol-text)', minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }
      }, baseName(snapshot?.workspace) || '—'),
      h(Button, {
        size: 'small', type: 'text', title: t('打开工作区'),
        style: { width: 26, height: 26, padding: 0, flex: 'none', marginLeft: 4 },
        onClick: () => act('open-workspace', null, t('已打开工作区'))
      }, h(Icon, { name: 'folder', size: 15, color: 'var(--ol-text)' }))),
    h('div', { style: { display: 'flex', alignItems: 'center', gap: 4, minWidth: 0, height: 26, fontSize: 13 } },
      h('span', { style: { color: 'var(--ol-muted)', flex: 'none' } }, t('会话 ID') + ': '),
      snapshot?.id ? h(Dropdown, {
        trigger: ['click'],
        menu: {
          items: [
            { key: 'open', label: t('前往会话') },
            { key: 'copy', label: t('复制 ID') }
          ],
          onClick: ({ key }) => {
            const id = snapshot.id;
            if (key === 'open') { if (onOpenSession) onOpenSession(id, role); return; }
            navigator.clipboard?.writeText(id);
            setSessionTip(t('会话ID已复制'));
            clearTimeout(sessionTipTimer.current);
            sessionTipTimer.current = setTimeout(() => setSessionTip(''), 1500);
          }
        }
      }, h(Tooltip, { title: sessionTip || t('会话 ID'), open: !!sessionTip },
        h('span', {
          style: { color: 'var(--ol-text)', minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap', cursor: 'pointer' }
        }, snapshot.id)))
        : h('span', { style: { color: 'var(--ol-text)', minWidth: 0 } }, '—')),
    drow(t('模型'), activeModel || snapshot?.model || '—'),
    drow(t('强度'), effortLabel(activeEffort), { muted: true }),
    h('div', { style: { display: 'flex', alignItems: 'center', gap: 4, minWidth: 0, height: 32, fontSize: 13 } },
      h('span', { style: { color: 'var(--ol-muted)', flex: 'none' } }, t('上下文') + ': '),
      h('span', { style: { color: 'var(--ol-muted)', whiteSpace: 'nowrap' } },
        (snapshot?.contextTokens != null ? snapshot.contextTokens.toLocaleString() : '—') + ' / '
        + (contextLimit > 0 ? contextLimit.toLocaleString() : '—')),
      h(Select, {
        size: 'small', value: contextChoice, options: contextOptions, style: { width: 92, flex: 'none', marginLeft: 4 },
        onChange: value => act('context', { limit: value }, t('已设置上下文上限'))
      })),
    // 「开始」「轮次/步数」只在快照带开始时间时显示（Loop 快照有；Worker 详情页与 WinForms 一致，不显示这两行）
    ...(startedAt ? [
      drow(t('开始'), new Date(startedAt).toLocaleString()),
      drow(t('轮次'), rounds + ' · ' + modelStepTotal + t(' 模型步') + ' · ' + stepTotal + t(' 工具步'))
    ] : []),
    h('div', { style: { display: 'grid', gridTemplateColumns: '65% 35%', alignItems: 'center', minWidth: 0 } },
      drow(t('成本'), snapshot?.cost != null ? snapshot.cost.toFixed(4) : '—', { muted: true }),
      drow(t('状态'), [snapshot?.state, snapshot?.outcome].filter(Boolean).join(' · ') || '—')),
    h('div', { style: { display: 'grid', gap: 0 } },
      ...[
        ['outside', t('工作区外访问（本工作区）'), t('仅对本工作区生效；设置里的全局开关对所有工作区生效')],
        ['sensitive', t('风险操作（本工作区）'), t('仅对本工作区生效；设置里的全局开关对所有工作区生效')],
        ['securityReview', t('安全回顾'), t('只作用于本工作区：关闭后本工作区不再在会话尾部插入安全回顾。')]
      ].map(([key, label, tip]) => h('div', {
        key, title: tip,
        style: { display: 'flex', alignItems: 'center', height: 28, gap: 8 }
      },
        h('span', {
          style: { flex: 1, minWidth: 0, fontSize: 13, color: 'var(--ol-muted)', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' }
        }, label),
        h(Switch, {
          checked: !!perm?.[key], disabled: !perm,
          onChange: v => setPermFlag(key, v)
        })))),
    h('div', { style: { height: 26 } }),
    h(Button, { size: 'small', onClick: openTemp }, t('清理临时产物')),
    h(Modal, {
      open: tempOpen, title: t('清理临时产物'), footer: null, width: 520,
      onCancel: () => setTempOpen(false), destroyOnClose: true
    },
      h('div', { style: { display: 'grid', gap: 10 } },
        h(Muted, null, !tempPlan ? t('扫描中…')
          : ((tempPlan.categories || []).length
            ? tf('共 {n} 类 · 合计 {size} · {files} 个文件',
              { n: tempPlan.categories.length, size: bytesText(tempPlan.totalBytes), files: tempPlan.totalFiles })
            : t('没有临时产物（.openloop/tmp 为空或不存在）'))),
        ((tempPlan && tempPlan.categories) || []).map(c =>
          h('label', { key: c.name, style: { display: 'flex', alignItems: 'center', gap: 8, cursor: 'pointer' } },
            h(Checkbox, { checked: tempSel.has(c.name), onChange: () => toggleTemp(c.name) }),
            h('span', { style: { flex: 1, minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } }, c.name),
            h(Muted, null, bytesText(c.bytes) + ' · ' + c.files))),
        h('div', { style: { display: 'flex', gap: 8 } },
          h(Button, {
            size: 'small',
            onClick: () => {
              const all = (tempPlan && tempPlan.categories) || [];
              setTempSel(prev => prev.size >= all.length
                ? new Set() : new Set(all.map(c => c.name)));
            }
          }, t('全选')),
          h(Button, { size: 'small', type: 'primary', loading: tempBusy, onClick: cleanTemp }, t('清理选中'))))));
  // 评测候选浮层（§6.3）：列该线候选，选中后「开始评测」→ POST /api/eval/start（F-b3395994/F-c2cadff4）。
  const evalSide = evalPopup ? h(Modal, {
    open: true, title: t('选择候选'), width: 520,
    onCancel: () => setEvalPopup(null), destroyOnClose: true,
    footer: [
      h(Button, { key: 'ignore', onClick: () => setEvalPopup(null) }, t('忽略')),
      h(Button, { key: 'start', type: 'primary', loading: evalBusy, disabled: !evalPick, onClick: startEval }, t('开始评测'))
    ]
  },
    h('div', { style: { display: 'grid', gap: 8 } },
      h(Muted, null, t('选中候选后立即开始真实任务评测：据此轮快照建 case 并起 B 面会话')),
      (evalPopup.candidates || []).map(c => h('label', {
        key: c.id, style: { display: 'flex', alignItems: 'center', gap: 8, cursor: 'pointer' }
      },
        h('input', { type: 'radio', name: 'eval-pick', value: c.id,
          checked: evalPick === c.id, onChange: () => setEvalPick(c.id) }),
        h('span', null, c.id + ' · v' + (c.version ?? '') + ' · ' + (c.status ?? '')),
        (c.tally || c.wins != null) ? h(Muted, null, ' · ' + t('胜 ') + (c.wins || 0) + ' / ' + t('负 ') + (c.losses || 0))
          : null))))
    : null;
  const puppetAll = ((puppetSheet && puppetSheet.actions) || []).map(a => {
    const params = (a.parameters || []).slice()
      .sort((x, y) => (x.required ? 0 : 1) - (y.required ? 0 : 1));
    return {
      name: a.name,
      desc: a.desc || '',
      paramText: params.length ? params.map(p => p.name + (p.required ? '' : '?')).join(', ') : '—'
    };
  }).sort((a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' }));

  const puppetQ = puppetFilter.trim().toLowerCase();
  const puppetRows = puppetQ
    ? puppetAll.filter(r => (r.name + ' ' + r.paramText + ' ' + r.desc).toLowerCase().includes(puppetQ))
    : puppetAll;

  const puppetHint = puppetSheet?.error
    ? t('读不到清单：') + puppetSheet.error
    : puppetSheet
      ? t('Puppet Action 清单 · 实例 ') + (puppetSheet.instance || '—') + ' · ' + puppetRows.length
        + (puppetQ ? ' / ' + puppetAll.length : '') + t(' 个 action')
        + (puppetSheet.at ? ' · ' + puppetSheet.at.toLocaleTimeString() : '')
      : t('Puppet Action 清单 · 读取中…');

  const puppetSide = h('div', { style: { padding: '0 10px 10px 14px', display: 'grid', gap: 8 } },
    h(Input, {
      size: 'small', allowClear: true, placeholder: t('筛选 action / 参数 / 说明'),
      value: puppetFilter, onChange: e => setPuppetFilter(e.target.value)
    }),
    h('div', { style: { display: 'flex', alignItems: 'center', gap: 8 } },
      h(Muted, { style: { flex: 1, minWidth: 0 } }, puppetHint),
      h(Button, { size: 'small', loading: !!puppetSheet?.loading, onClick: loadPuppet }, t('刷新'))),
    h(Table, {
      size: 'small', rowKey: 'name', pagination: false, dataSource: puppetRows, className: 'ol-puppet-table',
      locale: { emptyText: puppetSheet?.loading ? t('读取中…') : t('没有可用的 action') },
      onRow: row => ({ onDoubleClick: () => setText('/puppet ' + row.name + ' ') }),
      columns: [
        { title: 'Action', dataIndex: 'name', width: 116, ellipsis: true },
        { title: t('参数'), dataIndex: 'paramText', width: 104, ellipsis: true },
        { title: t('说明'), dataIndex: 'desc', width: 120, ellipsis: true }
      ]
    }),
    h(Muted, null, puppetSheet?.error
      ? t('壳启用 Puppet（B 面）后才能列出 action；清单来自壳的 /appagent/manifest。')
      : t('双击一行把这条命令填进输入框：/puppet <action> <参数…>（参数用自然语言写，模型自己对应）')));

  const taskSide = h('div', { style: { padding: '0 10px 10px 14px', display: 'grid', gap: 8 } },
    !(snapshot?.backgroundTasks || []).length
      ? h(Muted, null, t('没有后台命令'))
      : (snapshot.backgroundTasks || []).map((b, i) => {
        const internal = !!b.internal;
        const menu = internal ? null : {
          items: [{ key: 'kill', label: t('强制结束'), danger: true }],
          onClick: ({ key }) => {
            if (key !== 'kill' || !activeId) return;
            post(`${base}/${activeId}/background-kill`, { startedAtMs: b.startedAtMs })
              .then(() => message.success(t('已强制结束 ') + (b.label || '')))
              .catch(e => message.error(t('强制结束失败：') + e.message));
          }
        };
        const row = h('div', { style: { border: '1px solid var(--ol-border)', borderRadius: 6, padding: 8, display: 'grid', gap: 4 } },
          h('div', { style: { display: 'flex', alignItems: 'center', gap: 6 } },
            h('span', { className: 'ol-spin', style: b.timedOut ? { borderColor: '#ff4d4f', borderTopColor: 'transparent' } : undefined }),
            h('span', { style: { color: b.timedOut ? '#ff4d4f' : '#faad14', fontWeight: 600 } },
              (b.timedOut ? t('已超时仍在运行') : t('运行中')) + ' · ' + elapsedText(b)),
            internal ? null : h(Muted, null, 'PID ' + (b.pid || '—'))),
          h('div', { style: { fontWeight: 600, wordBreak: 'break-all' } }, b.label ? t(b.label) : '—'),
          internal ? null : h('div', {
            title: t('复制日志路径'), style: { wordBreak: 'break-all', fontSize: 12, color: 'var(--ol-accent)', cursor: 'pointer' },
            onClick: () => {
              navigator.clipboard?.writeText(b.logPath || '');
              message.success(t('已复制日志路径'));
            }
          }, b.logPath || '—'));
        return menu
          ? h(Dropdown, { key: (b.pid || 0) + '-' + i, trigger: ['contextMenu'], menu }, row)
          : h('div', { key: 'i-' + i }, row);
      }),
    h(Muted, null, t('这些命令由宿主盯着：结束或超时会把结果送回本会话。')));

  // LoopApp 侧栏页（F-ef81f25b 最小可用版）：列出会话工作区 LoopApps 下的应用，点开在 iframe 里渲染 index.html
  const loopAppSide = h('div', { style: { padding: '0 10px 10px 14px', display: 'grid', gap: 8 } },
    h(Muted, null, t('LoopApp 应用（本工作区 .openloop/tmp/LoopApps）')),
    h(Button, { size: 'small', onClick: loadLoopApps }, t('刷新')),
    loopApps.length === 0
      ? h(Muted, null, t('还没有 LoopApp'))
      : h('div', { style: { display: 'grid', gap: 4 } },
          loopApps.map(a => h('div', { key: a.slug, className: 'ol-item', style: { padding: '6px 8px', cursor: 'pointer' },
              onClick: () => setLoopAppOpenName(loopAppOpenName === a.slug ? '' : a.slug),
              title: a.slug },
            h('span', { style: { flex: 1, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } }, a.title || a.slug)))),
    loopAppOpenName
      ? h('iframe', {
          src: '/api/loopapps/file?ws=' + encodeURIComponent(snapshot?.workspace || '')
            + '&t=' + encodeURIComponent(loopAppOpenName),
          style: { width: '100%', height: 420, border: '1px solid var(--ol-border)', borderRadius: 6, background: 'var(--ol-surface)' }
        })
      : null);

  const fileSide = filePath
    ? h('div', { style: { padding: '0 10px 10px 14px', display: 'grid', gap: 8 } },
        h('div', { style: { display: 'flex', alignItems: 'center', gap: 8 } },
          h('div', { style: { flex: 1, minWidth: 0, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap', fontSize: 12 }, title: filePath }, filePath),
          h(Button, { size: 'small', onClick: () => { setFilePath(''); if (sideTab === 'file') setSideTab('detail'); } }, t('关闭'))),
        h('iframe', {
          src: '/api/file?path=' + encodeURIComponent(filePath)
            + '&workspace=' + encodeURIComponent(snapshot?.workspace || ''),
          title: filePath,
          style: { width: '100%', height: 'calc(100vh - 180px)', minHeight: 320, border: '1px solid var(--ol-border)', borderRadius: 6, background: 'var(--ol-surface)' }
        }))
    : h('div', { style: { padding: 24 } }, h(Muted, null, t('没有打开的文件')));

  const findingModal = h(Modal, {
    open: !!findingDetail,
    title: findingDetail ? findingDetail.id : '',
    width: 560,
    onCancel: () => setFindingDetail(null),
    footer: [
      h(Button, { key: 'copy', onClick: () => { navigator.clipboard?.writeText(findingDetail?.id || ''); message.success(t('已复制编号')); } }, t('复制编号')),
      h(Button, { key: 'close', type: 'primary', onClick: () => setFindingDetail(null) }, t('关闭'))
    ]
  }, h('div', { style: { whiteSpace: 'pre-wrap', wordBreak: 'break-word', fontSize: 13, lineHeight: 1.6 } }, findingDetail?.text || ''));

  const side = h('div', {
    style: {
      width: 360, flex: 'none', borderLeft: '1px solid var(--ol-border)', background: 'var(--ol-surface)',
      display: 'flex', flexDirection: 'column', minHeight: 0
    }
  },
    // 页签带与 WinForms 侧栏同一套（SessionView/LoopView.Designer 的 _side + _sideTabs）：
    // 上内边距 12 + 40 高的页签行（size=large）+ 内容上间距 8；项按文字宽度排、轨道铺满整栏
    // （AntdUI Full=false + Dock=Fill），所以不传 block（block 会把每项均分拉满）。
    h('div', { style: { height: 52, padding: '12px 10px 0 14px' } },
      h(Segmented, {
        size: 'large', style: { width: '100%', fontSize: 12 }, value: sideTab, onChange: setSideTab,
        options: loop
          ? [{ label: t('详情'), value: 'detail' }, { label: 'Harness', value: 'loop' },
            ...(puppetOpen ? [{ label: 'Puppet', value: 'puppet' }] : []),
            // 后台页默认不存在：有命令在跑才出现（与 WinForms 壳同一套）
            ...(tasksTab ? [{ label: t('后台') + ((snapshot?.waiting || 0) > 0 ? ' ' + snapshot.waiting : ''), value: 'tasks' }] : []),
            ...(loopAppOpen ? [{ label: 'LoopApp', value: 'loopapp' }] : []),
            ...(filePath ? [{ label: t('文件'), value: 'file' }] : [])]
          : [{ label: t('详情'), value: 'detail' },
            { label: 'Harness', value: 'loop' },
            // Puppet 页默认不存在：/puppet 打开后才出现在侧栏（与 WinForms 壳同一套）
            ...(puppetOpen ? [{ label: 'Puppet', value: 'puppet' }] : []),
            ...(tasksTab ? [{ label: t('后台') + ((snapshot?.waiting || 0) > 0 ? ' ' + snapshot.waiting : ''), value: 'tasks' }] : []),
            ...(loopAppOpen ? [{ label: 'LoopApp', value: 'loopapp' }] : []),
            ...(filePath ? [{ label: t('文件'), value: 'file' }] : [])]
      })),
    h('div', { className: 'ol-scroll', style: { flex: 1, minHeight: 0, marginTop: 8 } },
      sideTab === 'loop' ? loopSide
        : sideTab === 'detail' ? detailSide
          : sideTab === 'puppet' ? puppetSide
            : sideTab === 'loopapp' ? loopAppSide
              : sideTab === 'tasks' ? taskSide
                : sideTab === 'file' ? fileSide
                  : h('div', { style: { padding: 24 } }, h(Empty, { image: Empty.PRESENTED_IMAGE_SIMPLE, description: t('旁路未接入浏览器') }))));

  return h('div', { style: { display: 'flex', flexDirection: 'column', height: '100%', minHeight: 0 } },
    header,
    h('div', { style: { flex: 1, minHeight: 0, display: 'flex' } },
      targetOpen ? h(TargetPanel, {
        key: activeId, workspace: snapshot?.workspace || '', sessionId: activeId, request: targetReq,
        onClose: closeTargetPanel,
        onState: s => { targetStateRef.current = s; },
        onOpened: targetOpened
      }) : null,
      // 窄模式（设置 → 普通 → 宽模式 关，默认）：聊天列收窄到工具条排满的宽度并居中留白，同 WinForms ChatViewBase.ApplyNarrowPadding
      h('div', { style: { flex: 1, minWidth: 0, minHeight: 0, display: 'flex', justifyContent: 'center' } },
        h('div', {
          style: {
            flex: 1, minWidth: 0, display: 'flex', flexDirection: 'column', minHeight: 0, overflow: 'hidden',
            ...(wide || !narrowWidth ? {} : { maxWidth: narrowWidth })
          }
        }, chat, pending, composer)),
      sideOpen ? side : null),
    evalSide,
    findingModal);
}

// ---------------- 记忆账本窗口 ----------------

const LEDGER_TAB_DEFS = [
  { id: 'unknown', label: '未分诊' },
  { id: 'source', label: '源码' },
  { id: 'harness', label: 'Harness 方案' },
  { id: 'security', label: '安全审查' },
  { id: 'verifymanual', label: '人工核验' },
  { id: 'verifypuppet', label: 'Puppet 核验' },
  { id: 'memory', label: '记忆' }
];

const LEDGER_STATUS_LABEL = {
  open: '待处置', triaged: '已分诊', dispatched: '已派单', processing: '处理中',
  done: '已处理', dropped: '已删除', verified: '已核验', expired: '已过期',
  'verify-passed': '已核验', 'verify-failed': '未通过'
};

function ledgerStatusText(e) {
  if (e.regression) {
    if (e.verifyState === 'verify-passed') return t('已核验');
    if (e.verifyState === 'verify-failed') return t('未通过');
    if (e.verifyState === 'processing') return t('处理中');
    return t('待处置');
  }
  if (e.memory) return t(e.status === 'expired' ? '已过期' : '有效');
  return t(LEDGER_STATUS_LABEL[e.status] || e.status || '待处置');
}

function ledgerEntryText(entries) {
  const statusOf = e => ledgerStatusText(e);
  const verifyText = e => ({ puppet: t('Puppet 核验'), manual: t('人工核验'), passed: t('已通过'), failed: t('未通过') }[e.verify] || t('人工核验'));
  return entries.map(e => {
    const lines = [
      'ID: ' + (e.id || ''),
      t('时间: ') + (e.at || ''),
      t('来源: ') + (e.source || ''),
      t('状态: ') + statusOf(e),
      t('类型: ') + (e.objectKind || 'other'),
      t('级别: ') + (e.security || e.severity || 'info'),
      t('方向: ') + (e.effectiveTarget || 'unknown') + (e.triaged ? '' : t('（自报）'))
    ];
    if (e.regression) {
      lines.push(t('核验: ') + verifyText(e));
      if (e.verifyKind === 'visual') lines.push(t('核验类型: ') + t('视觉核验'));
      if (e.verifyGate === 'versiongate') lines.push(t('核验门槛: ') + t('换版后核验'));
    }
    if (e.regression && e.verifyVersion) lines.push(t('换版目标版本号: ') + e.verifyVersion);
    if (e.batch) lines.push(t('批次: ') + e.batch);
    if (e.kind) lines.push(t('类别: ') + e.kind);
    if (e.note) lines.push(t('备注: ') + e.note);
    lines.push('', t('摘要'), e.summary || '', '', t('证据'), e.evidence || '—', '', t('建议'), e.suggestion || '—');
    return lines.join('\n');
  }).join('\n\n' + '─'.repeat(40) + '\n\n');
}

function LedgerModal({ open, workspace, initialTab, onClose }) {
  usePoll(async () => { if (!open || !workspace) return; await load(true); }, 5000, open && !!workspace, [open, workspace]);
  const [view, setView] = useState(null);
  const [loading, setLoading] = useState(false);
  const [tab, setTab] = useState(initialTab || 'unknown');
  const [picked, setPicked] = useState({});
  const [hideDone, setHideDone] = useState({ source: false, harness: false });
  const [hideVerified, setHideVerified] = useState(true);
  const [filters, setFilters] = useState({});
  const [log, setLog] = useState('');
  const [detail, setDetail] = useState(null);
  const [dialog, setDialog] = useState(null);
  const [busy, setBusy] = useState(false);

  const load = async (silent) => {
    if (!workspace) return;
    if (!silent) setLoading(true);
    try {
      const r = await api('/api/ledger?workspace=' + encodeURIComponent(workspace));
      if (r?.ok) setView(r);
      else if (!silent) setLog(t('读取账本失败：') + (r?.error || ''));
    } catch (e) {
      if (!silent) setLog(t('读取账本失败：') + e.message);
    } finally {
      if (!silent) setLoading(false);
    }
  };

  useEffect(() => { if (open && workspace) load(false); }, [open, workspace]);
  useEffect(() => { if (open) setTab(initialTab || 'unknown'); }, [open, initialTab]);

  const entries = view?.entries || [];
  const filteredEntries = entries.filter(e => {
    const q = (filters.q || '').trim().toLowerCase();
    const type = filters.type || '';
    const status = filters.status || '';
    const level = filters.level || '';
    const kind = filters.kind || '';
    const tabBase = tab === 'unknown' ? e.isFinding && !e.triaged
      : tab === 'source' ? e.isFinding && e.triaged && (e.effectiveTarget || '').toLowerCase() === 'source'
      : tab === 'harness' ? e.isFinding && e.triaged && (e.effectiveTarget || '').toLowerCase() === 'harness'
      : tab === 'security' ? !e.regression && e.isSecurityEntry
      : tab === 'memory' ? e.memory
      : tab === 'verifymanual' ? e.regression && !e.isPuppetVerify
      : tab === 'verifypuppet' ? e.regression && e.isPuppetVerify
      : false;
    if (!tabBase) return false;
    if ((tab === 'source' || tab === 'harness') && hideDone[tab] && !status && e.status === 'done') return false;
    const verify = tab === 'verifymanual' || tab === 'verifypuppet';
    if (verify && hideVerified && !status && e.verifyClosed) return false;
    if (type && tab !== 'security' && tab !== 'memory' && !verify && (e.objectKind || 'other').toLowerCase() !== type) return false;
    if (status) {
      const actual = verify ? e.verifyState : e.status || 'open';
      if ((actual || '').toLowerCase() !== status.toLowerCase()) return false;
    }
    if (kind) {
      if (kind === 'state:gated') { if (!e.verifyVersion) return false; }
      else {
        const sep = kind.indexOf(':');
        const head = sep < 0 ? kind : kind.slice(0, sep);
        const key = sep < 0 ? '' : kind.slice(sep + 1);
        const actual = head === 'gate' ? (e.verifyGate || '') : (e.verifyKind || '');
        if ((actual || '').toLowerCase() !== key.toLowerCase()) return false;
      }
    }
    if (level) {
      const grade = e.isSecurityEntry ? (e.security || '').toLowerCase() : (e.severity || 'info').toLowerCase();
      if (grade !== level.toLowerCase()) return false;
    }
    if (q) {
      const text = [e.id, e.summary, e.evidence, e.suggestion, e.note].join(' ').toLowerCase();
      if (!text.includes(q)) return false;
    }
    return true;
  });

  const groups = useMemo(() => {
    const findings = entries.filter(e => e.isFinding);
    const verifyAll = entries.filter(e => e.regression);
    return {
      unknown: findings.filter(e => !e.triaged),
      source: findings.filter(e => e.triaged && (e.effectiveTarget || '').toLowerCase() === 'source'),
      harness: findings.filter(e => e.triaged && (e.effectiveTarget || '').toLowerCase() === 'harness'),
      security: entries.filter(e => !e.regression && e.isSecurityEntry),
      memory: entries.filter(e => e.memory),
      verifyAll,
      verifymanual: verifyAll.filter(e => !e.isPuppetVerify && !(hideVerified && e.verifyClosed)),
      verifypuppet: verifyAll.filter(e => e.isPuppetVerify && !(hideVerified && e.verifyClosed))
    };
  }, [entries, hideVerified]);

  const tabPending = list => list.filter(e => ['open', 'processing', null, undefined].includes(e.status)).length;
  const tabLabel = (def, list) => t(def.label) + ' ' + tabPending(list) + '/' + list.length;

  const verify = tab === 'verifymanual' || tab === 'verifypuppet';
  const visiblePicked = filteredEntries.filter(e => picked[e.id]);
  const ids = visiblePicked.map(e => e.id);
  const allPicked = filteredEntries.length > 0 && filteredEntries.every(e => picked[e.id]);

  const setFilter = patch => setFilters(f => ({ ...f, ...patch }));
  const togglePick = (id, on) => setPicked(p => { const n = { ...p }; if (on) n[id] = true; else delete n[id]; return n; });
  const selectAll = () => {
    if (allPicked) setPicked({});
    else { const n = {}; filteredEntries.forEach(e => { n[e.id] = true; }); setPicked(n); }
  };

  const doAction = async (action, extra = {}, okText) => {
    if (busy) return;
    if (['delete', 'reset', 'retarget', 'manual', 'verifyset', 'verifypass', 'memorystate'].includes(action) && ids.length === 0) {
      return message.warning(t('没有勾选条目'));
    }
    setBusy(true);
    try {
      const r = await post('/api/ledger/action', { workspace, action, ids, ...extra });
      if (r?.view) setView(r.view);
      setPicked({});
      if (r?.skipped > 0) message.warning(tf('跳过被冻结的 {n} 条（换版目标未达标）', { n: r.skipped }));
      if (okText) setLog(okText);
      return r;
    } catch (e) {
      message.error(t('操作失败：') + e.message);
      setLog(t('操作失败：') + e.message);
      return null;
    } finally {
      setBusy(false);
    }
  };

  const onAction = async action => {
    if (action === 'cleanup') {
      const target = tab === 'harness' ? 'harness' : 'source';
      const rows = tab === 'harness' ? groups.harness.filter(e => e.status === 'done') : groups.source.filter(e => e.status === 'done');
      if (rows.length === 0) return message.info(t('本栏没有已处理条目'));
      const c = await new Promise(resolve => setDialog({
        kind: 'confirm', title: t('清理已处理'), message: tf('把「{tab}」栏的 {n} 条已处理条目清理（标记删除并隐去）？', { tab: target === 'harness' ? 'Harness' : t('源码'), n: rows.length }),
        resolve: v => { setDialog(null); resolve(v); }, okText: t('清理'), danger: true
      }));
      if (!c) return;
      const r = await doAction('cleanup', { target });
      if (r) setLog(tf('已清理 {n} 条已处理', { n: r.done || 0 }));
      return;
    }
    if (action === 'delete') {
      if (ids.length === 0) return message.warning(t('没有勾选条目'));
      const c = await new Promise(resolve => setDialog({
        kind: 'confirm', title: t('删除'), message: tf('删除选中的 {n} 条 findings？（只记为已删除并从列表隐去，账本原文保留）', { n: ids.length }),
        resolve: v => { setDialog(null); resolve(v); }, okText: t('删除'), danger: true
      }));
      if (!c) return;
      const r = await doAction('delete');
      if (r) setLog(tf('已删除 {n} 条', { n: ids.length }));
      return;
    }
    if (action === 'reset') {
      if (ids.length === 0) return message.warning(t('没有勾选条目'));
      const c = await new Promise(resolve => setDialog({
        kind: 'confirm', title: t('重置为未分诊'), message: tf('把选中的 {n} 条重置为未分诊（回到未分诊栏重新分诊）？', { n: ids.length }),
        resolve: v => { setDialog(null); resolve(v); }, okText: t('确定')
      }));
      if (!c) return;
      const r = await doAction('reset');
      if (r) setLog(tf('已重置 {n} 条为未分诊', { n: ids.length }));
      return;
    }
    if (action === 'retarget') {
      const target = tab === 'source' ? 'harness' : 'source';
      if (ids.length === 0) return message.warning(t('没有勾选条目'));
      const r = await doAction('retarget', { target });
      if (r) setLog(tf('已调整 {n} 条分类', { n: ids.length }));
      return;
    }
    if (action === 'manualsource' || action === 'manualharness') {
      if (ids.length === 0) return message.warning(t('没有勾选条目'));
      const r = await doAction('manual', { target: action === 'manualharness' ? 'harness' : 'source' });
      if (r) setLog(tf('已手动分诊 {n} 条', { n: ids.length }));
      return;
    }
    if (action === 'verifypass') {
      if (ids.length === 0) return message.warning(t('没有勾选要核验的条目'));
      const r = await doAction('verifypass');
      if (r) setLog(tf('核验通过 {n} 条', { n: ids.length - (r.skipped || 0) }));
      return;
    }
    if (action === 'verifyfail') {
      if (ids.length === 0) return message.warning(t('没有勾选要标记未通过的条目'));
      const reason = await new Promise(resolve => setDialog({
        kind: 'input', title: t('核验未通过'), placeholder: t('核验未通过原因'),
        resolve: v => { setDialog(null); resolve(v); }, okText: t('确定')
      }));
      if (reason === null) return;
      const r = await doAction('verifyfail', { reason: (reason || '').trim() || '未说明' });
      if (r) setLog(tf('核验未通过 {n} 条，已为每条新建源码问题', { n: ids.length - (r.skipped || 0) }));
      return;
    }
    if (action === 'verifymanual' || action === 'verifypuppet') {
      if (ids.length === 0) return message.warning(t('没有勾选要分类的条目'));
      const r = await doAction('verifyset', { verify: action === 'verifymanual' ? 'manual' : 'puppet' });
      if (r) setLog(tf('已分类 {n} 条核验项', { n: ids.length - (r.skipped || 0) }));
      return;
    }
    if (action === 'verifyversion') {
      if (ids.length === 0) return message.warning(t('没有勾选要设置换版目标版本的条目'));
      const version = await new Promise(resolve => setDialog({
        kind: 'input', title: t('设置换版目标版本号'), placeholder: t('换版目标版本号占位'),
        resolve: v => { setDialog(null); resolve(v); }, okText: t('确定')
      }));
      if (version === null) return;
      const v = (version || '').trim();
      const r = await doAction('verifyversion', { version: v });
      if (r) setLog(v ? tf('已设置换版目标版本号 {v}', { v }) : t('已清除换版目标版本号'));
      return;
    }
    if (action === 'memoryexpire' || action === 'memoryrestore') {
      if (ids.length === 0) return message.warning(t('没有勾选记忆条目'));
      const r = await doAction('memorystate', { status: action === 'memoryexpire' ? 'expired' : 'open' });
      if (r) setLog(action === 'memoryexpire' ? tf('已标记过期 {n} 条', { n: ids.length }) : tf('已恢复有效 {n} 条', { n: ids.length }));
      return;
    }
    if (action === 'detail') {
      const rows = visiblePicked.length > 0 ? visiblePicked : filteredEntries;
      if (rows.length === 0) return message.info(t('没有可看详情的条目'));
      setDetail(ledgerEntryText(visiblePicked.length > 0 ? visiblePicked : rows.slice(0, 1)));
      return;
    }
    if (action === 'refresh') {
      await load(false);
      setLog(t('已刷新'));
    }
  };

  const f = filters;
  const typeOptions = [
    { value: '', label: t('全部类型') },
    ...['prompt', 'skill', 'rule', 'limit', 'guard', 'code', 'other'].map(v => ({ value: v, label: v }))
  ];
  const statusOptionsFor = () => {
    if (tab === 'memory') return [{ value: '', label: t('全部状态') }, { value: 'open', label: t('有效') }, { value: 'expired', label: t('已过期') }];
    if (verify) return [
      { value: '', label: t('全部状态') }, { value: 'open', label: t('待处置') }, { value: 'processing', label: t('处理中') },
      { value: 'verify-passed', label: t('已核验') }, { value: 'verify-failed', label: t('未通过') }
    ];
    if (tab === 'security') return [
      { value: '', label: t('全部状态') }, { value: 'open', label: t('待处置') }, { value: 'processing', label: t('处理中') }, { value: 'done', label: t('已处理') }
    ];
    return [
      { value: '', label: t('全部状态') }, { value: 'open', label: t('待处置') }, { value: 'processing', label: t('处理中') },
      { value: 'dispatched', label: t('已派单') }, { value: 'triaged', label: t('已分诊') }, { value: 'done', label: t('已处理') }
    ];
  };
  const levelOptions = tab === 'security'
    ? [{ value: '', label: t('全部等级') }, { value: 'high', label: t('高') }, { value: 'medium', label: t('中') }, { value: 'low', label: t('低') }]
    : [{ value: '', label: t('全部级别') }, { value: 'high', label: 'high' }, { value: 'warn', label: 'warn' }, { value: 'info', label: 'info' }];

  const tabItems = [
    { key: 'unknown', label: tabLabel(LEDGER_TAB_DEFS[0], groups.unknown) },
    { key: 'source', label: tabLabel(LEDGER_TAB_DEFS[1], groups.source) },
    { key: 'harness', label: tabLabel(LEDGER_TAB_DEFS[2], groups.harness) },
    { key: 'security', label: tabLabel(LEDGER_TAB_DEFS[3], groups.security) },
    { key: 'verifymanual', label: tabLabel(LEDGER_TAB_DEFS[4], groups.verifymanual) },
    { key: 'verifypuppet', label: tabLabel(LEDGER_TAB_DEFS[5], groups.verifypuppet) },
    { key: 'memory', label: tabLabel(LEDGER_TAB_DEFS[6], groups.memory) }
  ];

  const btn = (label, action, opts = {}) => h(Button, {
    key: opts.key || label, size: 'small', danger: !!opts.danger, disabled: !!opts.disabled || busy,
    onClick: () => onAction(action)
  }, label);

  const toolbar = h('div', { style: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 6, padding: '6px 0', borderTop: '1px solid var(--ol-border)' } },
    h(Button, { size: 'small', onClick: selectAll, disabled: busy }, allPicked ? t('取消全选') : t('全选')),
    btn(t('删除'), 'delete', { danger: true }),
    (tab === 'source' || tab === 'harness') ? h(Space, { size: 6 },
      h('label', { style: { display: 'inline-flex', alignItems: 'center', gap: 4, fontSize: 12 } },
        h(Checkbox, { checked: !!hideDone[tab], onChange: e => setHideDone(v => ({ ...v, [tab]: e.target.checked })) }), t('隐藏已处理')),
      btn(t('清理已处理'), 'cleanup'),
      btn(t('重置为未分诊'), 'reset'),
      btn(tab === 'source' ? t('转为Harness方案类') : t('转为源码类'), 'retarget')) : null,
    tab === 'unknown' ? h(Space, { size: 6 }, btn(t('转为源码类'), 'manualsource'), btn(t('转为Harness方案类'), 'manualharness')) : null,
    verify ? h(Space, { size: 6 },
      h('label', { style: { display: 'inline-flex', alignItems: 'center', gap: 4, fontSize: 12 } },
        h(Checkbox, { checked: hideVerified, onChange: e => setHideVerified(e.target.checked) }), t('隐藏已核验')),
      btn(t('核验通过'), 'verifypass'),
      btn(t('核验未通过'), 'verifyfail'),
      tab !== 'verifymanual' ? btn(t('分类为人工核验'), 'verifymanual') : null,
      tab !== 'verifypuppet' ? btn(t('分类为 Puppet 核验'), 'verifypuppet') : null,
      btn(t('设置换版目标版本号'), 'verifyversion')) : null,
    tab === 'memory' ? h(Space, { size: 6 }, btn(t('标记过期'), 'memoryexpire'), btn(t('恢复有效'), 'memoryrestore')) : null,
    btn(t('详情'), 'detail'),
    btn(t('刷新状态'), 'refresh'),
    h('div', { style: { flex: 1 } }),
    tab === 'harness' ? h(Muted, null, t('当前候选集：') + (view?.candidate ? 'v' + view.candidate : t('无'))) : null);

  const filterBar = h('div', { style: { display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: 8, padding: '8px 0' } },
    h(Input, {
      size: 'small', allowClear: true, style: { width: 240 },
      prefix: h(Icon, { name: 'search', size: 13, color: 'var(--ol-muted)' }),
      placeholder: t('搜索编号 / 摘要 / 证据'), value: f.q || '',
      onChange: e => setFilter({ q: e.target.value })
    }),
    !verify && tab !== 'security' && tab !== 'memory'
      ? h(Select, { size: 'small', style: { width: 120 }, value: f.type || '', options: typeOptions, onChange: v => setFilter({ type: v || '' }) }) : null,
    h(Select, { size: 'small', style: { width: 128 }, value: f.status || '', options: statusOptionsFor(), onChange: v => setFilter({ status: v || '' }) }),
    (tab === 'unknown' || tab === 'source' || tab === 'harness' || tab === 'security')
      ? h(Select, { size: 'small', style: { width: 128 }, value: f.level || '', options: levelOptions, onChange: v => setFilter({ level: v || '' }) }) : null,
    verify ? h(Select, {
        size: 'small', style: { width: 150 }, value: f.kind || '',
        options: [
          { value: '', label: t('全部分类') },
          { value: 'kind:visual', label: t('视觉核验') },
          { value: 'kind:', label: t('非视觉核验') },
          { value: 'gate:versiongate', label: t('换版后核验') },
          { value: 'gate:', label: t('可即刻核验') },
          { value: 'state:gated', label: t('设了换版目标版本号') }
        ],
        onChange: v => setFilter({ kind: v || '' })
      }) : null,
    h(Muted, null, tf('显示 {n} / {pool} 条', { n: filteredEntries.length, pool: entries.filter(e => {
      if (tab === 'unknown') return e.isFinding && !e.triaged;
      if (tab === 'source') return e.isFinding && e.triaged && (e.effectiveTarget || '').toLowerCase() === 'source';
      if (tab === 'harness') return e.isFinding && e.triaged && (e.effectiveTarget || '').toLowerCase() === 'harness';
      if (tab === 'security') return !e.regression && e.isSecurityEntry;
      if (tab === 'memory') return e.memory;
      if (tab === 'verifymanual') return e.regression && !e.isPuppetVerify;
      if (tab === 'verifypuppet') return e.regression && e.isPuppetVerify;
      return false;
    }).length })));

  const levelOf = e => e.isSecurityEntry ? (e.security || 'medium') : (e.severity || 'info');
  const levelColor = level => ({ high: '#ff4d4f', medium: '#faad14', warn: '#faad14', low: '#1677ff', info: '#8c8c8c' }[level] || '#8c8c8c');
  const verifyText = e => ({ puppet: t('Puppet 核验'), manual: t('人工核验'), passed: t('已通过'), failed: t('未通过') }[e.verify] || t('人工核验'));
  const ledgerColumns = [
    {
      key: 'pick', width: 36,
      render: (_, e) => h(Checkbox, { checked: !!picked[e.id], onChange: ev => togglePick(e.id, ev.target.checked) })
    },
    {
      title: t('编号'), dataIndex: 'id', width: 110,
      sorter: (a, b) => (a.id || '').localeCompare(b.id || ''),
      render: v => h('span', { style: { fontFamily: 'Consolas, monospace', fontWeight: 600, cursor: 'pointer' }, onClick: () => setDetail(ledgerEntryText([filteredEntries.find(x => x.id === v) || { id: v }])) }, v)
    },
    {
      title: t('时间'), dataIndex: 'at', width: 150,
      sorter: (a, b) => (a.at || '').localeCompare(b.at || ''),
      render: v => v || ''
    },
    {
      title: t('来源'), dataIndex: 'source', width: 70,
      sorter: (a, b) => (a.source || '').localeCompare(b.source || ''),
      render: v => v || ''
    },
    {
      title: t('方向'), width: 120,
      sorter: (a, b) => (a.effectiveTarget || '').localeCompare(b.effectiveTarget || ''),
      render: (_, e) => e.effectiveTarget
        ? h(Tag, { color: e.triaged ? 'blue' : 'default', style: { marginInlineEnd: 0 } },
            t(e.effectiveTarget) + (e.triaged ? '' : t('（自报）')))
        : ''
    },
    {
      title: t('类型'), dataIndex: 'objectKind', width: 80,
      sorter: (a, b) => (a.objectKind || 'other').localeCompare(b.objectKind || 'other'),
      render: v => v || 'other'
    },
    {
      title: t('类别'), dataIndex: 'kind', width: 80,
      sorter: (a, b) => (a.kind || '').localeCompare(b.kind || ''),
      render: v => v || ''
    },
    {
      title: t('级别'), width: 80,
      sorter: (a, b) => levelOf(a).localeCompare(levelOf(b)),
      render: (_, e) => h(Tag, { color: levelColor(levelOf(e)), style: { marginInlineEnd: 0 } }, levelOf(e))
    },
    {
      title: t('状态'), width: 90,
      sorter: (a, b) => ledgerStatusText(a).localeCompare(ledgerStatusText(b)),
      render: (_, e) => h(Tag, { color: e.status === 'done' || e.regression && e.verifyClosed ? 'green' : e.status === 'processing' ? 'processing' : 'default', style: { marginInlineEnd: 0 } }, ledgerStatusText(e))
    },
    {
      title: t('核验'), width: 90,
      sorter: (a, b) => (a.regression ? verifyText(a) : '').localeCompare(b.regression ? verifyText(b) : ''),
      render: (_, e) => e.regression ? verifyText(e) : ''
    },
    {
      title: t('核验类型'), width: 90,
      sorter: (a, b) => (a.verifyKind || '').localeCompare(b.verifyKind || ''),
      render: (_, e) => e.verifyKind === 'visual' ? t('视觉核验') : ''
    },
    {
      title: t('核验门槛'), width: 100,
      sorter: (a, b) => (a.verifyGate || '').localeCompare(b.verifyGate || ''),
      render: (_, e) => e.verifyGate === 'versiongate' ? t('换版后核验') : ''
    },
    {
      title: t('换版目标'), width: 110,
      sorter: (a, b) => (a.verifyVersion || '').localeCompare(b.verifyVersion || ''),
      render: (_, e) => e.verifyVersion
        ? h(Tag, { color: e.regression && e.frozen ? '#ff4d4f' : 'gold', style: { marginInlineEnd: 0 } }, '≥ v' + e.verifyVersion + (e.regression && e.frozen ? ' · ' + t('冻结') : ''))
        : ''
    },
    {
      title: t('主题'), dataIndex: 'topic', width: 90,
      sorter: (a, b) => (a.topic || '').localeCompare(b.topic || ''),
      render: v => v || ''
    },
    { title: t('摘要'), dataIndex: 'summary', width: 260, ellipsis: true, sorter: (a, b) => (a.summary || '').localeCompare(b.summary || '') },
    { title: t('证据'), dataIndex: 'evidence', width: 200, ellipsis: true },
    { title: t('建议'), dataIndex: 'suggestion', width: 200, ellipsis: true },
    { title: t('批次'), dataIndex: 'batch', width: 90, sorter: (a, b) => (a.batch || '').localeCompare(b.batch || ''), render: v => v || '' },
    { title: t('备注'), dataIndex: 'note', width: 180, ellipsis: true, render: v => v || '' }
  ];

  const tabContent = h('div', { style: { flex: 1, minHeight: 0, display: 'flex', flexDirection: 'column' } },
    filterBar,
    h('div', { style: { flex: 1, minHeight: 0, border: '1px solid var(--ol-border)', borderRadius: 6, overflow: 'auto' } },
      loading && !view
        ? h('div', { style: { padding: 24, textAlign: 'center' } }, h(Muted, null, t('读取中…')))
        : h(Table, {
            size: 'small', rowKey: 'id', pagination: false,
            columns: ledgerColumns, dataSource: filteredEntries,
            scroll: { x: 2400 },
            locale: { emptyText: t('没有条目') },
            onRow: e => ({ onDoubleClick: () => setDetail(ledgerEntryText([e])) })
          })),
    toolbar);

  const dialogEl = dialog ? h(Modal, {
    open: true, title: dialog.title,
    onCancel: () => dialog.resolve(dialog.kind === 'confirm' ? false : null),
    footer: [
      h(Button, { key: 'cancel', onClick: () => dialog.resolve(dialog.kind === 'confirm' ? false : null) }, t('取消')),
      h(Button, {
        key: 'ok', type: 'primary', danger: !!dialog.danger,
        onClick: () => dialog.resolve(dialog.kind === 'input' ? (dialog.value || '') : true)
      }, dialog.okText || t('确定'))
    ]
  },
    dialog.kind === 'confirm'
      ? h('div', { style: { lineHeight: 1.6, paddingTop: 6 } }, dialog.message || '')
      : h(Input, {
          autoFocus: true, value: dialog.value || '', placeholder: dialog.placeholder || '',
          onChange: e => setDialog(d => d ? { ...d, value: e.target.value } : d),
          onPressEnter: () => dialog.resolve(dialog.value || '')
        })) : null;

  return h(Modal, {
    open, title: t('记忆账本'), width: 1180, centered: true, footer: null, onCancel: onClose,
    style: { top: 24 }
  },
    h('div', { style: { height: '78vh', display: 'flex', flexDirection: 'column', minHeight: 0 } },
      h('div', { style: { display: 'flex', alignItems: 'center', gap: 10, paddingBottom: 4 } },
        h(Muted, { style: { wordBreak: 'break-all' } }, t('工作区：') + (workspace || '—')),
        h('div', { style: { flex: 1 } }),
        view?.runningVersion ? h(Muted, null, t('当前运行版本 ') + 'v' + view.runningVersion) : null),
      h('div', { style: { display: 'flex', alignItems: 'stretch', gap: 2, borderBottom: '1px solid var(--ol-border)', flex: 'none', overflowX: 'auto' } },
        tabItems.map(it => h('button', {
          key: it.key, type: 'button',
          onClick: () => { setTab(it.key); setPicked({}); },
          style: {
            border: 'none', background: 'transparent', cursor: 'pointer', whiteSpace: 'nowrap', flex: 'none',
            padding: '8px 10px', fontSize: 12.5, color: tab === it.key ? 'var(--ol-accent)' : 'var(--ol-text)',
            fontWeight: tab === it.key ? 600 : 400,
            borderBottom: tab === it.key ? '2px solid var(--ol-accent)' : '2px solid transparent'
          }
        }, it.label))),
      tabContent,
      h('div', { style: { minHeight: 20, paddingTop: 4, fontSize: 12, color: 'var(--ol-muted)' } }, log || '')),
    detail != null ? h(Modal, {
      open: true, title: t('详情'), width: 680, onCancel: () => setDetail(null),
      footer: h(Button, { type: 'primary', onClick: () => setDetail(null) }, t('关闭'))
    }, h('pre', { className: 'ol-tools', style: { maxHeight: '60vh', overflow: 'auto', whiteSpace: 'pre-wrap', margin: '8px 0 0' } }, detail)) : null,
    dialogEl);
}

// ---------------- Loop ----------------

/**
 * Harness 生效方式（与 WinForms 的 Harness 页同一套语义）：
 * 用户直配 = 改动下一个会话直接生效；A/B 评测 = Prompt / AGENTS.md 先暂存为候选包，
 * 过考核题并严格更好才激活。workspace 变了才重新拉一次，避免每次输入都请求。
 */
function HarnessModeRow({ workspace, onMode }) {
  const ws = (workspace || '').trim();
  const [mode, setMode] = useState('direct');
  const [pending, setPending] = useState([]);

  const load = async () => {
    if (!ws) { setMode('direct'); setPending([]); return; }
    try {
      const r = await api('/api/loop/mode?workspace=' + encodeURIComponent(ws));
      setMode(r?.mode === 'eval' ? 'eval' : 'direct');
      setPending(r?.pending || []);
    } catch { /* 读不到就保持默认，不打扰用户 */ }
  };
  useEffect(() => { load(); }, [ws]);
  useEffect(() => { onMode && onMode(mode); }, [mode]);

  const toggle = async () => {
    if (!ws) return message.warning(t('先填工作目录'));
    const next = mode === 'eval' ? 'direct' : 'eval';
    try {
      const r = await post('/api/loop/mode', { workspace: ws, mode: next });
      setMode(r?.mode === 'eval' ? 'eval' : 'direct');
      load();
    } catch (e) { message.error(t('切换失败：') + e.message); }
  };

  return h('div', { style: { display: 'grid', gap: 6 } },
    h(Button, { size: 'small', block: true, onClick: toggle },
      mode === 'eval' ? t('模式：A/B 评测') : t('模式：用户直配')),
    mode === 'eval' ? h(Muted, { style: { wordBreak: 'break-all' } },
      t('评测模式：在记忆账本 Harness 页「处理并生成候选集」出候选 → 在 Worker 会话的合格轮次点马形图标选候选「开始评测」→ 在评估报告页对比后采纳。')) : null,
    mode === 'eval' ? h(Muted, { style: { wordBreak: 'break-all' } },
      pending.length
        ? t('候选包待评估：') + pending.map(k => k === 'agents' ? 'AGENTS.md' : t('系统提示词')).join(' / ')
        : t('没有待评估的候选包')) : null);
}

function LoopPage({ defaultWorkspace, shot, setShot, sessions = [], onOpen, onNew, onOpenLedger }) {
  const [workspace, setWorkspace] = useState(localStorage.getItem('openloop.workspace') || defaultWorkspace || '');
  const [ledger, setLedger] = useState('');
  const [skills, setSkills] = useState([]);
  const [evolve, setEvolve] = useState(null);
  const [iteration, setIteration] = useState(null);
  const [plan, setPlan] = useState('');
  const [planData, setPlanData] = useState([]);
  const [model, setModel] = useState('');
  const [ruleName, setRuleName] = useState('');
  const [ruleText, setRuleText] = useState('');
  // 直配模式下候选包 / 考核题 / 评估报告 / 演进 / 回滚都不展开（与 WinForms Harness 页同一套）
  const [evalMode, setEvalMode] = useState(false);
  const [shellIncluded, setShellIncluded] = useState(true);
  const [publishMode, setPublishMode] = useState('aot');
  const [modeDefault, setModeDefault] = useState(false);
  const wsRef = useRef(workspace);
  useEffect(() => { wsRef.current = workspace; }, [workspace]);
  useEffect(() => { if (!workspace && defaultWorkspace) setWorkspace(defaultWorkspace); }, [defaultWorkspace]);
  useEffect(() => { localStorage.setItem('openloop.workspace', workspace); }, [workspace]);
  // 读了「设为默认」的发布形态就按它初始化；空 = 没设过，保持内置默认 aot
  useEffect(() => {
    api('/api/settings').then(s => {
      const saved = String(s?.defaultPublishMode || '').toLowerCase();
      if (['framework', 'selfcontained', 'aot'].includes(saved)) {
        setPublishMode(saved);
        setModeDefault(true);
      }
    }).catch(() => { /* 读不到设置就按内置默认 */ });
  }, []);
  const saveDefaultMode = async mode => {
    try { await post('/api/settings', { defaultPublishMode: mode || '' }); }
    catch (e) { message.error(t('保存失败：') + e.message); }
  };

  const refresh = async () => {
    const ws = wsRef.current.trim();
    if (!ws) { setLedger(t('先填工作目录')); setSkills([]); return; }
    try {
      const payload = await api('/api/loop/activation?workspace=' + encodeURIComponent(ws));
      if (payload?.activation) {
        const a = payload.activation;
        // 与 WinForms Harness 页同一口径：七类对象计数（payload.summary 由 HarnessObjects.ObjectSummary 给出）
        if (payload.summary) setLedger('v' + a.version + ' · ' + payload.summary);
        else {
          const rules = (a.features || []).filter(f => f.id && f.id.startsWith('rule.')).length;
          setLedger(tf('v{version} · {features} 特征 · {rules} 规则', { version: a.version, features: (a.features || []).length, rules }));
        }
      } else setLedger(t('账本未初始化（先跑一次或新建会话）'));
      setSkills(payload?.skills || []);
    } catch (e) { setLedger(t('读账本失败：') + e.message); setSkills([]); }
  };

  const pollEvolve = async () => {
    const ws = wsRef.current.trim();
    if (!ws) return;
    try {
      const s = await api('/api/loop/evolve?workspace=' + encodeURIComponent(ws));
      setEvolve(s);
      if (s?.state === 'running') setTimeout(pollEvolve, 2000);
      else refresh();
    } catch { /* 保持上次状态 */ }
  };

  const pollIteration = async () => {
    const ws = wsRef.current.trim();
    if (!ws) return;
    try {
      const s = await api('/api/loop/iteration?workspace=' + encodeURIComponent(ws));
      setIteration(s);
      // 进度行里的角色名与迭代窗口同口径：A/I 一律大写，不写小写 a/i
      if (s?.steps?.length) setPlan(s.steps.slice(-40)
        .map(l => String(l).replace(/^((?:OK|FAIL) )?(publish|stage|restart|update) ([ai])\b/,
          (m, p, verb, r) => (p || '') + verb + ' ' + r.toUpperCase()))
        .join('\n'));
      if (s?.state === 'running') setTimeout(pollIteration, 2000);
    } catch { /* 保持上次状态 */ }
  };

  useEffect(() => {
    if (!workspace.trim()) return;
    const timer = setTimeout(() => { refresh(); pollEvolve(); pollIteration(); }, 250);
    return () => clearTimeout(timer);
  }, [workspace]);

  const evolveText = useMemo(() => {
    if (!evolve) return '—';
    const parts = [evolve.state, evolve.phase];
    if (evolve.taskCount) parts.push(tf('题目 {n}', { n: evolve.taskCount }));
    if (evolve.state === 'running') {
      if (evolve.progressTotal) parts.push(`${evolve.progressDone || 0}/${evolve.progressTotal}`);
      if (evolve.progressTask) parts.push(evolve.progressTask);
      const start = Date.parse(evolve.startedAt || '');
      if (!Number.isNaN(start)) {
        const secs = Math.max(0, Math.floor((Date.now() - start) / 1000));
        parts.push(`${String(Math.floor(secs / 60)).padStart(2, '0')}:${String(secs % 60).padStart(2, '0')}`);
      }
    }
    if (evolve.state === 'done') parts.push(tf('候选 {cp}/{n}，基线 {bp}/{n}', { cp: evolve.candidatePassed, n: evolve.taskCount, bp: evolve.baselinePassed }));
    if (evolve.adopted) parts.push(t('已采纳 v') + evolve.candidateVersion);
    if (evolve.detail) parts.push(evolve.detail);
    if (evolve.error) parts.push(evolve.error);
    return parts.filter(Boolean).join(' · ');
  }, [evolve]);

  const iterationText = useMemo(() => {
    if (!iteration) return '—';
    const parts = [iteration.state];
    if (iteration.version) parts.push('v' + iteration.version);
    if (iteration.ok) parts.push(t('成功'));
    if (iteration.rolledBack) parts.push(t('已回滚'));
    if (iteration.error) parts.push(iteration.error);
    return parts.filter(Boolean).join(' · ');
  }, [iteration]);

  return h('div', { style: { display: 'flex', height: '100%', minHeight: 0 } },
    h('div', { className: 'ol-scroll', style: { flex: 1, minWidth: 0, padding: '14px 20px' } },
      h('div', { className: 'ol-section-title' }, t('工作区')),
      h(Input, {
        value: workspace, onChange: e => setWorkspace(e.target.value),
        placeholder: t('绝对路径'),
        onPressEnter: () => { refresh(); pollEvolve(); pollIteration(); },
        onBlur: () => { refresh(); pollEvolve(); pollIteration(); }
      }),
      h(Muted, { style: { display: 'block', margin: '6px 0 10px' } }, ledger || '—'),
      h(HarnessModeRow, { workspace, onMode: setEvalMode }),

      evalMode ? h('div', { style: { display: 'contents' } },
        h('div', { className: 'ol-section-title', style: { marginTop: 16 } }, t('演进')),
        h(Muted, { style: { display: 'block', margin: '0 0 8px' } },
          t('Harness 管当前工作区的五类对象：Prompt（系统提示词模板 + AGENTS.md）、Skill、Rule、Limit、Guard（含连接重试、免费额度恢复等自愈参数）；')
          + t('改提示词与 AGENTS.md 在桌面壳里用 /sysprompt、/agentsmd 让模型改，用户不直接编辑文本。')),
        h(Muted, { style: { display: 'block', margin: '0 0 8px' } },
          t('演进是攒够证据后的一次集中分诊：harness 类出候选并过考核题，源码类写派单，未知留到下一批。')
          + t('观察用 /report [工作区名|host] <内容> 记入 findings，只落账、不立即处理。')),
        h(Space, { wrap: true, style: { marginBottom: 6 } },
          h(Input, { value: model, onChange: e => setModel(e.target.value), placeholder: t('模型（留空用默认）'), style: { width: 280 } }),
          h(Button, {
            type: 'primary', disabled: evolve?.state === 'running',
            onClick: async () => {
              const ws = workspace.trim();
              if (!ws) return message.warning(t('先填工作目录'));
              try {
                setEvolve(await post('/api/loop/evolve', { workspace: ws, model: model.trim(), effort: '' }));
                setTimeout(pollEvolve, 2000);
              } catch (e) { message.error(t('演进启动失败：') + e.message); }
            }
          }, t('演进')),
          h(Button, {
            disabled: evolve?.state !== 'running',
            onClick: () => post('/api/loop/evolve/stop', { workspace: workspace.trim() }).catch(e => message.error(e.message))
          }, t('停止')),
          h('span', { style: { display: 'flex', alignItems: 'center', gap: 6, fontSize: 12, color: 'var(--ol-muted)' } },
            h(Switch, {
              size: 'small', checked: !!evolve?.autoEnabled,
              onChange: async enabled => {
                try {
                  const r = await post('/api/loop/auto', { workspace: workspace.trim(), enabled });
                  message.success(r.enabled ? t('自动演进已开启') : t('自动演进已关闭'));
                  pollEvolve();
                } catch (e) { message.error(t('设置失败：') + e.message); }
              }
            }), t('自动演进'))),
        h(Muted, { style: { display: 'block', marginBottom: 16 } }, evolveText),

        h('div', { className: 'ol-section-title' }, t('规则与回滚')),
        h(Space, { wrap: true, style: { marginBottom: 16 } },
          h(Input, { value: ruleName, onChange: e => setRuleName(e.target.value), placeholder: t('规则 id，如 rule.style'), style: { width: 220 } }),
          h(Input, { value: ruleText, onChange: e => setRuleText(e.target.value), placeholder: t('规则内容'), style: { width: 320 } }),
          h(Button, {
            onClick: async () => {
              const ws = workspace.trim();
              if (!ws || !ruleName.trim()) return message.warning(t('工作目录和规则 id 都要填'));
              try {
                const r = await post('/api/loop/rule', { workspace: ws, name: ruleName.trim(), text: ruleText.trim() });
                setRuleName(''); setRuleText('');
                message.success(t('已登记 ') + r.id);
                refresh();
              } catch (e) { message.error(t('登记失败：') + e.message); }
            }
          }, t('登记规则')),
          h(Popconfirm, {
            title: t('回滚到上一版？'), description: t('会写成新版本，旧版本文件不动。'),
            okText: t('回滚'), cancelText: t('取消'),
            onConfirm: async () => {
              try {
                const r = await post('/api/loop/rollback', { workspace: workspace.trim() });
                message.success(t('已回滚，当前 v') + r.version);
                refresh();
              } catch (e) { message.error(t('回滚失败：') + e.message); }
            }
          }, h(Button, null, t('回滚上一版')))),

        h('div', { className: 'ol-section-title' }, t('迭代')),
        h(Space, { wrap: true, style: { marginBottom: 6 } },
          h(Button, {
            type: 'primary', disabled: iteration?.state === 'running',
            onClick: async () => {
              const ws = workspace.trim();
              if (!ws) return message.warning(t('先填工作目录'));
              try {
                setIteration(await post('/api/loop/iteration', { workspace: ws, shell: shellIncluded, publishMode }));
                setTimeout(pollIteration, 2000);
              } catch (e) { message.error(t('迭代启动失败：') + e.message); }
            }
          }, t('开始迭代')),
          h(Button, {
            // 计划里壳节点有变化才可点（与 WinForms 迭代窗口同一判据与文案）
            disabled: iteration?.state === 'running'
              || !(planData || []).some(p => p.role === 'shell' && p.update !== false),
            onClick: async () => {
              const ws = workspace.trim();
              if (!ws) return message.warning(t('先填工作目录'));
              try {
                setIteration(await post('/api/loop/iteration', { workspace: ws, shell: true, publishMode, shellOnly: true }));
                setTimeout(pollIteration, 2000);
              } catch (e) { message.error(t('迭代启动失败：') + e.message); }
            }
          }, t('仅更新壳')),
          h(Button, {
            disabled: iteration?.state === 'running',
            onClick: async () => {
              const ws = workspace.trim();
              if (!ws) return message.warning(t('先填工作目录'));
              try {
                const r = await api('/api/loop/iteration/plan?workspace=' + encodeURIComponent(ws));
                const lines = [];
                if (r.summary) lines.push(r.summary);
                // 环境自足：缺 git、源码过旧、拉不下来、只有本地副本都在计划里说明（不阻断）
                if (r.gitMissing) lines.push(t('没有找到 git：编译、提交与换版都依赖它，先装 git 并加进 PATH。'));
                if (r.sourceOlder) lines.push(t('源码过旧：') + r.sourceOlder);
                if (r.sourceUnavailable) lines.push(t('源码拉不下来（二进制照常运行）：') + r.sourceUnavailable);
                if (r.pushBlocked) lines.push(t('推送无效：') + r.pushBlocked);
                if (r.pushUnverified) lines.push(t('推送未验证（没能连上远端）：') + r.pushUnverified);
                // 与 WinForms 计划表同口径：印 label（Worker（A）／Loop（I）），不印内部角色键 a/i
                for (const p of r.plan || []) lines.push(`${p.label || p.role} → ${p.target}${p.update === false ? t('（跳过）') : ''}`);
                setPlan(lines.join('\n'));
                setPlanData(r.plan || []);
              } catch (e) { message.error(t('生成计划失败：') + e.message); }
            }
          }, t('生成计划')),
          h(Button, {
            disabled: iteration?.state !== 'running',
            onClick: () => post('/api/loop/iteration/stop', {}).catch(e => message.error(e.message))
          }, t('停止')),
          h('span', { style: { display: 'flex', alignItems: 'center', gap: 6, fontSize: 12, color: 'var(--ol-muted)' } },
            h(Switch, { size: 'small', checked: shellIncluded, onChange: setShellIncluded }), t('连壳')),
          h('span', { style: { display: 'flex', alignItems: 'center', gap: 6, fontSize: 12, color: 'var(--ol-muted)' } },
            t('形态'),
            h(Select, {
              size: 'small', style: { width: 200 }, value: publishMode,
              onChange: v => { setPublishMode(v); if (modeDefault) saveDefaultMode(v); },
              disabled: iteration?.state === 'running',
              options: [
                { value: 'framework', label: t('框架依赖（需装 .NET）') },
                { value: 'selfcontained', label: t('自带框架') },
                { value: 'aot', label: t('壳自带框架 + A/I 本机代码（AOT）') }
              ]
            })),
          h('span', { style: { display: 'flex', alignItems: 'center', gap: 4, fontSize: 12, color: 'var(--ol-muted)' } },
            h(Checkbox, {
              checked: modeDefault,
              disabled: iteration?.state === 'running',
              onChange: e => {
                const on = !!e.target.checked;
                setModeDefault(on);
                saveDefaultMode(on ? publishMode : '');
              }
            }), t('设为默认'))),
        h(Muted, { style: { display: 'block', marginBottom: 8 } }, iterationText),
      ) : null,
      plan ? h('pre', { className: 'ol-tools' }, plan) : null),

    h('div', {
      style: {
        width: 320, flex: 'none', borderLeft: '1px solid var(--ol-border)', background: 'var(--ol-surface)',
        padding: 12, display: 'flex', flexDirection: 'column', gap: 6, minHeight: 0
      }
    },
      h(Muted, null, t('工作区')), h('div', { style: { wordBreak: 'break-all' } }, workspace || '—'),
      h('div', { style: { display: 'flex', alignItems: 'center', justifyContent: 'space-between', marginTop: 8 } },
        h(Muted, null, t('Loop 会话')),
        h(Button, { size: 'small', onClick: () => onNew && onNew() }, t('新建会话'))),
      h('div', { className: 'ol-scroll', style: { maxHeight: 200, display: 'grid', gap: 2 } },
        (sessions || []).length === 0
          ? h(Muted, null, t('（无）'))
          : (sessions || []).map(s => h('div', {
              key: s.id, className: 'ol-item', style: { padding: '4px 8px' },
              title: s.workspace || '', onClick: () => onOpen && onOpen(s.id)
            },
              h(Dot, { state: s.state, waiting: s.waiting, collab: s.collabWaiting, sleeping: s.sleeping, tip: s.id,
                purpose: s.purpose, isLoop: true }),
              h('span', { style: { flex: 1, overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } },
                (s.title || s.model || s.id)
                + (s.waiting > 0 ? tf(' · 后台 {n}', { n: s.waiting }) : '')
                + (s.collabWaiting > 0 ? tf(' · 协作 {n}', { n: s.collabWaiting }) : ''))))),
      h(Muted, { style: { marginTop: 8 } }, t('账本')), h('div', null, ledger || '—'),
      h(Button, { size: 'small', style: { marginTop: 4 }, onClick: () => onOpenLedger && onOpenLedger(workspace.trim(), 'harness') }, t('打开记忆账本')),
      h(Muted, { style: { marginTop: 8 } }, t('技能')), h('div', null, skills.length ? skills.length + t(' 个启用') : t('（无）')),
      skills.length ? h('pre', { className: 'ol-tools', style: { maxHeight: 240 } }, skills.join('\n')) : null));
}

// ---------------- Puppet 留言板会话（与 WinForms PuppetView 同源） ----------------

function PuppetPage({ host, workspace, onOpenSession }) {
  const [sheet, setSheet] = useState({ messages: [], hosts: '', title: '' });
  const [text, setText] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const chatRef = useRef(null);
  const load = async () => {
    try {
      const r = await api('/api/puppet/chat?workspace=' + encodeURIComponent(workspace || ''));
      setSheet({ messages: r?.messages || [], hosts: r?.hosts || '', title: r?.title || '' });
      setError('');
    } catch (e) { setError(e.message); }
  };
  usePoll(load, 2000, true, [host, workspace]);
  useEffect(() => {
    const el = chatRef.current;
    if (el) el.scrollTop = el.scrollHeight;
  }, [sheet.messages.length]);

  const submit = async () => {
    const value = text.trim();
    if (!value) return;
    if (/^\/complain(?:\s|$)/i.test(value)) {
      const complaint = value.slice(9).trim();
      if (!complaint) return message.warning(t('PuppetComplainEmpty'));
      try {
        const lines = [
          '[用户反馈] 对 Puppet 聊天室 ' + host + ' ' + (workspace || '') + ' 中的问题：' + complaint,
          '需要上下文时用 Puppet 工具读留言板（action="chat"）。'
        ];
        const created = await post('/api/loop/sessions', {});
        if (!created?.id) return message.error(t('新建会话失败'));
        await post('/api/loop/sessions/' + created.id + '/messages',
          { text: lines.join('\n'), tag: 'feedback', attachments: [] });
        setText('');
        if (onOpenSession) onOpenSession(created.id, 'loop');
        message.success(t('已转给 Loop'));
      } catch (e) { message.error(t('转发失败：') + e.message); }
      return;
    }
    try {
      setBusy(true);
      const r = await post('/api/puppet/say', { host, text: value, to: '', workspace });
      if (r && r.ok === false) throw new Error(t('没有可用的留言板'));
      setText('');
      await load();
    } catch (e) { message.error(t('发送失败：') + e.message); }
    finally { setBusy(false); }
  };

  const messages = sheet.messages || [];
  const head = h('div', {
    style: { flex: 'none', padding: '8px 16px', borderBottom: '1px solid var(--ol-border)', display: 'flex', gap: 12, alignItems: 'center' }
  },
    h('span', { style: { fontWeight: 600 } }, 'Puppet · ' + (sheet.title || workspace || host || '@A')),
    h(Muted, null, (sheet.hosts ? t('在线 ') + sheet.hosts : t('没有可用的留言板')) + ' · ' + messages.length + t(' 条留言')),
    h('div', { style: { flex: 1 } }),
    error ? h(Muted, { style: { color: '#ff4d4f' } }, error) : null);
  const chat = h('div', { ref: chatRef, className: 'ol-scroll', style: { flex: 1, minHeight: 0, padding: '12px 20px' } },
    messages.length === 0
      ? h(Empty, { image: Empty.PRESENTED_IMAGE_SIMPLE, description: t('暂无对话') })
      : messages.map((m, i) => {
          const user = m.agentId === 'U';
          const tag = m.status ? t('（状态）') : (!m.to ? t('（广播）') : ' → ' + m.to);
          return h('div', { key: (m.host || '') + '#' + (m.seq ?? i), className: 'ol-turn' },
            h('div', { className: 'ol-msg ' + (user ? 'ol-msg-user' : 'ol-msg-ai') },
              h('div', { className: 'ol-body' },
                user ? (m.text || '') : ((m.agentId || '') + ' ' + tag + '\n\n' + (m.text || '')))));
        }));
  const composer = h('div', { style: { flex: 'none', padding: '4px 16px 10px', borderTop: '1px solid var(--ol-border)' } },
    h(Input.TextArea, {
      value: text, onChange: e => setText(e.target.value), autoSize: { minRows: 2, maxRows: 6 },
      placeholder: t('PuppetChatHint'),
      onKeyDown: e => {
        if (e.key !== 'Enter' || e.shiftKey || e.nativeEvent?.isComposing) return;
        e.preventDefault();
        submit();
      }
    }),
    h('div', { style: { display: 'flex', alignItems: 'center', gap: 8, marginTop: 6 } },
      h(Muted, null, t('PuppetCommandComplain')),
      h('div', { style: { flex: 1 } }),
      h(Button, { type: 'primary', loading: busy, onClick: submit }, t('发送'))));
  return h('div', { style: { display: 'flex', flexDirection: 'column', height: '100%', minHeight: 0 } }, head, chat, composer);
}

// ---------------- Puppet 页面挂钩 ----------------

async function capturePage(region) {
  const root = document.documentElement;
  const width = root.scrollWidth;
  const height = root.scrollHeight;
  const clone = root.cloneNode(true);
  const source = [root, ...root.querySelectorAll('*')];
  const target = [clone, ...clone.querySelectorAll('*')];
  for (let i = 0; i < source.length; i++) {
    if (target[i].tagName === 'SCRIPT') { target[i].remove(); continue; }
    const computed = getComputedStyle(source[i]);
    let css = '';
    for (const name of computed) css += name + ':' + computed.getPropertyValue(name) + ';';
    target[i].style.cssText = css;
    const node = target[i];
    const live = source[i];
    if (node instanceof HTMLInputElement) {
      if (node.type !== 'password') node.setAttribute('value', live.value);
      if (node.type === 'checkbox' || node.type === 'radio') node.toggleAttribute('checked', live.checked);
    } else if (node instanceof HTMLSelectElement) {
      node.querySelectorAll('option').forEach((option, index) =>
        option.toggleAttribute('selected', !!live.options[index] && live.options[index].selected));
    } else if (node instanceof HTMLTextAreaElement) {
      node.textContent = live.value;
    }
  }
  const hideBars = document.createElement('style');
  hideBars.textContent = '*{scrollbar-width:none!important} *::-webkit-scrollbar{display:none!important;width:0!important;height:0!important}';
  (clone.querySelector('head') || clone).appendChild(hideBars);
  const svg = '<svg xmlns="http://www.w3.org/2000/svg" width="' + width + '" height="' + height +
    '"><foreignObject width="' + width + '" height="' + height + '">' +
    new XMLSerializer().serializeToString(clone) + '</foreignObject></svg>';
  const bitmap = await new Promise((resolve, reject) => {
    const image = new Image();
    image.onload = () => resolve(image);
    image.onerror = () => reject(new Error(t('svg 渲染失败')));
    image.src = 'data:image/svg+xml;charset=utf-8,' + encodeURIComponent(svg);
  });
  const x = Math.max(0, region.x | 0);
  const y = Math.max(0, region.y | 0);
  const w = region.width > 0 ? Math.min(region.width, width - x) : width - x;
  const hh = region.height > 0 ? Math.min(region.height, height - y) : height - y;
  if (w < 1 || hh < 1) throw new Error(t('截图区域为空'));
  const canvas = document.createElement('canvas');
  canvas.width = w;
  canvas.height = hh;
  canvas.getContext('2d').drawImage(bitmap, x, y, w, hh, 0, 0, w, hh);
  return canvas.toDataURL('image/png');
}

// ---------------- App ----------------

// ---------------- 设置（对齐 WinForms 设置页） ----------------

const SettingRow = ({ label, children, compact }) => h('div', {
  style: { display: 'grid', gridTemplateColumns: '88px 1fr', alignItems: 'center', gap: 10, marginBottom: compact ? 4 : 10 }
},
  h('div', { style: { fontSize: 13, color: 'var(--ol-text)' } }, label),
  h('div', { style: { minWidth: 0 } }, children));

const SettingHint = ({ children, warn, compact }) => h('div', {
  style: { fontSize: compact ? 11 : 12, color: warn ? 'var(--ol-error)' : 'var(--ol-muted)', margin: compact ? '-2px 0 8px 98px' : '-4px 0 12px 98px' }
}, children);

const SwitchRow = ({ label, checked, onChange, hint, warn, disabled, compact }) => h('div', null,
  h(SettingRow, { label, compact },
    h('div', { style: { display: 'flex', alignItems: 'center', gap: 8 } },
      h(Switch, { checked: !!checked, disabled: !!disabled, onChange }),
      hint ? h('span', { style: { fontSize: compact ? 11 : 12, color: warn ? 'var(--ol-error)' : 'var(--ol-muted)' } }, hint) : null)));

const blankProvider = () => ({
  name: 'OpenRouter', kind: 'openrouter', baseUrl: 'https://openrouter.ai/api/v1',
  hasKey: false, key: null, models: []
});

function SettingsPanel({ caps, onClose, onLanguage, onSettings, onImprove, onAiConfig, picking, tabs = [] }) {
  const [loaded, setLoaded] = useState(null);
  const [draft, setDraft] = useState(null);
  const [tab, setTab] = useState('general');
  const [busy, setBusy] = useState(false);
  const [providerIndex, setProviderIndex] = useState(0);
  const [modelInput, setModelInput] = useState('');
  const [propsModel, setPropsModel] = useState(null);
  const [propsDraft, setPropsDraft] = useState({ name: '', contextLimit: 0, callsPerMinute: 0, type: '' });
  const [providerStatus, setProviderStatus] = useState('');
  const [skills, setSkills] = useState({ root: '', rows: [], error: '' });
  const [skillScope, setSkillScope] = useState('project');
  const [skillWorkspace, setSkillWorkspace] = useState('');
  const [installPath, setInstallPath] = useState('');
  const [plugins, setPlugins] = useState({ workspaceRoot: '', globalRoot: '', rows: [], error: '' });
  const [pluginDraft, setPluginDraft] = useState(null);
  const [extensions, setExtensions] = useState({
    hook: { root: '', rows: [], error: '' },
    mcp: { root: '', rows: [], error: '' }
  });
  const [extensionDraft, setExtensionDraft] = useState(null);
  // 内置通道配置小窗：'openCode'（端点/密码/发现文件）或 'acp'（外部 ACP agent 条目）
  const [channelDraft, setChannelDraft] = useState(null);
  const [statsView, setStatsView] = useState('');
  const [statSessions, setStatSessions] = useState([]);
  const [statIndex, setStatIndex] = useState(0);
  const workspace = caps?.workspace || localStorage.getItem('openloop.workspace') || '';
  const currentWs = localStorage.getItem('openloop.workspace') || caps?.workspace || '';

  const reload = async () => {
    try {
      const s = await api('/api/settings');
      setLoaded(s);
      setDraft(JSON.parse(JSON.stringify(s)));
      setProviderIndex(0);
      onLanguage?.(s.language);
      onSettings?.(s);
    } catch (e) { message.error(t('读取设置失败：') + e.message); }
  };
  useEffect(() => { reload(); }, []);

  const skillWs = skillWorkspace || workspace;
  const loadSkills = async (scope, ws = skillWs) => {
    try {
      setSkills(await api(`/api/settings/skills?scope=${scope}&workspace=${encodeURIComponent(ws)}`) || {});
    } catch (e) { message.error(t('读取技能失败：') + e.message); }
  };
  useEffect(() => { if (tab === 'skills') loadSkills(skillScope, skillWs); }, [tab, skillScope, skillWs]);
  // 工具页统计：下拉只列当前标签栏可见的会话（Worker + Loop，不论是否在跑），当前工作区排最前默认选中；没有可见会话时留空
  const statOptions = statSessions.filter(s => s.workspace);
  const selectedStatWs = statOptions[statIndex]?.workspace || workspace;
  const loadStatSessions = async () => {
    try {
      const [workers, loops] = await Promise.all([
        api('/api/sessions?summary=1').catch(() => []),
        caps?.loop ? api('/api/loop/sessions?summary=1').catch(() => []) : []
      ]);
      const rows = [];
      (workers || []).forEach(s => { if (tabs.includes(s.id)) rows.push({ title: s.title || s.id, workspace: s.workspace }); });
      (loops || []).forEach(s => { if (tabs.includes('loop:' + s.id)) rows.push({ title: (s.title || s.id) + ' · ' + s.id, workspace: s.workspace }); });
      // 当前工作区排最前并默认选中；没有可见会话时下拉留空（统计默认仍按当前工作区查，selectedStatWs 会回退到 workspace）
      const cur = rows.findIndex(s => s.workspace === currentWs);
      if (cur > 0) rows.unshift(rows.splice(cur, 1)[0]);
      setStatSessions(rows);
      setStatIndex(0);
    } catch { /* 拉不到会话清单就用当前工作区 */ }
  };
  const loadStats = async () => {
    try {
      const r = await api(`/api/settings/token-stats?workspace=${encodeURIComponent(selectedStatWs)}`);
      setStatsView(r?.text || t('（暂无统计）'));
    } catch (e) { setStatsView(t('统计读取失败：') + e.message); }
  };
  useEffect(() => { if (tab === 'tools') loadStatSessions(); }, [tab]);
  useEffect(() => { if (tab === 'tools') loadStats(); }, [tab, selectedStatWs]);

  // 清除统计：删内存与落盘 jsonl，成功后立刻回显「暂无统计」
  const clearStats = async () => {
    try {
      const r = await post('/api/settings/token-stats/clear', { workspace: selectedStatWs });
      if (!r?.ok) { message.error(t('清除统计失败')); return; }
      message.success(t('已清除统计'));
      await loadStats();
    } catch (e) { message.error(t('清除统计失败：') + e.message); }
  };

  const loadPlugins = async () => {
    try {
      setPlugins(await api(`/api/settings/plugins?workspace=${encodeURIComponent(workspace)}`) || { rows: [] });
    } catch (e) { message.error(t('读取插件失败：') + e.message); }
  };
  useEffect(() => { if (tab === 'plugins') loadPlugins(); }, [tab]);

  // 内置通道（OpenCode / dsh）：打开模型或插件页就重探一次，服务可能在页面打开之后才启动
  const probeBuiltin = async () => {
    try {
      const r = await post('/api/settings/builtin/probe', {});
      const rows = r?.rows || [];
      setDraft(d => {
        if (!d) return d;
        const others = (d.providers || []).filter(p => !p.builtin);
        return { ...d, providers: others.concat(rows) };
      });
    } catch (e) { message.error(t('探测失败：') + e.message); }
  };
  useEffect(() => { if (tab === 'models' || tab === 'plugins') probeBuiltin(); }, [tab]);

  const openChannel = kind => {
    if (kind === 'openCode') {
      setChannelDraft({
        kind: 'openCode',
        url: draft?.openCodeUrl || '',
        password: '',
        hasPassword: !!draft?.openCodeHasPassword,
        clearPassword: false,
        discoveryFile: draft?.openCodeDiscoveryFile || ''
      });
    } else {
      setChannelDraft({ kind: 'acp', acpAgents: draft?.acpAgents || '' });
    }
  };
  const saveChannel = async () => {
    const d = channelDraft;
    if (!d) return;
    const body = d.kind === 'openCode'
      ? {
        openCodeUrl: d.url.trim(), openCodeDiscoveryFile: d.discoveryFile.trim(),
        ...(d.password ? { openCodePassword: d.password }
          : d.clearPassword ? { openCodeClearPassword: true } : {})
      }
      : { acpAgents: d.acpAgents };
    try {
      await post('/api/settings', body);
      setDraft(x => x ? {
        ...x,
        ...(d.kind === 'openCode'
          ? {
            openCodeUrl: d.url.trim(), openCodeDiscoveryFile: d.discoveryFile.trim(),
            openCodeHasPassword: d.clearPassword ? false : (!!x.openCodeHasPassword || !!d.password)
          }
          : { acpAgents: d.acpAgents })
      } : x);
      setChannelDraft(null);
      message.success(t('已保存'));
      if (d.kind === 'openCode') await probeBuiltin();
    } catch (e) { message.error(t('保存失败：') + e.message); }
  };

  const loadExtensions = async kind => {
    try {
      const payload = await api(`/api/settings/extensions?kind=${kind}`) || { rows: [] };
      setExtensions(current => ({ ...current, [kind]: payload }));
    } catch (e) { message.error(t('读取扩展失败：') + e.message); }
  };
  useEffect(() => {
    if (tab === 'hooks') loadExtensions('hook');
    if (tab === 'mcp') loadExtensions('mcp');
  }, [tab]);

  // 账本页懒加载：切到这一页才扫 dropped 条目与占用（账本大时不必在打开设置时读）
  const [ledgerView, setLedgerView] = useState(null);
  const [ledgerBusy, setLedgerBusy] = useState(false);
  const loadLedger = async () => {
    setLedgerBusy(true);
    try {
      const r = await api('/api/settings/ledger');
      setLedgerView(r || { rows: [], count: 0 });
    } catch (e) {
      setLedgerView(null);
      message.error(t('扫描账本失败：') + e.message);
    } finally { setLedgerBusy(false); }
  };
  useEffect(() => { if (tab === 'ledger') loadLedger(); }, [tab]);

  // 清理账本：删的是 findings.jsonl / triage.jsonl 原文，不可恢复，先确认
  const cleanLedger = async () => {
    const view = ledgerView || {};
    const count = view.count || 0;
    if (!count || ledgerBusy) return;
    if (!window.confirm(tf('彻底删除 {n} 条标记删除（dropped）的账本条目，回收约 {size}？删的是 findings.jsonl 与 triage.jsonl 的原文，不可恢复。',
      { n: count, size: bytesText(view.freeBytes) }))) return;
    setLedgerBusy(true);
    try {
      const r = await post('/api/settings/ledger/clean', {});
      if (!r?.ok) { message.error(r?.error || t('清理账本失败')); return; }
      message.success(tf('已清理 {n} 条，回收 {size}', { n: r.removed, size: bytesText(r.freedBytes) }));
      await loadLedger();
    } catch (e) { message.error(t('清理账本失败：') + e.message); }
    finally { setLedgerBusy(false); }
  };

  const saveExtension = async () => {
    if (!extensionDraft) return;
    setBusy(true);
    try {
      await post('/api/settings/extensions', extensionDraft);
      message.success(t('已保存'));
      setExtensionDraft(null);
      await loadExtensions(extensionDraft.kind);
    } catch (e) { message.error(t('保存失败：') + e.message); }
    finally { setBusy(false); }
  };

  const removeExtension = async (kind, row) => {
    if (!window.confirm(t('卸载后目录会移进回收目录，可捞回。确定卸载？') + '\n' + row.id)) return;
    try {
      await post('/api/settings/extensions/remove', { kind, directory: row.directory });
      await loadExtensions(kind);
    } catch (e) { message.error(t('卸载失败：') + e.message); }
  };

  const patch = p => setDraft(d => ({ ...d, ...p }));
  const providers = draft?.providers || [];
  const provider = providers[providerIndex] || null;
  const setProvider = (i, p) => setDraft(d => {
    const list = [...(d.providers || [])];
    list[i] = { ...list[i], ...p };
    return { ...d, providers: list };
  });

  const save = async () => {
    if (draft.fullAccess && !loaded.fullAccess
      && !window.confirm(t('完全许可会关闭路径边界、命令审批与环境变量隔离，子进程可能拿到密钥，也可以直接访问网络与任意路径。确定启用？'))) return;
    setBusy(true);
    try {
      const modelProps = {};
      for (const [id, p] of Object.entries(draft.modelProps || {})) {
        if (!id) continue;
        // 网页只编辑名称/上下文/调用频率，其余字段（类型等）原样带回，别在保存时丢掉
        if ((p?.name || '') === '' && !p?.contextLimit && !p?.callsPerMinute && !p?.type) continue;
        modelProps[id] = {
          ...p,
          name: p?.name || '',
          contextLimit: p?.contextLimit || 0,
          callsPerMinute: p?.callsPerMinute || 0
        };
      }
      // 联动值落库：完全许可/自动审批包含工作区外访问（与 WinForms 设置页同语义）
      // 内置通道配置（openCode* / acpAgents）只在各自小窗里写入，整页保存不带回，免得把折算出的默认条目写死
      const { openCodeUrl, openCodeHasPassword, openCodeDiscoveryFile, acpAgents, ...rest } = draft;
      const body = {
        ...rest,
        modelProps,
        allowOutsideWorkspace: !!(draft.fullAccess || draft.autoApprove || draft.allowOutsideWorkspace)
      };
      await post('/api/settings', body);
      message.success(t('已保存'));
      await reload();
    } catch (e) { message.error(t('保存失败：') + e.message); }
    setBusy(false);
  };

  const addProvider = () => {
    const list = [...providers, blankProvider()];
    setDraft(d => ({ ...d, providers: list }));
    setProviderIndex(list.length - 1);
    setProviderStatus('');
  };

  const removeProvider = () => {
    if (!provider) return;
    if (!window.confirm(tf('删除提供商「{name}」？', { name: provider.name }))) return;
    const list = providers.filter((_, i) => i !== providerIndex);
    setDraft(d => ({ ...d, providers: list }));
    setProviderIndex(Math.max(0, Math.min(providerIndex, list.length - 1)));
    setProviderStatus('');
  };

  const providerBody = extra => ({
    name: provider?.name || '', kind: provider?.kind || '', baseUrl: provider?.baseUrl || '',
    key: provider?.key ?? null, ...extra
  });

  const fetchModels = async () => {
    if (!provider) return;
    setProviderStatus(t('正在拉取模型…'));
    try {
      const r = await post('/api/settings/provider/fetch', providerBody({}));
      const merged = [...new Set([...(provider.models || []), ...(r.models || [])])];
      setProvider(providerIndex, { models: merged });
      setProviderStatus(tf('拉取到 {n} 个模型', { n: (r.models || []).length }));
    } catch (e) {
      setProviderStatus(t('拉取失败'));
      message.error(t('拉取失败：') + e.message);
    }
  };

  const testProvider = async () => {
    if (!provider) return;
    const model = (provider.models || [])[0];
    if (!model) return message.warning(t('先拉取或添加一个模型'));
    setProviderStatus(t('正在测试连接…'));
    try {
      const r = await post('/api/settings/provider/test', providerBody({ model }));
      setProviderStatus(t('连接正常：') + (r.reply || ''));
    } catch (e) {
      setProviderStatus(t('连接失败'));
      message.error(t('连接失败：') + e.message);
    }
  };

  const addModel = () => {
    const id = modelInput.trim();
    if (!id || !provider) return;
    if ((provider.models || []).some(m => m.toLowerCase() === id.toLowerCase())) return;
    setProvider(providerIndex, { models: [...(provider.models || []), id] });
    setModelInput('');
  };

  const removeModel = id => {
    if (!provider) return;
    if (provider.plugin && !(provider.declared || []).some(m => m.toLowerCase() === id.toLowerCase())) {
      setDisabled(id, true);
      return;
    }
    setProvider(providerIndex, { models: (provider.models || []).filter(m => m !== id) });
  };

  const openProps = id => {
    const p = draft?.modelProps?.[propsKey(id)];
    setPropsDraft({
      name: p?.name || '',
      contextLimit: p?.contextLimit || 0,
      callsPerMinute: p?.callsPerMinute || 0,
      type: p?.type || ''
    });
    setPropsModel(id);
  };

  const applyProps = () => {
    const key = propsKey(propsModel);
    setDraft(d => ({
      ...d,
      modelProps: {
        ...(d.modelProps || {}),
        [key]: {
          ...(d.modelProps?.[key] || {}),
          name: propsDraft.name.trim(),
          contextLimit: propsDraft.contextLimit || 0,
          callsPerMinute: propsDraft.callsPerMinute || 0,
          type: propsDraft.type || ''
        }
      }
    }));
    setPropsModel(null);
  };

  const toggleSkill = async (row, enabled) => {
    try {
      await post('/api/settings/skills', { workspace: skillWs, scope: skillScope, name: row.name, enabled });
      await loadSkills(skillScope, skillWs);
    } catch (e) { message.error(t('切换失败：') + e.message); }
  };

  const uninstallSkill = async row => {
    if (!window.confirm(tf('确定卸载技能「{name}」？\n\n会删除整个目录，不可恢复：\n{dir}', { name: row.name, dir: row.directory }))) return;
    try {
      await post('/api/settings/skills/uninstall', { workspace: skillWs, scope: skillScope, name: row.name });
      message.success(t('已卸载 ') + row.name);
      await loadSkills(skillScope, skillWs);
    } catch (e) { message.error(t('卸载失败：') + e.message); }
  };

  const installSkill = async () => {
    if (!installPath.trim()) return message.warning(t('先填技能目录的绝对路径'));
    try {
      const r = await post('/api/settings/skills/install', {
        workspace: skillWs, scope: skillScope, path: installPath.trim()
      });
      setInstallPath('');
      message.success(t('已安装到 ') + r.directory);
      await loadSkills(skillScope, skillWs);
    } catch (e) { message.error(t('安装失败：') + e.message); }
  };

  const blankPlugin = type => ({
    type, directory: '', id: '', name: '', baseUrl: '', modelsUrl: '', modelPrefix: '', key: '', models: 0,
    command: '', args: '', timeoutMs: type === 'tool' ? 60000 : 15000, urlPattern: '',
    toolName: '', toolDescription: '', toolParams: '', toolReadOnly: false
  });

  const savePlugin = async () => {
    if (!pluginDraft) return;
    if (!(pluginDraft.id || '').trim()) return message.warning(t('插件 id 不能为空'));
    try {
      const args = typeof pluginDraft.args === 'string'
        ? pluginDraft.args.split('\n').map(s => s.trim()).filter(Boolean)
        : pluginDraft.args;
      await post('/api/settings/plugins', { ...pluginDraft, args, workspace });
      message.success(t('已保存，会话里的提供商下拉重开一次就能看到新模型'));
      setPluginDraft(null);
      await loadPlugins();
    } catch (e) { message.error(t('保存失败：') + e.message); }
  };

  const removePlugin = async row => {
    const where = row.from === '全局' ? t('全局') : t('当前工作区');
    if (!window.confirm(tf('卸载{where}插件 {id}？\n\n整个目录会移进 OpenLoop 的插件回收目录，需要时能捞回来。\n{dir}', { where, id: row.id, dir: row.directory }))) return;
    try {
      await post('/api/settings/plugins/remove', { workspace, directory: row.directory });
      message.success(t('已卸载 ') + row.id);
      await loadPlugins();
    } catch (e) { message.error(t('卸载失败：') + e.message); }
  };

  if (!draft) return h('div', { style: { padding: 30, textAlign: 'center' } }, h(Muted, null, t('正在读取设置…')));

  const general = [
    h(SettingRow, { key: 'lang', label: t('语言') },
      h(Select, {
        value: draft.language || '', style: { width: 'calc(100% - 240px)', minWidth: 180 },
        onChange: v => patch({ language: v }),
        options: [{ value: '', label: t('跟随系统') }, { value: 'zh', label: t('中文') }, { value: 'en', label: 'English' }]
      })),
    h(SettingRow, { key: 'theme', label: t('主题色') },
      h(Select, {
        value: draft.theme || 'light', style: { width: 'calc(100% - 240px)', minWidth: 180 },
        onChange: v => patch({ theme: v }),
        options: [{ value: 'light', label: t('浅色') }, { value: 'dark', label: t('深色') }, { value: 'grayblue', label: t('灰蓝') }]
      })),
    h(SwitchRow, {
      key: 'agents', label: 'AGENTS.md', checked: draft.useAgentsMd,
      onChange: v => patch({ useAgentsMd: v }),
      hint: t('把全局与项目 AGENTS.md 注入系统提示词')
    }),
    h(SwitchRow, {
      key: 'think', label: t('思考过程'), checked: draft.thinkingExpandedByDefault,
      onChange: v => patch({ thinkingExpandedByDefault: v }),
      hint: t('新会话默认展开「思考与工具过程」')
    }),
    h(SettingRow, { key: 'stream', label: t('流式输出样式') },
      h(Select, {
        value: draft.streamStyle || 'round', style: { width: 'calc(100% - 240px)', minWidth: 180 },
        onChange: v => patch({ streamStyle: v }),
        options: [
          { value: 'round', label: t('按轮 · 工具行在思维区') },
          { value: 'step', label: t('按步 · 工具行在思维区') },
          { value: 'step-tools', label: t('按步 · 工具行在正文') }
        ]
      })),
    h(SettingHint, { key: 'stream-hint' }, t('一步 = 一次模型请求；工具行在正文时执行轨迹不再收进折叠区')),
    h(SwitchRow, {
      key: 'wide', label: t('宽模式'), checked: !!draft.wideMode,
      onChange: v => patch({ wideMode: v }),
      hint: t('聊天区铺满整个宽度，不居中留白、滚动条照常；关闭则收窄到工具条排满的宽度并隐藏滚动条')
    }),
    h(SwitchRow, {
      key: 'markdown', label: t('Markdown 渲染'), checked: draft.markdownEnabled !== false,
      onChange: v => patch({ markdownEnabled: v }),
      hint: t('正文自动按 Markdown 渲染；关闭后正文全部按纯文本渲染')
    }),
    h(SettingHint, { key: 'note' }, t('主题与语言在重启 OpenLoop 后生效；自动演进与自动迭代立即生效。'))
  ];

  const security = [
    h(SwitchRow, {
      key: 'full', label: t('完全许可'), checked: draft.fullAccess,
      onChange: v => patch({ fullAccess: v }),
      hint: t('关闭路径边界、命令审批与环境隔离，可直连网络'), warn: true
    }),
    h(SwitchRow, {
      key: 'auto', label: t('自动审批'), checked: draft.autoApprove,
      onChange: v => patch({ autoApprove: v }),
      hint: t('一切工具调用都无需审批（含工作区外访问与风险操作；打开后下面的「工作区外访问」一并生效）')
    }),
    h(SwitchRow, {
      key: 'outside', label: t('工作区外访问'), checked: draft.allowOutsideWorkspace,
      disabled: draft.fullAccess || draft.autoApprove,
      onChange: v => patch({ allowOutsideWorkspace: v }),
      hint: t('工作区外的读/写/执行都不再弹审批；被「完全许可」「自动审批」包含时自动勾选并禁用'),
      warn: false
    }),
    h(SwitchRow, {
      key: 'security-review', label: t('安全回顾'), checked: draft.securityReview,
      onChange: v => patch({ securityReview: v }),
      hint: t('会话收尾时若本轮有写文件、执行命令或访问网络等动作，插入一轮安全回顾；每个工作区可在会话详情页覆盖')
    }),
    h(SettingHint, { key: 'note' }, t('完全许可、自动审批立即生效。'))
  ];

  const iterate = [
    h(SwitchRow, {
      key: 'evolve', label: t('自动演进'), checked: draft.autoEvolve,
      onChange: v => patch({ autoEvolve: v }),
      hint: t('改行为版本：护栏、阈值、规则与技能顺序')
    }),
    h(SettingHint, { key: 'evolve-hint' },
      t('演进的对象是 Harness 的行为版本：只改当前工作区的护栏、阈值、规则与技能顺序（.openloop 激活集），')
      + t('不编译、不换二进制；攒够新证据就自动跑一轮 A/B 考核，候选更好才采纳。')),
    h(SwitchRow, {
      key: 'iterate', label: t('自动迭代'), checked: draft.autoIterate,
      onChange: v => patch({ autoIterate: v }),
      hint: t('改程序版本：工作树源码构建升版，换掉 A/I')
    }),
    h(SettingHint, { key: 'iterate-hint' },
      t('迭代的对象是 OpenLoop 程序本身：把工作树里的源码改动构建、升版并替换 A/I（不连壳，壳仍由 Loop 页「迭代」换）。')
      + t('演进采纳后自动跑一次，会重启 A、中断正在跑的会话；工作树有未提交改动时跳过。')),
    h(SwitchRow, {
      key: 'verify', label: t('自动核验'), checked: draft.autoVerify,
      onChange: v => patch({ autoVerify: v }),
      hint: t('可 Puppet 核验的回归项攒够 16 条自动起核验会话')
    }),
    h(SettingHint, { key: 'verify-hint' },
      t('可 Puppet 核验的回归项攒够 16 条时自动起一个核验会话：用户可见、可中止；与自动迭代互斥排队，默认关。'))
  ];

  const collab = [
    h(SwitchRow, {
      key: 'collab-on', label: t('启用协作'), checked: draft.enableCollab,
      onChange: v => patch({ enableCollab: v }),
      hint: t('给 Worker 与 Loop 会话挂 CollabStart / CollabMonitor / ReadSession')
    }),
    h(SettingRow, { key: 'collab-poll', label: t('监测间隔') },
      h(Select, {
        value: draft.collabPollSeconds || 30, style: { maxWidth: 240 },
        onChange: v => patch({ collabPollSeconds: v }),
        options: [
          { value: 10, label: t('10 秒') }, { value: 30, label: t('30 秒') },
          { value: 60, label: t('1 分钟') }, { value: 120, label: t('2 分钟') },
          { value: 300, label: t('5 分钟') }
        ]
      })),
    h(SwitchRow, {
      key: 'collab-reuse', label: t('沿用上下文'), checked: draft.collabReuseContext,
      onChange: v => patch({ collabReuseContext: v }),
      hint: t('协作会话带上发起方已完成的对话，复用前缀缓存（同模型才生效）')
    }),
    h(SettingHint, { key: 'collab-note' },
      t('协作会话是平级的独立会话，不是子 agent：它们不共享发起方的工具调用栈，只在同一工作区各干一段。')
      + t('发起方启动后不再自己动手，只做监测与协调；监测汇报以仿用户消息进入它的队列（队列里用特殊底色标出），')
      + t('全部会话结束或不可恢复地中止后自动停止。暂不支持跨工作区协作。')),
    h(SwitchRow, {
      key: 'opencode-task', label: t('OpenCode 任务'), checked: draft.enableOpenCodeTask,
      onChange: v => patch({ enableOpenCodeTask: v }),
      hint: t('把 OpenCodeTask 作为后台子 agent 工具提供；后台运行，结果由宿主消息回调')
    }),
    h('div', { key: 'opencode-task-config', style: { marginLeft: 98, marginTop: -6, marginBottom: 10 } },
      h(Button, { size: 'small', onClick: () => openChannel('openCode') }, t('配置'))),
    h(SwitchRow, {
      key: 'dsh-task', label: t('dsh 任务'), checked: draft.enableDshTask,
      onChange: v => patch({ enableDshTask: v }),
      hint: t('把 DshTask 作为后台子 agent 工具提供；后台运行，结果由宿主消息回调')
    }),
    h('div', { key: 'dsh-task-config', style: { marginLeft: 98, marginTop: -6, marginBottom: 10 } },
      h(Button, { size: 'small', onClick: () => openChannel('acp') }, t('配置'))),
    h(SettingHint, { key: 'collab-task-note' },
      t('这两项都是调用 OpenCode 或 dsh 来完成任务，需要对方处于运行中状态才能调用。'))
  ];

  // 账本页：清理账本（彻底删 dropped 条目），懒加载；一次扫全部已知工作区，条目带工作区列
  const ledgerPage = (() => {
    const view = ledgerView;
    const rows = view?.rows || [];
    const emptyText = ledgerBusy ? t('正在扫描账本…')
      : view == null ? t('切到本页时自动扫描')
        : rows.length === 0
          ? tf('已扫 {n} 个工作区（{m} 个有账本），没有标记删除的条目', { n: view.scanned || 0, m: view.withLedger || 0 })
          : '';
    return [
      h(SettingRow, { key: 'root', label: t('扫描范围') },
        h(Muted, { style: { display: 'block', wordBreak: 'break-all' } },
          view == null ? t('全部已知工作区')
            : tf('全部已知工作区 · 已扫 {n} 个 · {m} 个有账本', { n: view.scanned || 0, m: view.withLedger || 0 }))),
      h(SettingRow, { key: 'actions', label: '' },
        h('div', { style: { display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'center' } },
          h(Button, { disabled: ledgerBusy, onClick: loadLedger }, t('重新扫描')),
          h(Button, {
            danger: true, loading: ledgerBusy, disabled: !rows.length, onClick: cleanLedger
          }, t('清理账本')),
          ledgerBusy ? h(Muted, null, t('正在扫描账本…'))
            : rows.length === 0 ? null
              : h(Muted, null, tf('可清理 {n} 条 · 回收 {size} · 账本共 {total}', {
                n: rows.length, size: bytesText(view.freeBytes), total: bytesText(view.totalBytes)
              })))),
      h('div', {
        className: 'ol-scroll',
        style: { height: 320, border: '1px solid var(--ol-border)', borderRadius: 8, padding: 6 }
      },
        !rows.length
          ? h(Muted, { style: { display: 'block', padding: 8, wordBreak: 'break-all' } }, emptyText)
          : rows.map(row => h('div', {
            key: row.id,
            style: { display: 'flex', alignItems: 'center', gap: 10, padding: '6px 8px', borderBottom: '1px solid var(--ol-border)' }
          },
            h('div', { style: { minWidth: 0, flex: 1 } },
              h('div', { style: { fontSize: 13 } }, row.id,
                h(Muted, { style: { marginLeft: 8 } }, row.name || row.workspace || ''),
                h(Muted, { style: { marginLeft: 8 } }, (row.at || '').replace('T', ' ').slice(0, 16)),
                h(Muted, { style: { marginLeft: 8 } }, bytesText(row.bytes))),
              h(Muted, { style: { display: 'block', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } },
                row.summary || ''))))),
      h(SettingHint, { key: 'note' },
        t('记忆账本里的「删除」与「清理已处理」只把条目标记为已放弃（dropped）并从列表隐去，findings.jsonl 与 triage.jsonl 的原文仍在增长。')
        + t('这里的清理会把 dropped 条目的原文整行删掉，账本文件同步变小；删掉不可恢复。'))
    ];
  })();

  const tools = [
    h(SettingRow, { key: 'webfetch', label: 'WebFetch', compact: true },
      h(Select, {
        value: draft.webFetchMode || 'allow', style: { maxWidth: 240 },
        onChange: v => patch({ webFetchMode: v }),
        options: [
          { value: 'allow', label: t('免审批（默认）') },
          { value: 'ask', label: t('每次审批') },
          { value: 'off', label: t('关闭') }
        ]
      })),
    h(SettingHint, { key: 'hint', compact: true }, t('只读抓取 http/https 网页正文并转纯文本；不执行 JavaScript，内容按不可信数据处理。')),
    h(SettingHint, { key: 'note', compact: true }, t('内网与环回地址一律拒绝；只抓文本/HTML/JSON/XML，单页最多 2MB，结果默认 6000 字符，一轮最多 8 次。Worker 与 Loop 同时生效。')),
    h(SwitchRow, {
      key: 'readfile-boost', label: t('ReadFile 优化'), checked: draft.readFileBoost, compact: true,
      onChange: v => patch({ readFileBoost: v }),
      hint: t('开启后，ReadFile 读取大文件（超过 800 行）时不把全文一次塞进上下文：先返回骨架（结构行 + 头尾 + 关键词命中片段），支持 pattern 参数按正则返回相关行段，模型要细节时用同一工具带 offset 续读；已读文件缓存在内存，重复读取不重复解码。')
    }),
    h(SwitchRow, {
      key: 'tool-compress', label: t('工具输出压缩'), checked: draft.toolOutputCompress, compact: true,
      onChange: v => patch({ toolOutputCompress: v }),
      hint: t('开启后，Shell/Grep/WebFetch 等的大输出（超过 4096 字节）不再原样或简单截断进上下文：全文收编到本地缓存，回填保留首尾/错误行/统计的压缩视图与缓存路径，需要原文用 ReadFile 读缓存文件；历史消息中的高冗余内容（JSON/日志/diff/搜索结构）按类型压缩后进上下文，需要时可还原。')
    }),
    // token 节省统计（常设探针展示）：标题一行，会话下拉 + 刷新/清除按钮同行左对齐，统计文本占满下一行
    h(SettingRow, { key: 'stats', label: t('token 节省统计'), compact: true },
      h('div', { style: { minWidth: 0 } },
        h('div', { style: { display: 'flex', alignItems: 'center', gap: 8, marginBottom: 8 } },
          h(Select, {
            size: 'small', style: { width: 220 },
            value: statIndex,
            onChange: v => setStatIndex(v),
            options: statOptions.map((s, i) => ({ value: i, label: s.title + ' · ' + s.workspace }))
          }),
          h(Button, { size: 'small', onClick: loadStats }, t('刷新统计')),
          h(Button, { size: 'small', onClick: clearStats }, t('清除统计'))),
        h('pre', { style: { margin: 0, fontSize: 12, maxHeight: 150, overflow: 'auto', whiteSpace: 'pre-wrap' } }, statsView)))
  ];

  const providerOptions = providers.map((p, i) => ({
    value: i,
    label: p.builtin ? ((p.name || '') + t('（内置）'))
      : p.plugin ? (p.label || (p.name + t('（插件）')))
        : (p.name || (t('提供商 ') + (i + 1)))
  }));
  const modelProps = draft.modelProps || {};
  const disabledModels = draft.disabledModels || [];
  // 同名模型登记在多个提供商（AMD/AMD2/AMD3 同放一个 id）时，属性/停用按「裸名@提供商」分键，各家独立；
  // 只有一家时仍用裸名（与 WinForms 的 AppSettings.PropsKey 同口径）。
  const bareModel = id => {
    const at = id.lastIndexOf('@');
    if (at <= 0 || at >= id.length - 1) return id;
    const suffix = id.slice(at + 1);
    return providers.some(p => (p.name || '').toLowerCase() === suffix.toLowerCase()) ? id.slice(0, at) : id;
  };
  const propsKey = id => {
    const bare = bareModel(id);
    const owners = providers.filter(p => (p.models || []).some(m => m.toLowerCase() === bare.toLowerCase()));
    if (owners.length > 1 && provider) return bare + '@' + provider.name;
    return bare;
  };
  const isOff = id => disabledModels.some(m => m.toLowerCase() === propsKey(id).toLowerCase());
  const setDisabled = (id, off) => setDraft(d => {
    const key = propsKey(id);
    const list = (d.disabledModels || []).filter(m => m.toLowerCase() !== key.toLowerCase());
    return { ...d, disabledModels: off ? [...list, key] : list };
  });

  const models = [
    h(SettingRow, { key: 'provider', label: t('提供商') },
      h('div', { style: { display: 'flex', gap: 8, flexWrap: 'wrap' } },
        h(Select, {
          value: providers.length ? providerIndex : undefined, placeholder: t('还没有提供商'),
          style: { minWidth: 220 }, options: providerOptions,
          onChange: v => { setProviderIndex(v); setProviderStatus(''); }
        }),
        h(Button, { onClick: addProvider }, t('添加')),
        h(Button, { danger: true, disabled: !provider || provider.plugin || provider.builtin, onClick: removeProvider }, t('删除')))),
    h(SettingRow, { key: 'name', label: t('名称') },
      h(Input, {
        value: provider?.name || '', disabled: !provider || provider.plugin || provider.builtin, style: { maxWidth: 320 },
        onChange: e => setProvider(providerIndex, { name: e.target.value })
      })),
    h(SettingRow, { key: 'url', label: t('接口地址') },
      h(Input, {
        value: provider?.baseUrl || '', disabled: !provider || provider.plugin || provider.builtin, style: { maxWidth: 420 },
        onChange: e => setProvider(providerIndex, { baseUrl: e.target.value })
      })),
    h(SettingRow, { key: 'key', label: t('密钥') },
      h(Input.Password, {
        value: provider?.key ?? '', disabled: !provider || provider.plugin || provider.builtin, style: { maxWidth: 420 },
        placeholder: provider?.builtin ? t('内置')
          : provider?.plugin ? t('由插件清单管理')
            : provider?.hasKey && provider?.key == null ? t('已保存（留空表示不改）') : t('粘贴 API Key'),
        onChange: e => setProvider(providerIndex, { key: e.target.value })
      })),
    h(SettingRow, { key: 'actions', label: '' },
      h('div', { style: { display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'center' } },
        provider?.builtin ? [
          provider.canProbe
            ? h(Button, { key: 'probe', onClick: probeBuiltin }, t('重新探测'))
            : null,
          provider.kind === 'opencode'
            ? h(Button, { key: 'channel', onClick: () => openChannel('openCode') }, t('配置'))
            : null,
          h(Muted, { key: 'status' }, [provider.status, provider.source].filter(Boolean).join(' · '))
        ] : [
          provider?.plugin ? null : h(Button, { key: 'fetch', disabled: !provider, onClick: fetchModels }, t('拉取模型')),
          provider?.plugin ? null : h(Button, { key: 'test', disabled: !provider, onClick: testProvider }, t('测试')),
          h(Muted, { key: 'note' }, provider?.plugin
            ? (provider.ready ? t('插件提供商：模型的增删写回它的 plugin.json')
              : t('插件提供商当前不可用（服务未就绪），可以先停用'))
            : providerStatus)
        ])),
    provider?.builtin && provider.kind === 'opencode'
      ? h(SwitchRow, {
        key: 'native-shell', label: t('禁用原生Shell'), checked: draft.disableNativeShell !== false,
        onChange: v => patch({ disableNativeShell: v }),
        hint: t('内置通道的会话不提供运行时自带的 shell 工具，命令只走宿主 Shell（超时/后台/输出上限受控）；关掉后原生 shell 按审批执行。')
      })
      : null,
    h(SettingRow, { key: 'models', label: t('模型') },
      h('div', null,
        provider?.builtin ? null : h('div', { style: { display: 'flex', gap: 8, marginBottom: 8 } },
          h(Input, {
            value: modelInput, placeholder: t('模型 id，回车加入'), style: { maxWidth: 320 },
            onChange: e => setModelInput(e.target.value),
            onPressEnter: addModel
          }),
          h(Button, { disabled: !provider, onClick: addModel }, t('加入'))),
        h('div', {
          className: 'ol-scroll',
          style: { height: 220, border: '1px solid var(--ol-border)', borderRadius: 8, background: 'var(--ol-secondary)', padding: 6 }
        },
          (provider?.models || []).length === 0
            ? h(Muted, { style: { display: 'block', padding: 8 } }, t('这个提供商还没有模型'))
            : (provider.models || []).map(id => h('div', {
              key: id,
              style: { display: 'flex', alignItems: 'center', gap: 8, padding: '3px 6px' }
            },
              h('input', {
                type: 'checkbox', checked: !isOff(id), title: t('取消勾选=停用（不进出模型下拉）'),
                onChange: e => setDisabled(id, !e.target.checked)
              }),
              h('span', { style: { flex: 1, fontSize: 13, overflow: 'hidden', textOverflow: 'ellipsis' } }, id),
              modelProps[propsKey(id)]?.name || modelProps[propsKey(id)]?.contextLimit || modelProps[propsKey(id)]?.callsPerMinute
                ? h(Muted, null, `${modelProps[propsKey(id)]?.name || ''}${modelProps[propsKey(id)]?.contextLimit ? ' · ' + modelProps[propsKey(id)].contextLimit : ''}${modelProps[propsKey(id)]?.callsPerMinute ? ' · ' + modelProps[propsKey(id)].callsPerMinute + ' ' + t('次/分') : ''}`)
                : null,
              provider?.builtin ? null : h(Button, { size: 'small', type: 'link', onClick: () => openProps(id) }, t('属性')),
              provider?.builtin ? null : h(Button, { size: 'small', type: 'link', danger: true, onClick: () => removeModel(id) }, t('删除'))))))),
    h(SettingHint, { key: 'note' },
      t('「拉取模型」会请求提供商的 /models；「测试」会真的发一次最小补全。属性可设显示名称与上下文上限。')
      + t('插件贡献的提供商标着「（插件）」，模型增删写回插件清单，停用状态存在 settings.json。')
      + t('内置通道由 OpenLoop 直接接入，地址与模型只读；点「重新探测」同步状态。'))
  ];

  const skillRows = skills.rows || [];
  const skillWorkspaceOptions = Array.from(new Set([workspace, ...(loaded?.projects || [])].filter(w => !!w)))
    .map(w => ({ value: w, label: baseName(w) || w }));
  const skillsPage = [
    h(SettingRow, { key: 'workspace', label: t('工作区') },
      h(Select, {
        value: skillWs || undefined, onChange: setSkillWorkspace, showSearch: true, optionFilterProp: 'label',
        disabled: skillScope === 'global', style: { width: 320 },
        options: skillWorkspaceOptions
      })),
    h(SettingRow, { key: 'scope', label: t('范围') },
      h('div', { style: { display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' } },
        h(Segmented, {
          value: skillScope, onChange: setSkillScope,
          options: [{ value: 'global', label: t('全局') }, { value: 'project', label: t('项目') }]
        }),
        h(Muted, null, skills.root || (skillWs ? '' : t('先在项目里打开一个会话，或切到「全局」管理全局技能'))))),
    h(SettingRow, { key: 'install', label: t('安装') },
      h('div', { style: { display: 'flex', gap: 8, flexWrap: 'wrap' } },
        h(Input, {
          value: installPath, placeholder: t('含 SKILL.md 的目录（绝对路径）'), style: { maxWidth: 420 },
          onChange: e => setInstallPath(e.target.value)
        }),
        h(Button, { onClick: installSkill }, t('安装')))),
    h('div', {
      className: 'ol-scroll',
      style: { height: 320, border: '1px solid var(--ol-border)', borderRadius: 8, padding: 6 }
    },
      skills.error ? h(Muted, { style: { display: 'block', padding: 8 } }, skills.error)
        : skillRows.length === 0 ? h(Muted, { style: { display: 'block', padding: 8 } }, t('没有可管理的技能'))
          : skillRows.map(row => h('div', {
            key: row.name,
            style: { display: 'flex', alignItems: 'center', gap: 10, padding: '6px 8px', borderBottom: '1px solid var(--ol-border)' }
          },
            h(Switch, { size: 'small', checked: row.enabled, onChange: v => toggleSkill(row, v) }),
            h('div', { style: { minWidth: 0, flex: 1 } },
              h('div', { style: { fontSize: 13 } }, row.name,
                h(Muted, { style: { marginLeft: 8 } }, row.agents ? t('全局 .agents') : row.global ? t('全局') : row.opencode ? t('项目 .opencode') : t('项目'))),
              h(Muted, { style: { display: 'block', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } },
                row.description || row.directory || '')),
            h(Button, {
              size: 'small', danger: true,
              disabled: row.agents || (skillScope === 'project' && (row.global || row.opencode)),
              onClick: () => uninstallSkill(row)
            }, t('卸载'))))),
    h(SettingHint, { key: 'note' }, t('项目技能停用/启用走账本（由 I 收敛）；全局技能只改本机开关。.opencode/skills 里的技能由 opencode 管理，.agents/skills 里的技能由其他 agent 管理，这里只能看和开关。'))
  ];

  const pluginRows = plugins.rows || [];
  const builtinRows = providers.filter(p => p.builtin);
  const pluginsPage = [
    h(SettingRow, { key: 'roots', label: t('存放位置') },
      h('div', { style: { minWidth: 0 } },
        h(Muted, { style: { display: 'block', wordBreak: 'break-all' } },
          t('工作区 ') + (plugins.workspaceRoot || t('（还没打开工作区，只看全局）'))),
        h(Muted, { style: { display: 'block', wordBreak: 'break-all' } },
          t('全局 ') + (plugins.globalRoot || '')))),
    h(SettingRow, { key: 'actions', label: '' },
      h('div', { style: { display: 'flex', gap: 8, flexWrap: 'wrap' } },
        h(Dropdown, {
          trigger: ['click'],
          menu: {
            items: [
              { key: 'provider', label: t('模型型（provider）') },
              { key: 'tool', label: t('工具型（tool）') },
              { key: 'service', label: t('服务型（service）') }
            ],
            onClick: ({ key }) => setPluginDraft(blankPlugin(key))
          }
        }, h(Button, null, t('添加'))),
        h(Button, { onClick: loadPlugins }, t('刷新')))),
    h('div', {
      className: 'ol-scroll',
      style: { height: 320, border: '1px solid var(--ol-border)', borderRadius: 8, padding: 6 }
    },
      plugins.error ? h(Muted, { style: { display: 'block', padding: 8 } }, plugins.error)
        : h('div', null,
          builtinRows.map(row => h('div', {
            key: 'builtin-' + row.kind,
            style: { display: 'flex', alignItems: 'center', gap: 10, padding: '6px 8px', borderBottom: '1px solid var(--ol-border)' }
          },
            h('div', { style: { minWidth: 0, flex: 1 } },
              h('div', { style: { fontSize: 13 } }, row.name,
                h(Muted, { style: { marginLeft: 8 } }, row.kind),
                h(Muted, { style: { marginLeft: 8 } }, t('内置'))),
              h(Muted, { style: { display: 'block', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } },
                [row.status, row.source].filter(Boolean).join(' · ') || '')))),
          pluginRows.length === 0 ? h(Muted, { style: { display: 'block', padding: 8 } }, t('还没有插件'))
            : pluginRows.map(row => h('div', {
            key: row.directory,
            style: { display: 'flex', alignItems: 'center', gap: 10, padding: '6px 8px', borderBottom: '1px solid var(--ol-border)' }
          },
            h('div', { style: { minWidth: 0, flex: 1 } },
              h('div', { style: { fontSize: 13 } }, row.name,
                h(Muted, { style: { marginLeft: 8 } }, row.id),
                h(Muted, { style: { marginLeft: 8 } }, row.from || '')),
              h(Muted, { style: { display: 'block', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } },
                [row.kind, row.version, row.baseUrl].filter(Boolean).join(' · ') || row.directory)),
            h(Button, {
              size: 'small',
              onClick: () => setPluginDraft({
                type: row.type || 'provider',
                directory: row.directory, id: row.id, name: row.name,
                baseUrl: row.baseUrl || '', modelsUrl: row.modelsUrl || '',
                modelPrefix: row.modelPrefix || '', key: '', models: row.models || 0,
                command: row.command || '', args: row.args || [], timeoutMs: row.timeoutMs || 0,
                urlPattern: row.urlPattern || '', toolName: row.toolName || '',
                toolDescription: row.toolDescription || '', toolParams: row.toolParams || '',
                toolReadOnly: !!row.toolReadOnly
              })
            }, t('编辑')),
            h(Button, { size: 'small', danger: true, onClick: () => removePlugin(row) }, t('卸载')))))),
    h(SettingHint, { key: 'note' },
      t('存盘即生效，会话里的提供商下拉几秒内自己补上。「编辑」只改 provider 型插件的地址与密钥，')
      + t('工具/MCP 型插件的清单自己去目录里改；「卸载」把整个目录移进回收目录，可捞回。')
      + t('同名插件工作区优先，全局新插件点「添加」时写进当前工作区。'))
  ];

  // 挂钩与 MCP：全局安装、按工作区启用。两页结构同构，只有字段与说明不同。
  const extensionPage = kind => {
    const data = extensions[kind] || { rows: [] };
    const rows = data.rows || [];
    const hook = kind === 'hook';
    return [
      h(SettingRow, { key: 'root', label: t('安装目录') },
        h(Muted, { style: { display: 'block', wordBreak: 'break-all' } },
          data.root || (hook ? '%APPDATA%\\OpenLoop\\hooks' : '%APPDATA%\\OpenLoop\\mcp'))),
      h(SettingRow, { key: 'actions', label: '' },
        h('div', { style: { display: 'flex', gap: 8, flexWrap: 'wrap' } },
          h(Button, {
            onClick: () => setExtensionDraft({
              kind, directory: '', id: '', name: '', url: '', command: '',
              args: [], keyEnv: '', keyFile: '', timeoutMs: hook ? 5000 : 60000
            })
          }, t('添加')),
          h(Button, { onClick: () => loadExtensions(kind) }, t('刷新')))),
      h('div', {
        className: 'ol-scroll',
        style: { height: 320, border: '1px solid var(--ol-border)', borderRadius: 8, padding: 6 }
      },
        data.error ? h(Muted, { style: { display: 'block', padding: 8 } }, data.error)
          : rows.length === 0
            ? h(Muted, { style: { display: 'block', padding: 8 } }, hook ? t('还没有挂钩') : t('还没有 MCP 服务端'))
            : rows.map(row => h('div', {
              key: row.directory,
              style: { display: 'flex', alignItems: 'center', gap: 10, padding: '6px 8px', borderBottom: '1px solid var(--ol-border)' }
            },
              h('div', { style: { minWidth: 0, flex: 1 } },
                h('div', { style: { fontSize: 13 } }, row.name,
                  h(Muted, { style: { marginLeft: 8 } }, row.id)),
                h(Muted, { style: { display: 'block', overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } },
                  [row.target, row.timeoutMs ? row.timeoutMs + 'ms' : ''].filter(Boolean).join(' · '))),
              h(Button, {
                size: 'small',
                onClick: () => setExtensionDraft({ ...row, kind, args: row.args || [] })
              }, t('编辑')),
              h(Button, { size: 'small', danger: true, onClick: () => removeExtension(kind, row) }, t('卸载'))))),
      h(SettingHint, { key: 'note' },
        t('只装在全局目录（挂钩程序与 MCP 端点没有「工作区的版本」）。装好之后去 Harness 配置里按工作区启用或停用——装不等于用。卸载会把目录搬进回收目录，可捞回。'))
    ];
  };

  const tabMeta = [
    ['general', t('普通')], ['security', t('安全')], ['iterate', t('迭代')], ['tools', t('工具')],
    ['models', t('模型')], ['skills', t('技能')], ['plugins', t('插件')], ['hooks', t('挂钩')],
    ['mcp', 'MCP'], ['collab', t('协作')], ['ledger', t('账本')]
  ];
  const tabLabelOf = key => (tabMeta.find(x => x[0] === key) || [key, key])[1];
  return h('div', { style: { minHeight: 508, display: 'flex', flexDirection: 'column' } },
    h('div', { style: { flex: 1, minHeight: 0 } },
    h(Tabs, {
      size: 'small', type: 'card', activeKey: tab, onChange: setTab,
      items: [
        { key: 'general', label: t('普通'), children: h('div', { style: { paddingTop: 12 } }, general) },
        { key: 'security', label: t('安全'), children: h('div', { style: { paddingTop: 12 } }, security) },
        { key: 'iterate', label: t('迭代'), children: h('div', { style: { paddingTop: 12 } }, iterate) },
        { key: 'tools', label: t('工具'), children: h('div', { style: { paddingTop: 12 } }, tools) },
        { key: 'models', label: t('模型'), children: h('div', { style: { paddingTop: 12 } }, models) },
        { key: 'skills', label: t('技能'), children: h('div', { style: { paddingTop: 12 } }, skillsPage) },
        { key: 'plugins', label: t('插件'), children: h('div', { style: { paddingTop: 12 } }, pluginsPage) },
        { key: 'hooks', label: t('挂钩'), children: h('div', { style: { paddingTop: 12 } }, extensionPage('hook')) },
        { key: 'mcp', label: t('MCP'), children: h('div', { style: { paddingTop: 12 } }, extensionPage('mcp')) },
        { key: 'collab', label: t('协作'), children: h('div', { style: { paddingTop: 12 } }, collab) },
        { key: 'ledger', label: t('账本'), children: h('div', { style: { paddingTop: 12 } }, ledgerPage) }
      ]
    })),
    h('div', { style: { display: 'flex', alignItems: 'center', gap: 8, marginTop: 12, paddingTop: 8 } },
      onImprove ? h(Button, {
        type: 'text', 'data-ol-improve': '1', title: t('改进此页'),
        style: { width: 34, height: 34, padding: 0, borderRadius: 8 },
        onClick: () => onImprove(tabLabelOf(tab), tabLabelOf(tab), tabMeta.findIndex(x => x[0] === tab))
      }, h(Icon, { name: 'improve', size: 17, color: 'var(--ol-muted)' })) : h('span', { style: { width: 34 } }),
      h('div', { style: { flex: 1 } }),
      onAiConfig ? h(Button, {
        style: { width: 148, height: 34 }, onClick: () => onAiConfig(tabLabelOf(tab))
      }, t('让Agent辅助我配置')) : null,
      h(Button, { style: { width: 84, height: 34 }, onClick: onClose }, t('取消')),
      h(Button, { type: 'primary', loading: busy, style: { width: 92, height: 34 }, onClick: save }, t('保存'))),
    h(Modal, {
      open: pluginDraft != null,
      title: pluginDraft?.directory
        ? t('编辑插件')
        : t(pluginDraft?.type === 'tool' ? '添加工具型插件' : pluginDraft?.type === 'service' ? '添加服务型插件' : '添加插件'),
      okText: t('保存'), cancelText: t('取消'), width: 560,
      onOk: savePlugin, onCancel: () => setPluginDraft(null)
    },
      pluginDraft ? h('div', { style: { display: 'grid', gap: 10, paddingTop: 8 } },
        h(Muted, null, pluginDraft.directory || t('会写进当前工作区的插件目录（没有工作区就写全局）')),
        h(Muted, null, t(pluginDraft.type === 'tool'
          ? '工具型插件靠一个子进程（stdio 一行 JSON）向会话贡献工具；清单写 entry.command 与 contributions.tools[0]。'
          : pluginDraft.type === 'service'
            ? '服务型插件由宿主按需拉起本地服务子进程（service），provider 的 baseUrl 写 auto 即用它的地址。'
            : '模型型插件向会话贡献一个 OpenAI 兼容的模型端点；模型清单靠 ModelsUrl 自动发现。')),
        h(Input, {
          value: pluginDraft.id, disabled: !!pluginDraft.directory,
          placeholder: t('插件 id（也是目录名）'),
          onChange: e => setPluginDraft(d => ({ ...d, id: e.target.value }))
        }),
        h(Input, {
          value: pluginDraft.name, placeholder: t('下拉里显示的名字，留空用 id'),
          onChange: e => setPluginDraft(d => ({ ...d, name: e.target.value }))
        }),
        pluginDraft.type !== 'tool' ? h('div', null, h(Input, {
          value: pluginDraft.baseUrl,
          placeholder: pluginDraft.type === 'service'
            ? t('auto：用本插件 service 的地址')
            : t('OpenAI 兼容根地址，例如 http://127.0.0.1:3065/v1'),
          onChange: e => setPluginDraft(d => ({ ...d, baseUrl: e.target.value }))
        })) : null,
        pluginDraft.type === 'provider' ? h('div', null, h(Input, {
          value: pluginDraft.modelsUrl, placeholder: t('可选：GET 这个地址取 data[].id 当模型清单'),
          onChange: e => setPluginDraft(d => ({ ...d, modelsUrl: e.target.value }))
        })) : null,
        pluginDraft.type === 'provider' ? h('div', null, h(Input, {
          value: pluginDraft.modelPrefix, placeholder: t('可选：界面上的模型前缀，发上游前会去掉，例如 a2a/'),
          onChange: e => setPluginDraft(d => ({ ...d, modelPrefix: e.target.value }))
        })) : null,
        pluginDraft.type === 'provider' ? h(Input.Password, {
          value: pluginDraft.key,
          placeholder: pluginDraft.directory ? t('写入同目录 key.txt；留空表示不改') : t('写入同目录 key.txt，可留空'),
          onChange: e => setPluginDraft(d => ({ ...d, key: e.target.value }))
        }) : null,
        pluginDraft.type !== 'provider' ? h('div', null, h(Input, {
          value: pluginDraft.command, placeholder: pluginDraft.type === 'service' ? t('本地服务启动命令，例如 node') : t('启动命令，例如 node'),
          onChange: e => setPluginDraft(d => ({ ...d, command: e.target.value }))
        })) : null,
        pluginDraft.type !== 'provider' ? h('div', null, h(Input.TextArea, {
          value: typeof pluginDraft.args === 'string' ? pluginDraft.args : (pluginDraft.args || []).join('\n'),
          placeholder: t('一行一个参数'), autoSize: { minRows: 2, maxRows: 5 },
          onChange: e => setPluginDraft(d => ({ ...d, args: e.target.value }))
        })) : null,
        pluginDraft.type !== 'provider' ? h('div', null, h(Input, {
          value: String(pluginDraft.timeoutMs || ''), placeholder: pluginDraft.type === 'tool' ? '60000' : '15000',
          onChange: e => setPluginDraft(d => ({ ...d, timeoutMs: parseInt(e.target.value, 10) || 0 }))
        })) : null,
        pluginDraft.type === 'service' ? h('div', null, h(Input, {
          value: pluginDraft.urlPattern, placeholder: t('从 stdout 每行里提取服务地址的正则'),
          onChange: e => setPluginDraft(d => ({ ...d, urlPattern: e.target.value }))
        })) : null,
        pluginDraft.type === 'tool' ? h('div', null, h(Input, {
          value: pluginDraft.toolName, placeholder: t('工具名，例如 Echo'),
          onChange: e => setPluginDraft(d => ({ ...d, toolName: e.target.value }))
        })) : null,
        pluginDraft.type === 'tool' ? h('div', null, h(Input, {
          value: pluginDraft.toolDescription, placeholder: t('给模型看的工具说明'),
          onChange: e => setPluginDraft(d => ({ ...d, toolDescription: e.target.value }))
        })) : null,
        pluginDraft.type === 'tool' ? h('div', null, h(Input, {
          value: pluginDraft.toolParams, placeholder: t('参数提示，例如 text: string（要回显的文本）'),
          onChange: e => setPluginDraft(d => ({ ...d, toolParams: e.target.value }))
        })) : null,
        pluginDraft.type === 'tool' ? h('label', { style: { display: 'flex', alignItems: 'center', gap: 6 } },
          h('input', {
            type: 'checkbox', checked: !!pluginDraft.toolReadOnly,
            onChange: e => setPluginDraft(d => ({ ...d, toolReadOnly: e.target.checked }))
          }), t('只读工具')) : null,
        pluginDraft.directory
          ? h(Muted, null, tf('清单声明了 {n} 个模型，这里不改 models 与工具/MCP 字段。', { n: pluginDraft.models || 0 })) : null) : null),
    h(Modal, {
      open: extensionDraft != null,
      title: extensionDraft?.directory
        ? t(extensionDraft.kind === 'hook' ? '编辑挂钩' : '编辑 MCP 服务端')
        : t(extensionDraft?.kind === 'hook' ? '新建挂钩' : '新建 MCP 服务端'),
      okText: t('保存'), cancelText: t('取消'), width: 560,
      onOk: saveExtension, onCancel: () => setExtensionDraft(null)
    },
      extensionDraft ? h('div', { style: { display: 'grid', gap: 10, paddingTop: 8 } },
        h(Muted, null, extensionDraft.directory
          || (extensionDraft.kind === 'hook' ? '%APPDATA%\\OpenLoop\\hooks' : '%APPDATA%\\OpenLoop\\mcp')),
        h(Input, {
          value: extensionDraft.id, disabled: !!extensionDraft.directory,
          placeholder: t('id（也是目录名），例如 puppet-mcp'),
          onChange: e => setExtensionDraft(d => ({ ...d, id: e.target.value }))
        }),
        h(Input, {
          value: extensionDraft.name || '', placeholder: t('显示名称，留空用 id'),
          onChange: e => setExtensionDraft(d => ({ ...d, name: e.target.value }))
        }),
        extensionDraft.kind === 'hook' ? null : h(Input, {
          value: extensionDraft.url || '',
          placeholder: t('Streamable HTTP 地址，例如 http://127.0.0.1:19190/mcp（与命令二选一）'),
          onChange: e => setExtensionDraft(d => ({ ...d, url: e.target.value }))
        }),
        h(Input, {
          value: extensionDraft.command || '',
          placeholder: extensionDraft.kind === 'hook'
            ? t('要跑的挂钩程序，例如 node')
            : t('stdio 启动命令（与地址二选一），例如 node'),
          onChange: e => setExtensionDraft(d => ({ ...d, command: e.target.value }))
        }),
        h(Input, {
          value: (extensionDraft.args || []).join(' '),
          placeholder: t('参数，空格分隔'),
          onChange: e => setExtensionDraft(d => ({
            ...d, args: e.target.value.split(/\s+/).filter(Boolean)
          }))
        }),
        extensionDraft.kind === 'hook' ? null : h(Input, {
          value: extensionDraft.keyEnv || '', placeholder: t('密钥环境变量名，例如 PUPPET_KEY'),
          onChange: e => setExtensionDraft(d => ({ ...d, keyEnv: e.target.value }))
        }),
        extensionDraft.kind === 'hook' ? null : h(Input, {
          value: extensionDraft.keyFile || '', placeholder: t('密钥文件路径，可用 {root} 指本目录'),
          onChange: e => setExtensionDraft(d => ({ ...d, keyFile: e.target.value }))
        }),
        h(Input, {
          value: String(extensionDraft.timeoutMs || ''),
          placeholder: t('超时（毫秒）'),
          onChange: e => setExtensionDraft(d => ({ ...d, timeoutMs: parseInt(e.target.value, 10) || 0 }))
        })) : null),
    h(Modal, {
      open: channelDraft != null,
      title: channelDraft?.kind === 'acp' ? t('外部 ACP agent 条目') : t('OpenCode 通道配置'),
      okText: t('保存'), cancelText: t('取消'), width: 560,
      onOk: saveChannel, onCancel: () => setChannelDraft(null)
    },
      channelDraft?.kind === 'openCode'
        ? h('div', { style: { display: 'grid', gap: 10, paddingTop: 8 } },
          h(Muted, null, t('三项都可留空：空着走默认发现链。只对内置 OpenCode 通道（含 OpenCode 任务）生效，通常无需修改。')),
          h(Input, {
            value: channelDraft.url, placeholder: t('兼容端点：http://127.0.0.1:4873（留空 = 按发现链找 service.json）'),
            onChange: e => setChannelDraft(d => ({ ...d, url: e.target.value }))
          }),
          h(Input.Password, {
            value: channelDraft.password,
            placeholder: channelDraft.hasPassword ? t('已保存（留空表示不改）') : t('Basic 密码（可留空；DPAPI 保护保存）'),
            onChange: e => setChannelDraft(d => ({ ...d, password: e.target.value }))
          }),
          channelDraft.hasPassword ? h('label', { style: { display: 'flex', alignItems: 'center', gap: 6, fontSize: 13 } },
            h('input', {
              type: 'checkbox', checked: !!channelDraft.clearPassword,
              onChange: e => setChannelDraft(d => ({ ...d, clearPassword: e.target.checked }))
            }),
            t('清除已保存的密码')) : null,
          h(Input, {
            value: channelDraft.discoveryFile, placeholder: t('发现文件：留空 = 默认发现链（~/.local/state/opencode/service.json 等）'),
            onChange: e => setChannelDraft(d => ({ ...d, discoveryFile: e.target.value }))
          }))
        : channelDraft?.kind === 'acp'
          ? h('div', { style: { display: 'grid', gap: 10, paddingTop: 8 } },
            h(Muted, null, t('每行一条：name | command args | modelPrefix（前缀可省，缺省 <name>/；参数含空格用双引号包住；# 开头为注释）。留空 = 沿用旧 dsh 配置折算的默认条目，通常无需修改。')),
            h(Input.TextArea, {
              value: channelDraft.acpAgents, rows: 8,
              onChange: e => setChannelDraft(d => ({ ...d, acpAgents: e.target.value }))
            }))
          : null),
    h(Modal, {
      open: propsModel != null, title: t('模型属性'), okText: t('确定'), cancelText: t('取消'),
      onOk: applyProps, onCancel: () => setPropsModel(null), width: 420
    },
      h('div', { style: { display: 'grid', gap: 10, paddingTop: 8 } },
        h(Muted, null, propsModel),
        h(Input, {
          value: propsDraft.name, placeholder: t('显示名称（留空沿用模型 id）'),
          onChange: e => setPropsDraft(p => ({ ...p, name: e.target.value }))
        }),
        h(Input, {
          value: String(propsDraft.contextLimit || ''), placeholder: t('上下文上限（token，0 表示自动）'),
          onChange: e => setPropsDraft(p => ({ ...p, contextLimit: parseInt(e.target.value, 10) || 0 }))
        }),
        h(Input, {
          value: String(propsDraft.callsPerMinute || ''), placeholder: t('调用频率限制（次/分，0 表示不限制）'),
          onChange: e => setPropsDraft(p => ({ ...p, callsPerMinute: parseInt(e.target.value, 10) || 0 }))
        }),
        h('div', { style: { display: 'flex', alignItems: 'center', gap: 8 } },
          h('span', { style: { fontSize: 13, color: 'var(--ol-text)', flex: 'none' } }, t('模型类型')),
          h(Select, {
            value: propsDraft.type || '', style: { flex: 1 },
            onChange: v => setPropsDraft(p => ({ ...p, type: v || '' })),
            options: [
              { value: '', label: t('自动（探测）') },
              { value: 'chat', label: t('文本对话') },
              { value: 'decision', label: t('决策模型') }
            ]
          })))));
}

function App() {
  const [caps, setCaps] = useState(null);
  const [models, setModels] = useState([]);
  const [images, setImages] = useState([]);
  const [imageProfiles, setImageProfiles] = useState([]);
  const [imageProfile, setImageProfile] = useState('');
  const changeImageProfile = useCallback(v => {
    setImageProfile(v);
    post('/api/image-profile', { profile: v }).catch(() => {});
  }, []);
  const [recent, setRecent] = useState([]);
  const [sessions, setSessions] = useState([]);
  const [loopSessions, setLoopSessions] = useState([]);
  const [puppetSessions, setPuppetSessions] = useState([]);
  const [tabs, setTabs] = useState(() => {
    try { return JSON.parse(localStorage.getItem('openloop.tabs') || '[]'); } catch { return []; }
  });
  // 表格视图 / 平铺视图是标签栏里的独立页（与 WinForms 同一入口：会话页右键 → 平铺视图 / 表格视图）。
  // 不进 openloop.tabs：那两个是派生视图，刷新后按当前标签栏重建；平铺方块草稿按会话键存在这里。
  const [gridOpen, setGridOpen] = useState(false);
  const [tiledOpen, setTiledOpen] = useState(false);
  const [lineageOpen, setLineageOpen] = useState(false);
  // Loop 页（Harness）与 WinForms 一样由菜单「Loop 会话」打开，不常驻标签栏
  const [loopOpen, setLoopOpen] = useState(false);
  const drafts = useRef({});
  const [activeKey, setActiveKey] = useState('overview');
  const [snapshot, setSnapshot] = useState(null);
  const [project, setProject] = useState(null);
  const [shot, setShot] = useState(localStorage.getItem('openloop.shot') === '1');
  // 语言：setLang 只为了让整棵树用新的 LANG 重渲染
  const [, setLang] = useState('zh');
  const pickLanguage = value => setLang(applyLanguage(value));
  const [langNow, setLangNow] = useState('');
  const [themeNow, setThemeNow] = useState('light');
  // 主菜单「主题 / 语言」二级菜单（与 WinForms BuildMainMenu 同一组）：写设置后再改界面
  const pickTheme = async value => {
    if (value === themeNow) return message.info(t('当前已是该主题。'));
    try {
      await post('/api/settings', { theme: value });
      setThemeNow(value);
      message.info(t('主题在重启 OpenLoop 后生效'));
    } catch (e) { message.error(t('设置失败：') + e.message); }
  };
  const pickLanguageSetting = async value => {
    try {
      await post('/api/settings', { language: value });
      pickLanguage(value);
      setLangNow(value);
    } catch (e) { message.error(t('设置失败：') + e.message); }
  };
  const [newOpen, setNewOpen] = useState(false);
  const [aboutOpen, setAboutOpen] = useState(false);
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [notifOpen, setNotifOpen] = useState(false);
  const [notifVersion, setNotifVersion] = useState(0);
  const [ledgerOpen, setLedgerOpen] = useState(false);
  const [ledgerWorkspace, setLedgerWorkspace] = useState('');
  const [ledgerTab, setLedgerTab] = useState('unknown');
  const openLedger = (ws, tab) => {
    setLedgerWorkspace((ws || caps?.workspace || project || '').trim());
    setLedgerTab(tab || 'unknown');
    setLedgerOpen(true);
  };
  const [newWorkspace, setNewWorkspace] = useState('');
  const [newModel, setNewModel] = useState('');
  const [newEffort, setNewEffort] = useState('');
  const [newFreeOnly, setNewFreeOnly] = useState(true);
  const [status, setStatus] = useState('');

  const stateRef = useRef({ activeKey, snapshot, sessions, loopSessions, shot, tabs });
  useEffect(() => { stateRef.current = { activeKey, snapshot, sessions, loopSessions, shot, tabs }; });
  useEffect(() => { localStorage.setItem('openloop.tabs', JSON.stringify(tabs)); }, [tabs]);

  // 本地限流拦下请求（throttleSeq 每次 +1）：弹一次通知，让用户知道限流在生效、可在设置里关掉。
  // 换会话时先对齐序号：打开一个早先被限流过的会话不该立刻弹通知。
  const throttleSeq = useRef(0);
  const throttlePrimed = useRef(false);
  useEffect(() => { throttlePrimed.current = false; throttleSeq.current = 0; }, [activeKey]);
  const noteThrottle = next => {
    const seq = next?.throttleSeq || 0;
    if (!throttlePrimed.current) { throttlePrimed.current = true; throttleSeq.current = seq; return; }
    if (seq <= throttleSeq.current) return;
    throttleSeq.current = seq;
    message.warning(tf('限流生效：{model} 每分钟最多 {n} 次，本次为此等待了 {s} 秒。不需要限流可在设置 → 模型属性里把「调用频率」改成 0。', {
      model: next.throttleModel || '', n: next.throttlePerMinute || 0,
      s: Math.max(0.1, Math.round((next.throttleWaitedMs || 0) / 100) / 10)
    }), 8);
  };

  // 宿主登记了一条安全审查告知（中低等级结论，securityNoticeSeq 每次 +1）：弹一次通知并留档。
  // 与限流同一口径：换会话时先对齐序号，打开一个早存过结论的会话不该立刻弹。
  const securitySeq = useRef(0);
  const securityPrimed = useRef(false);
  useEffect(() => { securityPrimed.current = false; securitySeq.current = 0; }, [activeKey]);
  const noteSecurity = next => {
    const seq = next?.securityNoticeSeq || 0;
    if (!securityPrimed.current) { securityPrimed.current = true; securitySeq.current = seq; return; }
    if (seq <= securitySeq.current) return;
    securitySeq.current = seq;
    if (!next?.securityNotice) return;
    notify('warning', next.securityNotice, { id: next.id || '', title: next.title || next.id || '' }, 10);
  };

  // 探索护栏的是/否确认也要进通知记录（带会话标题，与 WinForms 同一口径）：闪过去之后还能查到是哪个会话在问
  const asksSeen = useRef(new Set());
  const noteAsk = next => {
    const origin = { id: next?.id || '', title: next?.title || next?.id || '' };
    (next?.prompts || []).forEach(p => {
      const key = origin.id + ':' + p.id;
      if (p.kind !== 'continue' || asksSeen.current.has(key)) return;
      asksSeen.current.add(key);
      notify('warning', p.text || t('继续执行？'), origin, 10);
    });
  };

  // Loop 会话与 Worker 会话同屏但不同端点：标签键带 loop: 前缀，运行态在 I（LoopSessionHost）
  const loopActive = activeKey.startsWith('loop:');
  // Puppet 留言板会话是独立页签（与 WinForms 的 PuppetView 页同一形态），没有会话快照要轮询
  const puppetActive = activeKey.startsWith('puppet:');
  const specialView = activeKey === 'overview' || activeKey === 'loop' || activeKey === 'grid' || activeKey === 'tiled' || activeKey === 'lineage' || puppetActive;
  const activeId = specialView ? null : (loopActive ? activeKey.slice(5) : activeKey);
  const activeBase = loopActive ? '/api/loop/sessions' : '/api/sessions';

  // ---------------- 「改进此页」：两段式控件拾取（对齐 WinForms MainForm.BeginImprovePick / ImprovePick） ----------------
  const [picking, setPicking] = useState(false);

  // 当前页的界面对象描述：与 WinForms 的 ImproveTarget 同字段（页面名 / 归属 / 控件树路径）
  const improvePage = () => {
    const title = (snapshot?.title || activeId || '').trim();
    if (activeId) {
      return {
        kind: '页', name: title || activeId, owner: 'Web 壳',
        path: 'App → Tabs[' + activeKey + '] 会话页（' + (loopActive ? 'Loop' : 'Worker') + '）'
      };
    }
    const label = activeKey === 'loop' ? 'Harness' : activeKey === 'grid' ? t('表格视图')
      : activeKey === 'tiled' ? t('平铺视图') : activeKey === 'lineage' ? t('关系视图') : t('会话');
    return { kind: '页', name: label, owner: 'Web 壳', path: 'App → Tabs[' + activeKey + '] ' + label + '页' };
  };

  // 落定（或整页）：与 WinForms 的 OpenImproveSession 同一语义——另起一个改进 Loop 会话，
  // 提示以「滞后宿主提示」落进它的历史（defer 不触发模型轮，用户选好模型发第一条消息时 agent 才读到）。
  // 不往当前 Worker 会话里塞：Worker 侧没有 defer 通道，且改进会话的工作区恒为 OpenLoop 自身。
  const postDeferredImprove = async (page, note) => {
    const text = improvePrompt(page, note);
    try {
      const created = await post('/api/loop/sessions', {
        // 不带 workspace：改进会话建在 OpenLoop 自身工作区（LoopApiHandler.LoopWorkspaceOf 的兜底），
        // 与 WinForms 的 LoopScope.SessionWorkspace 同一口径；带上当前 Worker 工作区就把账本记错了地方。
        model: ''
      });
      const id = created?.id || '';
      if (!id) throw new Error(t('没有可用的会话'));
      await post('/api/loop/sessions/' + encodeURIComponent(id) + '/defer', { text, tag: 'host' });
      await openSession(id, 'loop');
      message.success(t('已起改进会话，接下来描述你的意见即可'));
    } catch (e) { message.error(t('改进此页失败：') + e.message); }
  };

  // 顶栏「改进此页」：没在拾取 → 进入拾取模式；已在拾取 → 放弃拾取、改进整个页面
  const startImprove = () => {
    if (ImprovePick.live) {
      const page = ImprovePick.wholePage() || improvePage();
      postDeferredImprove(page, '');
      return;
    }
    ImprovePick.enter(improvePage(), (picked, note) => postDeferredImprove(picked, note), () => setPicking(false));
    setPicking(true);
  };
  const startImproveFrom = target => {
    ImprovePick.enter(target,
      (picked, note) => { setPicking(false); postDeferredImprove(picked, note); },
      () => setPicking(false));
    setPicking(true);
  };


  // 表格视图与平铺视图的数据：行 = 标签栏上还开着的会话（与 WinForms 的 IsOpenOnTabStrip 同一口径）。
  // 服务商与 WinForms 的 ProviderOf 同源：先看模型目录给的归属，再看 opencode/<模型>@<提供商> 后缀。
  const providerByModel = useMemo(() => {
    const map = new Map();
    for (const m of models || []) if (m.provider) map.set(m.id, m.provider);
    return map;
  }, [models]);
  const providerFor = id => {
    if (!id) return '';
    const known = providerByModel.get(id);
    if (known) return known;
    const at = id.lastIndexOf('@');
    if (at > 0) return id.slice(at + 1);
    const slash = id.indexOf('/');
    return slash > 0 ? id.slice(0, slash) : '';
  };
  const openRows = useMemo(() => {
    // 协作主控 = 别的协作会话把它记成父会话（与 SessionGrid 的 Relation 同一条可见信息）
    const masters = new Set();
    for (const s of [...(sessions || []), ...(loopSessions || [])]) if (s?.parent) masters.add(s.parent);
    const out = [];
    for (const key of tabs) {
      const loop = key.startsWith('loop:');
      const id = loop ? key.slice(5) : key;
      const s = (loop ? (loopSessions || []) : (sessions || [])).find(x => x.id === id);
      if (!s) continue;
      const state = s.state || 'idle';
      out.push({
        key, id, loop, series: loop ? 'loop' : 'worker',
        title: s.title || id, workspace: s.workspace || '',
        state, sleeping: !!s.sleeping, waiting: s.waiting || 0, collabWaiting: s.collabWaiting || 0,
        steps: s.steps || 0, contextTokens: s.contextTokens, contextLimit: s.contextLimit || 0,
        lastActiveAt: s.lastActiveAt || '',
        model: s.model || '', provider: providerFor(s.model || ''),
        purpose: s.purpose || '', mode: s.mode || '',
        failed: state === 'interrupted', pinned: false,
        relation: masters.has(id) ? t('协作主控') : (s.parent ? t('协作参与') + ' ' + s.parent : ''),
        stateKey: s.sleeping ? 'sleep'
          : state === 'running' ? 'run' : state === 'waiting' ? 'wait'
            : state === 'interrupted' ? 'fail' : state === 'done' ? 'done' : 'idle'
      });
    }
    return out;
  }, [tabs, sessions, loopSessions, providerByModel]);

  const [wideMode, setWideMode] = useState(false);
  const [markdownEnabled, setMarkdownEnabled] = useState(true);
  const applySettings = s => {
    pickLanguage(s?.language);
    setLangNow(s?.language || '');
    const themeValue = ['light', 'dark', 'grayblue'].includes(s?.theme) ? s.theme : 'light';
    document.documentElement.dataset.theme = themeValue;
    setThemeNow(themeValue);
    setWideMode(!!s?.wideMode);
    setMarkdownEnabled(s?.markdownEnabled !== false);
    THINK_OPEN = !!s?.thinkingExpandedByDefault;
    THINK_STATE.clear();   // 设置变了就以新默认重排：手动点开过的轮次也回到新默认
  };
  useEffect(() => {
    api('/api/settings').then(s => applySettings(s)).catch(() => { /* 设置还没就绪就按系统的来 */ });
  }, []);

  const reloadSessions = async () => {
    try { setSessions(await api('/api/sessions') || []); } catch { /* A 未就绪 */ }
  };

  useEffect(() => {
    (async () => {
      try {
        const c = await api('/api/capabilities');
        setCaps(c);
        if (!c.worker) setActiveKey('loop');
        else {
          try {
            const m = await api('/api/models' + (c.workspace ? '?ws=' + encodeURIComponent(c.workspace) : ''));
            setModels(m?.models || []);
            setImages(m?.images || []);
            setImageProfiles(m?.imageProfiles || []);
            setImageProfile(m?.imageProfile || '');
            setRecent(m?.recent || []);
          } catch { /* 模型目录可能未就绪 */ }
        }
      } catch (e) { setStatus(t('拿不到能力位：') + e.message); }
    })();
  }, []);

  const reloadModels = async () => {
    try {
      const m = await api('/api/models' + (caps?.workspace ? '?ws=' + encodeURIComponent(caps.workspace) : ''));
      setModels(m?.models || []);
      setImages(m?.images || []);
      setImageProfiles(m?.imageProfiles || []);
      setImageProfile(m?.imageProfile || '');
      setRecent(m?.recent || []);
    } catch { /* 目录重拉失败不挡操作 */ }
  };

  usePoll(async () => {
    try {
      const rows = await api('/api/sessions');
      setSessions(rows || []); (rows || []).forEach(noteAsk);
    } catch { /* 忽略瞬时失败 */ }
  }, 3000, !!caps?.worker);

  // Loop 会话列表：I 的 /api/loop/sessions（经 A 的代理，网页从哪个端口打开都能用）
  usePoll(async () => {
    try {
      const rows = await api('/api/loop/sessions');
      setLoopSessions(rows || []); (rows || []).forEach(noteAsk);
    } catch { /* I 未就绪 */ }
  }, 3000, !!caps?.loop);

  // Puppet 聊天室（按工作区 = 一个聊天室 = 一个 Tab）：只在左侧选中 [Puppet] 时拉
  usePoll(async () => {
    try { setPuppetSessions(await api('/api/puppet/rooms') || []); }
    catch { /* 壳未就绪 */ }
  }, 3000, !!caps && project === PUPPET_TAG);

  const openSession = async (id, role = 'worker') => {
    if (!id) return;
    const key = role === 'loop' ? 'loop:' + id : id;
    const base = role === 'loop' ? '/api/loop/sessions' : '/api/sessions';
    const list = role === 'loop' ? loopSessions : sessions;
    setTabs(prev => prev.includes(key) ? prev : [...prev, key]);
    setActiveKey(key);
    let data = null;
    const row = list.find(s => s.id === id);
    if (!row || row.live !== false) {
      try { data = await api(base + '/' + id); } catch { /* 只有索引里的历史会话 */ }
    }
    if (!data) {
      data = await post(base, { id, workspace: row?.workspace || '', model: row?.model || '' });
    }
    setSnapshot(data);
    localStorage.setItem('openloop.session', id);
    if (data?.workspace) localStorage.setItem('openloop.workspace', data.workspace);
  };

  // 标签键 → 打开那条会话（表格视图 / 平铺方块共用同一入口）
  const openKey = key => openSession(key.startsWith('loop:') ? key.slice(5) : key,
    key.startsWith('loop:') ? 'loop' : 'worker');

  // 打开 Puppet 聊天室页（左侧 [Puppet] 列表点一行）：key = 'puppet:' + 工作区（一个工作区一个聊天室一个 Tab）
  const openPuppet = (host, workspace) => {
    const key = 'puppet:' + (workspace || '');
    setTabs(prev => prev.includes(key) ? prev : [...prev, key]);
    setActiveKey(key);
  };

  // [Loop] 页的新建会话：与 WinForms 同口径，工作区恒为 OpenLoop 自身（不拿哨兵当工作区）
  const newLoopSession = async () => {
    try {
      const created = await post('/api/loop/sessions', {});
      if (!created?.id) return message.error(t('新建会话失败'));
      await openSession(created.id, 'loop');
    } catch (e) { message.error(t('新建会话失败：') + e.message); }
  };

  // 正文里的会话 id 链接（A-/I-）与 @标题：mdRenderSegments 派发事件，这里调 openSession。
  // 链接里是留言板 id（带 A-/I- 前缀），新会话 id 本身也带前缀、老会话是裸 id：先按列表对一遍。
  useEffect(() => {
    const onOpen = e => {
      const id = e?.detail?.id;
      if (!id) return;
      const role = /^I-/i.test(id) ? 'loop' : 'worker';
      const list = (role === 'loop' ? loopSessions : sessions) || [];
      const hit = list.find(s => s.id === id)
        || list.find(s => normalizeBoardId(role === 'loop' ? 'I' : 'A', s.id) === id);
      openSession(hit ? hit.id : id.replace(/^[AI]-/i, ''), role);
    };
    window.addEventListener('ol-open-session', onOpen);
    return () => window.removeEventListener('ol-open-session', onOpen);
  }, [sessions, loopSessions]);

  // 关掉一个标签页（平铺方块右上角 ✕ 与标签页 ✕ 同一语义：只摘页面，不删会话）。
  // 平铺页里只剩一个方块时解散它（与 TiledView 的 Dissolved 同一口径：单方块平铺页没有意义）。
  const closeTab = key => {
    const next = tabs.filter(t => t !== key);
    setTabs(next);
    // 解散平铺页的判据是「还会剩几个方块」，不是 tabs 数组长度：tabs 里可能还留着已不在会话列表里的旧 id，
    // 按 next.length 数会让只剩 1 个方块时平铺页赖着不走（与 TiledView.Dissolved 的「方块数 ≤ 1」对齐）。
    const openKeys = new Set([...(sessions || []), ...(loopSessions || [])].map(s => s.id));
    const nextBlocks = next.filter(t => openKeys.has(t.startsWith('loop:') ? t.slice(5) : t)).length;
    if (tiledOpen && nextBlocks <= 1) {
      setTiledOpen(false);
      if (activeKey === 'tiled') setActiveKey('overview');
    }
    if (activeKey === key) { setActiveKey('overview'); setSnapshot(null); }
  };

  // 表格视图的两个行内动作：停止当前轮 / 打开会话工作区（与 WinForms 的 SessionGrid 操作列同源）
  const stopRow = async row => {
    try { await post((row.loop ? '/api/loop/sessions' : '/api/sessions') + '/' + row.id + '/stop'); }
    catch (e) { message.error(t('失败：') + e.message); }
  };
  const openWorkspaceRow = async row => {
    try { await post((row.loop ? '/api/loop/sessions' : '/api/sessions') + '/' + row.id + '/open-workspace'); }
    catch (e) { message.error(t('失败：') + e.message); }
  };

  // Bot 形态（docs/DESIGN-BOT-MODE.md §5.4）：只有一个会话，不显示会话列表与标签栏。
  // 直接渲染第一条（Bot 会话），历史由桌面壳的 /tcf bot 提供，Web 侧不放派生入口。
  const botMode = !!caps?.bot;
  const botSession = botMode
    ? sessions.find(s => s.workspace === (caps?.botWorkspace || s.workspace)) || sessions[0]
    : null;

  useEffect(() => {
    if (!botMode || !botSession?.id || snapshot?.id === botSession.id) return;
    // Bot 单会话页：进来就把那一条的完整快照拉下来（不走 tabs / activeKey）
    let alive = true;
    (async () => {
      try {
        const data = await api('/api/sessions/' + encodeURIComponent(botSession.id));
        if (alive && data) setSnapshot(data);
      } catch { /* 稍后轮询会补上 */ }
    })();
    return () => { alive = false; };
  }, [botMode, botSession?.id, snapshot?.id]);

  usePoll(async () => {
    const base = activeBase;
    try {
      // 带版本号：没变就 304，省掉整份轮次正文的序列化与传输（与 WinForms 同一口径）
      const since = stateRef.current.snapshot?.revision;
      const r = await apiSince(base + '/' + activeId, since);
      if (r.changed && r.data) { setSnapshot(r.data); noteThrottle(r.data); noteSecurity(r.data); noteAsk(r.data); }
    } catch {
      // 只有「索引里有、宿主里没有」才从磁盘恢复；会话被删掉就别再 POST 把他救回来
      const row = (base === '/api/loop/sessions' ? stateRef.current.loopSessions : stateRef.current.sessions)
        .find(s => s.id === activeId);
      if (!row) {
        setSnapshot(null);
        setTabs(prev => prev.filter(t => t !== activeKey));
        setActiveKey('overview');
        setStatus(t('会话已删除：') + activeId);
        return;
      }
      if (row.live !== false) return;
      try {
        const again = await post(base, { id: activeId, workspace: row.workspace || '', model: row.model || '' });
        if (again) { setSnapshot(again); setStatus(t('已重连 ') + activeId); }
      } catch (e) { setStatus(t('会话读取失败：') + e.message); }
    }
  }, 800, !!activeId, [activeId, activeBase, activeKey]);

  // Ctrl+1/2/3：切到表格/关系/平铺视图（已有该页则激活，没有则打开；与 MainForm.ProcessCmdKey 同一组，输入框里也生效）。
  useEffect(() => {
    if (botMode || !caps?.worker) return;
    const onKey = e => {
      if (!e.ctrlKey || e.metaKey || e.altKey || e.shiftKey || e.repeat) return;
      if (e.key === '1') {
        e.preventDefault();
        setGridOpen(true);
        setActiveKey('grid');
      } else if (e.key === '2') {
        e.preventDefault();
        setLineageOpen(true);
        setActiveKey('lineage');
      } else if (e.key === '3') {
        e.preventDefault();
        setTiledOpen(true);
        setActiveKey('tiled');
      } else if (e.key === '`' || e.code === 'Backquote') {
        e.preventDefault();
        setActiveKey('overview');
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [botMode, caps]);

  useEffect(() => {
    let alive = true;
    // 页面状态每秒上报一次：内容没变就别发（指纹去重），页面在后台时降到 5 秒一次。
    // 这只是给 Puppet 的观测挂钩，不是业务数据，少发几拍不影响任何流程。
    let lastState = '';
    const tick = async () => {
      const s = stateRef.current;
      const body = {
        url: location.href,
        tab: s.activeKey,
        sessionId: s.activeKey === 'overview' || s.activeKey === 'loop' ? ''
          : (s.activeKey.startsWith('loop:') ? s.activeKey.slice(5) : s.activeKey),
        sessionCount: s.sessions.length + s.loopSessions.length,
        sessionState: s.snapshot?.state || '',
        prompts: (s.snapshot?.prompts || []).length,
        pending: (s.snapshot?.pending || []).length,
        width: window.innerWidth,
        height: window.innerHeight,
        dpr: window.devicePixelRatio || 1,
        captureEnabled: s.shot
      };
      const fingerprint = JSON.stringify(body);
      if (fingerprint !== lastState || s.shot) {
        lastState = fingerprint;
        try { await post('/api/puppet/state', body); } catch { /* 旧宿主没有挂钩 */ }
      }
      if (s.shot) {
        try {
          const pending = await api('/api/puppet/pending');
          if (pending) await post('/api/puppet/shot', { id: pending.id, png: await capturePage(pending) });
        } catch (e) { setStatus(t('Puppet 截图失败：') + e.message); }
      }
      if (alive) setTimeout(tick, document.hidden ? 5000 : 1000);
    };
    tick();
    return () => { alive = false; };
  }, []);

  const deleteSession = async (id, role = 'worker') => {
    const key = role === 'loop' ? 'loop:' + id : id;
    const base = role === 'loop' ? '/api/loop/sessions' : '/api/sessions';
    try {
      await api(base + '/' + id, { method: 'DELETE' });
      setTabs(prev => prev.filter(t => t !== key));
      if (activeKey === key) { setActiveKey('overview'); setSnapshot(null); }
      if (role === 'loop') setLoopSessions(prev => prev.filter(s => s.id !== id));
      else await reloadSessions();
      message.success(t('已删除会话 ') + id);
    } catch (e) { message.error(t('删除失败：') + e.message); }
  };

  const createSession = async () => {
    if (!newWorkspace.trim()) return message.warning(t('先填工作目录'));
    try {
      const created = await post('/api/sessions', { workspace: newWorkspace.trim(), model: newModel.trim(), effort: newEffort });
      setNewOpen(false);
      setNewModel('');
      setNewEffort('');
      await reloadSessions();
      await openSession(created.id);
    } catch (e) { message.error(t('新建失败：') + e.message); }
  };

  // 主菜单：与 WinForms BuildMainMenu 逐项对齐（顺序、分组、二级单选打勾）。
  // 「在浏览器打开 / 复制 Web 地址 / 退出」只属于桌面壳，Web 版没有对应物，不摆无效入口。
  const check = (label, on) => h('span', null, label,
    on ? h('span', { style: { marginLeft: 8, color: 'var(--ol-accent)' } }, '✓') : null);
  const mi = (name, color) => h(Icon, { name, size: 15, color: color || 'var(--ol-text)' });
  const items = [
    // Bot 形态只有一个会话：新建/会话列表/Loop 会话置灰而不隐藏（与 WinForms BuildMainMenu 的 Enabled = !BotMode 同口径）
    ...(caps?.worker ? [
      { key: 'new', icon: mi('plus'), label: t('新建会话…'), disabled: botMode },
      { key: 'list', icon: mi('list'), label: t('会话列表'), disabled: botMode }
    ] : []),
    { key: 'notifications', icon: mi('bell'), label: t('通知记录') },
    { type: 'divider' },
    { key: 'loop', icon: mi('loop'), label: t('Loop 会话'), disabled: botMode },
    { type: 'divider' },
    { key: 'theme', icon: mi('theme'), label: t('主题'), children: [
      { key: 'theme-light', label: check(t('浅色'), themeNow === 'light') },
      { key: 'theme-dark', label: check(t('深色'), themeNow === 'dark') },
      { key: 'theme-grayblue', label: check(t('灰蓝'), themeNow === 'grayblue') }
    ] },
    { key: 'language', icon: mi('language'), label: t('语言'), children: [
      { key: 'lang-auto', label: check(t('跟随系统'), !langNow) },
      { key: 'lang-zh', label: check(t('中文'), langNow === 'zh') },
      { key: 'lang-en', label: check('English', langNow === 'en') }
    ] },
    { type: 'divider' },
    { key: 'settings', icon: mi('settings'), label: t('设置…') },
    { key: 'improve', icon: mi('improve'), label: t('改进此页') },
    { type: 'divider' },
    { key: 'about', icon: mi('info', 'var(--ol-muted)'), label: t('关于') }
  ];

  const menu = {
    items,
    onClick: ({ key }) => {
      if (key === 'new') {
        if (project === LOOP_TAG) { newLoopSession(); return; }
        setNewWorkspace(project && project !== PUPPET_TAG ? project : (caps?.workspace || ''));
        setNewOpen(true);
      } else if (key === 'list') setActiveKey('overview');
      else if (key === 'notifications') setNotifOpen(true);
      else if (key === 'loop') { setLoopOpen(true); setActiveKey('loop'); }
      else if (key.startsWith('theme-')) pickTheme(key.slice(6));
      else if (key === 'lang-auto') pickLanguageSetting('');
      else if (key === 'lang-zh') pickLanguageSetting('zh');
      else if (key === 'lang-en') pickLanguageSetting('en');
      else if (key === 'settings') setSettingsOpen(true);
      else if (key === 'improve') startImprove();
      else if (key === 'about') setAboutOpen(true);
    }
  };

  // 标签栏右键（与 WinForms 壳同一组动作，同一套分组）：活动 = 正在跑的会话
  // 一级只有「打开」「关闭」两组，二级去掉开/关字样；会话页（全局页）另给平铺/表格视图，
  // 会话页签在已有平铺页时给「加入平铺视图」（与 MainForm.OnTabMouseUp 同一套）。
  const isRunningTab = key => {
    const loop = key.startsWith('loop:');
    const id = loop ? key.slice(5) : key;
    const row = (loop ? loopSessions : sessions).find(s => s.id === id);
    return (snapshot && snapshot.id === id && activeKey === key ? snapshot.state : row?.state) === 'running';
  };
  const onTabMenu = key => {
    if (key === 'tile' || key === 'addtile') { setTiledOpen(true); setActiveKey('tiled'); return; }
    if (key === 'grid') { setGridOpen(true); setActiveKey('grid'); return; }
    if (key === 'lineage') { setLineageOpen(true); setActiveKey('lineage'); return; }
    if (key === 'openactive') {
      const running = [
        ...sessions.filter(s => s.state === 'running').map(s => s.id),
        ...loopSessions.filter(s => s.state === 'running').map(s => 'loop:' + s.id)
      ];
      if (running.length === 0) return message.info(t('没有运行中的会话'));
      setTabs(prev => {
        const next = [...prev];
        running.forEach(id => { if (!next.includes(id)) next.push(id); });
        return next;
      });
    } else if (key === 'recent5') {
      const recent = [
        ...sessions.map(s => ({ key: s.id, at: Date.parse(s.lastActiveAt || '') || 0 })),
        ...loopSessions.map(s => ({ key: 'loop:' + s.id, at: Date.parse(s.lastActiveAt || s.updatedAt || '') || 0 }))
      ].sort((a, b) => b.at - a.at).slice(0, 5).map(x => x.key);
      if (recent.length === 0) return message.info(t('没有会话'));
      setTabs(prev => {
        const next = [...prev];
        recent.forEach(id => { if (!next.includes(id)) next.push(id); });
        return next;
      });
    } else if (key === 'others' || key === 'left' || key === 'right' || key === 'all') {
      const special = ['grid', 'tiled', 'lineage', 'loop'];
      if (key === 'all') {
        setTabs([]);
        setGridOpen(false); setTiledOpen(false); setLineageOpen(false); setLoopOpen(false);
        setActiveKey('overview');
        return;
      }
      if (key === 'others') {
        const keepSession = id && !special.includes(id) && id !== 'overview' ? id : null;
        setTabs(keepSession ? [keepSession] : []);
        if (activeKey !== id && activeKey !== 'overview') {
          if (special.includes(activeKey)) {
            if (activeKey === 'grid') setGridOpen(false);
            if (activeKey === 'tiled') setTiledOpen(false);
            if (activeKey === 'lineage') setLineageOpen(false);
            if (activeKey === 'loop') setLoopOpen(false);
          }
          setActiveKey(keepSession || 'overview');
        }
        return;
      }
      // 左侧/右侧：以当前页在标签顺序中的位置为准；特殊页面不参与标签序列
      const pos = tabs.indexOf(id);
      if (pos < 0) return;
      const drop = key === 'left' ? tabs.slice(0, pos) : tabs.slice(pos + 1);
      setTabs(tabs.filter(t => !drop.includes(t)));
      if (drop.includes(activeKey)) setActiveKey(id);
    } else if (key === 'closenactive') {
      if (sessions.length === 0 && loopSessions.length === 0) return message.warning(t('会话列表还没加载完'));
      const keep = tabs.filter(isRunningTab);
      setTabs(keep);
      if (!keep.includes(activeKey) && !specialView) setActiveKey('overview');
    } else if (key === 'closeworker') {
      const keep = tabs.filter(t => t.startsWith('loop:'));
      setTabs(keep);
      if (!keep.includes(activeKey) && !specialView) setActiveKey('overview');
    } else if (key === 'closeloop') {
      const keep = tabs.filter(t => !t.startsWith('loop:'));
      setTabs(keep);
      if (!keep.includes(activeKey) && !specialView) setActiveKey('overview');
    }
  };
  const tabMenu = id => ({
    items: [
      // 平铺/表格视图：与 WinForms 一样挂在「会话」页（全局页）上，一级项，不进「打开」子菜单
      ...(!id ? [
        // 与 MainForm.OnTabMouseUp 同一组：表格视图 Ctrl+1、平铺视图 Ctrl+3、关系视图 Ctrl+2
        { key: 'grid', label: h('span', null, t('表格视图'), h('span', { style: { marginLeft: 8, fontSize: 12, color: '#999' } }, 'Ctrl+1')) },
        { key: 'tile', label: h('span', null, t('平铺视图'), h('span', { style: { marginLeft: 8, fontSize: 12, color: '#999' } }, 'Ctrl+3')) },
        { key: 'lineage', label: h('span', null, t('关系视图'), h('span', { style: { marginLeft: 8, fontSize: 12, color: '#999' } }, 'Ctrl+2')) },
        { type: 'divider' }
      ] : []),
      // 会话页签：已有平铺页才给「加入平铺视图」（没有平铺页时单会话平铺没有意义）
      ...(id && id !== 'grid' && id !== 'tiled' && tiledOpen
        ? [{ key: 'addtile', label: t('加入平铺视图') }, { type: 'divider' }] : []),
      {
        key: 'open-group', label: t('打开'),
        children: [
          { key: 'openactive', label: t('所有活动会话') },
          { key: 'recent5', label: t('最近5个会话') }
        ]
      },
      {
        key: 'close-group', label: t('关闭'),
        children: [
          ...(id ? [
            { key: 'close', label: t('当前页面') },
            { key: 'others', label: t('其他页面') },
            { key: 'left', label: t('左侧所有页面') },
            { key: 'right', label: t('右侧所有页面') },
            { type: 'divider' }
          ] : []),
          { key: 'closenactive', label: t('所有非活动会话') },
          { type: 'divider' },
          { key: 'closeworker', label: t('所有 Worker 会话') },
          { key: 'closeloop', label: t('所有 Loop 会话') },
          { type: 'divider' },
          { key: 'all', label: t('全部页面') }
        ]
      }
    ],
    onClick: ({ key }) => {
      if (key === 'close' && id) {
        if (id === 'grid') { setGridOpen(false); if (activeKey === 'grid') setActiveKey('overview'); return; }
        if (id === 'tiled') { setTiledOpen(false); if (activeKey === 'tiled') setActiveKey('overview'); return; }
        if (id === 'lineage') { setLineageOpen(false); if (activeKey === 'lineage') setActiveKey('overview'); return; }
        if (id === 'loop') { setLoopOpen(false); if (activeKey === 'loop') setActiveKey('overview'); return; }
        closeTab(id);
        return;
      }
      onTabMenu(key);
    }
  });
  // Antd 的 Dropdown 对 children 用 Children.only：传字符串会让整个 App 挂载失败（F-f85b40a7）。
  // 这里统一兜一层元素，调用点传字符串也不会再炸。
  const tabLabel = (label, id) => h(Dropdown, { trigger: ['contextMenu'], menu: tabMenu(id) },
    React.isValidElement(label) ? label : h('span', null, label));

  const sessionTab = key => {
    if (key.startsWith('puppet:')) {
      const [host, workspace] = key.slice(7).split('|');
      const row = (puppetSessions || []).find(s => (s.workspace || '') === (workspace || ''));
      const title = row?.title || workspace || host || '—';
      const label = 'Puppet · ' + title;
      return {
        key,
        label: tabLabel(h('span', { style: { display: 'inline-flex', alignItems: 'center', maxWidth: 240 } },
          h(Dot, { state: row?.live ? 'running' : 'idle', tip: key }),
          h('span', { style: { overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } }, label)), key)
      };
    }
    const loop = key.startsWith('loop:');
    const id = loop ? key.slice(5) : key;
    const row = (loop ? loopSessions : sessions).find(s => s.id === id);
    const mine = snapshot && snapshot.id === id && activeKey === key;
    const state = (mine ? snapshot.state : row?.state) || 'idle';
    const waiting = (mine ? snapshot.waiting : row?.waiting) || 0;
    const collab = (mine ? snapshot.collabWaiting : row?.collabWaiting) || 0;
    const sleeping = mine ? !!snapshot.sleeping : !!row?.sleeping;
    const purpose = (mine ? snapshot.purpose : row?.purpose) || '';
    const bot = (mine ? snapshot.mode : row?.mode) === 'bot';
    // 后台命令数/协作会话数直接写进标签文字：图标有时看不清（与 WinForms 的「· 后台 N」「· 协作 N」后缀同一套）
    const label = (mine ? (snapshot.title || id) : (row?.title || row?.model || id))
      + (waiting > 0 ? tf(' · 后台 {n}', { n: waiting }) : '')
      + (collab > 0 ? tf(' · 协作 {n}', { n: collab }) : '');
    return {
      key,
      label: tabLabel(h('span', { style: { display: 'inline-flex', alignItems: 'center', maxWidth: 240 } },
        h(Dot, { state, waiting, collab, sleeping, purpose, isLoop: loop, isBot: bot }),
        h('span', { style: { overflow: 'hidden', textOverflow: 'ellipsis', whiteSpace: 'nowrap' } }, label)), key)
    };
  };

  const tabItems = botMode
    ? []
    : caps?.worker
      ? [
          { key: 'overview', label: tabLabel(h('span', { style: { display: 'inline-flex', alignItems: 'center', gap: 6 } },
            h(Icon, { name: 'list', size: 14, color: 'var(--ol-muted)' }), t('会话'))), closable: false },
          // 固定槽位与 MainForm.NormalizeTabOrder 同一顺序：表格/关系/平铺视图固定在最左，其余页签相对顺序不变
          ...(gridOpen ? [{ key: 'grid', label: tabLabel(t('表格视图'), 'grid') }] : []),
          ...(lineageOpen ? [{ key: 'lineage', label: tabLabel(t('关系视图'), 'lineage') }] : []),
          ...(tiledOpen ? [{ key: 'tiled', label: tabLabel(t('平铺视图'), 'tiled') }] : []),
          ...tabs.map(sessionTab)
        ]
      : [];
  if (!botMode && caps?.loop && (loopOpen || !caps?.worker)) tabItems.push({ key: 'loop', label: tabLabel('Harness', 'loop'), closable: !!caps?.worker });

  // @标题 链接的会话标题表（与 WinForms SessionMentionMap 同一来源：Worker 会话 + Loop 会话）
  setMentionSources(sessions, loopSessions);

  let page;
  if (caps == null) page = h('div', { style: { padding: 40, textAlign: 'center' } }, h(Muted, null, status || t('正在连接…')));
  else if (botMode) {
    // Bot 单会话页：直接渲染那一条（没有标签栏、没有会话列表、没有新建/删除）
    page = h(SessionPage, {
      snapshot, models, recent, images, imageProfiles, imageProfile, onImageProfile: changeImageProfile,
      shot, setShot, reloadModels, caps,
      activeId: botSession?.id || '',
      base: '/api/sessions', role: 'worker', wide: wideMode, markdownEnabled,
      onOpenSession: openSession, onOpenLedger: openLedger,
      onModel: (m, e) => botSession?.id && post(`/api/sessions/${botSession.id}/model`, { model: m, effort: e })
    });
  } else if (activeKey === 'overview') {
    page = h(OverviewPage, {
      sessions, loopSessions, puppetSessions, project, setProject,
      onOpen: openSession, onOpenLoop: id => openSession(id, 'loop'), onOpenPuppet: openPuppet,
      onOpenLedger: openLedger,
      onNew: ws => {
        // [Puppet] 页的会话由 agent 自己出现；哨兵不能当工作区传下去
        setNewWorkspace(ws !== undefined ? ws : (project && project !== PUPPET_TAG ? project : (caps?.workspace || '')));
        setNewOpen(true);
      },
      onNewLoop: newLoopSession,
      onDelete: deleteSession,
      onImprove: startImprove, picking,
      onOpenLoopPage: () => { setLoopOpen(true); setActiveKey('loop'); },
      caps
    });
  } else if (activeKey === 'loop') {
    page = h(LoopPage, {
      defaultWorkspace: caps?.workspace || '', shot, setShot,
      sessions: loopSessions, onOpen: id => openSession(id, 'loop'), onNew: newLoopSession, onOpenLedger: openLedger
    });
  } else if (puppetActive) {
    const workspace = activeKey.slice(7);
    page = h(PuppetPage, { host: '', workspace, onOpenSession: openSession });
  } else if (activeKey === 'grid') {
    page = h(GridPage, {
      rows: openRows, onOpen: openKey, onStop: stopRow, onWorkspace: openWorkspaceRow,
      onClose: key => closeTab(key)
    });
  } else if (activeKey === 'tiled') {
    page = h(TiledPage, { rows: openRows, drafts, onClose: closeTab, onOpen: openKey, markdownEnabled });
  } else if (activeKey === 'lineage') {
    // 节点 = 标签栏开着的会话（openRows，与表格/平铺视图同一口径）：关掉标签页的会话立刻从图上消失
    const lineageRows = openRows.map(r => ({
      id: r.id, title: r.title, workspace: r.workspace, loop: r.loop,
      state: r.state, model: r.model, steps: r.steps,
      waiting: r.waiting, collabWaiting: r.collabWaiting, sleeping: r.sleeping,
      failed: r.failed, pinned: r.pinned, kind: r.mode === 'bot' ? 'bot' : '', purpose: r.purpose
    }));
    page = h(RelationView, {
      nodes: lineageRows,
      roleOf: s => (s.loop ? 'loop' : 'worker'),
      onOpen: id => {
        const row = lineageRows.find(x => x.id === id);
        openSession(id, row && row.loop ? 'loop' : 'worker');
      },
      onMenu: (id, isLoop, key) => {
        const row = lineageRows.find(x => x.id === id) || {};
        const rr = { id, loop: isLoop, workspace: row.workspace, state: row.state };
        if (key === 'open') openSession(id, isLoop ? 'loop' : 'worker');
        else if (key === 'workspace') openWorkspaceRow(rr);
        else if (key === 'close') closeTab((isLoop ? 'loop:' : '') + id);
        else if (key === 'stop') stopRow(rr);
      }
    });
  } else {
    page = h(SessionPage, {
      snapshot, models, recent, images, imageProfiles, imageProfile, onImageProfile: changeImageProfile,
      activeId, shot, setShot, reloadModels, caps,
      base: activeBase, role: loopActive ? 'loop' : 'worker', wide: wideMode, markdownEnabled,
      onOpenSession: openSession, onOpenLedger: openLedger,
      onModel: (m, e) => post(`${activeBase}/${activeId}/model`, { model: m, effort: e }),
      onDelete: id => deleteSession(id, loopActive ? 'loop' : 'worker')
    });
  }

  const themeTokens = {
    light: { colorPrimary: '#1677ff', colorBgContainer: '#ffffff', colorBgLayout: '#f5f5f5', colorBgElevated: '#ffffff', colorBorder: '#e8e8e8', colorBorderSecondary: '#f0f0f0', colorText: '#1f1f1f', colorTextSecondary: '#8c8c8c' },
    dark: { colorPrimary: '#4096ff', colorBgContainer: '#1f1f1f', colorBgLayout: '#141414', colorBgElevated: '#262626', colorBorder: '#303030', colorBorderSecondary: '#303030', colorText: '#e8e8e8', colorTextSecondary: '#a6a6a6' },
    grayblue: { colorPrimary: '#3b6ea5', colorBgContainer: '#ffffff', colorBgLayout: '#eef2f6', colorBgElevated: '#ffffff', colorBorder: '#dce3ea', colorBorderSecondary: '#e5ebf1', colorText: '#1f2937', colorTextSecondary: '#6b7280' }
  }[themeNow] || {};
  return h(ConfigProvider, {
    theme: {
      algorithm: themeNow === 'dark' ? theme.darkAlgorithm : theme.defaultAlgorithm,
      token: { ...themeTokens, colorBgMask: 'rgba(0, 0, 0, .45)', borderRadius: 8 }
    },
    button: { autoInsertSpace: false }
  },
    h('div', { style: { height: '100%', display: 'flex', flexDirection: 'column', background: 'var(--ol-page)' } },
      h(TopBar, { menu, onSettings: () => setSettingsOpen(true), onNotifications: () => setNotifOpen(true),
        onImprove: botMode ? null : startImprove, picking }),
      // Bot 形态不显示标签栏（只有一个会话，§5.4）
      botMode ? null : h('div', { className: 'ol-tabs-bar' },
        h(Tabs, {
          type: 'editable-card', size: 'small', hideAdd: true,
          activeKey, items: tabItems,
          onChange: key => {
            setActiveKey(key);
            // 平铺/表格/关系视图是派生页（键不是会话 id），切过去就只切页
            if (key === 'overview' || key === 'loop' || key === 'grid' || key === 'tiled' || key === 'lineage') return;
            // Puppet 留言板页自己轮询，不建会话快照
            if (key.startsWith('puppet:')) return;
            openSession(key.startsWith('loop:') ? key.slice(5) : key, key.startsWith('loop:') ? 'loop' : 'worker');
          },
          onEdit: (key, action) => {
            if (action !== 'remove') return;
            // 平铺/表格/关系视图是派生页：关掉只摘这一页，不动会话本身（与 WinForms 同一口径）
            if (key === 'grid') { setGridOpen(false); if (activeKey === 'grid') setActiveKey('overview'); return; }
            if (key === 'tiled') { setTiledOpen(false); if (activeKey === 'tiled') setActiveKey('overview'); return; }
            if (key === 'lineage') { setLineageOpen(false); if (activeKey === 'lineage') setActiveKey('overview'); return; }
            if (key === 'loop') { setLoopOpen(false); if (activeKey === 'loop') setActiveKey('overview'); return; }
            closeTab(key);
          },
          tabBarStyle: { margin: 0 }
        })),
      h('div', { style: { flex: 1, minHeight: 0, background: 'var(--ol-surface)' } }, page),
      status ? h('div', { style: { position: 'fixed', right: 16, bottom: 8, fontSize: 12, color: 'var(--ol-muted)' } }, status) : null,
      h(Modal, {
        open: newOpen, title: t('新建会话'), okText: t('创建'), cancelText: t('取消'), width: 560,
        onOk: createSession, onCancel: () => setNewOpen(false)
      },
        h('div', { style: { display: 'grid', gap: 8 } },
          h('div', { style: { display: 'grid', gap: 4 } },
            h('span', { style: { fontSize: 12, color: 'var(--ol-muted)' } }, t('项目')),
            h(Select, {
              value: (() => {
                const known = [...new Set([caps?.workspace || '', ...(sessions || []).map(x => x.workspace || '')].filter(Boolean))];
                return known.includes(newWorkspace) ? newWorkspace : undefined;
              })(),
              placeholder: t('选择已有项目'), allowClear: true,
              options: [...new Set([caps?.workspace || '', ...(sessions || []).map(x => x.workspace || '')].filter(Boolean))]
                .map(ws => ({ value: ws, label: baseName(ws) + '  ·  ' + ws })),
              onChange: v => setNewWorkspace(v || '')
            }),
            h(Input, { value: newWorkspace, onChange: e => setNewWorkspace(e.target.value), placeholder: t('工作目录（绝对路径）') })),
          h('div', { style: { display: 'grid', gap: 4 } },
            h('span', { style: { fontSize: 12, color: 'var(--ol-muted)' } }, t('模型')),
            h(Select, {
              value: newModel || undefined, allowClear: true, showSearch: true, optionFilterProp: 'label',
              placeholder: t('留空用默认'), style: { width: '100%' },
              options: (models || []).filter(m => !newFreeOnly || m.free).map(m => ({ value: m.id, label: m.name || m.id })),
              onChange: v => setNewModel(v || '')
            })),
          h('div', { style: { display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' } },
            h('span', { style: { display: 'inline-flex', alignItems: 'center', gap: 6, fontSize: 12, color: 'var(--ol-muted)' } },
              h(Switch, { size: 'small', checked: newFreeOnly, onChange: setNewFreeOnly }), t('只看免费')),
            h(Select, {
              value: newEffort, style: { width: 110 }, onChange: v => setNewEffort(v),
              options: [{ value: '', label: t('自动') }, { value: 'low', label: t('低') },
                { value: 'medium', label: t('中') }, { value: 'high', label: t('高') }]
            })))),
      h(Modal, {
        open: settingsOpen, title: t('设置'), width: 820, footer: null, centered: true, style: { top: 0, paddingBottom: 0 },
        onCancel: () => setSettingsOpen(false), destroyOnClose: true
      },
        h(SettingsPanel, { caps, onClose: () => setSettingsOpen(false), onLanguage: pickLanguage, onSettings: applySettings,
          onImprove: startImproveFrom, picking,
          onAiConfig: pageLabel => {
            setSettingsOpen(false);
            postDeferredImprove({ kind: '设置页 Tab', name: pageLabel, owner: '设置窗体', path: 'App → 设置 → 标签页 [' + pageLabel + ']' }, '');
          },
          tabs })),
      h(Modal, {
        open: notifOpen, title: t('通知记录'), width: 820,
        footer: [
          h(Button, { key: 'clear', danger: true, onClick: () => { notifyLog.length = 0; setNotifVersion(v => v + 1); } }, t('清空')),
          h(Button, { key: 'close', type: 'primary', onClick: () => setNotifOpen(false) }, t('关闭'))
        ],
        onCancel: () => setNotifOpen(false)
      },
        h('div', { style: { maxHeight: 480, overflowY: 'auto' }, 'data-notif-version': notifVersion },
          notifyLog.length === 0
            ? h(Empty, { image: Empty.PRESENTED_IMAGE_SIMPLE, description: t('还没有通知') })
            : h('div', { style: { display: 'grid' } },
              h('div', {
                style: { display: 'grid', gridTemplateColumns: '150px 56px 1fr', gap: 8, padding: '6px 4px', borderBottom: '1px solid var(--ol-border)', fontSize: 12, fontWeight: 600, color: 'var(--ol-muted)' }
              },
                h('span', null, t('时间')), h('span', null, t('级别')), h('span', null, t('来源会话 / 消息'))),
              [...notifyLog].reverse().map((n, i) => h(Dropdown, {
                key: notifyLog.length - i,
                trigger: ['contextMenu'],
                menu: {
                  items: [
                    { key: 'open', label: t('打开来源会话'), disabled: !n.session },
                    { key: 'copy', label: t('复制') }
                  ],
                  onClick: ({ key }) => {
                    if (key === 'open' && n.session) { setNotifOpen(false); openSession(n.session); }
                    else if (key === 'copy') {
                      const level = n.kind === 'error' || n.kind === 'warning' ? t('错误') : t('信息');
                      navigator.clipboard?.writeText([n.at.toLocaleString(), level, n.source || '—', n.text].join('\t'));
                      message.success(t('已复制'));
                    }
                  }
                }
              },
                h('div', {
                  title: n.session ? t('打开来源会话') : undefined,
                  onClick: n.session ? () => { setNotifOpen(false); openSession(n.session); } : undefined,
                  style: {
                    display: 'grid', gridTemplateColumns: '150px 56px 1fr', gap: 8,
                    padding: '6px 4px', borderBottom: '1px solid var(--ol-border)',
                    cursor: n.session ? 'pointer' : 'default'
                  }
                },
                  h('span', { style: { fontSize: 12, color: 'var(--ol-muted)' } }, n.at.toLocaleString()),
                  h('span', { style: { fontSize: 12, color: n.kind === 'error' ? 'var(--ol-error)' : 'var(--ol-text)' } },
                    n.kind === 'error' || n.kind === 'warning' ? t('错误') : t('信息')),
                  h('div', { style: { minWidth: 0 } },
                    h('div', { style: { fontSize: 12, color: 'var(--ol-muted)' } }, n.source || '—'),
                    h('div', { style: { fontSize: 13, wordBreak: 'break-word' } }, n.text)))))))),
      ledgerOpen ? h(LedgerModal, {
        open: true, workspace: ledgerWorkspace, initialTab: ledgerTab,
        onClose: () => setLedgerOpen(false)
      }) : null,
      h(Modal, {
        open: aboutOpen, title: t('关于'), footer: null, onCancel: () => setAboutOpen(false)
      },
        h('div', { style: { display: 'grid', gap: 6 } },
          h('div', null, t('OpenLoop 浏览器壳')),
          h(Muted, null, t('角色：') + (caps?.worker ? 'Worker + Loop' : caps?.loop ? 'Loop' : '—')),
          h(Muted, null, t('默认工作区：') + (caps?.workspace || '—')),
          h(Muted, null, t('模型目录：') + (models.length ? models.length + t(' 个') : t('未就绪'))),
          h(Muted, null, t('会话：') + sessions.length + t(' 个')),
          h(PuppetRow, { shot, setShot })))));
}

try {
  ReactDOM.createRoot(document.getElementById('root')).render(h(App));
} catch (e) {
  document.title = 'ERR:' + (e && e.message ? e.message : e);
}
