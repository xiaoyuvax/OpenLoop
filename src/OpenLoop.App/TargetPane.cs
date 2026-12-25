using System.Security.Cryptography;
using System.Text;
using CDS.Markdown;
using FastColoredTextBoxNS;
using FastColoredTextBoxNS.Text;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Store;
using Puppet.Core.AppAgent;

namespace OpenLoop.App
{
    /// <summary>
    /// TargetCentricSession 的目标对象：一个可修订、可呈现的东西。
    /// 现在只有 prompt / agents 两种文本目标；以后加 svg/gltf/web 只是换 Kind 与呈现控件。
    /// </summary>
    internal sealed class TargetSpec
    {
        internal const string PromptKind = PromptCatalog.SystemKind;
        internal const string AgentsKind = PromptCatalog.AgentsKind;

        /// <summary>OpenLoop 全局 AGENTS.md：不属于任何工作区，不登记账本、没有候选包。</summary>
        internal const string GlobalAgentsKind = "globalagents";

        /// <summary>
        /// 约定细则文件 AGENTS.2.md：与 <see cref="AgentsKind"/> 并列的文本目标（`/agentsmd 2`）。
        /// 走 FileKind 那条路（不按内容哈希登记账本），是 AGENTS.md 的按需读取层。
        /// </summary>
        internal const string AgentsNotesKind = "agentsnotes";

        /// <summary>工作区里的普通文本文件（如 docs 下的设计文档）：只在本工作区内打开，不登记账本。</summary>
        internal const string FileKind = "file";

        /// <summary>文件夹目标（TCF 文件夹管理器）：树形呈现，增删改经 Folder* 动作直接落盘。</summary>
        internal const string FolderKind = "folder";

        /// <summary>
        /// Bot 会话历史目标（仅 Bot 形态）：左栏列出本工作区的 Bot 会话，点开只读看轮次。
        /// 数据由**宿主**读（.openloop 受 WorkspaceScope 保护，agent 工具读不到），不经 agent。
        /// </summary>
        internal const string BotSessionsKind = "botsessions";

        /// <summary>正文编辑器：text=只读文本；svg=文本 + 实时预览；html=文本 + 已保存版本预览；gltf=覆盖层 JSON + 3D 预览；tree=文件夹树。</summary>
        internal const string EditorText = "text";
        internal const string EditorSvg = "svg";
        internal const string EditorHtml = "html";
        internal const string EditorGltf = "gltf";
        internal const string EditorTree = "tree";

        /// <summary>单列列表（Bot 会话历史）：复用 TreeView 容器，隐藏展开箭头。</summary>
        internal const string EditorList = "list";

        /// <summary>prompt | agents | …（以后：svg / gltf / web）。</summary>
        internal string Kind { get; init; }
        internal string Title { get; init; }
        internal string Path { get; init; }

        /// <summary>正文编辑器；带预览面的目标在 FCTB 与 WebView2 之间二选一。</summary>
        internal string Editor { get; init; } = EditorText;

        /// <summary>只读资产（gltf 模型）；null = 目标本身没有独立资产。</summary>
        internal string Asset { get; init; }

        /// <summary>可写缓冲路径（只有 gltf 与 Path 相同、与 Asset 分离）；null = 缓冲就是 Path。</summary>
        internal string Sidecar { get; init; }

        /// <summary>
        /// 持久态编辑：改动立刻落盘，不需要用户点保存（glTF 覆盖层）。
        /// 内存态（false）：改动只进缓冲，等用户确认才写盘（prompt / agents / svg / html）。
        /// 为什么 glTF 走持久态：模型带的外部贴图/二进制塞不进内存，只能按 URL 从磁盘取；
        /// 覆盖层是附属产物，立刻生效更自然，也不必让用户为一份渲染参数点保存。
        /// </summary>
        internal bool Persistent { get; init; }

        /// <summary>会话工作区：闲置回收按它取账本 limit.browser_idle。</summary>
        internal string Workspace { get; init; }

        internal bool Web => Editor is EditorSvg or EditorHtml or EditorGltf;

        /// <summary>文件夹目标：正文区是树，不是文本缓冲。</summary>
        internal bool Folder => string.Equals(Kind, FolderKind, StringComparison.OrdinalIgnoreCase);

        /// <summary>Bot 会话历史目标：正文区是单列列表（复用树容器），只读。</summary>
        internal bool BotSessions => string.Equals(Kind, BotSessionsKind, StringComparison.OrdinalIgnoreCase);

        /// <summary>主体是 md 文本（系统提示词 / AGENTS.md / .md 文件）：可切 MarkdownTextBox 渲染视图。</summary>
        internal bool IsMarkdown
        {
            get
            {
                if (_isMarkdown.HasValue) return _isMarkdown.Value;
                string path = Path ?? "";
                _isMarkdown = System.IO.Path.GetExtension(path).ToLowerInvariant() is ".md" or ".markdown";
                return _isMarkdown.Value;
            }
        }
        private bool? _isMarkdown;

        /// <summary>非 md 的纯文本目标：按扩展名交给 FCTB 自动识别语言着色。</summary>
        internal string CodeLanguage => LanguageKeyOf(System.IO.Path.GetExtension(Path ?? "").ToLowerInvariant());

        private static string LanguageKeyOf(string ext) => ext switch
        {
            ".csproj" or ".props" or ".targets" or ".sln" or ".slnx" or ".xaml" or ".xml" or ".config" => "xml",
            ".ts" or ".tsx" or ".jsx" or ".mjs" or ".cjs" => "js",
            ".htm" or ".html" => "html",
            ".py" => "python",
            ".ps1" => "powershell",
            ".rb" => "ruby",
            ".cpp" or ".cc" or ".cxx" => "cpp",
            ".h" or ".hpp" => "cpp",
            _ => ext.TrimStart('.'),
        };

        /// <summary>「实际」形态（只读），没有就隐藏那一页。</summary>
        internal Func<string> Actual { get; init; }

        /// <summary>编辑的是候选包（A/B 评测模式）：面板顶部浅黄底提示，别让人以为已生效。</summary>
        internal bool Candidate { get; init; }

        /// <param name="seedSource">候选包的播种来源（正式文件可能不在本工作区，见 Loop）。</param>
        /// <param name="actualWorkspace">「实际」页去哪个工作区找 trace；null = 本工作区。</param>
        internal static TargetSpec Prompt(string workspace, string seedSource = null, string actualWorkspace = null)
        {
            bool eval = HarnessMode.IsEval(workspace);
            return new()
            {
                Kind = PromptCatalog.SystemKind,
                Title = eval ? Localization.T("TargetSystemTitleCandidate") : Localization.T("TargetSystemTitle"),
                Path = PromptCatalog.EditingPath(workspace, PromptCatalog.SystemKind, seedSource),
                Workspace = workspace,
                Actual = () => NewestTracePrompt(actualWorkspace ?? workspace),
                Candidate = eval
            };
        }

        /// <param name="seedSource">候选包的播种来源（Loop 的正式 AGENTS.md 在源码根，不在会话工作区）。</param>
        internal static TargetSpec Agents(string workspace, string seedSource = null)
        {
            bool eval = HarnessMode.IsEval(workspace);
            return new()
            {
                Kind = PromptCatalog.AgentsKind,
                Title = eval ? Localization.T("TargetAgentsTitleCandidate") : "AGENTS.md",
                Path = PromptCatalog.EditingPath(workspace, PromptCatalog.AgentsKind, seedSource),
                Workspace = workspace,
                Candidate = eval
            };
        }

        /// <summary>
        /// AGENTS.2.md：约定细则文件（不注入、按需读取）。文件不存在时先用骨架落盘，
        /// 否则目标面板打开的是一个空文件（agent 会以为是空项目）。
        /// </summary>
        internal static TargetSpec AgentsNotes(string workspace)
        {
            string full = System.IO.Path.Combine(workspace, OpenLoop.Service.Shell.WorkspaceInit.AgentsNotesFile);
            if (!System.IO.File.Exists(full))
            {
                System.IO.Directory.CreateDirectory(workspace);
                System.IO.File.WriteAllText(full, OpenLoop.Service.Shell.WorkspaceInit.AgentsNotesTemplate(),
                    new System.Text.UTF8Encoding(false));
            }
            return FileSpec(workspace, full);
        }

        /// <summary>OpenLoop 全局 AGENTS.md（%APPDATA%\OpenLoop）：跨工作区，所有会话共用一份。</summary>
        internal static TargetSpec GlobalAgents()
            => new()
            {
                Kind = GlobalAgentsKind,
                Title = Localization.T("TargetGlobalAgentsTitle"),
                Path = OpenLoop.Service.Config.AppSettings.GlobalAgentsPath
            };

        /// <summary>
        /// 按用户/agent 给的路径打开目标：路径解析交给 <see cref="TargetPathResolver"/>（不要求精确写法），
        /// 命中文件夹就开文件夹管理器、命中文件就按扩展名选编辑器。
        /// 工作区外的路径要过审批（approveOutside 返回 false 就拒绝）。
        /// </summary>
        internal static TargetSpec FromPath(string workspace, string input, Func<string, bool> approveOutside = null)
        {
            var hit = TargetPathResolver.Resolve(workspace, input, out var suggestions);
            if (hit == null)
            {
                string hint = suggestions.Count == 0
                    ? Localization.T("TargetPathNotFoundNone")
                    : string.Format(Localization.T("TargetPathSuggestions"), string.Join("、", suggestions));
                throw new ArgumentException(string.Format(Localization.T("TargetPathNotFound"), input ?? "", hint));
            }
            if (hit.OutsideWorkspace && approveOutside?.Invoke(hit.FullPath) != true)
                throw new ArgumentException(Localization.T("TargetFileOutside") + hit.FullPath);
            return hit.IsFolder ? FolderSpec(workspace, hit.FullPath) : FileSpec(workspace, hit.FullPath);
        }

        /// <summary>
        /// 工作区里的普通文本文件：标题是文件名，没有「实际」页（磁盘就是它的实际形态）。
        /// </summary>
        internal static TargetSpec FileSpec(string workspace, string full)
        {
            return new()
            {
                Kind = FileKind,
                Title = System.IO.Path.GetFileName(full),
                // gltf/glb：缓冲是可写覆盖层（工作区 .openloop/tcf 下），模型只读；
                // 扩展名决定编辑器：带预览面的目标在正文区换控件，寻址与保存状态机不变
                Editor = System.IO.Path.GetExtension(full).ToLowerInvariant() switch
                {
                    ".svg" => EditorSvg,
                    ".html" or ".htm" => EditorHtml,
                    ".gltf" or ".glb" => EditorGltf,
                    _ => EditorText
                },
                Asset = IsGltf(full) ? full : null,
                Sidecar = IsGltf(full) ? SidecarPath(workspace, full) : null,
                Path = IsGltf(full) ? SidecarPath(workspace, full) : full,
                // 判别原则：多文件包走持久态（改动直接落盘、隐藏保存按钮），单文件走内存态（等用户保存）。
                // glTF 恒为包；html 只有引用同目录资源时才算包；svg / 其它单文件恒为单文件。
                Persistent = IsPackage(full, ReadTextForProbe(full)),
                Workspace = workspace
            };
        }

