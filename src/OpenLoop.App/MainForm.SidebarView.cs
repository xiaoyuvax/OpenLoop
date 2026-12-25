using OpenLoop.Service.OpenUI;
using OpenLoop.Service.Storage;

namespace OpenLoop.App
{
    /// <summary>
    /// 「侧栏视图」（会话页右键菜单 / Ctrl+0）：
    /// · 标签栏只保留当前根会话 + 沿 lineage 向下展开的衍生会话（旁路 btw 不自动上标签，只在侧栏浏览器里出现）；
    /// · 切换根会话：旧 lineage 的标签里仍在活动的隐藏保留视图缓存，不活动的丢弃视图；
    ///   重新激活某会话时只补开它仍然活动的衍生会话（关闭后非活动的不会再被拉起）；
    /// · 根会话标签固定在首位（NormalizeTabOrder）；
    /// · 侧栏左栏（壳 `_root` 第 0 列，壳层唯一一份 SidebarExplorer）显示项目/会话浏览器；当前页 TCF 展开时临时收起，关掉 TCF 再放回；
    /// · 进入平铺视图（Ctrl+3 / 平铺视图菜单）即退出侧栏视图。
    /// </summary>
    public partial class MainForm
    {
        private bool _sidebarView;
        private bool _sidebarBusy;
        private string _sidebarRootId = "";
        private readonly Dictionary<object, AntdUI.TabPage> _sidebarStash = new();
        private readonly Dictionary<object, DateTime> _viewSeen = new();
        private readonly System.Windows.Forms.Timer _viewIdle = new() { Interval = 60_000 };
        private bool _viewIdleWired;

        private void EnsureViewIdleTimer()
        {
            if (_viewIdleWired) return;
            _viewIdleWired = true;
            _viewIdle.Tick += (_, _) => CheckIdleViews();
            _viewIdle.Start();
        }

        internal bool SidebarViewActive => _sidebarView;

        private void ToggleSidebarView() => SetSidebarView(!_sidebarView);

        private void SetSidebarView(bool on)
        {
            if (on == _sidebarView)
            {
                if (on) ApplySidebarView();
                return;
            }
            _sidebarView = on;
            if (on)
            {
                EnsureViewIdleTimer();
                _sidebarRootId = IdOf((_tabs.SelectedTab as AntdUI.TabPage)?.Tag as Session ?? null)
                    ?? IdOf((_tabs.SelectedTab as AntdUI.TabPage)?.Tag as LoopView)
                    ?? IdOf(Current);
                if (string.IsNullOrEmpty(_sidebarRootId)) _sidebarRootId = IdOf(_loopView);
                ApplySidebarView();
            }
            else
            {
                SyncSidebarExplorer();
                RestoreSidebarStash();
                RestoreOverviewPageInSidebar();
                _sidebarRootId = "";
                NormalizeTabOrder();
                SaveOpenTabs();
            }
        }

        /// <summary>侧栏视图下「会话」总览标签不出现：从标签栏摘掉（选中它时先把选中移到根会话页）。</summary>
        private void HideOverviewPageInSidebar()
        {
            if (_hidingOverview || !_sidebarView || _overviewPage == null) return;
            if (!_tabs.Pages.Contains(_overviewPage)) return;
            // 只剩总览这一页（还没有可看的会话）：先留着，等挂上会话页再摘
            if (_tabs.Pages.Count <= 1) return;
            _hidingOverview = true;
            try
            {
                if (_tabs.SelectedTab == _overviewPage)
                {
                    var root = SidebarRootPage();
                    var next = root != null && _tabs.Pages.Contains(root) && root != _overviewPage
                        ? root
                        : _tabs.Pages.FirstOrDefault(p => p != _overviewPage);
                    if (next != null) _tabs.SelectTab(next);   // 先选走：ShowPage 顺带把总览页 Showed 置 false
                }
                if (_tabs.Pages.Contains(_overviewPage) && _tabs.SelectedTab != _overviewPage)
                    _tabs.Pages.Remove(_overviewPage);
            }
            finally
            {
                _hidingOverview = false;
            }
        }

        private bool _hidingOverview;

        /// <summary>退出侧栏视图：「会话」总览页放回标签栏首位，选中页保持退出前那一页。</summary>
        private void RestoreOverviewPageInSidebar()
        {
            if (_overviewPage == null || _tabs.Pages.Contains(_overviewPage)) return;
            var current = _tabs.SelectedTab;
            _tabs.Pages.Insert(0, _overviewPage);
            if (current != null && _tabs.Pages.Contains(current)) _tabs.SelectedTab = current;
        }

