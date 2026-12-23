using System.Diagnostics;
using System.Text;
using CDS.Markdown;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Shell;
using OpenLoop.Service.Source;

namespace OpenLoop.App
{
    /// <summary>
    /// 关于窗口：左侧程序图标（最大分辨率帧）与标题，右侧只读文本框列出各组件版本
    /// （迭代版本图里的节点都在列：外部组件、Core/Service、A/I、壳）；
    /// 下方「退回上一个版本并重启」把 A/I 换回上一版本并重启，关窗后由 MainForm 重启壳——
    /// Loop 页打不开时从这里退，仍然走确认框 + 显式重启，不静默换版。
    /// </summary>
    public partial class AboutForm : Form
    {
        private bool _rollingBack;
        private bool _pulling;

        /// <summary>「拖最新原仓源码并迭代」已把源码对齐到官方最新：关窗后由 MainForm 接着弹出迭代窗口。</summary>
        internal bool PullLatestRequested { get; private set; }

        /// <summary>「退回上一个版本并重启」已把 A/I 退回并重启：关窗后由 MainForm 重启壳。</summary>
        internal bool RollbackRestartRequested { get; private set; }

        public AboutForm()
        {
            InitializeComponent();
            UiStyle.CloakOnShow(this);
            Initialize();
        }

        private void Initialize()
        {
            Icon = UiIcons.App;
            _picLogo.Image = LargestIconFrame(UiIcons.App);
            _lblTitle.Text = Localization.T("AppTitle");
            _lblSub.Text = Localization.T("AppSubtitle");
            _txtVersions.Text = VersionSummary();
            _btnRollback.Text = Localization.T("退回上一个版本并重启");
            _tips.SetToolTip(_btnRollback,
                Localization.T("把 A/I 退回上一版本并重启 OpenLoop（没有上一版本时不可用）"));
            _tips.SetToolTip(_btnPullLatest, Localization.T("AboutPullLatestHint"));
            _tips.SetToolTip(_btnRepo, Localization.T("AboutRepoHint"));
            FitActionButtons();
            SyncButtons();
            // Readme 的四周留白用宿主 Panel 的 Padding 实现，MarkdownTextBox 按自己的客户区折行。
            // 原先用 EM_SETRECT + 关开 WordWrap 强制重排：切换 WordWrap 会重建句柄，重建又触发
            // Resize → 120ms 定时器 → 再重排，成了死循环，文字与鼠标指针因此一直闪。
            _readmeHost.Padding = UiRichText.MarkdownMargin(DeviceDpi);
            // 自述文件页签懒加载：整篇 SetMarkdown 是同步重排（长 README 秒级），而默认页签是「组件版本」；
            // 构造时就渲染会让点开「关于」先卡住、窗口还被 cloak 遮着。切到该页签才渲染。
            _tabs.SelectedIndexChanged += (_, _) =>
            {
                if (!_readmeLoaded && _tabs.SelectedTab == _tabReadme) LoadReadme();
            };
            Shown += (_, _) => AlignRepoButton();
        }

        private bool _readmeLoaded;

        /// <summary>
        /// 版本行 = 版本图里的全部节点：节点顺序与迭代列表一致（被引用的组件在前），
        /// 号的取法与 <see cref="IterationRunner.CurrentVersion"/> 同口径——
        /// A/I/壳看运行态，其余节点看 versions/state.json 基准，都读不到用源码声明号。
        /// 读取任一步失败只降级成一行错误说明，不让整个窗体构造失败（否则点「关于」毫无反应）。
        /// </summary>
        internal static string[] VersionLines()
        {
            try
            {
                return BuildVersionLines();
            }
            catch (Exception ex)
            {
                AppLog.Error("读取版本信息失败", ex);
                return [Localization.T("AboutVersionsFailed") + ex.Message];
            }
        }