        /// <summary>文件夹目标：树形呈现，所有操作直接落盘（没有「保存」这一步）。</summary>
        internal static TargetSpec FolderSpec(string workspace, string full)
        {
            string trimmed = full.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            string name = System.IO.Path.GetFileName(trimmed);
            return new()
            {
                Kind = FolderKind,
                Title = string.IsNullOrEmpty(name) ? trimmed : name,
                Path = trimmed,
                Editor = EditorTree,
                Persistent = true,
                Workspace = workspace
            };
        }

        private static bool IsGltf(string path)
            => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".gltf" or ".glb";

        /// <summary>
        /// Bot 会话历史目标（§14.3）：只读列表。Path 存工作区根（列表要从它下面的
        /// .openloop/chats 读），数据由壳读——agent 的工具碰不到 .openloop。
        /// </summary>
        internal static TargetSpec BotSessionsSpec(string workspace)
        {
            string full = System.IO.Path.GetFullPath((workspace ?? "").Trim());
            string name = System.IO.Path.GetFileName(full.TrimEnd(
                System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
            return new()
            {
                Kind = BotSessionsKind,
                Title = Localization.T("Bot 历史") + (string.IsNullOrEmpty(name) ? "" : " · " + name),
                Path = full,
                Editor = EditorList,
                Persistent = false,   // 只读：没有保存这一步
                Workspace = workspace
            };
        }

        /// <summary>
        /// 判定包类型时只读一次文件内容（html 要看有没有相对引用）。
        /// 读不到就当空串：单文件判定更保守（走内存态，用户点保存才写），不会误把包当单文件。
        /// </summary>
        private static string ReadTextForProbe(string path)
        {
            try
            {
                if (!System.IO.File.Exists(path)) return "";
                // 只看头部就够（引用都在 head / 开头），避免把大文件整个读进来
                using var reader = new System.IO.StreamReader(path, System.Text.Encoding.UTF8, true);
                var buffer = new char[64 * 1024];
                int read = reader.Read(buffer, 0, buffer.Length);
                return read <= 0 ? "" : new string(buffer, 0, read);
            }
            catch
            {
                return "";
            }
        }

        /// <summary>
        /// 文件包判定：内容是否引用同目录/相对路径的外部资源（css / js / 图 / 字体…）。
        /// 判别原则（用户拍板）：**多文件包走持久态，单文件走内存态**。
        /// glTF 天然是包（.bin + 贴图），html 只有引用了外部本地资源才算包；
        /// svg 单文件即可自包含，所以恒为单文件。
        /// </summary>
        internal static bool IsPackage(string path, string text)
        {
            string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (ext is ".gltf" or ".glb") return true;   // 模型 + .bin + 贴图
            if (ext is not (".html" or ".htm")) return false;

            // 只看相对引用的外部资源：绝对 URL、data:、片段、内联都不是包
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
                         text ?? "", @"(?:src|href)\s*=\s*[""'](?<u>[^""']+)[""']",
                         System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                string url = m.Groups["u"].Value.Trim();
                if (url.Length == 0) continue;
                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("//", StringComparison.Ordinal)
                    || url.StartsWith("#", StringComparison.Ordinal)
                    || url.StartsWith("/", StringComparison.Ordinal))   // 站点绝对路径：本地面板无法解析，不算本包资源
                    continue;
                return true;   // 有相对引用 = 依赖同目录其它文件 = 包
            }
            return false;
        }

        /// <summary>覆盖层落点固定在工作区 .openloop/tcf/（不污染模型所在目录），文件名带相对路径防重名。</summary>
        internal static string SidecarPath(string workspace, string asset)
        {
            string root = System.IO.Path.GetFullPath(workspace ?? "");
            string relative = System.IO.Path.GetRelativePath(root, asset);
            return System.IO.Path.Combine(root, ".openloop", "tcf",
                relative.Replace('\\', '_').Replace('/', '_') + ".json");
        }