        /// <summary>退出侧栏视图：把藏起来的（活动、保留视图缓存的）标签页放回标签栏。</summary>
        private void RestoreSidebarStash()
        {
            foreach (var kv in _sidebarStash.ToList())
            {
                var page = kv.Value;
                if (page == null || page.IsDisposed) { _sidebarStash.Remove(kv.Key); continue; }
                if (!_tabs.Pages.Contains(page)) _tabs.Pages.Add(page);
            }
            _sidebarStash.Clear();
        }

        private object OwnerOf(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            var s = _sessions.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            if (s != null) return s;
            var loop = LoopOf(id);
            return loop;
        }

        private AntdUI.TabPage PageOf(object owner) => owner switch
        {
            Session s => s.Page,
            LoopView l => _loops.TryGetValue(LoopKey(l.Workspace, l.SessionId), out var e) ? e.Page : null,
            _ => null
        };

        private static bool IsBtwOwner(object owner) => owner switch
        {
            Session s => s.IsSideWork || string.Equals(s.Purpose, SessionLineage.Btw, StringComparison.OrdinalIgnoreCase),
            LoopView l => string.Equals(l.Purpose, SessionLineage.Btw, StringComparison.OrdinalIgnoreCase),
            _ => false
        };

        /// <summary>根 + 沿 lineage 向下展开的全部衍生会话（所有用途，多层）。</summary>
        private List<object> LineageOwners(object root)
        {
            var result = new List<object>();
            var links = SessionLineage.All();
            var bySource = new Dictionary<string, List<SessionLink>>(StringComparer.OrdinalIgnoreCase);
            foreach (var link in links)
            {
                if (string.IsNullOrWhiteSpace(link?.SourceId) || string.IsNullOrWhiteSpace(link.Id)) continue;
                if (!bySource.TryGetValue(link.SourceId, out var list)) bySource[link.SourceId] = list = [];
                list.Add(link);
            }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<object>();
            queue.Enqueue(root);
            while (queue.Count > 0)
            {
                var owner = queue.Dequeue();
                string id = IdOf(owner);
                if (id == null || !seen.Add(id)) continue;
                result.Add(owner);
                if (!bySource.TryGetValue(id, out var children)) continue;
                foreach (var link in children)
                {
                    var child = OwnerOf(link.Id);
                    if (child != null) queue.Enqueue(child);
                }
            }
            return result;
        }

        private void EnsureOwnerTab(object owner)
        {
            if (InTiled(owner)) return;   // 已在平铺/协作视图里的不另挂标签页
            switch (owner)
            {
                case Session session:
                    EnsureView(session);
                    if (session.Page != null && !_tabs.Pages.Contains(session.Page))
                    {
                        _sidebarStash.Remove(owner);
                        _tabs.Pages.Add(session.Page);
                        UpdateTabIcon(session.Page);
                    }
                    break;
                case LoopView loop:
                    if (_loops.TryGetValue(LoopKey(loop.Workspace, loop.SessionId), out var entry)
                        && !_tabs.Pages.Contains(entry.Page))
                    {
                        _sidebarStash.Remove(owner);
                        _tabs.Pages.Add(entry.Page);
                        UpdateTabIcon(entry.Page);
                    }
                    break;
            }
        }

