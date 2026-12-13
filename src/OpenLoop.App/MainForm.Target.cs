using System.ComponentModel;
using System.Text.Json;
using Puppet.Core.AppAgent;

namespace OpenLoop.App
{
    /// <summary>
    /// TCF（目标面板）的壳内 Puppet 入口：6 个动作按 sessionId 转发到对应会话的 <see cref="TargetPane"/>。
    ///
    /// 为什么动作声明在 MainForm 而不是 TargetPane：<c>[PuppetAction]</c> 只扫 DeclaredOnly，
    /// 声明在面板上不会出现在 MainForm 的 manifest 里；而 Worker 会话（A 进程）只能打到壳的 MainForm。
    /// 缺省 sessionId = 当前标签页，只给手工调试用——后台会话必须显式给 id，否则会改到用户正看的面板。
    /// </summary>
    public partial class MainForm
    {
        /// <summary>读取目标正文的一页；toLine=0 表示到末尾，nextLine=0 表示已读完。</summary>
        [PuppetAction(Desc = "读目标面板正文：从 fromLine 起读一页（≤4000 字符），按返回的 nextLine 翻到 0；行号 1-based，toLine=0=到末尾")]
        public OperationResult TargetRead(string sessionId, int fromLine = 1, int toLine = 0)
            => OnTarget(sessionId, pane => pane.Read(fromLine, toLine));

        /// <summary>替换 [fromLine, toLine]；fromLine=toLine+1 即插入，text="" 即删除。</summary>
        [PuppetAction(Desc = "替换目标面板的 [fromLine,toLine]；fromLine=toLine+1=插入，text=\"\"=删除；只改内存，写盘等用户确认")]
        public OperationResult TargetReplace(string sessionId, int fromLine, int toLine, string text)
            => OnTarget(sessionId, pane => pane.Replace(fromLine, toLine, text));

        /// <summary>尾部追加（按原样，不自动补换行）。</summary>
        [PuppetAction(Desc = "在目标面板末尾按原样追加 text（不自动补换行）；只改内存")]
        public OperationResult TargetAppend(string sessionId, string text)
            => OnTarget(sessionId, pane => pane.Append(text));

        /// <summary>丢弃缓冲、重读磁盘。</summary>
        [PuppetAction(Desc = "丢弃目标面板缓冲、重读磁盘（文件被外部改过时用它重新同步）")]
        public OperationResult TargetReload(string sessionId)
            => OnTarget(sessionId, pane => pane.ReloadFromDisk());

        /// <summary>只把保存状态推到待确认，不写盘。</summary>
        [PuppetAction(Desc = "把目标面板推到「待保存」状态（按钮变色），不写盘：写盘只由用户点保存触发")]
        public OperationResult TargetRequestSave(string sessionId)
            => OnTarget(sessionId, pane => pane.RequestSave());

        /// <summary>丢弃未保存的编辑（需用户已确认）。</summary>
        [PuppetAction(Risk = "High", Desc = "丢弃目标面板未保存的编辑、回到磁盘内容（会丢改动，先问用户）")]
        public OperationResult TargetDiscard(string sessionId)
            => OnTarget(sessionId, pane => pane.DiscardEdits());

        /// <summary>文件夹目标：列一层目录（文件夹在前、文件在后）。</summary>
        [PuppetAction(Desc = "文件夹目标列目录：path 相对目标文件夹（默认根），返回 name/type/path/size/modified 与 state")]
        public OperationResult TargetFolderList(string sessionId, string path = null)
            => OnTarget(sessionId, pane => pane.FolderList(path));

        /// <summary>文件夹目标：新建空文件或文件夹（直接落盘）。</summary>
        [PuppetAction(Desc = "文件夹目标新建条目：path 相对目标文件夹；folder=true 建文件夹、false 建空文件；直接落盘、立即生效")]
        public OperationResult TargetFolderCreate(string sessionId, string path, bool folder = false)
            => OnTarget(sessionId, pane => pane.FolderCreate(path, folder));

