using OpenLoop.Service.Shell;
using OpenLoop.Service.Source;
using OpenLoop.Service.Web;
using Puppet.Core;

namespace OpenLoop.App
{
    /// <summary>
    /// 迭代确认与进度窗口：先摊开「谁、从哪个版本、升到哪个版本、改了什么」，用户点头才执行；
    /// 执行中把每一步写进进度框。A/I 换完才重启壳（界面会退出），重启后由启动流程再打开本窗口报告结果。
    /// </summary>
    public partial class IterationForm : Form, IPuppet
    {
        [PuppetIgnore] string IPuppet.AgentAccessKey => PuppetKeyVault.GlobalKey;
        [PuppetIgnore] Common.Logging.ILog IPuppet.AgentLog => AppLog.Log;

        string IPuppet.AgentInstanceName => "IterationForm";

        private readonly string _workspace;
        private readonly List<RolePlan> _plan;
        private CancellationTokenSource _cts;
        private bool _running;
        private bool _gitBusy;
        private bool _hasGitChanges;
        private readonly bool _reportMode;
        private readonly bool _upstreamNewer;
        private readonly IReadOnlyDictionary<string, VersionEntry> _before;
        private bool _canRollback;
        private bool _rollingBack;
        private bool _rolledBack;
        /// <summary>只有本地副本：推送按钮无效，原因写进 tooltip 与日志。</summary>
        private bool _pushBlocked;
        private string _pushNote = "";
        /// <summary>推送无效的说明只写进进度框一次：每次刷新状态都刷一行会盖住真正的进度。</summary>
        private bool _pushNoted;
        private bool _modeInit;

        public IterationForm(string workspace, List<RolePlan> plan, string summary, bool upstreamNewer = false,
            IEnumerable<string> notes = null)
        {
            InitializeComponent();
            UiStyle.CloakOnShow(this);
            _workspace = workspace ?? "";
            _plan = plan ?? [];
            _upstreamNewer = upstreamNewer;

            Text = Localization.T("IterTitleConfirm");
            _txtSummary.Text = summary ?? "";
            _modeInit = true;
            LoadDefaultMode();
            _modeInit = false;
            // 行高用 Dip() 缩放，容器高度也用同一把尺子：否则高分屏上最后几个部件会被裁掉
            _root.RowStyles[0] = new RowStyle(SizeType.Absolute, Dip(222));
            RenderPlan();
            _lblStatus.Text = Localization.T(upstreamNewer
                ? "IterUpstreamStatus"
                : _plan.Any(p => p.Update) ? "IterReadyHint" : "IterNoUpdates");
            // 环境自足：缺 git、源码拉不下来、只有本地副本都在这窗口里给文字说明（二进制照常跑）
            foreach (string note in notes ?? [])
                if (!string.IsNullOrWhiteSpace(note)) Log(note);
            // 只有壳变了：告诉用户这次可以「仅更新壳」，不必把 A/I 一起重启
            if (ShellNeedsUpdate && !OthersNeedUpdate) Log(Localization.T("IterShellOnlyHint"));
            SyncButtons();
        }