        private static string[] BuildVersionLines()
        {
            var state = VersionState.Read();
            var store = new VersionStore();
            // current.json 只读一次：VersionStore.Current/Exe 每次调用都会重新读盘
            Dictionary<string, VersionEntry> current = store.Read() ?? new(StringComparer.OrdinalIgnoreCase);
            string publishMode = ResolvePublishMode(current);
            var lines = new List<string>
            {
                Localization.T("IterModeLabel") + "：" + PublishModeDescription(publishMode)
            };
            foreach (var node in VersionScan.Nodes())
            {
                string version = node.Id switch
                {
                    BusRoles.A or BusRoles.I => RoleVersion(node.Id, current),
                    "shell" => ExeVersion(Application.ExecutablePath),
                    _ => state != null && state.TryGetValue(node.Id, out var entry) ? entry?.Version : ""
                };
                if (string.IsNullOrWhiteSpace(version))
                    version = DeclaredVersion(node);
                lines.Add($"{node.Label}：{OrUnknown(version)}{PublishModeSuffix(node.Id, current, publishMode)}");
            }
            return [.. lines];
        }

        /// <summary>某个角色实际跑的发布形态：优先探测产物本身（current.json 记的值可能来自旧版的误判），探测不出才信登记值。</summary>
        private static string EntryMode(string role, Dictionary<string, VersionEntry> current)
        {
            if (!current.TryGetValue(role, out var entry) || entry == null) return "";
            if (!string.IsNullOrWhiteSpace(entry.Dir))
            {
                string probed = Iteration.ProbeMode(entry.Dir, role);
                if (!string.IsNullOrWhiteSpace(probed)) return probed;
            }
            return entry.PublishMode ?? "";
        }

        /// <summary>当前发布形态：先看 current.json 的 A/I 登记，旧壳没写形态时退回最近一轮迭代记录。</summary>
        private static string ResolvePublishMode(Dictionary<string, VersionEntry> current)
        {
            foreach (string role in new[] { BusRoles.A, BusRoles.I })
            {
                string mode = EntryMode(role, current);
                if (!string.IsNullOrWhiteSpace(mode)) return mode;
            }
            return OpenLoop.Service.Loop.IterationService.LastPublishMode();
        }

        private static string PublishModeDescription(string mode)
        {
            if (string.IsNullOrWhiteSpace(mode)) return Localization.T("未知");
            return Localization.T(mode.Trim().ToLowerInvariant() switch
            {
                Iteration.AotMode => "AboutModeAot",
                Iteration.SelfContainedMode => "AboutModeSelfContained",
                _ => "AboutModeFramework"
            });
        }

        /// <summary>发布形态后缀：A/I 在 current.json 里记了形态才显示（如「（本机 AOT）」）。</summary>
        private static string PublishModeSuffix(string role, Dictionary<string, VersionEntry> current, string resolvedMode)
        {
            if (role != BusRoles.A && role != BusRoles.I) return "";
            string mode = EntryMode(role, current);
            if (string.IsNullOrWhiteSpace(mode)) mode = resolvedMode;
            if (string.IsNullOrWhiteSpace(mode)) return "";
            return "（" + Localization.T(mode.Trim().ToLowerInvariant() switch
            {
                Iteration.SelfContainedMode => "IterSelfContained",
                Iteration.AotMode => "IterAot",
                _ => "IterFrameworkDependent"
            }) + "）";
        }

        /// <summary>多行版本文本；MainForm.Versions（Puppet）仍用「 | 」连成一行。</summary>
        internal static string VersionSummary() => string.Join(Environment.NewLine, VersionLines());

        /// <summary>源码里声明的版本号（VersionGraph 节点的 VersionFile），读不到返回空。</summary>
        private static string DeclaredVersion(VersionNode node)
        {
            try
            {
                string path = Path.IsPathRooted(node.VersionFile)
                    ? node.VersionFile
                    : Path.Combine(node.RepoRoot, node.VersionFile);
                return File.Exists(path) ? SourceSync.ParseVersion(File.ReadAllText(path, Encoding.UTF8)) : "";
            }
            catch
            {
                return "";
            }
        }