        /// <summary>文件夹目标：改名；newName 带 / 时按目标文件夹根解析（等于移动）。</summary>
        [PuppetAction(Desc = "文件夹目标重命名/移动：path 是现有条目，newName 是新名字（带 / 时相对目标文件夹根）；直接落盘")]
        public OperationResult TargetFolderRename(string sessionId, string path, string newName)
            => OnTarget(sessionId, pane => pane.FolderRename(path, newName));

        /// <summary>文件夹目标：删除条目（目录整棵删）。</summary>
        [PuppetAction(Risk = "High", Desc = "文件夹目标删除条目（目录整棵删除）；目标文件夹根不可删，删前先问用户")]
        public OperationResult TargetFolderDelete(string sessionId, string path)
            => OnTarget(sessionId, pane => pane.FolderDelete(path));

        /// <summary>预览页内部的真实状态（Puppet 排查用）；空 sessionId = 当前标签页。</summary>
        [PuppetAction(Desc = "读目标面板预览页的内部状态：就绪标志、容器尺寸、页面 readyState、元素显示与尺寸（排查空白画面用）")]
        public OperationResult TargetPreviewDiagnostics(string sessionId)
            => OnTarget(sessionId, pane => pane.PreviewDiagnostics());

        /// <summary>在预览页里执行一段 JS 并返回结果（排查空白画面用；页面无回传通道，只走宿主单向调用）。</summary>
        [PuppetAction(Desc = "在目标面板的预览页里执行 JS 并返回结果（排查预览问题用）")]
        public OperationResult TargetPreviewEval(string sessionId, string js)
            => OnTarget(sessionId, pane => pane.PreviewEval(js));

        /// <summary>截预览页（svg / html / gltf），PNG 经 Puppet asset 通道返回。</summary>
        [PuppetAction(Desc = "截取目标面板的预览画面（svg / html / gltf），PNG 作为可下载产物返回；面板在源码页时自动切回预览页")]
        public OperationResult TargetShot(string sessionId)
            => OnTarget(sessionId, pane => pane.Shot());

        /// <summary>当前标签页目标面板的状态（只给手工调试：PuppetState，不进 B 面）。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string TargetState
            => JsonSerializer.Serialize(TargetPaneFor(null)?.StateObject() ?? EmptyTargetState());

        /// <summary>某个会话自己的目标面板状态（严格入口；空会话 id 给空状态，不回落当前标签页）。</summary>
        [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public string TargetStateFor(string sessionId)
            => JsonSerializer.Serialize(TargetPaneFor(sessionId)?.StateObject() ?? EmptyTargetState());

        /// <summary>在会话左栏打开目标面板；sessionId 必须显式给（agent 侧由宿主注入），空则失败。</summary>
        [PuppetAction(Desc = "在某会话左栏打开目标面板（TCF）：kind=prompt|agents|file|folder；agents 后跟 global 改全局 AGENTS.md；file/folder 的 path 可模糊（plan.md / docs/plan.md 都行），空 path=工作区文件夹，命中文件夹开文件夹管理器；sessionId 由宿主注入，不给就失败（不回落当前标签页）")]
        public OperationResult TargetOpen(string sessionId, string kind = TargetSpec.AgentsKind, string path = null)
        {
            kind = string.IsNullOrWhiteSpace(kind) ? TargetSpec.AgentsKind : kind.Trim().ToLowerInvariant();
            // /agentsmd global 的 Puppet 形态：kind=agents + path 首个词 global → 全局 AGENTS.md
            // （kind=globalagents 是旧调用/旧脚本的兼容入口，内部继续用同一 kind）
            if (kind == TargetSpec.AgentsKind && !string.IsNullOrWhiteSpace(path))
            {
                string p = path.Trim();
                int sp = p.IndexOfAny([' ', '\t', '\n']);
                string first = sp < 0 ? p : p[..sp];
                if (string.Equals(first, "global", StringComparison.OrdinalIgnoreCase))
                {
                    kind = TargetSpec.GlobalAgentsKind;
                    path = sp < 0 ? null : p[(sp + 1)..].Trim();
                }
            }
            if (kind != TargetSpec.PromptKind && kind != TargetSpec.AgentsKind
                && kind != TargetSpec.GlobalAgentsKind && kind != TargetSpec.FileKind
                && kind != TargetSpec.FolderKind)
                return OperationResult.Failure("kind 只支持 prompt / agents / file / folder（agents 后跟 global 改全局 AGENTS.md）");

            var pane = OpenTargetFor(sessionId, kind, path);
            if (pane == null)
                return OperationResult.Failure(
                    string.IsNullOrWhiteSpace(sessionId)
                        ? "必须给会话 id：目标面板只对本会话生效（宿主注入；空值不回落当前标签页）"
                        : $"找不到会话 {sessionId} 的目标面板",
                    new Dictionary<string, object> { ["state"] = EmptyTargetState() });
            return OperationResult.Success("目标面板已打开",
                new Dictionary<string, object> { ["state"] = pane.StateObject() });
        }

        /// <summary>按 id 找到会话并打开目标面板（先 Worker 再 Loop）。空 id 一律失败。</summary>
        private TargetPane OpenTargetFor(string sessionId, string kind, string path = null)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return null;

            var session = _sessions.FirstOrDefault(s =>
                string.Equals(s.Id, sessionId, StringComparison.OrdinalIgnoreCase));
            if (session != null)
            {
                var view = EnsureView(session);
                if (view == null) return null;
                view.OpenTarget(kind, path: path);
                return view.TargetPane;
            }

            var loop = _loops.Values.FirstOrDefault(e => e.View != null
                && string.Equals(e.View.SessionId, sessionId, StringComparison.OrdinalIgnoreCase));
            if (loop.View == null) return null;
            loop.View.OpenTarget(kind, path);
            return loop.View.TargetPane;
        }