        private void ApplySidebarView()
        {
            if (!_sidebarView || _sidebarBusy || _closing) return;
            var root = OwnerOf(_sidebarRootId);
            if (root == null) return;
            _sidebarBusy = true;
            try
            {
                var lineage = LineageOwners(root);
                var ids = new HashSet<string>(lineage.Select(IdOf).Where(i => i != null), StringComparer.OrdinalIgnoreCase);

                // 0) 藏起来的旧标签（stash）：已不活动的丢弃视图（规则：切走时非活动的就丢），活动的留着。
                //    已经挂回标签栏的（新建/重开时挂回的）从 stash 摘掉：不能当旧标签关掉，否则刚点开的页会被立刻收走。
                foreach (var kv in _sidebarStash.ToList())
                {
                    if (kv.Value != null && _tabs.Pages.Contains(kv.Value))
                    {
                        _sidebarStash.Remove(kv.Key);
                        continue;
                    }
                    if (IsActiveOwner(kv.Key)) continue;
                    _sidebarStash.Remove(kv.Key);
                    if (kv.Value == null || kv.Value.IsDisposed) continue;
                    CloseTab(kv.Value);
                }

                // 1) 不属于当前 lineage 的会话标签：活动 → 藏起来（保留视图缓存）；不活动 → 关掉（丢弃视图）
                foreach (var page in _tabs.Pages.ToList())
                {
                    if (page.Tag is TiledView tiled && tiled.IsCollab)
                    {
                        // 协作平铺页不属于当前 lineage（旧根那批成员）：解散它、成员还原成标签页，
                        // 再按同一条规则处理（属当前 lineage 保留；活动 → 藏起来；不活动 → 关掉）
                        bool belongs = tiled.Items.Any(i => IdOf(i.Owner) is { } oid && ids.Contains(oid));
                        if (belongs) continue;
                        var members = tiled.Items.ToList();
                        _tabs.Pages.Remove(page);
                        tiled.Dispose();
                        foreach (var item in members)
                        {
                            ReopenTiledItem(item);
                            var memberPage = PageOf(item.Owner);
                            if (memberPage == null) continue;
                            string mid = IdOf(item.Owner);
                            if (mid != null && ids.Contains(mid)) continue;
                            if (IsActiveOwner(item.Owner))
                            {
                                _tabs.Pages.Remove(memberPage);
                                _sidebarStash[item.Owner] = memberPage;
                            }
                            else if (_tabs.Pages.Contains(memberPage))
                            {
                                CloseTab(memberPage);
                            }
                        }
                        continue;
                    }
                    if (page.Tag is not (Session or LoopView)) continue;
                    string id = IdOf(page.Tag);
                    if (id != null && ids.Contains(id)) continue;
                    if (IsActiveOwner(page.Tag))
                    {
                        _tabs.Pages.Remove(page);
                        _sidebarStash[page.Tag] = page;
                    }
                    else
                    {
                        CloseTab(page);
                    }
                }

                // 2) 拉起仍活动的衍生会话（根无条件）；旁路不自动上标签
                //    协作视图（平铺页）在时，它替代根会话的标签位：根页签收起（留在 stash，不挂回）
                bool collabPageShowing = _tabs.Pages.Any(p => p.Tag is TiledView t && t.IsCollab);
                foreach (var owner in lineage)
                {
                    bool isRoot = ReferenceEquals(owner, root);
                    if (!isRoot && !IsActiveOwner(owner)) continue;
                    if (!isRoot && IsBtwOwner(owner)) continue;
                    if (isRoot && collabPageShowing)
                    {
                        var rootPage = PageOf(owner);
                        if (rootPage != null && _tabs.Pages.Contains(rootPage))
                        {
                            _tabs.Pages.Remove(rootPage);
                            _sidebarStash[owner] = rootPage;
                        }
                        continue;
                    }
                    EnsureOwnerTab(owner);
                }

                // 3) 根固定首位 + 侧栏浏览器
                NormalizeTabOrder();
                SyncSidebarExplorer();
                HideOverviewPageInSidebar();
                SaveOpenTabs();
            }
            finally
            {
                _sidebarBusy = false;
            }
        }

        private void OnSidebarTabChanged()
        {
            if (!_sidebarView || _sidebarBusy || _closing) return;
            var owner = (_tabs.SelectedTab as AntdUI.TabPage)?.Tag;
            if (owner is not (Session or LoopView)) return;
            string id = IdOf(owner);
            if (string.IsNullOrWhiteSpace(id)) return;
            _sidebarStash.Remove(owner);   // 用户手动打开的会话从隐藏缓存转正
            RememberViewSeen(owner);
            if (string.Equals(id, _sidebarRootId, StringComparison.OrdinalIgnoreCase)) return;
            // 当前 lineage 里的会话（用户在浏览器里手动打开）：留在序列中，不改根
            var root = OwnerOf(_sidebarRootId);
            if (root != null && LineageOwners(root).Any(o => string.Equals(IdOf(o), id, StringComparison.OrdinalIgnoreCase))) return;
            _sidebarRootId = id;
            ApplySidebarView();
        }