        /// <summary>壳重启过：打开时直接展示上一轮的报告。</summary>
        public IterationForm(IterationReport report)
        {
            InitializeComponent();
            UiStyle.CloakOnShow(this);
            _workspace = report?.Workspace ?? "";
            _plan = [];
            _reportMode = true;
            // 旧壳写报告时不认识 Before：成功且没自动回退时，previous.json 就是迭代前的版本
            _before = report?.Before is { Count: > 0 } before ? before : PreviousVersions(report);
            _canRollback = _before != null && RolesToRestore(
                new Dictionary<string, VersionEntry>(_before, StringComparer.OrdinalIgnoreCase)).Count > 0;
            // 报告模式没有可退回的版本时也留着按钮（灰掉），别让入口忽隐忽现
            _btnRollback.Visible = true;

            Text = Localization.T(report is { Ok: true } ? "IterTitleDone" : "IterTitleFailed");
            _planScroll.Visible = false;
            _root.RowStyles[0] = new RowStyle(SizeType.Absolute, 0F);
            _lblSummary.Visible = false;
            _txtSummary.Visible = false;
            _txtSummary.Text = "";
            // 报告模式没有计划和摘要：把这两行的高度收掉，别留一大片空白
            _root.RowStyles[1] = new RowStyle(SizeType.Absolute, 0F);
            _root.RowStyles[2] = new RowStyle(SizeType.Absolute, 0F);
            _btnStart.Visible = false;
            _btnShellOnly.Visible = false;
            _modeRow.Visible = false;
            _root.RowStyles[5] = new RowStyle(SizeType.Absolute, 0F);
            _btnClose.Text = Localization.T("Close");
            _txtLog.Text = IterationRunner.ReportText(report);
            _lblStatus.Text = report is { Ok: true }
                ? Localization.T("IterOk") + (report.ShellRestarted ? Localization.T("IterShellRestarted") : "")
                : Localization.T("IterFailed") + (report.RolledBack ? Localization.T("IterRolledBackToBefore") : "");
            SyncButtons();
        }

        /// <summary>壳重启交给 MainForm：写报告 → 起重启脚本 → 退出本进程。返回 false = 这次先不重启。</summary>
        public Func<IterationReport, bool> ShellRestart { get; set; }

        /// <summary>壳已发布、用户选了先不重启：按钮改成「重启壳」，等会话跑完再点。</summary>
        private IterationReport _pendingRestart;

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            PuppetRegistry.Register(this);   // 让 agent 能读计划/日志并截图确认
            _ = RefreshGitStateAsync();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            PuppetRegistry.Unregister("IterationForm");
            base.OnFormClosed(e);
        }

        public string PlanText => string.Join("\n", _plan.Select(p =>
            $"{p.Label}\t{p.Current}\t{p.Target}\t{ActionOf(p)}"));

        public string LogText => _txtLog.Text;

        public string StatusText => _lblStatus.Text;

        public void StartFromPuppet()
        {
            if (_pendingRestart != null) { RestartShell(); return; }
            StartAsync(confirmUpstream: false);
        }

        private void RenderPlan()
        {
            _planHost.Controls.Clear();
            _planHost.RowCount = _plan.Count + 1;
            _planHost.RowStyles.Clear();
            for (int i = 0; i <= _plan.Count; i++)
                _planHost.RowStyles.Add(new RowStyle(SizeType.Absolute, Dip(26)));

            Cell(Localization.T("IterColPart"), 0, 0, bold: true);
            Cell(Localization.T("IterColCurrent"), 1, 0, bold: true);
            Cell(Localization.T("IterColTarget"), 2, 0, bold: true);
            Cell(Localization.T("IterColAction"), 3, 0, bold: true);

            for (int i = 0; i < _plan.Count; i++)
            {
                var p = _plan[i];
                int row = i + 1;
                Cell(p.Label, 0, row);
                Cell(string.IsNullOrWhiteSpace(p.Current) ? "—" : p.Current, 1, row);
                Cell(string.IsNullOrWhiteSpace(p.Target) ? "—" : p.Target, 2, row,
                    tone: p.Update ? UiStyle.Accent : UiStyle.Muted);
                Cell(ActionOf(p) + " · " + p.Note, 3, row,
                    tone: p.Update ? UiStyle.Text : UiStyle.Muted);
            }
        }

        private static string ActionOf(RolePlan plan)
            => Localization.T(!plan.Update ? "IterActKeep" : plan.Current == plan.Target ? "IterActRebuild" : "IterActBump");

        private int Dip(int value) => (int)Math.Round(value * DeviceDpi / 96.0);

        private void Cell(string text, int column, int row, bool bold = false, Color? tone = null)
        {
            var label = new AntdUI.Label
            {
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
                Text = text,
                Font = new Font("Segoe UI", 9F, bold ? FontStyle.Bold : FontStyle.Regular),
                ForeColor = tone ?? UiStyle.Text,
                TextAlign = ContentAlignment.MiddleLeft,
                Margin = new Padding(0)
            };
            _planHost.Controls.Add(label, column, row);
        }