        /// <summary>最近一次运行实际注入的系统提示词（trace 里落的 system.md）。</summary>
        internal static string NewestTracePrompt(string workspace)
        {
            try
            {
                string dir = System.IO.Path.Combine(workspace, ".openloop", "traces");
                if (!Directory.Exists(dir)) return null;
                var latest = Directory.GetDirectories(dir)
                    .OrderByDescending(d => System.IO.Path.GetFileName(d), StringComparer.Ordinal)
                    .FirstOrDefault(d => System.IO.File.Exists(System.IO.Path.Combine(d, "system.md")));
                return latest == null
                    ? null
                    : System.IO.File.ReadAllText(System.IO.Path.Combine(latest, "system.md"), Encoding.UTF8);
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// 会话左栏的目标面板（TCF 的第一个实例）：文本驻留内存、agent 经 Puppet 改、用户确认后落盘。
    /// 用户仍不能直接打字（面板只读）；改动来源是模型经由本面板的动作，不是文件工具。
    /// 缓冲就是编辑器文本，不另存副本；折叠面板不丢内容。
    /// </summary>
    internal sealed partial class TargetPane : UserControl
    {
        private const string Clean = "clean";
        private const string Dirty = "dirty";
        private const string Pending = "pendingSave";
        private const string Failed = "failed";

        private TargetSpec _spec;
        private Action<string> _changed;
        private FileSystemWatcher _watcher;
        private System.Windows.Forms.Timer _debounce;
        private readonly HashSet<string> _dirtyDirs = new(StringComparer.OrdinalIgnoreCase);
        private bool _fullRefreshPending;
        private bool _actual;
        private Form _undocked;
        private bool _docking;            // 代码要求把独立窗口搬回面板（不是用户点窗体的 X）
        private string _session = "";
        private bool _expanded;
        private bool _revealPending;      // Reveal 的 BeginInvoke 补滚惰性标记：连改多段只补最后一拍
        private bool _bannerHidden;           // 用户点了提示条上的 ×：本次目标绑定内不再显示（换目标时复位）
        private bool _fitting;                // FitBanner 改高度会触发 _bannerBar.SizeChanged：防重入
        private readonly List<TargetSpec> _history = new(); // 工具栏「后退/前进」的文件/文件夹浏览历史
        private int _histPos = -1;            // 当前目标在历史里的位置；-1 = 还没有可导航的目标
        private bool _fromHistory;            // 后退/前进中的 Bind 不把目标再压进历史

        private TargetPreviewView _preview;
        private bool _showSource;              // web 目标：正文区显示源码页而不是预览页
        private bool _markdownRendered;        // md 目标：正文区显示 MarkdownTextBox 渲染页（否则 FCTB 源码，可编辑）
        private Panel _markdownHost;            // 渲染页容器（可滚动，按宽度重算内容高度）
        private MarkdownTextBox _markdown;      // 与 FilePreviewView 同一个渲染控件
        private string _markdownText;          // 已渲染进 _markdown 的文本：内容没变不重排（长文档重排要几秒）
        private System.Windows.Forms.Timer _markdownFit; // 拖分隔条合并重排
        private System.Windows.Forms.Timer _idle;
        private DateTime _lastTouchUtc;
        private bool _idleBlocked;             // 闲置到期但有未保存改动：只标状态，不销毁（脏内容不因无人值守被丢）

        private string _status = Clean;
        private string _lastError = "";
        private string _highlightError = "";  // 最近一次往 FCTB 写正文时高亮抛的异常（文本已生效，只记原因）
        private bool _diskChanged;
        private string _directiveKey;        // 已发出去的目标说明对应的目标状态：相同就不再重复拼（见 DirectiveForMessage）
        private string _directiveTarget;     // 上一条说明对应的目标（Kind|Path）：换了目标时交代「之前那条作废」
        private bool _bom;
        private bool _crlf = true;
        private string _baseline;
        private string _diskText = "";

        internal TargetPane()
        {
            InitializeComponent();
            // 固定像素的内边距在高 DPI 下等于贴边：按 DPI 放大，并留一条左侧边条（只留边条，不显示行号）
            _text.Paddings = new Padding(Dip(8), Dip(6), Dip(8), Dip(6));
            _text.LeftPadding = Dip(16);   // 与聊天区同宽的 gutter（ChatFlowControl.FoldGutterWidth）
            _text.IndentBackColor = UiStyle.Page;
            _text.ServiceLinesColor = UiStyle.Border;
            // 换用 gutter 版 FCTB（md 表格在 gutter 画图标，点击打开 LoopApp；行号/折叠/滚动行为不变）
            ReplaceTextWithGutterBox();
            // Segmented 在工具条的 AutoSize 列里 Dock=Fill 量不到内容宽，列会塌到 3px（点不到也看不见）：
            // 只加 MinimumSize 也不够（AutoSize 列量的是 PreferredSize，不吃 MinimumSize），
            // 改成不自量宽、按两段文案实测宽度给尺寸，列就按这个宽度排（F-16703fcb）。
            _segMode.AutoSize = false;
            _segMode.Dock = DockStyle.None;
            _segMode.Anchor = AnchorStyles.Left;
            MeasureSeg();
            UpdateHistoryButtons(); // 初始无历史：后退/前进置灰
            _idle = new System.Windows.Forms.Timer { Interval = 15000 };
            _idle.Tick += (_, _) => OnIdleTick();
            _idle.Start();
            // 面板被拆掉（切会话、关窗）时把 watcher、防抖 Timer 与预览页一起收掉，否则后台还在跑
            Disposed += (_, _) =>
            {
                Shutdown();
                _idle?.Dispose();
                _idle = null;
                _markdownFit?.Dispose();
                _markdownFit = null;
                DestroyPreview();
            };
            SizeChanged += (_, _) => FitBanner();
            // 拆出去独立窗口后本控件尺寸不变，提示条宽度跟着窗体走：量高度也要跟着它
            _bannerBar.SizeChanged += (_, _) => FitBanner();
            // 标题栏右键「改进此页」：面板整体右键由会话宿主挂（AttachPanelMenu），
            // 但工具栏是子控件、右键不冒泡到面板，标题上就没有菜单——这里补上。
            _bar.MouseUp += OnBarMenu;
            _lblTitle.MouseUp += OnBarMenu;
        }

        /// <summary>「改进此页」：请求宿主针对目标面板起改进会话（与侧栏页签右键同一条路径）。</summary>
        internal event Action ImproveRequested;

        private void OnBarMenu(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right) return;
            var item = new AntdUI.ContextMenuStripItem(Localization.T("MenuImprovePage"))
            { ID = "improve", IconSvg = UiIcons.Of(UiIcons.Improve, UiStyle.Text) };
            AntdUI.ContextMenuStrip.open(_bar, selected =>
            {
                if (selected?.ID == "improve") ImproveRequested?.Invoke();
            }, new AntdUI.IContextMenuStripItem[] { item });
        }

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        /// <summary>
        /// 按两段文案实测宽高排分段控件：Segmented 自量宽在工具条的 AutoSize 列里拿不到内容宽（列塌到 3px），
        /// 所以关掉 AutoSize、由这里给出尺寸；文案变化（网页 / 模板两套）后要再调一次。
        /// </summary>
        private void MeasureSeg()
        {
            int w = 0, h = 0;
            var font = _segMode.Font ?? Font;
            foreach (var item in _segMode.Items)
            {
                var text = item?.Text ?? "";
                if (text.Length == 0) continue;
                var size = System.Windows.Forms.TextRenderer.MeasureText(text, font);
                w += size.Width + Dip(28);   // 每段的左右内边距
                h = Math.Max(h, size.Height);
            }
            // 分段控件自己还有一层内边距与边框，宽度留一点余量；下限 150 DIP 保住两段短文案可点
            int width = Math.Max(Dip(150), w + Dip(16));
            int height = Math.Max(Dip(28), h + Dip(10));
            _segMode.MinimumSize = new System.Drawing.Size(width, height);
            _segMode.Size = new System.Drawing.Size(width, height);
        }

        internal string Kind => _spec?.Kind ?? "";
        internal string Title => _spec?.Title ?? "";
        internal string Path => _spec?.Path ?? "";
        internal bool Candidate => _spec?.Candidate == true;
        internal bool IsDirty => _spec?.Folder != true && _status != Clean;
        internal bool IsExpanded => _expanded;
        private string Buffer => _text.Text;

        /// <summary>用户点「关闭」：宿主收起目标模式（面板不自己拆，由会话决定布局）。</summary>
        internal event Action CloseRequested;

        /// <summary>展开/收起切换（Bind/Expand/Collapse 后触发）：宿主据此收起/放回壳左侧的工作区列。</summary>
        internal event Action ExpandedChanged;

        /// <summary>
        /// 绑定/切换目标。同一目标（Kind+Path）只展开，不重读脏缓冲。
        /// 有未保存内容且目标变了：壳自己问用户（保存/放弃/取消），取消返回 false。
        /// </summary>
        internal bool Bind(TargetSpec spec, string session, Action<string> changed = null)
        {
            if (spec != null && SameTarget(spec, _spec))
            {
                _session = session ?? "";
                _changed = changed;
                Expand();
                return true;
            }
            if (!ResolveDirty(Localization.T("TargetActionSwitch"))) return false;

            // 浏览历史只收文件/文件夹目标（prompt/agents 是编辑对象，不该混进文件导航栈）
            if (!_fromHistory && spec != null && (spec.Folder || spec.Kind == TargetSpec.FileKind))
                PushHistory(spec);
            _fromHistory = false;

            Shutdown();
            // 已 undock 的正文控件在独立窗体里：换目标/收起前先关窗，让它回到面板
            BringBack();
            _spec = spec;
            _session = session ?? "";
            _changed = changed;
            _lblTitle.Text = spec?.Title ?? "";
            // web 类目标：正文区在「预览 / 源码」两页之间切（prompt 类仍是「模板 / 实际」）
            bool web = spec?.Web == true;
            _segMode.Items[0].Text = Localization.T(web ? "TargetTabPreview" : "TargetTabTemplate");
            _segMode.Items[1].Text = Localization.T(web ? "TargetTabSource" : "TargetTabActual");
            // 文案换了宽度也跟着变：重新实测一次（分段控件不自量宽，见 MeasureSeg）
            MeasureSeg();
            // web 目标（svg / html / gltf）的页切换改用工具栏图标按钮（_btnView），
            // 不用分段控件——Segmented 在工具条 AutoSize 列里会被挤塌（实测 3px，点不到也看不见）。
            _segMode.Visible = spec != null && !web && spec.Actual != null;
            _actual = false;
            _showSource = false;
            _markdownRendered = false;
            _bannerHidden = false;
            _segMode.SelectIndex = 0;
            Touch();
            // md 默认源码可编辑；其它文本按扩展名交给 FCTB 自动着色
            // 挂语言也会跑一次整篇高亮（ResetMarkdownStyles），同一个高亮 bug 能在这里抛出来：同样降级并留痕
            try
            {
                _text.Language = spec == null ? Language.Markdown
                    : spec.IsMarkdown ? Language.Markdown
                    : LanguageDetector.StringToLanguage(spec.CodeLanguage);
            }
            catch (Exception ex)
            {
                // 留痕到面板状态：否则这次切换的失败在 LoadFromDisk 前后完全看不出来
                _highlightError = ex.Message;
                OpenLoop.Service.Logging.AppLog.Warn("目标面板切换语法高亮失败：" + ex.Message);
            }
            if (web) EnsurePreview();
            if (spec?.Folder == true) EnsureTree();
            if (spec?.BotSessions == true) EnsureBotList();
            _bannerBar.Visible = spec != null && !_bannerHidden;
            // 不能读 _banner.Visible 判断：Bind 时面板还在折叠的 SplitContainer 里，Visible 读到的是有效可见性 false
            ShowBanner();
            _tips.SetToolTip(_lblTitle, _spec?.Asset == null ? Path : _spec.Asset + " → " + Path);
            _expanded = true;
            ExpandedChanged?.Invoke();
            Watch();
            if (spec?.Folder == true) RefreshTree();
            else if (spec?.BotSessions == true) RefreshBotList();
            else
            {
                LoadFromDisk(register: true);
                EnsureGltfSidecar();
            }
            ApplyView();
            return true;
        }

        /// <summary>折叠面板：内容与脏标志留在控件里，只停掉 watcher。</summary>
        internal void Collapse()
        {
            BringBack();
            Shutdown();
            _expanded = false;
            ExpandedChanged?.Invoke();
            // 收起就算说明已失效：下次展开（哪怕还是同一个目标）重新给一次，
            // 模型才知道面板又打开、现在该对着谁改。见 DirectiveForMessage。
            _directiveKey = null;
            _directiveTarget = null;
        }

        /// <summary>重新展开：干净就重读磁盘，脏就保留并标记「磁盘已变」。</summary>
        internal void Expand()
        {
            // 面板从折叠态重新打开算一次新展开：用户收掉的提示条重新出现（同一目标不重复 Bind）
            bool was = _expanded;
            if (!_expanded) _bannerHidden = false;
            _expanded = true;
            if (!was) ExpandedChanged?.Invoke();
            Touch();
            // 同一目标只 Expand 时也要保证树在：面板折叠过、树被回收后重开 /tcf 不该只剩空面板
            if (_spec?.Folder == true) { EnsureTree(); RefreshTree(); }
            if (_spec != null) _bannerBar.Visible = !_bannerHidden;
            if (_spec?.Web == true) EnsurePreview();
            Watch();
            Reload();
            ApplyView();
            UpdateSaveButton();
        }

        private static bool SameTarget(TargetSpec a, TargetSpec b)
            => b != null
               && string.Equals(a.Kind, b.Kind, StringComparison.OrdinalIgnoreCase)
               && string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);

        // ---------------- 工具栏「后退/前进」：文件/文件夹浏览历史 ----------------

        /// <summary>把目标压进历史（相邻重复去重；超过上限丢掉最旧的）。</summary>
        private void PushHistory(TargetSpec spec)
        {
            int remove = _history.Count - _histPos - 1;
            if (remove > 0) _history.RemoveRange(_histPos + 1, remove); // 前进分支作废
            if (_histPos >= 0 && _history.Count > _histPos
                && SameTarget(_history[_histPos], spec))
            {
                UpdateHistoryButtons(); // 与当前目标重复（后退后再次打开同一文件）：位置不动
                return;
            }
            _history.Add(spec);
            _histPos = _history.Count - 1;
            if (_history.Count > HistoryLimit) // 只留尾部，避免浏览得越久占得越多
            {
                _history.RemoveAt(0);
                _histPos--;
            }
            UpdateHistoryButtons();
        }
        private const int HistoryLimit = 50;

        /// <summary>后退/前进：有未保存改动先问（保存/放弃/取消），然后 Bind 回目标。</summary>
        private void NavigateHistory(int delta)
        {
            int next = _histPos + delta;
            if (next < 0 || next >= _history.Count) return;
            if (!ResolveDirty(Localization.T("TargetActionSwitch"))) return;
            _fromHistory = true;
            try
            {
                if (Bind(_history[next], _session, _changed))
                {
                    _histPos = next;
                    UpdateHistoryButtons();
                }
            }
            finally
            {
                _fromHistory = false;
            }
        }

        private void UpdateHistoryButtons()
        {
            if (_btnBack == null || _btnForward == null) return;
            _btnBack.Enabled = _histPos > 0;
            _btnForward.Enabled = _histPos >= 0 && _histPos < _history.Count - 1;
        }

        private void OnBack(object sender, EventArgs e) => NavigateHistory(-1);
        private void OnForward(object sender, EventArgs e) => NavigateHistory(+1);

        /// <summary>顶部浅黄提示条：面板只读、改动走对应命令；A/B 评测模式下另说候选包。</summary>
        private void ShowBanner()
        {
            if (_spec == null) return;
            if (_spec.Folder)
            {
                SetBannerText(Localization.T("TargetBannerFolder"));
                return;
            }
            if (_spec.BotSessions)
            {
                SetBannerText(Localization.T("Bot 历史是运行记录，只读；点一条在下面看轮次。"));
                return;
            }
            if (_spec.Kind == TargetSpec.FileKind)
            {
                // 普通文件没有对应的聊天命令：改动只经模型的目标动作，用户确认后保存
                string text = Localization.T("TargetBannerFile");
                // html 文件包的预览取磁盘：有未保存改动时明说看到的是已保存版本，别让人误以为改了没反应
                if (_spec.Editor == TargetSpec.EditorHtml && _spec.Persistent && IsDirty)
                    text += Localization.T("TargetBannerStale");
                SetBannerText(text);
                return;
            }
            string command = _spec?.Kind switch
            {
                TargetSpec.GlobalAgentsKind => Localization.T("TargetCommandGlobal"),
                TargetSpec.AgentsKind => Localization.T("TargetCommandAgents"),
                _ => Localization.T("TargetCommandSystem")
            };
            // 两条途径都行：命令在面板里逐条改（多轮修订、确认后统一保存），或让 agent 直接改文件（watcher 同步过来）
            SetBannerText(string.Format(Localization.T("TargetBanner"), command)
                + (_spec?.Candidate == true ? Localization.T("TargetBannerCandidate") : ""));
        }

        /// <summary>
        /// 提示条文案的唯一入口：语法高亮失败时在后面接一句原因。
        /// 高亮坏了文本照样显示、照样能改能存，但用户得知道「颜色不对是因为高亮抛异常」，
        /// 否则只会当成界面抽风（2026-12-13 就是这么静默丢了两次替换的上下文）。
        /// </summary>
        private void SetBannerText(string text)
        {
            _banner.Text = string.IsNullOrEmpty(_highlightError)
                ? text
                : text + "（语法高亮失败：" + _highlightError + "）";
            FitBanner();
        }

        /// <summary>面板是竖窄栏，提示按真实宽度折行量高度（与 HarnessView 同一做法）。</summary>
        private void FitBanner()
        {
            // 同理不能读 _banner.Visible：展开前高度也要按真实宽度量好
            if (_spec == null || _fitting) return;
            int chrome = _btnBannerClose.Width + _btnBannerClose.Margin.Horizontal;
            int outer = _bannerBar.ClientSize.Width > 0 ? _bannerBar.ClientSize.Width : ClientSize.Width;
            int width = Math.Max(120, outer - chrome - _banner.Padding.Horizontal);
            int height = TextRenderer.MeasureText(
                _banner.Text, _banner.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak).Height;
            _fitting = true;
            try { _bannerBar.Height = Math.Max(28, height + _banner.Padding.Vertical + 2); }
            finally { _fitting = false; }
        }

        /// <summary>用户收掉提示条：只隐藏这次绑定里的说明，不影响正文与保存；换目标时重新出现。</summary>
        private void OnBannerClose(object sender, EventArgs e)
        {
            _bannerHidden = true;
            _bannerBar.Visible = false;
            Touch();
        }

        /// <summary>watcher / 重新展开时调：脏缓冲不覆盖，只记「磁盘已变」。</summary>
        internal void Reload()
        {
            if (_spec == null || IsDisposed) return;
            Touch();
            if (_spec.Folder)
            {
                RefreshTree();
                return;
            }
            if (_actual)
            {
                ShowBuffer(_spec.Actual?.Invoke() ?? "");
                return;
            }

            var raw = TryReadRaw(_spec.Path);
            if (raw == null) return;   // 正在被写：watcher 随后还会再来一次
            if (IsDirty)
            {
                _diskChanged = !SameHash(raw.Value.Hash, _baseline);
                ShowBanner();
                UpdateSaveButton();
                return;
            }

            string before = _diskText;
            _bom = raw.Value.Bom;
            _crlf = raw.Value.Crlf;
            _baseline = raw.Value.Hash;
            _diskText = raw.Value.Text;
            _diskChanged = false;
            _status = Clean;
            _lastError = "";
            ShowBuffer(_diskText);
            UpdateEmptyHint();
            UpdateSaveButton();
            // 磁盘内容真的变了才登记（内容没变不重复登记）：WriteFile 这条旧路径改的文件也得激活，
            // 否则模型落了盘但运行期还在用旧模板。保存成功后 TrySave 另登记一次。
            if (!string.Equals(before, _diskText, StringComparison.Ordinal)) _changed?.Invoke(_diskText);
        }

        private void LoadFromDisk(bool register)
        {
            var raw = TryReadRaw(_spec.Path);
            _diskText = raw?.Text ?? "";
            _bom = raw?.Bom ?? false;
            _crlf = raw?.Crlf ?? true;
            _baseline = raw?.Hash;
            _status = Clean;
            _lastError = "";
            _diskChanged = false;
            _actual = false;
            ShowBuffer(_diskText);
            UpdateEmptyHint();
            UpdateSaveButton();
            if (register) _changed?.Invoke(_diskText);
        }

        private void ShowBuffer(string text)
        {
            string value = text ?? "";
            if (string.Equals(_text.Text, value, StringComparison.Ordinal)) return;
            int caret = Math.Min(_text.SelectionStart, value.Length);
            AssignText(value);
            // 提示条是唯一能说出「高亮抛异常」的地方：Bind 是先 ShowBanner 再 LoadFromDisk，
            // 这里不刷就永远停在旧文案上；成功时也刷，好把上一次的失败说明消掉
            ShowBanner();
            // FCTB 的 Text setter 把选区留在正文末尾，SelectionStart 只挪 Start 不收起 End：
            // 只设 Start 会让整篇变成选中态（蓝底），必须把长度一起清零；再滚到光标（首读=顶部）。
            _text.SelectionStart = caret;
            _text.SelectionLength = 0;
            _text.DoSelectionVisible();
            if (_markdownRendered && _spec?.IsMarkdown == true) RenderMarkdown(value);
            if (!_actual) RefreshPreview();
        }

        /// <summary>
        /// 把正文写进 FCTB：语法高亮的异常不能穿透出去。
        ///
        /// FCTB 的 Text setter 先换文本、再在 OnTextChanged → OnSyntaxHighlight 里跑高亮，
        /// 高亮抛异常时「文本已经换了、后面的记账全没做」，调用方（TargetReplace / Bind）看到的是
        /// 失败，而缓冲其实已经变了——2026-12-13 实测：TextSelectionRange.SetStyle 拿到 null 样式
        /// （Markdown 嵌套高亮共用样式槽，前一门语言没填 ClassNameStyle）抛 NRE，TargetReplace 连报
        /// 两次失败，模型据此以为替换没上去、反复重做，把面板缓冲改乱。
        /// 文本已落进控件，这里只记原因、让后续 dirty/基线记账照常走，把异常降级成状态里的 lastError。
        /// </summary>
        private void AssignText(string value)
        {
            _highlightError = "";
            try
            {
                _text.Text = value;
            }
            catch (Exception ex)
            {
                // 高亮失败不影响文本显示与后续记账，但必须留痕：否则面板状态会显示一切正常
                _highlightError = ex.Message;
                OpenLoop.Service.Logging.AppLog.Warn("目标面板语法高亮失败（文本已生效）：" + ex.Message);
            }
        }

        /// <summary>空面板要能一眼看出「读的是哪个文件」：指错路径或文件还没建时不该只有一片空白。</summary>
        private void UpdateEmptyHint()
        {
            if (_spec == null) return;
            string title = _spec.Title ?? "";
            if (_baseline == null) title += Localization.T("TargetFileMissing");
            _lblTitle.Text = title;
        }

        internal void Shutdown()
        {
            // 独立窗口里还挂着正文/工具栏：一起关掉（不走用户关闭语义、不再触发 CloseRequested），
            // 否则面板 Dispose 后留下一个装着编辑器的孤儿窗口（BrowserView.Dispose 同一处理）
            var undocked = _undocked;
            _undocked = null;
            if (undocked != null && !undocked.IsDisposed)
            {
                _docking = true;   // 别让 FormClosed 把这次关窗当成用户动作再去收左栏
                undocked.Close();
            }
            _watcher?.Dispose();
            _watcher = null;
            _debounce?.Stop();
            _debounce?.Dispose();
            _debounce = null;
        }

        /// <summary>upsert：目录里文件被整体替换也要能感知（WriteFile 是覆盖写）。</summary>
        private void Watch()
        {
            Shutdown();
            bool folder = _spec?.Folder == true;
            string dir = folder ? _spec?.Path : System.IO.Path.GetDirectoryName(_spec?.Path);
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

            _dirtyDirs.Clear();
            _fullRefreshPending = false;
            _debounce = new System.Windows.Forms.Timer { Interval = 400 };
            _debounce.Tick += (_, _) =>
            {
                _debounce.Stop();
                if (_spec?.Folder == true) RefreshDirtyTree();
                else Reload();
            };
            _watcher = new FileSystemWatcher(dir)
            {
                Filter = folder ? "*" : System.IO.Path.GetFileName(_spec.Path),
                // 文件夹目标要看到子目录里的增删；Buffer 溢出时事件会丢，靠面板的刷新按钮补
                IncludeSubdirectories = folder,
                NotifyFilter = folder
                    ? NotifyFilters.DirectoryName | NotifyFilters.FileName | NotifyFilters.LastWrite
                    : NotifyFilters.LastWrite | NotifyFilters.Size
                      | NotifyFilters.FileName | NotifyFilters.CreationTime,
                EnableRaisingEvents = true
            };
            // 文件夹目标整树监听：RefreshTree 跑 git status 会写 .git/index，
            // 不过滤 .git 目录就是「git 写索引 → watcher 触发 → 再跑 git」的自激闪烁。
            void Touch(string path)
            {
                if (IsDisposed || _debounce == null) return;
                string p = path == null ? null : path.Replace('\\', '/');
                if (p != null)
                {
                    if (folder)
                    {
                        if (p.Contains("/.git/") || p.EndsWith("/.git", StringComparison.Ordinal)) return;
                        string parent = System.IO.Path.GetDirectoryName(path);
                        if (!string.IsNullOrEmpty(parent))
                        {
                            lock (_dirtyDirs) _dirtyDirs.Add(parent);
                        }
                        // 目录本身变动：它可能在树里还不存在，且子项的展开态整段没了，走全量重建兜底。
                        if (Directory.Exists(path)) { lock (_dirtyDirs) _fullRefreshPending = true; }
                    }
                }
                else
                {
                    // Error 事件没有路径（缓冲溢出/内部错误）：收集到的脏目录不可信，全量重建。
                    lock (_dirtyDirs) _fullRefreshPending = true;
                }
                try { BeginInvoke(new Action(() => { if (_debounce != null) { _debounce.Stop(); _debounce.Start(); } })); }
                catch (InvalidOperationException) { }
            }
            FileSystemEventHandler touch = (_, e) => Touch(e?.FullPath);
            _watcher.Changed += touch;
            _watcher.Created += touch;
            _watcher.Deleted += touch;
            _watcher.Renamed += (_, e) => Touch(e?.FullPath);
            // Error 没有路径（缓冲溢出/内部错误）：路径未知，不按 .git 过滤，直接触发刷新
            _watcher.Error += (_, e) => Touch(null);
        }

        private void OnModeChanged(object sender, AntdUI.IntEventArgs e)
        {
            if (_spec?.Web == true)
            {
                // web 目标：第二页是只读源码（脏缓冲不切换也保留，预览取磁盘）
                _showSource = (e?.Value ?? 0) == 1;
                Touch();
                ApplyView();
                UpdateSaveButton();
                return;
            }
            bool actual = (e?.Value ?? 0) == 1;
            // 两页共用一个正文控件：有未保存改动时切到「实际」会把缓冲冲掉，先让用户处置
            if (actual && IsDirty && !ResolveDirty(Localization.T("TargetActionActual")))
            {
                _segMode.SelectIndex = 0;
                return;
            }
            _actual = actual;
            Touch();
            Reload();
            ApplyView();
            UpdateSaveButton();
        }

        // ---------------- 预览面（svg / html）与闲置回收 ----------------

        private void EnsurePreview()
        {
            if (_preview != null || _spec?.Web != true) return;
            _preview = new TargetPreviewView { Dock = DockStyle.Fill, Visible = false };
            // Dock 布局从 z-order 底部向顶部进行：Fill 必须放 z-order 顶部（index 0=最前）才会最后
            // 布局、拿剩余区域。原 SetChildIndex(Count-1) 把 Fill 放 z-order 底、最先布局占满全面板，
            // _bar/_bannerBar 随后压上来盖住正文上沿（实测：首次切预览时顶部被工具条遮住；
            // undock/redock 重新按序 Add 后正确）。WebView2 盖条问题由布局区域不重叠解决。
            Controls.Add(_preview);
            Controls.SetChildIndex(_preview, 0);
            _lastTouchUtc = DateTime.UtcNow;
        }

        /// <summary>正文区按目标类型二选一：web 预览页 / md 渲染页 / 可编辑 FCTB 源码。</summary>
        private void ApplyView()
        {
            bool preview = _spec?.Web == true && !_showSource;
            bool renderMd = _spec?.IsMarkdown == true && _markdownRendered && !_actual && !preview;
            bool tree = _spec?.Folder == true;
            bool list = _spec?.BotSessions == true;
            _text.Visible = !preview && !renderMd && !tree;
            if (_preview != null) _preview.Visible = preview;
            if (_tree != null) _tree.Visible = tree;
            // Bot 历史：列表（Top，固定高度）与只读正文（Fill）上下两段
            if (_botList != null)
            {
                _botList.Visible = list;
                if (list)
                {
                    _botList.Dock = DockStyle.Top;
                    _botList.Height = Dip(220);
                }
            }
            if (list) _text.Visible = true;
            EnsureMarkdownView(renderMd);
            if (renderMd) RenderMarkdown(Buffer);
            else DestroyMarkdownView();
            RefreshTableTags();
            if (preview) RefreshPreview();
            else ShowBanner();
            // 视图切换按钮：md 目标 = Markdown 渲染 / 源码；web 目标（svg / html / gltf）= 预览 / 覆盖层源码。
            // prompt / agents 的「模板 / 实际」仍走分段控件 _segMode。
            if (_spec?.IsMarkdown == true)
            {
                bool showToggle = !_actual && !preview && !IsDisposed;
                _btnView.Visible = showToggle;
                _btnView.IconSvg = UiIcons.Of(_markdownRendered ? UiIcons.Edit : UiIcons.Eye, UiStyle.Text);
                _tips.SetToolTip(_btnView, Localization.T(_markdownRendered ? "TargetTipViewSource" : "TargetTipViewMarkdown"));
            }
            else if (_spec?.Web == true)
            {
                _btnView.Visible = !IsDisposed;
                _btnView.IconSvg = UiIcons.Of(_showSource ? UiIcons.Eye : UiIcons.Edit, UiStyle.Text);
                _tips.SetToolTip(_btnView, Localization.T(_showSource ? "TargetTipViewPreview" : "TargetTipEditPreview"));
            }
            else
            {
                _btnView.Visible = false;
            }
            // 预览在面板刚展开时容器可能还没尺寸（Bind 早于布局完成）：延后一拍补一次
            if (preview && _preview != null && !_preview.Ready)
                BeginInvoke(new Action(() => { if (!IsDisposed && _preview is { Visible: true }) RefreshPreview(); }));
        }

        private void OnToggleView(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            if (_spec?.IsMarkdown == true)
            {
                if (_actual) return;
                _markdownRendered = !_markdownRendered;
            }
            else if (_spec?.Web == true)
            {
                _showSource = !_showSource;
            }
            else
            {
                return;
            }
            Touch();
            ApplyView();
        }

        private void EnsureMarkdownView(bool visible)
        {
            if (!visible) return;
            if (_markdownHost == null)
            {
                _markdownHost = new Panel
                {
                    Name = "targetMarkdownHost",
                    Dock = DockStyle.Fill,
                    BackColor = UiStyle.Surface,
                };
                _markdown = new MarkdownTextBox
                {
                    Name = "targetMarkdown",
                    TabStop = false,
                    Dock = DockStyle.Fill,
                    ScrollBars = RichTextBoxScrollBars.Vertical,
                    BackColor = UiStyle.Surface,
                };
                _markdownFit = new System.Windows.Forms.Timer { Interval = 120 };
                _markdownFit.Tick += (_, _) => { _markdownFit.Stop(); FitMarkdown(); };
                // 滚轮由 MarkdownTextBox 自己的垂直滚动条处理（原来内容撑高 + 外层 AutoScroll：
                // RichTextBox 吞掉 WM_MOUSEWHEEL，外层永远滚不动）；Resize 后格式化矩形重置，
                // EM_SETRECT 四周留白要跟着重设（120ms 合并连续触发）。
                _markdown.Resize += (_, _) => { _markdownFit.Stop(); _markdownFit.Start(); };
                _markdownHost.Resize += (_, _) => { _markdownFit.Stop(); _markdownFit.Start(); };
                _markdownHost.Controls.Add(_markdown);
                // gutter 表格标签：盖在 MarkdownTextBox 左侧，识别 md 表格显示图标，点击打开 LoopApp
                // （RichTextBox 无 gutter 钩子，overlay 自己轮询重算；竖线与图标与聊天区同一套样式）
                _mdGutter = new TargetMarkdownGutterOverlay(_markdown)
                {
                    Dock = DockStyle.Left,
                    Width = Dip(16),
                };
                _mdGutter.TableAppRequested += table => TableAppRequested?.Invoke(table);
                _markdownHost.Controls.Add(_mdGutter);
                _markdownHost.Controls.SetChildIndex(_mdGutter, 0);
            }
            // 只在「刚建好还没放进任何容器」时才挂到面板；已 undock 时 parent=独立窗体，别抢回来
            if (_markdownHost.Parent == null)
            {
                Controls.Add(_markdownHost);
                // 同 _preview：Fill 必须放 z-order 顶部（index 0）才最后布局拿剩余区域，
                // 否则 dock 先让它占满、_bar/_bannerBar 压上来盖住正文上沿
                Controls.SetChildIndex(_markdownHost, 0);
            }
            _markdownHost.Visible = true;
            FitMarkdown();
        }

        private void DestroyMarkdownView()
        {
            if (_markdownHost == null) return;
            _markdownHost.Visible = false;
            _mdGutter?.RefreshTags();
        }

        private void FitMarkdown()
        {
            if (_markdown == null || _markdownHost == null) return;
            Padding m = UiRichText.MarkdownMargin(DeviceDpi);
            UiRichText.ApplyMargins(_markdown, m.Left, m.Top, m.Right, m.Bottom);
            // 滚动/重排后重算图标：overlay 自带的 120ms 定时器也会做，但 Fit 时内容刚变、立即刷一次更跟手
            _mdGutter?.RefreshTags(_markdownText);
        }

        /// <summary>刷新源码视图的 gutter 表格标签（md 目标才挂；其它语言/空缓冲清空）。</summary>
        private void RefreshTableTags()
        {
            if (_srcGutter == null || IsDisposed) return;
            if (_spec?.IsMarkdown != true || _markdownRendered || _actual)
            {
                _srcGutter.RefreshTableTags("");
                return;
            }
            _srcGutter.RefreshTableTags(Buffer);
        }

        private void RenderMarkdown(string text)
        {
            if (_markdown == null) EnsureMarkdownView(true);
            string value = Normalize(text);
            // 重排一整篇 markdown 在长文档上要几秒（实测 660 行 ≈ 7s，UI 线程整卡）：
            // 只在内容真的变了才重排。ApplyView 会在 undock / 切页 / 关窗时反复调用，
            // 每次都重排就是「独立窗口点关闭卡住」。
            if (string.Equals(value, _markdownText, StringComparison.Ordinal))
            {
                FitMarkdown();
                return;
            }
            _markdownText = value;
            // 后台 STA 预渲染，UI 线程只赋值 RTF（长文档不再整卡几秒）；回来后重算留白与 gutter 标签。
            // 渲染期间内容又变了：UiMarkdown 按最后一次作废旧结果，这里不重复排。
            UiMarkdown.Render(_markdown, text ?? "", FitMarkdown);
        }

        /// <summary>svg 取缓冲（改动即见）；html 取磁盘（外部资源靠同目录解析，预览的是已保存版本）；gltf 资产 + 缓冲覆盖层实时叠加。</summary>
        private void RefreshPreview()
        {
            if (_preview == null || _spec == null || _spec.Web != true) return;
            string error;
            bool ok;
            if (_spec.Editor == TargetSpec.EditorGltf)
            {
                ok = _preview.ShowGltf(System.IO.Path.GetDirectoryName(_spec.Asset),
                    System.IO.Path.GetFileName(_spec.Asset), out error);
                if (ok) ok = _preview.ApplyGltfOverlay(Buffer, out error);
            }
            else
            {
                if (_spec.Editor == TargetSpec.EditorSvg)
                    ok = _preview.ShowSvg(Buffer, out error);
                else if (_spec.Persistent)
                    // 文件包：从磁盘按相对路径解析（css/js/图都在同目录）
                    ok = _preview.ShowHtml(System.IO.Path.GetDirectoryName(_spec.Path),
                        System.IO.Path.GetFileName(_spec.Path), out error);
                else
                    // 单文件：缓冲直接进 srcdoc，改完即见
                    ok = _preview.ShowHtmlInline(Buffer, out error);
            }
            if (!ok) AppLog.Warn("目标预览刷新失败：" + _spec.Path + "（" + error + "）");
            else AppLog.Info($"目标预览已刷新：editor={_spec.Editor} pane={_preview.ClientSize.Width}x{_preview.ClientSize.Height}");
        }

        /// <summary>gltf 首开：没有覆盖层就由渲染器 dump 一份节点骨架落盘，作为可写缓冲的基线。</summary>
        private void EnsureGltfSidecar()
        {
            if (_spec?.Editor != TargetSpec.EditorGltf || System.IO.File.Exists(_spec.Path)) return;
            if (_preview == null) EnsurePreview();
            if (_preview == null) return;
            if (!_preview.ShowGltf(System.IO.Path.GetDirectoryName(_spec.Asset),
                    System.IO.Path.GetFileName(_spec.Asset), out string error))
            {
                AppLog.Warn("gltf 预览加载失败：" + _spec.Asset + "（" + error + "）");
                return;
            }
            if (!_preview.DumpScene(out string json, out error))
            {
                AppLog.Warn("gltf 骨架 dump 失败：" + _spec.Asset + "（" + error + "）");
                return;
            }
            try
            {
                WriteRaw(_spec.Path, json, false, false);
                LoadFromDisk(register: true);
                Watch();
            }
            catch (Exception ex)
            {
                AppLog.Warn("gltf 覆盖层写入失败：" + _spec.Path + "（" + ex.Message + "）");
            }
        }

        private void DestroyPreview()
        {
            var view = _preview;
            _preview = null;
            if (view == null) return;
            Controls.Remove(view);
            view.Dispose();
        }

        private void Touch() => _lastTouchUtc = DateTime.UtcNow;

        /// <summary>
        /// 闲置回收：干净面板到期就关闭并销毁 WebView2；有未保存改动时只标 idleBlocked 并重新计时
        /// （脏内容不因无人值守被静默丢弃）。阈值复用账本 limit.browser_idle。
        /// </summary>
        private void OnIdleTick()
        {
            // undock 的独立窗口由用户自己关（关窗即销毁），不参与闲置计时
            if (_undocked != null && !_undocked.IsDisposed)
            {
                _lastTouchUtc = DateTime.UtcNow;
                return;
            }
            if (_spec == null || IsDisposed || !_expanded || _preview == null)
            {
                _lastTouchUtc = DateTime.UtcNow;
                return;
            }
            int minutes = OpenLoop.Service.OpenUI.LoopAppLayout.IdleMinutes(_spec.Workspace);
            if (minutes <= 0) { _lastTouchUtc = DateTime.UtcNow; return; }
            if ((DateTime.UtcNow - _lastTouchUtc).TotalMinutes < minutes) return;
            if (IsDirty)
            {
                _idleBlocked = true;
                _lastTouchUtc = DateTime.UtcNow;
                return;
            }
            _idleBlocked = false;
            CloseRequested?.Invoke();
            DestroyPreview();
        }

        // ---------------- Puppet 动作（由 MainForm.Target.cs 转发） ----------------

        internal OperationResult Read(int fromLine, int toLine)
        {
            if (_spec == null || IsDisposed) return Missing();
            if (_spec.Folder) return Fail("这是文件夹目标：用 TargetFolderList 列目录，文本动作不适用");
            Touch();
            var buffer = Buffer;
            var page = TargetText.Page(buffer, fromLine, toLine);
            return OperationResult.Success(null, new Dictionary<string, object>
            {
                ["text"] = page.Text,
                ["fromLine"] = page.From,
                ["toLine"] = page.To,
                ["totalLines"] = page.Total,
                ["chars"] = buffer.Length,
                ["nextLine"] = page.Next,
                ["state"] = StateObject(buffer)
            });
        }

        internal OperationResult Replace(int fromLine, int toLine, string text)
        {
            if (!Editable(out var error)) return error;
            int total = Buffer.Split('\n').Length;
            var result = TargetText.Replace(Buffer, fromLine, toLine, text);
            if (!result.Ok) return Fail(result.Error);
            // 渲染视图里 FCTB 被隐藏：先切回源码视图，编辑位置才看得见（Reveal 要作用在可见控件上），
            // 也让 SetBuffer 跳过渲染视图：内容要回源码页显示，此刻整篇重排纯属浪费（长文档一次 ~7s）
            if (_markdownRendered) { _markdownRendered = false; ApplyView(); }
            SetBuffer(result.Text);
            RevealLines(fromLine, CountLines(text));
            return OperationResult.Success(null, new Dictionary<string, object>
            {
                ["fromLine"] = fromLine,
                ["toLine"] = toLine <= 0 ? total : toLine,
                ["state"] = StateObject()
            });
        }

        internal OperationResult Append(string text)
        {
            if (!Editable(out var error)) return error;
            // 追加前总行数 +1 = 新内容第一行（1-based）；空缓冲时从第 1 行起
            int fromLine = CountLines(Buffer) + 1;
            // 同 Replace：先切回源码视图再写缓冲，省掉一次看不见的整篇重排
            if (_markdownRendered) { _markdownRendered = false; ApplyView(); }
            SetBuffer(Buffer + Normalize(text ?? ""));
            RevealLines(fromLine, CountLines(text ?? ""));
            return OperationResult.Success(null, new Dictionary<string, object>
            {
                ["state"] = StateObject()
            });
        }

        internal OperationResult ReloadFromDisk()
        {
            if (_spec == null || IsDisposed) return Missing();
            if (_spec.Folder)
            {
                RefreshTree(forceGit: true);
                Touch();
                return OperationResult.Success("已刷新文件夹树",
                    new Dictionary<string, object> { ["state"] = StateObject() });
            }
            if (_actual) return Fail("当前是「实际」页（只读 trace），没有可重读的文件");
            LoadFromDisk(register: true);
            Touch();
            ApplyView();
            return OperationResult.Success(null, new Dictionary<string, object> { ["state"] = StateObject() });
        }

        internal OperationResult RequestSave()
        {
            if (_spec == null || IsDisposed) return Missing();
            if (_actual) return Fail("当前是「实际」页（只读 trace），不能保存");
            if (_spec.Persistent)
                return OperationResult.Success("持久态目标：每次改动已直接写盘，不需要保存",
                    new Dictionary<string, object> { ["state"] = StateObject() });
            if (!IsDirty)
                return OperationResult.Success("没有未保存的改动", new Dictionary<string, object> { ["state"] = StateObject() });
            _status = Pending;
            Touch();
            UpdateSaveButton();
            return OperationResult.Success("已标记待保存：写盘要用户点保存按钮确认，现在还没写",
                new Dictionary<string, object> { ["state"] = StateObject() });
        }

        internal OperationResult DiscardEdits()
        {
            if (_spec == null || IsDisposed) return Missing();
            if (_spec.Folder)
            {
                RefreshTree();
                return OperationResult.Success("文件夹目标没有未保存的改动，已刷新",
                    new Dictionary<string, object> { ["state"] = StateObject() });
            }
            if (_actual) return Fail("当前是「实际」页（只读 trace），没有可丢弃的改动");
            // 持久态每次改动都已落盘：没有「未保存的改动」可丢弃，重读只是回到磁盘现状
            LoadFromDisk(register: false);
            Touch();
            ApplyView();
            return OperationResult.Success(
                _spec.Persistent ? "持久态目标：改动每次都直接写盘，这里只是重读磁盘现状" : null,
                new Dictionary<string, object> { ["state"] = StateObject() });
        }

        /// <summary>预览页内部状态（排查空白画面用）：面板与预览两层都报。</summary>
        internal OperationResult PreviewDiagnostics()
        {
            if (_spec == null || IsDisposed) return Missing();
            string preview = _preview == null ? "preview=null（还没创建）" : _preview.PreviewDiagnostics;
            return OperationResult.Success(
                $"editor={_spec.Editor} showSource={_showSource} expanded={_expanded} pane={ClientSize.Width}x{ClientSize.Height} | {preview}",
                new Dictionary<string, object> { ["state"] = StateObject() });
        }

        /// <summary>在预览页里执行一段 JS 并返回结果（排查用）。</summary>
        internal OperationResult PreviewEval(string js)
        {
            if (_spec == null || IsDisposed) return Missing();
            if (_preview == null) return Fail("预览页尚未创建");
            return _preview.EvalForDebug(js, out string value, out string error)
                ? OperationResult.Success("已执行", new Dictionary<string, object> { ["result"] = value, ["state"] = StateObject() })
                : Fail(error);
        }

        /// <summary>截预览页（svg / html / gltf）；面板在源码页时先切回预览页。PNG 走 Puppet asset 通道。</summary>
        internal OperationResult Shot()
        {
            if (_spec == null || IsDisposed) return Missing();
            if (_spec.Web != true) return Fail("该目标没有预览页（只有 svg / html / gltf 有）");
            if (!_expanded) return Fail("目标面板已收起：先展开再截图");
            _showSource = false;
            ApplyView();
            if (_preview == null) EnsurePreview();
            if (_preview == null) return Fail("预览页尚未创建");
            if (!_preview.Shot(out string png, out string error)) return Fail(error);
            Touch();
            string name = System.IO.Path.GetFileNameWithoutExtension(_spec.Asset ?? _spec.Path);
            return OperationResult.Success("已截图",
                new PuppetArtifact("target-" + name + ".png", "image/png", Convert.FromBase64String(png)));
        }

        private bool Editable(out OperationResult error)
        {
            error = null;
            if (_spec == null || IsDisposed) { error = Missing(); return false; }
            if (_spec.Folder)
            {
                error = Fail("这是文件夹目标：用 TargetFolderCreate / TargetFolderRename / TargetFolderDelete 操作，文本动作不适用");
                return false;
            }
            if (_actual) { error = Fail("当前是「实际」页（只读 trace），不能编辑"); return false; }
            return true;
        }

        private OperationResult Missing()
            => OperationResult.Failure("该会话没有绑定编辑目标（目标面板未打开）",
                new Dictionary<string, object> { ["state"] = StateObject() });

        private OperationResult Fail(string message)
            => OperationResult.Failure(message, new Dictionary<string, object> { ["state"] = StateObject() });

        /// <summary>刚改的那段滚到可见并选中：面板只读，用户得一眼看到 agent 改在哪。</summary>
        private void RevealLines(int fromLine, int lineCount)
        {
            string text = Buffer;
            // 按行号定位（1-based），不换算字符偏移：行内字符数（含 CRLF 的 \r）由
            // 行模型自己算，避免 LF 归一化缓冲与 FCTB 行模型在 CRLF/md 视图下的错位
            // （F-3874fdb4：选区和字符索引错位，多行累积偏 1）。
            var lines = text.Split('\n');
            int startLine = Math.Clamp(fromLine - 1, 0, Math.Max(lines.Length - 1, 0));
            int endLine;
            if (lineCount <= 0)
            {
                // 从 fromLine 起到末尾
                endLine = lines.Length - 1;
            }
            else
            {
                endLine = Math.Min(fromLine + lineCount - 1, lines.Length) - 1;
                endLine = Math.Max(endLine, startLine);
            }
            // 选中整行：End 列 = 该行 LF 缓冲长度（与 FCTB 行模型的行内字符数一致；
            // \r 若存在于缓冲已被 Normalize 去掉，行内没有 \r，长度即列数）
            int endCol = lines[endLine].Length;
            Reveal(startLine, 0, endLine, endCol);
        }

        /// <summary>按行号区间（0-based）选中并滚动到可见：只走 Place，不碰字符偏移。</summary>
        private void Reveal(int startLine, int startCol, int endLine, int endCol)
        {
            if (IsDisposed) return;
            int maxLine = Math.Max(_text.LinesCount - 1, 0);
            startLine = Math.Clamp(startLine, 0, maxLine);
            endLine = Math.Clamp(endLine, startLine, maxLine);
            var sel = _text.Selection;
            sel.Start = new FastColoredTextBoxNS.Types.Place(startCol, startLine);
            sel.End = new FastColoredTextBoxNS.Types.Place(
                endCol == int.MaxValue ? int.MaxValue : Math.Max(endCol, 0),
                endLine);
            // FCTB 的 Selection.End 越界会钳制到行尾，但 DoSelectionVisible 需要非空/可见；
            // 用 SelectionStart/Length 兜底：End 的 iChar 若超行尾，FCTB 会收拢。这里确保 End >= Start
            if (endCol == int.MaxValue)
            {
                // 到末尾：整行选中（含最后一行）——直接选到文本末尾
                _text.SelectionStart = _text.TextLength;
                _text.SelectionLength = 0;
            }
            else
            {
                _text.SelectionStart = _text.PlaceToPosition(sel.Start);
                _text.SelectionLength = Math.Max(0, _text.PlaceToPosition(sel.End) - _text.SelectionStart);
            }
            _text.DoSelectionVisible();
            // 编辑刚切回源码视图时布局可能还没算完（SplitContainer 刚展开），
            // DoVisibleRectangle 会按旧 ClientSize 算滚动量、滚不到位：延后一拍补一次。
            // 连续编辑多次会堆积 BeginInvoke，这里用惰性标记只补最后一拍。
            if (_revealPending) return;
            _revealPending = true;
            BeginInvoke(new Action(() =>
            {
                _revealPending = false;
                if (IsDisposed) return;
                _text.DoSelectionVisible();
            }));
        }

        /// <summary>替换块落在缓冲里的行数（末尾换行只是块分隔符，不多算一行；与 TargetText.Block 同口径）。</summary>
        private static int CountLines(string text)
        {
            string normalized = Normalize(text);
            if (normalized.EndsWith('\n')) normalized = normalized[..^1];
            return normalized.Length == 0 ? 0 : normalized.Split('\n').Length;
        }

        private void SetBuffer(string text)
        {
            if (string.Equals(_text.Text, text, StringComparison.Ordinal)) return;
            int caret = _text.SelectionStart;
            _text.BeginUpdate();
            try { AssignText(text); }
            finally { _text.EndUpdate(); }
            _text.SelectionStart = Math.Min(caret, _text.Text.Length);
            Touch();
            if (_spec?.Persistent == true)
            {
                // 持久态（glTF 覆盖层）：改完立刻写盘，不进 dirty、不弹保存。
                // 写失败要留下原因，别让用户以为已经生效。
                if (!TrySavePersistent()) return;
            }
            else
            {
                _status = Dirty;
                _lastError = "";
                var raw = TryReadRaw(_spec.Path);
                if (raw != null) _diskChanged = !SameHash(raw.Value.Hash, _baseline);
            }
            ShowBanner();
            if (_markdownRendered && _spec?.IsMarkdown == true) RenderMarkdown(Buffer);
            RefreshTableTags();
            RefreshPreview();
            UpdateSaveButton();
        }

        /// <summary>
        /// 持久态写盘：直接用当前缓冲覆盖文件并刷新基线。失败时记 lastError 并保持 dirty，
        /// 让保存按钮重新出现（用户还能手动重试），不静默吞掉。
        /// </summary>
        private bool TrySavePersistent()
        {
            try
            {
                WriteRaw(_spec.Path, Buffer, _bom, _crlf);
                var after = TryReadRaw(_spec.Path);
                _bom = after?.Bom ?? _bom;
                _crlf = after?.Crlf ?? _crlf;
                _baseline = after?.Hash;
                _diskText = after?.Text ?? Buffer;
                _status = Clean;
                _lastError = "";
                _diskChanged = false;
                _changed?.Invoke(Buffer);
                return true;
            }
            catch (Exception ex)
            {
                _status = Dirty;
                _lastError = string.Format(Localization.T("TargetSaveFailed"), ex.Message);
                return false;
            }
        }

        /// <summary>用户点保存（唯一写盘入口）。返回 false 时 _lastError 说明原因。</summary>
        internal bool TrySave()
        {
            if (_spec == null || _actual || IsDisposed) return false;
            try
            {
                var current = TryReadRaw(_spec.Path);
                if (current == null)
                {
                    SetFailed(Localization.T("TargetDiskBusy"));
                    return false;
                }
                if (!SameHash(current.Value.Hash, _baseline))
                {
                    SetFailed(Localization.T("TargetDiskChanged"));
                    return false;
                }

                WriteRaw(_spec.Path, Buffer, _bom, _crlf);
                var after = TryReadRaw(_spec.Path);
                _bom = after?.Bom ?? _bom;
                _crlf = after?.Crlf ?? _crlf;
                _baseline = after?.Hash;
                _diskText = after?.Text ?? Buffer;
                _status = Clean;
                _lastError = "";
                _diskChanged = false;
                UpdateEmptyHint();
                UpdateSaveButton();
                Touch();
                ShowBanner();
                RefreshPreview();
                _changed?.Invoke(Buffer);
                return true;
            }
            catch (Exception ex)
            {
                SetFailed(string.Format(Localization.T("TargetSaveFailed"), ex.Message));
                return false;
            }
        }

        private void SetFailed(string message)
        {
            _status = Failed;
            _lastError = message;
            UpdateSaveButton();
        }

        internal Dictionary<string, object> StateObject() => StateObject(Buffer);

        internal Dictionary<string, object> StateObject(string buffer) => new()
        {
            ["kind"] = Kind,
            ["title"] = Title,
            ["path"] = Path,
            ["session"] = _session,
            ["candidate"] = _spec?.Candidate == true,
            ["actual"] = _actual,
            ["visible"] = _expanded && !IsDisposed,
            ["editor"] = _spec?.Editor ?? TargetSpec.EditorText,
            ["folder"] = _spec?.Folder == true,
            ["isMarkdown"] = _spec?.IsMarkdown == true,
            ["markdownRendered"] = _markdownRendered,
            ["language"] = _spec?.IsMarkdown == true ? "markdown" : _spec?.CodeLanguage ?? "",
            ["asset"] = _spec?.Asset ?? "",
            ["sidecar"] = _spec?.Sidecar ?? "",
            ["webgl"] = _spec?.Editor == TargetSpec.EditorGltf && _preview != null && _preview.WebGl2,
            ["dirty"] = IsDirty,
            ["pendingSave"] = _status == Pending,
            // 只有「html 文件包」的预览取自磁盘、才可能滞后；单文件 html 走 srcdoc，改完即见
            ["previewStale"] = _spec?.Editor == TargetSpec.EditorHtml && _spec.Persistent && IsDirty,
            ["persistent"] = _spec?.Persistent == true,
            ["idleBlocked"] = _idleBlocked ? "dirty" : "",
            ["banner"] = _spec != null && !_bannerHidden,
            ["lines"] = buffer.Split('\n').Length,
            ["chars"] = buffer.Length,
            ["lastError"] = _lastError,
            ["highlightError"] = _highlightError,
            ["status"] = _status,
            ["diskChanged"] = _diskChanged
        };

        /// <summary>
        /// 启用提示（TCF）：agent 的操作认知全来自这一块（动作清单从 B 面 manifest 生成，接口一改提示跟着变）。
        /// 同一条消息里只拼一次，由 <see cref="DirectiveForMessage"/> 决定这次要不要给；
        /// <paramref name="switched"/> 为真时开头交代旧的说明作废，免得模型两条都认。
        /// </summary>
        internal string Prompt(string target, bool switched = false)
        {
            if (_spec == null) return "";
            // 面板收起时不给提示：设计 §2.1「面板一关就自然消失」
            if (!_expanded) return "";
            var sb = new StringBuilder();
            sb.Append(OpenLoop.Core.Agent.HostPrompt.TargetLead);
            if (switched)
                sb.Append("编辑目标已切换：之前那条目标说明作废，以这一条为准。").AppendLine();
            // Bot 历史是只读运行记录：不能落进「唯一编辑目标是这个文件」那套话术，
            // 否则模型会去调文本动作（会被拒），还会以为自己该改历史。
            if (_spec.BotSessions)
                return sb
                       .Append("用户正看着左栏「" + Title + "」面板，它是本工作区 Bot 的**历史运行记录**（只读）。\n")
                       .Append("不要修改这些历史，也不要对它们调用任何编辑动作；用户问起时按下面列出的轮次回答即可。\n")
                       .Append("路径：" + Path + "\n").ToString();
            string buffer = Buffer;
            bool folder = _spec.Folder;
            sb.Append("用户正看着左栏「").Append(Title)
              .Append(folder ? "」面板，本会话的编辑目标是这个文件夹：" : "」面板，本会话的唯一编辑目标是这个文件：").AppendLine();
            sb.Append("路径：").AppendLine(Path);
            if (folder)
                sb.Append("sessionId=").Append(_session)
                  .AppendLine("；动作里的路径相对这个文件夹，也接受工作区相对写法（docs/a.md、/docs/a.md）与绝对路径。");
            else
                sb.Append("sessionId=").Append(_session).Append("；行号 1-based 闭区间；面板缓冲 ")
                  .Append(buffer.Split('\n').Length).Append(" 行 / ").Append(buffer.Length).AppendLine(" 字符。");
            if (Candidate) sb.AppendLine("这是 A/B 评测候选包：未过考核不生效。");
            if (_actual) sb.AppendLine("面板现在在「实际」页（只读 trace）：编辑动作会被拒绝，等用户切回编辑页。");
            if (_diskChanged) sb.AppendLine("磁盘已被外部改动：现在保存会被拒绝，先 TargetReload 再改。");
            if (_spec.Web == true)
                sb.AppendLine(_spec.Editor switch
                {
                    TargetSpec.EditorSvg => "这是 svg 目标：左栏可切「预览 / 源码」，预览随缓冲实时重绘；想看画面用 TargetShot。",
                    TargetSpec.EditorGltf => "这是 gltf 目标：面板缓冲是覆盖层 JSON（节点 TRS/可见性、材质、相机、背景），预览随缓冲实时叠加；"
                        + "资产 " + _spec.Asset + " 只读，改覆盖层、不要动资产文件；看画面用 TargetShot。",
                    _ => "这是 html 目标：预览取磁盘已保存版本（同目录 css/js/图只读），保存后才更新；看画面用 TargetShot。"
                });
            sb.Append("动作（Puppet 工具 target=").Append(target)
              .Append("、instance=").Append(PuppetActions.MainInstance)
              .AppendLine("、action=invoke；第一个参数都传 sessionId）：");
            var actions = PuppetActions.Cached?.Actions
                .Where(a => a.Name.StartsWith("Target", StringComparison.OrdinalIgnoreCase)).ToList();
            if (actions is { Count: > 0 })
                foreach (var action in actions)
                    sb.Append("- ").Append(action.Name).Append('（').Append(action.ParamText)
                      .Append("）：").AppendLine(action.Desc);
            else
                sb.AppendLine("- 清单暂未取到：Puppet target=... action=describe instance=" + PuppetActions.MainInstance + "（一般不必，稍后再看）。");
            if (folder)
            {
                sb.AppendLine("先 TargetFolderList 看现状，改完再列一次核对；左栏的树随磁盘实时刷新，用户看得见每一步。");
                sb.Append("这是文件夹目标：TargetFolderCreate / TargetFolderRename / TargetFolderDelete 直接落盘、立即生效，"
                    + "没有「保存」这一步，也不要调 TargetRequestSave。改完一句话说明改了什么。");
            }
            else
            {
                sb.AppendLine("读全文按返回的 nextLine 翻页到 0；按行号改时只读目标区段。不需要先探测 manifest、不需要读文档。");
                sb.AppendLine("规则：只改这个文件，不要动其它文件；不要用 WriteFile 改它（会与面板冲突）。");
                if (_spec.Persistent)
                    sb.Append("这是持久态目标：每次改动直接写盘、立即生效，没有「保存」这一步，也不要调 TargetRequestSave。改完一句话说明改了什么。");
                else
                    sb.Append("改动只进内存并实时显示；写盘只由用户点保存按钮触发——TargetRequestSave 只标记待确认，不要谎报已保存。改完一句话说明改了什么。");
            }
            return sb.ToString();
        }

        /// <summary>
        /// 面板开着时拼在用户消息前面的启用提示：同一目标只给一次，目标或改变规则的状态
        /// （只读页 / 磁盘已变 / 候选包 / 编辑器类型）变了才再给一次；面板关掉重开也算新一次。
        /// 目标没变时返回空串——说明已经在上下文里，逐条重复只会挤占上下文、还可能让模型分不清哪条在生效。
        /// </summary>
        internal string DirectiveForMessage(string target)
        {
            if (_spec == null || !_expanded) return "";
            if (string.Equals(DirectiveKey(), _directiveKey, StringComparison.Ordinal)) return "";
            return Prompt(target, _directiveTarget != null
                && !string.Equals(TargetKey(), _directiveTarget, StringComparison.Ordinal));
        }

        /// <summary>消息真的发出后调用：记住这条说明已经给过。没发出去（断线、配置缺失）就不记，下次补上。</summary>
        internal void CommitDirective()
        {
            if (_spec == null || !_expanded) return;
            _directiveKey = DirectiveKey();
            _directiveTarget = TargetKey();
        }

        /// <summary>目标身份：换目标时要在新说明里交代旧的作废。</summary>
        private string TargetKey() => string.Join("|", Kind, Path, _session);

        /// <summary>目标身份 + 会改变规则的状态；缓冲行数/字符数不进来（每改一次都变，不能当「目标变了」）。</summary>
        private string DirectiveKey() => string.Join("|", TargetKey(),
            _actual ? "actual" : "", _diskChanged ? "changed" : "", Candidate ? "candidate" : "",
            _spec?.Web == true ? _spec.Editor : "", _spec?.Persistent == true ? "persistent" : "");

        private void UpdateSaveButton()
        {
            if (_spec == null || IsDisposed) return;
            // 持久态（glTF 覆盖层）改动立刻落盘：没有「保存」这件事，按钮隐藏——
            // 让用户一眼看出这种类型不需要点保存。只有写盘失败时才重新露出，好让他手动重试。
            bool persistent = _spec.Persistent;
            if (persistent && _status != Failed)
            {
                _btnSave.Visible = false;
                _tips.SetToolTip(_btnSave, "");
                return;
            }
            _btnSave.Visible = true;
            _btnSave.Enabled = !_actual;
            string tip;
            switch (_status)
            {
                case Pending:
                    _btnSave.IconSvg = UiIcons.Of(UiIcons.Clock, UiStyle.Accent);
                    tip = Localization.T("TargetTipPending");
                    break;
                case Failed:
                    _btnSave.IconSvg = UiIcons.Of(UiIcons.Warning, UiStyle.Error);
                    tip = string.Format(Localization.T("TargetSaveFailed"), _lastError);
                    break;
                case Dirty:
                    _btnSave.IconSvg = UiIcons.Of(UiIcons.Edit,
                        _diskChanged ? UiStyle.Error : UiStyle.Accent);
                    tip = _diskChanged ? Localization.T("TargetTipDirtyDisk") : Localization.T("TargetTipDirty");
                    break;
                default:
                    _btnSave.IconSvg = UiIcons.Of(UiIcons.Save, UiStyle.Muted);
                    tip = Localization.T("TargetTipClean");
                    break;
            }
            _tips.SetToolTip(_btnSave, tip + "\n" + Path);
        }

        private void OnSave(object sender, EventArgs e)
        {
            if (!IsDirty)
            {
                _tips.Show(Localization.T("TargetTipClean"), _btnSave);
                return;
            }
            if (!TrySave()) MessageBox.Show(FindForm(), _lastError, Localization.T("保存失败"), MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        /// <summary>关闭面板：有未保存内容就壳自己三选一（保存 / 放弃 / 取消），不绕 agent。</summary>
        private void OnClose(object sender, EventArgs e)
        {
            if (!ResolveDirty(Localization.T("TargetActionClose"))) return;
            // 独立窗口里点面板的 ×：两件事都要做——关掉独立窗口（控件搬回面板）再收起左栏。
            // 只发 CloseRequested 的话窗口要是没被真正关掉，就剩一个被搬空的白窗口。
            BringBack();
            CloseRequested?.Invoke();
        }

        /// <summary>有未保存内容时问用户。true = 可以继续（已保存或已放弃）。</summary>
        private bool ResolveDirty(string action)
        {
            if (!IsDirty) return true;
            // 持久态目标（gltf 覆盖层等）没有「未保存的缓冲」这回事：每次改动已直接写盘，
            // 只有写盘失败才会留下脏状态。这里不该弹「保存/放弃/取消」：取消会把这次切目标
            // 静默吞掉（/tcf 无参数在 gltf 目标上不切换，F-7c0e0e7b），保存也没意义（同一份写盘刚失败）。
            // 再试一次写盘，仍失败就留痕后照常切换。
            if (_spec?.Persistent == true)
            {
                if (!TrySavePersistent())
                    AppLog.Warn($"目标面板持久态写入失败，{action}时丢弃未写盘的内容：{_spec?.Path}（{_lastError}）");
                return true;
            }
            var answer = MessageBox.Show(FindForm(),
                string.Format(Localization.T("TargetUnsavedAsk"), Title, action),
                Localization.T("TargetUnsavedTitle"), MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (answer == DialogResult.Cancel) return false;
            if (answer == DialogResult.Yes && !TrySave())
            {
                MessageBox.Show(FindForm(), _lastError, Localization.T("保存失败"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            // 放弃：缓冲回到磁盘内容（有未保存改动的状态随之清掉）
            if (answer == DialogResult.No) LoadFromDisk(register: false);
            return true;
        }

        private void OnUndock(object sender, EventArgs e)
        {
            // 二态复用：独立窗口时再点一下 = 收回左栏（与 BrowserView 的 dock/undock 同一手感）
            if (_undocked != null && !_undocked.IsDisposed)
            {
                BringBack();
                return;
            }
            Touch();

            var form = new Form
            {
                Text = _lblTitle.Text,
                Width = (int)Math.Round(760 * DeviceDpi / 96.0),
                Height = (int)Math.Round(900 * DeviceDpi / 96.0),
                StartPosition = FormStartPosition.CenterScreen
            };
            // 工具栏与提示条一起搬：保存按钮/状态不能留在被折叠的面板里；预览面同受这块布局管理
            Controls.Remove(_text);
            Controls.Remove(_bannerBar);
            Controls.Remove(_bar);
            if (_preview != null) Controls.Remove(_preview);
            if (_markdownHost != null) Controls.Remove(_markdownHost);
            if (_tree != null) Controls.Remove(_tree);
            form.Controls.Add(_text);
            if (_preview != null) form.Controls.Add(_preview);
            if (_markdownHost != null) form.Controls.Add(_markdownHost);
            if (_tree != null) form.Controls.Add(_tree);
            form.Controls.Add(_bannerBar);
            form.Controls.Add(_bar);
            _text.Dock = DockStyle.Fill;
            form.FormClosed += (_, _) =>
            {
                bool userClosed = !_docking;   // 用户点窗体的 X：独立窗口消失即收起左栏
                _docking = false;
                if (!ReferenceEquals(_undocked, form)) return;   // Shutdown 已收走：别再碰面板状态
                _undocked = null;
                if (IsDisposed) return;
                Controls.Add(_text);
                if (_preview != null) Controls.Add(_preview);
                if (_markdownHost != null) Controls.Add(_markdownHost);
                if (_tree != null) Controls.Add(_tree);
                Controls.Add(_bannerBar);
                Controls.Add(_bar);
                Controls.SetChildIndex(_text, 0);
                if (_tree != null) Controls.SetChildIndex(_tree, 0);
                ApplyView();
                ApplyUndockButton();
                FitBanner();
                // 用户主动关掉独立窗口 = 收起左栏（面板是竖窄栏，独立窗口是它的主形态）
                if (userClosed) CloseRequested?.Invoke();
            };
            _undocked = form;
            form.Show();
            ApplyUndockButton();
        }

        /// <summary>把独立窗口搬回面板（按钮二态的另一半；面板被折叠/换目标时也走它）。</summary>
        private void BringBack()
        {
            if (_undocked == null || _undocked.IsDisposed) return;
            _docking = true;
            _undocked.Close();
        }

        /// <summary>undock 按钮按当前形态换图标与 tooltip：面板里=搬出去，独立窗口里=搬回来。</summary>
        private void ApplyUndockButton()
        {
            if (IsDisposed) return;
            bool undocked = _undocked != null && !_undocked.IsDisposed;
            _btnUndock.IconSvg = UiIcons.Of(undocked ? UiIcons.Dock : UiIcons.Undock, UiStyle.Text);
            _tips.SetToolTip(_btnUndock, Localization.T(undocked ? "TargetTipDock" : "TargetTipUndock"));
        }

        // ---------------- 读写的字节保真 ----------------

        /// <summary>统一成 \n：面板缓冲只有一种行分隔符，行号才稳定。</summary>
        private static string Normalize(string text) => (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

        private static (string Text, bool Bom, bool Crlf, string Hash)? TryReadRaw(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return ("", false, true, null);
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                string text = new UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
                bool crlf = text.Contains("\r\n");
                text = Normalize(text);
                return (text, bom, crlf, Convert.ToHexString(SHA256.HashData(bytes)));
            }
            catch (IOException)
            {
                return null;   // 正在被写：watcher 随后还会再来一次
            }
        }

        private static void WriteRaw(string path, string text, bool bom, bool crlf)
        {
            string dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string normalized = Normalize(text);
            string output = crlf ? normalized.Replace("\n", "\r\n") : normalized;
            string tmp = path + ".tcf-" + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            File.WriteAllText(tmp, output, new UTF8Encoding(bom));
            try
            {
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            finally
            {
                if (File.Exists(tmp)) File.Delete(tmp);
            }
        }

        private static bool SameHash(string a, string b) => string.Equals(a, b, StringComparison.Ordinal);
    }
}