        /// <summary>
        /// 侧栏视图下协作平铺页被用户关掉（dismiss）：协作成员按 lineage 回到标签栏，
        /// 根会话页签也从 stash 归位，并把根重新设为首位。
        /// </summary>
        private void OnCollabDismissedInSidebarView(IReadOnlyList<TiledItem> items)
        {
            if (items == null || items.Count == 0) return;
            string rootId = _sidebarRootId;
            // 协作页的发起方（主控）是固定置顶的那一项；没置顶就取第一项
            var pinned = items.FirstOrDefault(i => i.Pinned) ?? items[0];
            string pinnedId = IdOf(pinned.Owner);
            if (!string.IsNullOrWhiteSpace(pinnedId)) rootId = pinnedId;
            if (string.IsNullOrWhiteSpace(rootId)) return;
            _sidebarRootId = rootId;
            foreach (var item in items)
            {
                if (item.Owner is Session or LoopView) EnsureOwnerTab(item.Owner);
            }
            // 根页签若还在 stash：放回标签栏
            var root = OwnerOf(rootId);
            if (root != null)
            {
                var rootPage = PageOf(root);
                if (rootPage != null && _sidebarStash.Remove(root) && !_tabs.Pages.Contains(rootPage))
                    _tabs.Pages.Add(rootPage);
            }
            NormalizeTabOrder();
            SyncSidebarExplorer();
            SaveOpenTabs();
        }

        private bool _sidebarShown;

        /// <summary>壳层唯一一份侧栏浏览器：侧栏视图开着、且当前页的 TCF 没展开时显示（TCF 展开时临时收起）。</summary>
        private void SyncSidebarExplorer()
        {
            if (_sidebarExplorer == null || _sidebarExplorer.IsDisposed) return;
            bool show = _sidebarView && !SelectedTargetExpanded();
            if (_sidebarShown != show)
            {
                _sidebarShown = show;
                _sidebarExplorer.Visible = show;
                _root.ColumnStyles[0].Width = show ? Dip(280) : 0;
                _root.PerformLayout();
            }
            if (!show) return;
            _sidebarExplorer.RefreshList();
            if (_sidebarExplorer.TickPulse(_tabPulsePhase) && !_tabPulse.Enabled) _tabPulse.Start();
        }

        /// <summary>当前选中页（会话/Loop 视图）的 TCF 是否展开：展开时壳左侧的工作区列让位。</summary>
        private bool SelectedTargetExpanded()
        {
            var pane = (_tabs.SelectedTab as AntdUI.TabPage)?.Tag switch
            {
                Session s => s.View?.TargetPane,
                LoopView l => l.TargetPane,
                _ => null
            };
            return pane?.IsExpanded == true;
        }

        private void WireExplorer(SidebarExplorer explorer)
        {
            if (explorer == null) return;
            explorer.Sessions = () => _sessions;
            explorer.Loops = () => LoopIndex.List();
            explorer.Projects = () => _settings.Projects;
            explorer.LiveLoop = loop => _loops.TryGetValue(LoopKey(loop.Workspace, loop.SessionId), out var entry)
                ? entry.View
                : null;
            explorer.OpenRequested += OpenFromExplorer;
            explorer.OpenActiveRequested += OpenActiveSessions;
            explorer.NewSessionRequested += OpenNewSessionTab;
            explorer.LedgerRequested += OpenLedgerForWorkspace;
            explorer.RemoveProjectRequested += OnRemoveProjectRequested;
            explorer.CloseRequested += () => SetSidebarView(false);
        }

        /// <summary>当前页的侧栏浏览器（侧栏视图关闭、TCF 展开或停在总览页时为 null）。</summary>
        private SidebarExplorer ActiveExplorer() => SyncVisible() ? _sidebarExplorer : null;

        private bool SyncVisible() => _sidebarView && _sidebarExplorer is { IsDisposed: false, Visible: true };