        /// <summary>
        /// 读配置里的默认发布形态：设过就选它并勾上「设为默认」；没设过保持 Designer 的默认（AOT）、不勾。
        /// </summary>
        private void LoadDefaultMode()
        {
            string saved = AppSettings.Load().DefaultPublishMode ?? "";
            if (saved.Length == 0) return;
            foreach (AntdUI.SelectItem item in _selMode.Items)
            {
                if (!string.Equals(item.Tag as string, saved, StringComparison.OrdinalIgnoreCase)) continue;
                _selMode.SelectedValue = saved;
                _chkModeDefault.Checked = true;
                return;
            }
        }

        /// <summary>勾选 = 把当前形态记为默认；取消勾选 = 清掉已存的默认（回落内置默认 AOT）。</summary>
        private void OnModeDefaultChanged(object sender, EventArgs e)
        {
            if (_modeInit) return;
            PersistDefaultMode(_chkModeDefault.Checked ? _selMode.SelectedValue as string : "");
        }

        /// <summary>勾着「设为默认」时改下拉：默认跟着改；没勾只动本次选择，不写配置。</summary>
        private void OnModeSelectionChanged(object sender, EventArgs e)
        {
            if (_modeInit || !_chkModeDefault.Checked) return;
            PersistDefaultMode(_selMode.SelectedValue as string);
        }

        private void PersistDefaultMode(string mode)
        {
            try
            {
                var result = SettingsMan.Update(SettingsScope.Global,
                    new SettingsPatch().SetScalar("DefaultPublishMode", mode ?? ""));
                if (!result.Ok) AppLog.Warn("保存默认发布形态失败：" + result.Error);
            }
            catch (Exception ex)
            {
                AppLog.Warn("保存默认发布形态失败：" + ex.Message);
            }
        }

        private void OnStart(object sender, EventArgs e)
        {
            if (_pendingRestart != null) { RestartShell(); return; }
            StartAsync(confirmUpstream: true);
        }

        /// <summary>只换壳：A/I 不发布、不登记、不重启，只发布壳并在成功后重启自己。</summary>
        private void OnStartShellOnly(object sender, EventArgs e)
        {
            if (_pendingRestart != null) { RestartShell(); return; }
            StartAsync(confirmUpstream: true, shellOnly: true);
        }

        /// <summary>计划里壳要更新（只有它变了才谈得上「只换壳」）。</summary>
        private bool ShellNeedsUpdate => _plan.Any(p => p.Role == "shell" && p.Update);

        /// <summary>计划里除壳以外还有节点要更新：此时全量迭代才有意义。</summary>
        private bool OthersNeedUpdate => _plan.Any(p => p.Role != "shell" && p.Update);

        /// <summary>壳已发布、等用户点头再切：成功会退出进程；返回说明这次仍不重启，按钮留着。</summary>
        private void RestartShell()
        {
            if (_pendingRestart == null) return;
            if (ShellRestart?.Invoke(_pendingRestart) == true) _pendingRestart = null;
        }