        private OperationResult OnTarget(string sessionId, Func<TargetPane, OperationResult> action)
        {
            var pane = TargetPaneFor(sessionId);
            if (pane != null) return action(pane);
            return OperationResult.Failure(
                string.IsNullOrWhiteSpace(sessionId)
                    ? "必须给会话 id：目标面板只对本会话生效（宿主注入；空值不回落当前标签页）"
                    : $"找不到会话 {sessionId} 的目标面板",
                new Dictionary<string, object> { ["state"] = EmptyTargetState() });
        }

        /// <summary>
        /// 按 id 找那个会话的目标面板（先 Worker 再 Loop）。
        /// 空 id **不再回落当前标签页**：agent 侧由宿主注入本会话 id，手工 Puppet 调试也必须显式给，
        /// 否则后台会话会误改用户正看的那个会话（2026-12-11 实测 TCF 串台）。
        /// </summary>
        private TargetPane TargetPaneFor(string sessionId)
        {
            if (string.IsNullOrWhiteSpace(sessionId)) return null;

            var session = _sessions.FirstOrDefault(s =>
                string.Equals(s.Id, sessionId, StringComparison.OrdinalIgnoreCase));
            if (session != null) return EnsureView(session)?.TargetPane;

            var loop = _loops.Values.FirstOrDefault(e =>
                e.View != null && string.Equals(e.View.SessionId, sessionId, StringComparison.OrdinalIgnoreCase));
            return loop.View?.TargetPane;
        }

        private static Dictionary<string, object> EmptyTargetState() => new()
        {
            ["kind"] = "",
            ["title"] = "",
            ["path"] = "",
            ["session"] = "",
            ["candidate"] = false,
            ["actual"] = false,
            ["visible"] = false,
            ["editor"] = TargetSpec.EditorText,
            ["folder"] = false,
            ["asset"] = "",
            ["sidecar"] = "",
            ["webgl"] = false,
            ["dirty"] = false,
            ["pendingSave"] = false,
            ["previewStale"] = false,
            ["idleBlocked"] = "",
            ["lines"] = 0,
            ["chars"] = 0,
            ["lastError"] = "",
            ["highlightError"] = "",
            ["status"] = "clean",
            ["diskChanged"] = false
        };
    }
}