        private static string RoleVersion(string role, Dictionary<string, VersionEntry> current)
        {
            var runtime = OpenLoop.Service.Runtime.RuntimeInfo.TryLoad(
                OpenLoop.Service.Runtime.AppPaths.RuntimeFile(role));
            if (!string.IsNullOrWhiteSpace(runtime?.Version)) return runtime.Version;

            string exe = null;
            if (current.TryGetValue(role, out var entry) && !string.IsNullOrWhiteSpace(entry?.Dir))
            {
                string candidate = VersionStore.ExePath(entry.Dir, role);
                if (File.Exists(candidate)) exe = candidate;
            }
            if (string.IsNullOrWhiteSpace(exe))
                exe = System.IO.Path.Combine(AppContext.BaseDirectory, "backends", VersionStore.ExeName(role));
            return ExeVersion(exe);
        }

        private static string ExeVersion(string exe)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe)) return "";
                string raw = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).ProductVersion ?? "";
                return SourceSync.ParseVersion(raw);
            }
            catch
            {
                return "";
            }
        }

        private static string OrUnknown(string version)
            => string.IsNullOrWhiteSpace(version) ? Localization.T("未知") : version;

        /// <summary>可退回的上一版本：previous.json 有登记、目录还在、且不是当前跑的这份（与 LoopView 同一口径）。</summary>
        private static Dictionary<string, VersionEntry> RollbackTargets()
        {
            var store = new VersionStore();
            var map = new Dictionary<string, VersionEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (string role in new[] { BusRoles.A, BusRoles.I })
            {
                var entry = store.Previous(role);
                if (string.IsNullOrWhiteSpace(entry?.Dir) || !Directory.Exists(entry.Dir)) continue;
                if (string.Equals(store.Current(role)?.Dir, entry.Dir, StringComparison.OrdinalIgnoreCase)) continue;
                map[role] = entry;
            }
            return map;
        }

        private void SyncRollback() => _btnRollback.Enabled = !_rollingBack && RollbackTargets().Count > 0;

        /// <summary>
        /// 按钮宽度按 TextRenderer 实测：AntdUI 的 AutoSize(PSize) 用 Canvas.MeasureText 估宽，
        /// 中文长文案（「拖最新原仓源码并迭代」）会少算一截导致文字被截。
        /// 宽度 = 文字宽 + 图标（有 IconSvg 时）+ 左右内边距与圆角留白；高度保持 32。
        /// </summary>
        private void FitActionButtons()
        {
            FitButton(_btnRollback);
            FitButton(_btnPullLatest);
        }

        private void FitButton(AntdUI.Button button)
        {
            if (button == null || button.IsDisposed) return;
            int dpi = DeviceDpi;
            // 大号字体档由 AppFont 在 Idle 时按档放大：构造时拿到的是 9pt，宽度要按放大后的字号量
            float scale = AppFont.IsLarge ? AppFont.Scale : 1f;
            button.Width = ActionButtonWidth(button.Text ?? "", button.Font, !string.IsNullOrEmpty(button.IconSvg),
                button.Padding.Horizontal, dpi, scale);
        }

        /// <summary>按钮宽度实测值：文字实测宽 + 图标（有 IconSvg 时）+ 左右留白；最小 172。</summary>
        internal static int ActionButtonWidth(string text, Font font, bool hasIcon, int paddingHorizontal, int dpi,
            float fontScale = 1f)
        {
            font ??= SystemFonts.DefaultFont;
            using var measuredFont = fontScale > 1.01f
                ? new Font(font.FontFamily, font.Size * fontScale, font.Style)
                : null;
            const TextFormatFlags flags = TextFormatFlags.NoPrefix;
            Size measured = TextRenderer.MeasureText(text ?? "", measuredFont ?? font, Size.Empty, flags);
            int icon = hasIcon ? (int)Math.Round(measured.Height * 0.7 + measured.Height * 0.25) : 0;
            int horizontal = (int)Math.Round((paddingHorizontal + 48) * dpi / 96.0);
            return Math.Max(172, measured.Width + icon + horizontal);
        }

        private void SyncButtons()
        {
            SyncRollback();
            _btnPullLatest.Enabled = !_rollingBack && !_pulling;
        }

        /// <summary>
        /// 拖最新原仓源码并迭代：当前版本已经不能用时的兜底入口。
        /// 先把源码工作树强制对齐官方最新（GitHub → Gitee），成功就关窗并让 MainForm 弹迭代窗口；
        /// 失败只把原因写进状态行，不动工作树、不悄悄换版。
        /// </summary>
        private async void OnPullLatest(object sender, EventArgs e)
        {
            if (_pulling || _rollingBack) return;
            if (MessageBox.Show(this, Localization.T("AboutPullLatestAsk"),
                    Localization.T("AboutPullLatest"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            _pulling = true;
            SyncButtons();
            _lblStatus.Text = Localization.T("状态: 正在拉取最新源码…");
            try
            {
                var pull = await OpenLoop.Service.Source.SourceSync.PullLatestAsync();
                if (!pull.Ok)
                {
                    _lblStatus.Text = Localization.T("状态: 拉取最新源码失败");
                    AppLog.Error("拉取最新源码失败：" + pull.Detail);
                    AppNotify.error(this, Localization.T("拉取最新源码失败"), pull.Detail,
                        AntdUI.TAlignFrom.TR, null, 6);
                    return;
                }

                AppLog.Info("已拉取最新源码：" + pull.Detail);
                _lblStatus.Text = Localization.T("状态: 已拉取最新源码");
                _txtVersions.Text = VersionSummary();
                PullLatestRequested = true;
                Close();
            }
            catch (Exception ex)
            {
                AppLog.Error("拉取最新源码失败", ex);
                _lblStatus.Text = Localization.T("状态: 拉取最新源码失败");
                AppNotify.error(this, Localization.T("拉取最新源码失败"), ex.Message,
                    AntdUI.TAlignFrom.TR, null, 6);
            }
            finally
            {
                _pulling = false;
                SyncButtons();
            }
        }

        /// <summary>
        /// 项目仓库地址：优先本机 origin（开发布局下是真实仓库），读不到回退官方 GitHub 地址。
        /// git 不可用或仓库没配 origin 时不阻塞（按钮仍可用，指向官方）。
        /// </summary>
        private static async Task<string> RepoUrlAsync()
        {
            try
            {
                string root = OpenLoop.Service.Source.LoopScope.SourceRoot;
                var origin = await OpenLoop.Service.Source.SourceSync.OriginAsync(root);
                if (!string.IsNullOrWhiteSpace(origin))
                    return origin.TrimEnd('/', '\\');
            }
            catch
            {
            }
            return OpenLoop.Service.Source.SourceSync.OpenLoopUrl.TrimEnd('/', '\\');
        }

        /// <summary>在默认浏览器打开仓库页（本机 origin 可能带 .git 后缀或 SSH 形式，能开就开，开不了不打扰）。</summary>
        private async void OnOpenRepo(object sender, EventArgs e)
        {
            string url = await RepoUrlAsync();
            if (url.StartsWith("git@", StringComparison.Ordinal))
            {
                string rest = url.Contains(':') ? url[(url.IndexOf(':') + 1)..] : url;
                url = "https://github.com/" + rest;
            }
            url = url.Replace(".git", "", StringComparison.OrdinalIgnoreCase);
            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppLog.Error("打开仓库页失败", ex);
                AppNotify.error(this, Localization.T("打开失败："), ex.Message,
                    AntdUI.TAlignFrom.TR, null, 4);
            }
        }

        /// <summary>
        /// Readme 渲染（与右侧文件预览同一个 MarkdownTextBox）：
        /// 按界面语言取本仓库 README.md（英文）/ README.zh-CN.md（中文），另一种存在时兜底，都没有就显示缺失说明（不弹错）。
        /// </summary>
        private void LoadReadme()
        {
            if (_readmeLoaded) return;
            _readmeLoaded = true;
            string root = OpenLoop.Service.Source.LoopScope.SourceRoot;
            string readme = Path.Combine(root, Localization.IsEnglish ? "README.md" : "README.zh-CN.md");
            if (!File.Exists(readme))
            {
                readme = Path.Combine(root, Localization.IsEnglish ? "README.zh-CN.md" : "README.md");
            }
            if (!File.Exists(readme))
            {
                _readmeHost.Controls.Add(new AntdUI.Label
                {
                    Dock = DockStyle.Fill,
                    Text = Localization.T("AboutNoReadme"),
                    TextAlign = ContentAlignment.MiddleCenter,
                    ForeColor = UiStyle.Muted,
                });
                return;
            }
            try
            {
                var markdown = new MarkdownTextBox
                {
                    TabStop = false,
                    Dock = DockStyle.Fill,
                    ScrollBars = RichTextBoxScrollBars.Vertical,
                    BackColor = UiStyle.Surface,
                };
                // 后台 STA 预渲染（SetMarkdown + 深色代码底替换一次产出 RTF），UI 线程只赋值；失败退回同步渲染
                UiMarkdown.Render(markdown, File.ReadAllText(readme, Encoding.UTF8));
                // 留白由 _readmeHost.Padding 给（见 Initialize），RichTextBox 折行按自己的客户区，不需要重排 hack
                _readmeHost.Controls.Add(markdown);
            }
            catch (Exception ex)
            {
                AppLog.Error("读取 Readme 失败", ex);
                _readmeHost.Controls.Add(new AntdUI.Input
                {
                    Dock = DockStyle.Fill,
                    Multiline = true,
                    ReadOnly = true,
                    BackColor = UiStyle.Surface,
                    Text = Localization.T("AboutReadmeFailed") + ex.Message,
                });
            }
        }

        private async void OnRollback(object sender, EventArgs e)
        {
            if (_rollingBack) return;
            var targets = RollbackTargets();
            if (targets.Count == 0)
            {
                _btnRollback.Enabled = false;
                _lblStatus.Text = Localization.T("状态: 当前已经是上一轮之前的版本");
                return;
            }

            string where = string.Join(Localization.T("ListSep"),
                targets.Select(t => $"{t.Key.ToUpperInvariant()} {t.Value.Version}"));
            if (MessageBox.Show(this, string.Format(Localization.T("AboutConfirmRevert"), where),
                    Localization.T("退回上一个版本并重启"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            _rollingBack = true;
            SyncButtons();
            _lblStatus.Text = Localization.T("状态: 正在退回…");
            try
            {
                var steps = await IterationRunner.RollbackAsync(targets, _ => { }, local: true);
                if (steps.Count > 0 && steps.All(s => s.Ok))
                {
                    // 下一轮把这两个角色当「未发布」，重编当前源码版本；与 LoopView 的退回同一处理
                    VersionState.Forget(targets.Keys);
                    // 退回只换 A/I；壳也重启一次，界面看到的就是退回后的版本（关窗后由 MainForm 执行）
                    RollbackRestartRequested = true;
                    _lblStatus.Text = Localization.T("状态: 已退回上一版本，正在重启…");
                    Close();
                }
                else
                {
                    string reason = AppNotify.RollbackFailureText(steps);
                    _lblStatus.Text = Localization.T("状态: 退回未全部成功") + reason;
                    AppNotify.error(this, Localization.T("退回失败"), reason, AntdUI.TAlignFrom.TR, null, 6);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("退回失败", ex);
                _lblStatus.Text = Localization.T("状态: 退回失败");
                AppNotify.error(this, Localization.T("退回失败"), ex.Message,
                    AntdUI.TAlignFrom.TR, null, 4);
            }
            finally
            {
                _rollingBack = false;
                SyncButtons();
                _txtVersions.Text = VersionSummary();
            }
        }
    }
}