        private async void StartAsync(bool confirmUpstream, bool shellOnly = false)
        {
            if (_running || _rollingBack || _reportMode) return;
            if (!(shellOnly ? _btnShellOnly.Enabled : _btnStart.Enabled)) return;

            // 上游更新只做提醒，不禁止：用户可以选择仍用本地代码迭代
            if (confirmUpstream && _upstreamNewer &&
                MessageBox.Show(this,
                    Localization.T("IterUpstreamAsk"),
                    Localization.T("IterUpstreamTitle"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            _running = true;
            _btnStart.Enabled = false;
            _btnShellOnly.Enabled = false;
            _btnClose.Enabled = false;
            _btnClose.Text = Localization.T("IterBusy");
            SyncButtons();
            _lblStatus.Text = Localization.T("IterRunning");
            _cts = new CancellationTokenSource();

            try
            {
                // 迭代由 I 执行：这里只提交、轮询、显示；换 I 期间请求会短暂断开
                using var client = new LoopApiClient();
                string mode = _selMode.SelectedValue as string ?? Iteration.FrameworkMode;
                Log(Localization.T("IterModeLabel") + "：" + Localization.T(mode switch
                {
                    Iteration.SelfContainedMode => "IterSelfContained",
                    Iteration.AotMode => "IterAot",
                    _ => "IterFrameworkDependent"
                }));
                if (string.Equals(mode, Iteration.AotMode, StringComparison.OrdinalIgnoreCase))
                    Log(Localization.T("IterAotSlowHint"));
                if (shellOnly) Log(Localization.T("IterShellOnlyLog"));
                await client.StartIterationAsync(_workspace, true, mode, _cts.Token, shellOnly);
                var updating = shellOnly ? _plan.Where(p => p.Role == "shell" && p.Update) : _plan.Where(p => p.Update);
                Log(Localization.T("IterStartLog") + updating.Select(p => $"{p.Label} {p.Current}→{p.Target}")
                    .DefaultIfEmpty(Localization.T("IterRebuildOnly")).Aggregate((a, b) => a + Localization.T("ListSep") + b));

                var state = await client.WaitIterationAsync(_workspace, Log, TimeSpan.FromMinutes(15), _cts.Token);
                var report = state.Report ?? new IterationReport { Workspace = _workspace };
                report.Ok = state.Ok;
                report.PublishMode ??= mode;
                report.Version = state.Version;
                report.ShellDir = state.ShellDir;
                report.RolledBack = state.RolledBack;

                if (state.State != "done")
                {
                    Log(IterationRunner.ReportText(report));
                    if (!string.IsNullOrWhiteSpace(state.Error)) Log(state.Error);
                    _lblStatus.Text = Localization.T(report.RolledBack ? "IterFailedRolledBack" : "IterFailed");
                    Finish();
                    return;
                }

                if (report.Steps.Count > 0) Log(IterationRunner.ReportText(report));
                if (!string.IsNullOrWhiteSpace(report.ShellDir))
                {
                    _lblStatus.Text = Localization.T("IterRestarting");
                    Log(Localization.T("IterRestartLog"));
                    await Task.Delay(3000);
                    if (ShellRestart?.Invoke(report) == true) return;
                    // 用户选择先不重启（有会话在跑）：A/I 已是新版本、新壳已发布，留个入口稍后切换
                    _pendingRestart = report;
                    report.ShellRestarted = false;
                    _lblStatus.Text = Localization.T("IterOkNoRestart");
                    Log(Localization.T("IterNoRestartLog"));
                    Finish();
                    return;
                }

                _lblStatus.Text = Localization.T("IterOkNoShell");
                Log(Localization.T(report.PublishMode == Iteration.AotMode ? "IterNoShellLogAot" : "IterNoShellLog"));
                Finish();
            }
            catch (OperationCanceledException)
            {
                _lblStatus.Text = Localization.T("IterCancelled");
                Log(Localization.T("IterCancelledLog"));
                Finish();
            }
            catch (Exception ex)
            {
                AppLog.Error("迭代异常", ex);
                _lblStatus.Text = Localization.T("IterFailed");
                Log(Localization.T("IterErrorLog") + ex.Message);
                Finish();
            }
            finally
            {
                _cts?.Dispose();
                _cts = null;
            }
        }

        private void Finish()
        {
            _running = false;
            _btnClose.Enabled = true;
            _btnClose.Text = Localization.T("Close");
            SyncButtons();
            // 这一轮刚改过版本号/源码，工作树状态会变，重新问一次
            _ = RefreshGitStateAsync();
        }

        /// <summary>按钮可用性只有一处口径：没有要升/重编的部件不给开始，工作树干净不给提交。</summary>
        private void SyncButtons()
        {
            _btnStart.Text = Localization.T(_pendingRestart != null ? "IterRestartShell" : "IterStart");
            _btnStart.Enabled = !_reportMode && !_running
                && (_pendingRestart != null || _plan.Any(p => p.Update));
            // 只换壳：计划里壳要变、且没有待重启的壳时才有意义（A/I 不变，换版期间不打断它们）
            _btnShellOnly.Enabled = !_reportMode && !_running && _pendingRestart == null && ShellNeedsUpdate;
            _btnCommit.Enabled = _hasGitChanges && !_running && !_gitBusy && !_rollingBack;
            // 只有本地副本时推送按钮无效（推不出去）：灰掉，原因写进进度框（别让用户以为点了就同步了）
            _btnPush.Enabled = _btnCommit.Enabled && !_pushBlocked;
            if (_pushBlocked && _pushNote.Length > 0 && !_pushNoted)
            {
                _pushNoted = true;
                Log(Localization.T("IterPushBlocked") + _pushNote);
            }
            _btnRollback.Enabled = _canRollback && !_rollingBack && !_rolledBack;
            _selMode.Enabled = !_reportMode && !_running;
            _chkModeDefault.Enabled = !_reportMode && !_running;
            FitButtons();
        }

        /// <summary>
        /// 底部按钮宽度按文字实测（各语言文案长度不同，写死宽度会截字）：
        /// 文案在运行期会变（运行中/后台提交/重启壳），所以每次改完文案都重新量一次。
        /// </summary>
        private void FitButtons()
        {
            float scale = AppFont.IsLarge ? AppFont.Scale : 1f;
            foreach (var button in new[] { _btnStart, _btnShellOnly, _btnRollback, _btnCommit, _btnPush, _btnClose })
                ButtonFit.Fit(button, DeviceDpi, 88, scale);
        }

        /// <summary>问 I 一次工作树是否干净；I 不可达时保持禁用（提交本来也得走 I）。</summary>
        private async Task RefreshGitStateAsync()
        {
            try
            {
                using var client = new LoopApiClient();
                var status = await client.GitStatusAsync();
                var pending = (status?.Repos ?? []).Where(r => r.Files.Count > 0).ToList();
                _hasGitChanges = pending.Count > 0;
                var blocked = pending.FirstOrDefault(r => r.PushBlocked);
                _pushBlocked = blocked != null;
                _pushNote = blocked?.PushNote ?? "";
            }
            catch
            {
                _hasGitChanges = false;
            }
            if (!IsDisposed) SyncButtons();
        }
        private async void OnCommit(object sender, EventArgs e) => await CommitAsync(push: false);

        private async void OnCommitPush(object sender, EventArgs e) => await CommitAsync(push: true);

        /// <summary>
        /// 迭代结束后提交本次改动：先取预览（每个仓库的文件清单 + token），原样带回再提交。
        /// force 恒为 true：点按钮本身就是显式确认，服务端那道「上一轮失败先别提交」的闸只拦自动调用。
        /// </summary>
        private async Task CommitAsync(bool push)
        {
            if (_gitBusy || _running || _rollingBack) return;
            _gitBusy = true;
            SyncButtons();
            _lblStatus.Text = Localization.T(push ? "IterCommittingPush" : "IterCommitting");
            _btnClose.Text = Localization.T("IterCloseBackground");
            FitButtons();
            Log(Localization.T("IterCommitBackgroundHint"));

            try
            {
                using var client = new LoopApiClient(timeout: TimeSpan.FromMinutes(5));
                var status = await client.GitStatusAsync();
                foreach (var bad in (status?.Repos ?? []).Where(r => !string.IsNullOrWhiteSpace(r.Error)))
                    Log(string.Format(Localization.T("IterSkipRepo"), bad.Id, bad.Error));

                var repos = (status?.Repos ?? []).Where(r => r.Files.Count > 0).ToList();
                if (repos.Count == 0)
                {
                    Log(Localization.T("IterNoChangesLog"));
                    _lblStatus.Text = Localization.T("IterNoChanges");
                    return;
                }

                foreach (var repo in repos)
                    Log(string.Format(Localization.T("IterPreviewRepo"), repo.Id, repo.Branch, repo.Files.Count)
                        + (string.IsNullOrWhiteSpace(repo.DiffStat) ? "" : " · " + repo.DiffStat));

                var tokens = repos.ToDictionary(r => r.Id, r => r.Token, StringComparer.OrdinalIgnoreCase);
                // 只有本地副本的仓库推不出去：只提交不推送，并把原因写进日志（别让用户以为已经同步）
                var blocked = repos.Where(r => r.PushBlocked).ToList();
                bool effectivePush = push && blocked.Count == 0;
                foreach (var repo in blocked)
                    Log(string.Format(Localization.T("IterPushBlockedRepo"), repo.Id, repo.PushNote));
                // 一个仓库一个请求：组件多、推送慢时每完成一个就写一行结果，不必等全部推完才看到东西
                var result = await client.GitCommitEachAsync(
                    repos.Select(r => r.Id), null, effectivePush, tokens,
                    onStart: id => Log(id + " " + Localization.T("IterCommitting")),
                    onDone: repo =>
                    {
                        if (!repo.Ok)
                        {
                            string fail = string.Format(Localization.T("IterRepoFail"), repo.Id, repo.Error);
                            Log(fail);
                            AppLog.Warn("提交失败：" + fail);
                            return;
                        }
                        string extra = !effectivePush && push && blocked.Any(b => b.Id == repo.Id)
                            ? Localization.T("IterPushedSkipped")
                            : push ? (repo.Pushed ? Localization.T("IterPushed") : string.Format(Localization.T("IterPushFailed"), repo.Error)) : "";
                        Log($"OK {repo.Id} {repo.Commit}{extra}");
                        // 每个仓库可能推 origin + 镜像（GitHub → Gitee）：逐个列出来，失败的那个要一眼能认出
                        foreach (var item in repo.Pushes)
                        {
                            string line = (item.Ok ? "✓ " : "✗ ")
                                + (item.Mirror ? Localization.T("IterPushMirror") : Localization.T("IterPushOrigin"))
                                + " " + GitService.TargetLabel(item.Target)
                                + (item.Ok ? "" : " · " + item.Error);
                            Log("    " + line);
                            if (!item.Ok) AppLog.Warn($"推送失败：{repo.Id} {line}");
                        }
                    },
                    force: true);

                bool allOk = result?.Repos is { Count: > 0 } list && list.All(r => r.Ok);
                // 镜像推失败时不能报「已推送」：状态要跟逐远端的实际结果一致
                bool pushFailed = effectivePush && (result?.Repos ?? []).Any(r => r.Pushes.Any(p => !p.Ok));
                string committed = Localization.T(!allOk ? "IterCommitPartial"
                    : pushFailed ? "IterPushPartial"
                    : push ? (effectivePush ? "IterCommittedPush" : "IterCommittedLocalOnly") : "IterCommitted");
                // 提交期间用户可能已经关窗：此时只剩日志，别再碰已销毁的控件
                if (!IsDisposed) _lblStatus.Text = committed;
                if (!allOk || pushFailed) AppLog.Warn("提交结果：" + committed);
            }
            catch (Exception ex)
            {
                AppLog.Error("提交失败", ex);
                Log(Localization.T("IterCommitErrorLog") + ex.Message);
                if (!IsDisposed) _lblStatus.Text = Localization.T("IterCommitFailed");
            }
            finally
            {
                _gitBusy = false;
                if (!IsDisposed)
                {
                    _btnClose.Text = Localization.T("Close");
                    SyncButtons();
                }
                // 提交后工作树多半干净了：按钮跟着关掉
                _ = RefreshGitStateAsync();
            }
        }

        /// <summary>
        /// 结果窗口的手动回退：按计划阶段记下的 A/I 版本退（不按 previous.json——自动回退后那里指向刚判坏的版本）。
        /// 只退 A/I，壳保持当前版本。
        /// </summary>
        private async void OnRollback(object sender, EventArgs e)
        {
            if (_rollingBack || _rolledBack || !_canRollback) return;

            var before = _before == null
                ? null
                : new Dictionary<string, VersionEntry>(_before, StringComparer.OrdinalIgnoreCase);
            var roles = RolesToRestore(before);
            if (roles.Count == 0)
            {
                _canRollback = false;
                _lblStatus.Text = Localization.T("IterAlreadyBefore");
                SyncButtons();
                return;
            }

            string target = string.Join(Localization.T("ListSep"), roles.Select(r => $"{r} {before[r].Version}"));
            if (MessageBox.Show(this, string.Format(Localization.T("IterRollbackAsk"), target),
                    Localization.T("IterRollback"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;

            _rollingBack = true;
            SyncButtons();
            _btnClose.Enabled = false;
            _lblStatus.Text = Localization.T("IterRollingBack");
            Log(Localization.T("IterRollbackLog") + target);

            try
            {
                var steps = await IterationRunner.RollbackAsync(before, Log, local: true);
                if (steps.Count > 0 && steps.All(s => s.Ok))
                {
                    // 下一轮把这两个角色当「未发布」，重编当前源码版本；被退回的 I 可能是旧版，只能改共享基准
                    VersionState.Forget(roles);
                    _rolledBack = true;
                    _lblStatus.Text = Localization.T("IterRolledBack");
                    Log(Localization.T("IterRolledBackLog") + target);
                }
                else
                {
                    string reason = AppNotify.RollbackFailureText(steps);
                    _lblStatus.Text = Localization.T("IterRollbackPartial") + reason;
                    Log(reason);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("退回失败", ex);
                Log(Localization.T("IterRollbackErrorLog") + ex.Message);
                _lblStatus.Text = Localization.T("IterRollbackFailed");
            }
            finally
            {
                _rollingBack = false;
                _btnClose.Enabled = true;
                SyncButtons();
                _ = RefreshGitStateAsync();
            }
        }

        /// <summary>
        /// 报告里没有 Before 时的兜底：只有「成功且没自动回退」的迭代，previous.json 才一定是迭代前版本。
        /// 失败自动回退后 previous 可能指向刚判坏的版本，不能用。
        /// </summary>
        private static Dictionary<string, VersionEntry> PreviousVersions(IterationReport report)
        {
            if (report is not { Ok: true, RolledBack: false }) return null;
            var store = new VersionStore();
            var map = new Dictionary<string, VersionEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (string role in new[] { "a", "i" })
            {
                var entry = store.Previous(role);
                if (entry?.Dir is { Length: > 0 }) map[role] = entry;
            }
            return map.Count > 0 ? map : null;
        }

        /// <summary>当前跑的不是迭代前版本的角色（只算登记的 A/I）。</summary>
        private static List<string> RolesToRestore(IReadOnlyDictionary<string, VersionEntry> before)
        {
            var store = new VersionStore();
            var roles = new List<string>();
            foreach (string role in new[] { "a", "i" })
            {
                if (before == null || !before.TryGetValue(role, out var entry)) continue;
                if (string.IsNullOrWhiteSpace(entry?.Dir) || !Directory.Exists(entry.Dir)) continue;
                if (SameDir(store.Current(role)?.Dir, entry.Dir)) continue;
                roles.Add(role);
            }
            return roles;
        }

        private static bool SameDir(string left, string right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
            try
            {
                return string.Equals(
                    Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private void OnClose(object sender, EventArgs e)
        {
            if (_running)
            {
                _cts?.Cancel();
                return;
            }
            Close();
        }

        /// <summary>「改进此页」：进入控件拾取模式（再点一次本按钮 = 改进整个迭代窗口）。</summary>
        private void OnImprovePage(object sender, EventArgs e)
        {
            if (Owner is not MainForm main) return;
            main.BeginImprovePick(sender as Control ?? _btnImprove, new ImproveTarget("迭代窗口", "迭代确认", "迭代窗体",
                $"{nameof(IterationForm)} → 计划 / 模式 / 进度框（{_workspace}）"));
        }

        private void Log(string line)
        {
            if (string.IsNullOrWhiteSpace(line) || IsDisposed) return;
            line = IterationRunner.ProgressLine(line);
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(Log), line);
                return;
            }
            _txtLog.Text = _txtLog.Text.Length == 0
                ? line
                : _txtLog.Text + Environment.NewLine + line;
            _txtLog.SelectionStart = _txtLog.Text.Length;
            _txtLog.ScrollToCaret();
        }
    }
}