        /// <summary>
        /// 侧栏浏览器点一条会话：与当前根同 lineage → 追加/切到该标签页（根不变）；
        /// 非同 lineage → 切换根会话（旧 lineage 按侧栏视图规则收起/关闭）。
        /// </summary>
        private void OpenFromExplorer(object owner)
        {
            if (owner == null) return;
            string id = IdOf(owner);
            if (string.IsNullOrWhiteSpace(id)) return;
            if (_sidebarView)
            {
                var root = OwnerOf(_sidebarRootId);
                bool sameLineage = root != null && LineageOwners(root)
                    .Any(o => string.Equals(IdOf(o), id, StringComparison.OrdinalIgnoreCase));
                if (!sameLineage)
                {
                    _sidebarRootId = id;
                    switch (owner)
                    {
                        case Session session: ShowSession(session); break;
                        case LoopRef loop: EnsureLoop(loop.Workspace, true, loop.SessionId); break;
                    }
                    ApplySidebarView();
                    return;
                }
                switch (owner)
                {
                    case Session session:
                        EnsureOwnerTab(session);
                        if (session.Page != null && _tabs.Pages.Contains(session.Page)) _tabs.SelectTab(session.Page);
                        break;
                    case LoopRef loop:
                        var view = EnsureLoop(loop.Workspace, select: false, sessionId: loop.SessionId);
                        if (view != null && _loops.TryGetValue(LoopKey(view.Workspace, view.SessionId), out var entry))
                        {
                            if (!_tabs.Pages.Contains(entry.Page)) _tabs.Pages.Add(entry.Page);
                            _tabs.SelectTab(entry.Page);
                        }
                        break;
                }
                return;
            }
            switch (owner)
            {
                case Session session: ShowSession(session); break;
                case LoopRef loop: EnsureLoop(loop.Workspace, true, loop.SessionId); break;
            }
        }

        private AntdUI.TabPage SidebarRootPage()
        {
            if (!_sidebarView) return null;
            var root = OwnerOf(_sidebarRootId);
            return root != null ? PageOf(root) : null;
        }

        // ── 活动视图闲置回收：超过 IdleRecycleMinutes（设置页「闲置对象回收」，0=不回收）未被用户激活就放下视图，后台继续跑 ──

        private void RememberViewSeen(object owner)
        {
            if (owner == null) return;
            _viewSeen[owner] = DateTime.UtcNow;
        }

        private void CheckIdleViews()
        {
            if (_closing) return;
            foreach (var session in _sessions.ToList())
            {
                if (session.View == null || session.Page == null) continue;
                if (_tabs.SelectedTab == session.Page) continue;
                if (InTiled(session) || _floatingWindows.ContainsKey(session)) continue;
                if (!session.View.CanRecycleIdleView) continue;
                int minutes = LoopAppLayout.IdleMinutes(session.Workspace);
                if (minutes <= 0) continue;
                var seen = _viewSeen.TryGetValue(session, out var at) ? at : session.LastActiveAt.ToUniversalTime();
                if ((DateTime.UtcNow - seen).TotalMinutes < minutes) continue;
                ReleaseSessionViewForIdle(session);
            }
            foreach (var entry in _loops.Values.ToList())
            {
                var view = entry.View;
                if (view == null || entry.Page == null) continue;
                if (_tabs.SelectedTab == entry.Page) continue;
                if (InTiled(view) || _floatingWindows.ContainsKey(view)) continue;
                if (!view.CanRecycleIdleView) continue;
                int minutes = LoopAppLayout.IdleMinutes(view.Workspace);
                if (minutes <= 0) continue;
                var seen = _viewSeen.TryGetValue(view, out var at) ? at : DateTime.UtcNow;
                if ((DateTime.UtcNow - seen).TotalMinutes < minutes) continue;
                ReleaseLoopViewForIdle(view);
            }
        }

        private void ReleaseSessionViewForIdle(Session session)
        {
            if (session?.View is not { } view) return;
            var page = session.Page;
            // 与 ReleaseSessionView 同一收摊口径（不调 Shutdown：那会写盘/给留言板发结束；这里只放下视图）
            // 注意：Session 的 TabPage 由 CreateSession 建、ShowSession 复用，这里只摘控件不 Dispose 页面
            _tabs.Pages.Remove(page);
            page?.Controls.Remove(view);
            session.ReleasedTurns = session.Book.Turns.Count;
            session.View = null;
            view.Dispose();
            session.Book.Clear();
            _viewSeen.Remove(session);
            _sidebarStash.Remove(session);
            RefreshOverview();
        }

        private void ReleaseLoopViewForIdle(LoopView view)
        {
            string key = LoopKey(view.Workspace, view.SessionId);
            if (!_loops.TryGetValue(key, out var entry) || !ReferenceEquals(entry.View, view)) return;
            var page = entry.Page;
            // 与 ReleaseLoopView 同一口径：不调 Shutdown（会话在 I 里还活着，只是壳不再看它）
            _loops.Remove(key);
            if (_loopView == view) { _loopView = null; _loopPage = null; }
            _tabs.Pages.Remove(page);
            page?.Controls.Remove(view);
            view.Dispose();
            if (page != null && page.Parent == null) page.Dispose();
            _viewSeen.Remove(view);
            _sidebarStash.Remove(view);
            RefreshOverview();
        }
    }
}
