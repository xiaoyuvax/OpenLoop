using System.Text;
using System.Text.Json;
using Common.Logging;
using Microsoft.Web.WebView2.Core;
using Puppet.Core;
using Puppet.Core.AppAgent;
using Puppet.Core.Extentions;
using OpenLoop.Assets;
using OpenLoop.Service.OpenUI;

namespace OpenLoop.App
{
    /// <summary>页面能问到的本会话状态（只读快照，不含别的会话）。</summary>
    public sealed record LoopAppSessionState(bool Busy, string Model, string Title, int QueueLength);

    /// <summary>
    /// 一个会话的内嵌浏览器向 agent 暴露的接口（Puppet 实例 <c>LoopApp-&lt;会话id&gt;</c>）。
    ///
    /// 会话边界全靠这个形状：实例在 <see cref="Configure"/> 时绑定 owner，
    /// 所有 action 的签名里都没有会话参数——页面无论怎么调用都指不到别的会话。
    /// 页面经 <c>chrome.webview.postMessage</c> 进来（见 OnWebMessage），不经端口、不需要 key。
    /// </summary>
    public partial class BrowserView : IPuppet
    {
        /// <summary>WebView2 虚拟域：把本会话的 LoopApps 目录当成一个站点。</summary>
        internal const string VirtualHost = "openui.local";

        private string _owner = "";
        private string _loopAppsRoot = "";
        private bool _registered;
        private bool _mapped;
        private string _shimId;
        private System.Windows.Forms.Timer _collapseTimer;

        /// <summary>agent 本次显式指定的呈现方式（dock|float；空=按布局自动判定）。</summary>
        private string _windowMode = "";

        /// <summary>归一化后的独立窗口关闭键（如 <c>ctrl+w</c>；空=不设，关窗靠窗口 X）。</summary>
        private string _closeKey = "";

        [PuppetIgnore] string IPuppet.AgentAccessKey => PuppetKeyVault.GlobalKey;
        [PuppetIgnore] ILog IPuppet.AgentLog => AppLog.Log;

        string IPuppet.AgentInstanceName => "LoopApp-" + (string.IsNullOrWhiteSpace(_owner) ? "unknown" : _owner);

        /// <summary>本浏览器所属会话 id（只用于实例名与人看；任何 action 都不接受它做参数）。</summary>
        [PuppetIgnore] public string Owner => _owner;

        /// <summary>读本会话状态（宿主注入：BrowserView 不认识 Session）。</summary>
        [PuppetIgnore] public Func<LoopAppSessionState> StateProvider { get; set; }

        /// <summary>把页面数据作为一条用户消息入队本会话；返回一句结果说明。</summary>
        [PuppetIgnore] public Func<string, string> SubmitHandler { get; set; }

        /// <summary>停止本会话当前轮；返回是否本来在跑。</summary>
        [PuppetIgnore] public Func<bool> StopHandler { get; set; }

        /// <summary>
        /// 绑定 owner 与该会话的 LoopApps 目录，并把本视图注册成会话级 Puppet 实例。
        /// 「网页」页创建时由宿主调用；重复调用只更新路径，不重复注册。
        /// 不建目录：落盘由 <see cref="LoopAppPaths.Create"/> 这类写入口负责。
        /// </summary>
        public void Configure(string owner, string loopAppsRoot)
        {
            _owner = (owner ?? "").Trim();
            string root = loopAppsRoot ?? "";
            if (!string.Equals(_loopAppsRoot, root, StringComparison.OrdinalIgnoreCase)) _mapped = false;
            _loopAppsRoot = root;
            if (_registered || string.IsNullOrWhiteSpace(_owner)) return;
            PuppetRegistry.Register(this);
            _registered = true;
        }

        // ---- 页面可直接调的 action（A 面/B 面同名；页面经消息桥进来） ----

        /// <summary>读本会话状态。</summary>
        [PuppetAction(Desc = "读本会话状态：busy / model / title / queueLen")]
        public string SessionState()
        {
            var state = StateProvider?.Invoke();
            if (state == null) return "{\"busy\":false}";
            return JsonSerializer.Serialize(new
            {
                busy = state.Busy,
                model = state.Model ?? "",
                title = state.Title ?? "",
                queueLen = state.QueueLength
            });
        }

        /// <summary>把页面提交的数据作为一条用户消息放进本会话队列（唯一会唤醒 agent 的动作）。</summary>
        [PuppetAction(Desc = "把页面提交的数据作为一条用户消息放进本会话队列；collapse=false 用于需要页面常开的场景（如核验表）")]
        public OperationResult SessionSubmit(string text, string tag = "task", bool collapse = true)
        {
            if (string.IsNullOrWhiteSpace(text)) return OperationResult.Failure("text 为空");
            var handler = SubmitHandler;
            if (handler == null) return OperationResult.Failure("这个浏览器没有绑定会话");
            string message = handler(text.Trim());
            if (collapse) CollapseAfterSubmit();
            return OperationResult.Success(message ?? "已提交", new { accepted = true });
        }

        /// <summary>
        /// 页面交回数据后立刻收起网页页：用户点完按钮看到窗口自己消失，才算「提交生效」。
        /// 只等轮次收尾再收在长轮次里等于没反应——2026-11-29 实测：用户点了确认按钮，
        /// 窗口不关、会话也没动静，以为接线坏了。
        /// 延后一拍再收：回执要先送到页面，按钮才来得及变成「已提交」。
        /// </summary>
        private void CollapseAfterSubmit()
        {
            if (IsDisposed || _collapseTimer != null) return;
            var timer = new System.Windows.Forms.Timer { Interval = 250 };
            _collapseTimer = timer;
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                timer.Dispose();
                if (ReferenceEquals(_collapseTimer, timer)) _collapseTimer = null;
                if (!IsDisposed) HideAndCollapse();
            };
            timer.Start();
        }

        /// <summary>撤掉还没到点的「提交后收起」（新一轮任务开始时用）。</summary>
        private void CancelCollapseAfterSubmit()
        {
            var timer = _collapseTimer;
            _collapseTimer = null;
            if (timer == null) return;
            timer.Stop();
            timer.Dispose();
        }

        /// <summary>新一轮任务开始（打开 LoopApp）：清掉上一轮没到点的收起与「用户已停靠」的意愿。</summary>
        private void ResetSubmitted()
        {
            CancelCollapseAfterSubmit();
            _userDocked = false;
            _windowMode = "";
            _closeKey = "";
        }

        /// <summary>停止本会话当前轮。</summary>
        [PuppetAction(Desc = "停止本会话当前轮")]
        public OperationResult SessionStop()
            => StopHandler?.Invoke() == true
                ? OperationResult.Success("已停止本会话当前轮")
                : OperationResult.Failure("本会话没有在运行");

        /// <summary>
        /// 打开本会话的一个 LoopApp。<paramref name="target"/> 收应用目录名，也收完整页面 URL
        /// （agent 手上常常是 <c>LoopAppPaths.Url(name)</c> 那个串，别让它因为多传了个 URL 就失败）。
        /// </summary>
        [PuppetAction(Desc = "打开本会话的一个 LoopApp：name 是应用目录名（也接受页面 URL）；window=dock|float|auto；closeKey 是独立窗口的关闭键")]
        public OperationResult LoopAppOpen(string target, string window = null, string closeKey = null)
        {
            string slug = SlugOf(target);
            if (string.IsNullOrWhiteSpace(_loopAppsRoot))
                return OperationResult.Failure("这个浏览器没有绑定会话工作区");
            if (string.IsNullOrWhiteSpace(slug))
                return OperationResult.Failure("name 为空");
            if (!File.Exists(Path.Combine(_loopAppsRoot, slug.Replace('/', Path.DirectorySeparatorChar), "index.html")))
                return OperationResult.Failure($"还没有这个 LoopApp：{slug}");

            string url = LoopAppPaths.Url(slug);
            ResetSubmitted();
            _windowMode = NormalizeWindowMode(window);
            _closeKey = LoopAppKey.Normalize(closeKey);
            if (!Navigate(url, out string error)) return OperationResult.Failure(error);
            // LoopApp 是给人点的：打开即解锁（普通网页仍按原语义锁着）
            SetInteract(true);
            return OperationResult.Success("已打开 " + slug, url);
        }

        /// <summary>
        /// 把 markdown 表格直接渲染进浏览器，不写盘：导航到 about:blank 再注入一段自包含脚本。
        /// 比 create→write→open 快一个数量级，适合点表格标签即时展示。
        /// </summary>
        [PuppetAction(Desc = "把 markdown 表格直接渲染进本会话的浏览器（不写盘、最快）；window=dock|float")]
        public OperationResult LoopAppTable(string markdown, string window = null)
        {
            if (string.IsNullOrWhiteSpace(markdown))
                return OperationResult.Failure("markdown 为空");
            if (string.IsNullOrWhiteSpace(_loopAppsRoot))
                return OperationResult.Failure("这个浏览器没有绑定会话工作区");

            ResetSubmitted();
            _windowMode = NormalizeWindowMode(window);
            _closeKey = "";
            if (!Navigate("about:blank", out string error)) return OperationResult.Failure(error);

            // 页面是空白壳，真正的渲染由这步脚本注入：等导航完成再写内容
            return InjectTableAfterLoad(markdown);
        }

        /// <summary>导航到空白页后把表格内容注入进去（导航是异步的，脚本要等文档就绪）。</summary>
        private OperationResult InjectTableAfterLoad(string markdown)
        {
            string js = LoopAppTableRender.Script(markdown);
            if (!EnsureCore(out string initError)) return OperationResult.Failure(initError);
            try
            {
                // 轮询等文档就绪（最长 20 秒与 WebView2 泵一致），就绪后注入渲染脚本
                long start = Environment.TickCount64;
                string ready = "false";
                while (Environment.TickCount64 - start < WaitTimeoutMs)
                {
                    if (!Eval("document.readyState", out ready, out _) || ready == "\"loading\"")
                    {
                        Thread.Sleep(10);
                        continue;
                    }
                    break;
                }
                if (!Eval(js, out string value, out string jsError)) return OperationResult.Failure(jsError);
                SetInteract(true);
                FitTableWindow(value);
                return OperationResult.Success("已渲染表格", value);
            }
            catch (Exception ex)
            {
                return OperationResult.Failure("渲染表格失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 表格渲染完后按自然尺寸决定呈现：窄表留在侧栏，宽表弹独立窗口并让窗口贴合内容。
        /// 宽度判据 = 表格自然宽（max-content）比侧栏可用宽宽，或渲染脚本量出横向溢出；
        /// agent 显式指定了 dock/float 就按它来，不再看内容。
        /// </summary>
        private void FitTableWindow(string value)
        {
            var metric = LoopAppLayout.ParseTableMetric(value);
            if (metric == null || metric.Width <= 0) return;
            if (_userDocked) return;   // 用户自己关过窗 = 他要停靠：不再自动浮出
            if (_windowMode == "dock") return;
            if (_windowMode != "float")
            {
                // 表格自然宽是 WebView 的 CSS 像素（DIP），侧栏宽度要换算成 DIP 再比（250% DPI 下直接比物理像素会误判）
                int sideWidth = (int)Math.Round(ClientSize.Width * 96.0 / DeviceDpi);
                if (metric.Width <= sideWidth && metric.OverflowX <= LoopAppLayout.OverflowTolerance)
                    return;   // 窄表：留在侧栏即可
            }
            FitFloat(metric.Width, metric.Height);
        }

        /// <summary>
        /// 浮出独立窗口并按内容尺寸自适应：客户区 = 内容自然尺寸 + 留白，封顶屏幕工作区 90%，开好后居中。
        /// 封顶后仍放不下的表格由 table-wrap 的滚动条承接（自然且必要）。
        /// </summary>
        private void FitFloat(int width, int height)
        {
            OnUi(() =>
            {
                if (IsDisposed) return;
                if (!IsUndocked) Undock();
                else WindowFocus.ShowOrActivate(_undocked);
                if (!IsUndocked) return;
                // 内容尺寸是 DIP、屏幕工作区是物理像素：换算交给纯函数（LoopAppLayout.FitWindow），避免 250% 下算错
                var area = Screen.FromControl(_undocked).WorkingArea;
                var (w, h) = LoopAppLayout.FitWindow(width, height, area.Width, area.Height, DeviceDpi / 96.0);
                _undocked.ClientSize = new Size(w, h);
                CenterOnScreen();
            });
        }

        /// <summary>把独立窗口在所在屏的工作区里居中（CenterScreen 只在 Show 时定位一次，改过尺寸要重算）</summary>
        private void CenterOnScreen()
        {
            if (!IsUndocked) return;
            var area = Screen.FromControl(_undocked).WorkingArea;
            var bounds = _undocked.Bounds;
            _undocked.Location = new Point(
                area.Left + (area.Width - bounds.Width) / 2,
                area.Top + (area.Height - bounds.Height) / 2);
        }

        /// <summary>
        /// 重新加载当前 LoopApp。
        /// 不用 <c>location.reload()</c>：经脚本触发的 reload 在 WebView2 里会被静默丢弃
        /// （实测页面时间戳不动），而重新 Navigate 到同一个 URL 是确定生效的。
        /// </summary>
        [PuppetAction(Desc = "重新加载本会话的 LoopApp（改完文件用这个，不要用 location.reload()）")]
        public OperationResult LoopAppReload()
        {
            string url = Url;
            if (!IsLoopAppPage) return OperationResult.Failure("当前页面不是 LoopApp（先 LoopAppOpen）");
            // 每次都生成新时间戳（先剥掉旧的 ?t=）：复用旧时间戳会让 reload 导航到同一 URL，
            // WebView2 启发式缓存直接复用旧页面，reload 变成空操作（2026-11-26 实测复现）
            int q = url.IndexOf('?');
            if (q >= 0) url = url.Substring(0, q);
            string fresh = url + "?t=" + DateTimeOffset.Now.ToUnixTimeMilliseconds();
            return Navigate(fresh, out string error)
                ? OperationResult.Success("已重新加载", fresh)
                : OperationResult.Failure(error);
        }

        /// <summary>在页面里执行 JS，返回 WebView2 的 JSON 结果串（字符串结果带引号）。</summary>
        [PuppetAction(Desc = "在本会话的 LoopApp 里执行 JS；改完文件用 LoopAppReload")]
        public OperationResult LoopAppEval(string js)
        {
            if (string.IsNullOrWhiteSpace(js)) return OperationResult.Failure("js 为空");
            if (!IsLoopAppPage) return OperationResult.Failure("当前页面不是 LoopApp（先 LoopAppOpen）");
            return Eval(js, out string value, out string error)
                ? OperationResult.Success("已执行", value)
                : OperationResult.Failure(error);
        }

        /// <summary>截当前页面；PNG 经 Puppet asset 通道返回（agent 可直接下载，不落临时文件路径）。</summary>
        [PuppetAction(Desc = "截取本会话 LoopApp 的当前画面，PNG 作为可下载产物返回")]
        public OperationResult LoopAppShot()
        {
            if (!Screenshot(out string png, out string error)) return OperationResult.Failure(error);
            return OperationResult.Success("已截图",
                new PuppetArtifact("loopapp-" + LoopAppPaths.Slug(_owner) + ".png", "image/png", Convert.FromBase64String(png)));
        }

        /// <summary>浏览器状态：锁定/浮动/地址。</summary>
        public string LoopAppState
            => $"{(_interact ? "unlocked" : "locked")} | {(IsUndocked ? "undocked" : "docked")} | {Url}";

        [PuppetAction(Desc = "把本会话的 LoopApp 搬进独立窗口；closeKey 是关闭键（如 Ctrl+W）")]
        public OperationResult LoopAppUndock(string closeKey = null)
        {
            if (!string.IsNullOrWhiteSpace(closeKey)) _closeKey = LoopAppKey.Normalize(closeKey);
            Undock();
            ApplyCloseKey();
            return OperationResult.Success(_closeKey.Length > 0
                ? $"已搬进独立窗口，按 {_closeKey} 关闭"
                : "已搬进独立窗口（关窗用窗口右上角的 X）");
        }

        /// <summary>
        /// 关闭独立窗口并销毁页面：页面内的关闭按钮、注入的关闭键都走这里。
        /// 关窗本身交给 <see cref="Undock"/> 挂的 FormClosed——销毁语义只写在那一处。
        /// 不留 WebView2 在后台占内存，下次 open 重新建。
        /// </summary>
        [PuppetAction(Desc = "关闭独立窗口并销毁本页（释放 WebView2）；页面也可自己调")]
        public OperationResult LoopAppKeyClose()
        {
            if (!IsUndocked) return OperationResult.Success("当前在侧栏，没有独立窗口");
            CloseAndDispose();
            return OperationResult.Success("已关闭独立窗口并销毁页面");
        }

        private void CloseAndDispose()
        {
            OnUi(() =>
            {
                if (IsUndocked) { _undocked.Close(); return; }
                Touch();
                (IdleExpired ?? CollapseRequested)?.Invoke();
            });
        }

        /// <summary>
        /// 把关闭键注入当前页面（导航完成与 undock 时各调一次）。
        /// 页面自己不用写监听：注入的是捕获阶段 keydown，焦点在输入框里也收得到。
        /// </summary>
        private void ApplyCloseKey()
        {
            string script = LoopAppKey.Script(_closeKey);
            if (script.Length == 0 || !IsLoopAppPage || !_ready) return;
            Eval(script, out _, out _);
        }

        private static string NormalizeWindowMode(string mode)
        {
            string text = (mode ?? "").Trim().ToLowerInvariant();
            return text is "dock" or "float" ? text : "";
        }

        [PuppetAction(Desc = "把独立窗口里的 LoopApp 搬回右侧栏")]
        public OperationResult LoopAppDock()
        {
            BringBack();
            return OperationResult.Success("已搬回右侧栏");
        }

        [PuppetAction(Desc = "解锁/锁定：解锁后用户可以直接点按 LoopApp")]
        public OperationResult LoopAppInteract(bool enabled)
        {
            SetInteract(enabled);
            return OperationResult.Success(enabled ? "已解锁：用户可以操作" : "已锁定：由 Agent 控制");
        }

        /// <summary>当前页面是不是本会话的 LoopApp（而不是外部网页）。</summary>
        private bool IsLoopAppPage
            => (Url ?? "").StartsWith("https://" + VirtualHost + "/", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 从「目录名」或「页面 URL」里取出相对落盘根的目标路径（<c>会话/应用</c>，旧布局是 <c>应用</c>）。
        /// 认 <c>https://openui.local/&lt;会话&gt;/&lt;应用&gt;/...</c>，其余按名字归一（逐段 slug）。
        /// </summary>
        private static string SlugOf(string target)
        {
            string text = (target ?? "").Trim();
            if (text.Length == 0) return "";
            foreach (string prefix in new[] { "https://" + VirtualHost + "/", "http://" + VirtualHost + "/" })
            {
                if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                text = text[prefix.Length..];
                int cut = text.IndexOfAny(['?', '#']);
                if (cut >= 0) text = text[..cut];
                break;
            }
            var parts = text.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (parts.Count > 1 && parts[^1].Equals("index.html", StringComparison.OrdinalIgnoreCase))
                parts.RemoveAt(parts.Count - 1);
            return string.Join('/', parts.Select(LoopAppPaths.Slug));
        }

        /// <summary>
        /// 把 <c>https://openui.local</c> 映射到本会话的 LoopApps 目录。
        /// 纯读路径：目录不存在就直接回 false，建目录是写入口（<see cref="LoopAppPaths.Create"/>）的事。
        /// 需要时先把 WebView2 建起来——第一次 <see cref="LoopAppOpen"/> 时它还没初始化。
        /// </summary>
        private bool ApplyVirtualHost()
        {
            if (_mapped) return true;
            if (string.IsNullOrWhiteSpace(_loopAppsRoot)) return false;
            if (!Directory.Exists(_loopAppsRoot)) return false;
            if (!_ready && !EnsureCore(out _)) return false;
            try
            {
                _web.CoreWebView2.SetVirtualHostNameToFolderMapping(
                    VirtualHost, _loopAppsRoot, CoreWebView2HostResourceAccessKind.Allow);
                _mapped = true;
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Warn("openui.local 映射失败：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 注入桥垫片：每个新文档都会先跑它，把 postMessage 往返包成 <c>ui.call</c> 的 Promise。
        /// 只在映射域里生效（垫片自己也判 origin），被导航到远程站点等于没有。
        /// </summary>
        private void InstallShim(CoreWebView2 core)
        {
            if (_shimId != null) return;
            try
            {
                var task = core.AddScriptToExecuteOnDocumentCreatedAsync(OpenUiBridge.Shim);
                if (Pump(task)) _shimId = task.Result;
            }
            catch (Exception ex)
            {
                AppLog.Warn("LoopApp 桥垫片注入失败：" + ex.Message);
            }
        }

        // ---- 页面 → agent 的消息桥 ----

        /// <summary>页面发来一条消息：转成本实例的 action，结果按 id 回给页面。</summary>
        internal void OnWebMessage(string source, string json)
        {
            string id = null;
            try
            {
                // shim 注入到每个新文档：远程站点也能拿到 postMessage，必须按来源拦住
                if (!_ready || !IsLoopAppSource(source)) return;

                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "null" : json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return;

                var root = doc.RootElement;
                if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                    id = idEl.GetString();

                string action = root.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String
                    ? a.GetString() : null;
                if (string.IsNullOrWhiteSpace(action))
                {
                    Reply(id, false, null, "缺少 action");
                    return;
                }

                string body = ((IPuppet)this).Invoke(action, BuildArgs(root));
                var (ok, data, err) = ParseAgentResult(body);
                Reply(id, ok, data, err);
            }
            catch (Exception ex)
            {
                Reply(id, false, null, ex.Message);
            }
        }

        /// <summary>只有映射域下的页面算 LoopApp；其余来源一律不服务。</summary>
        private static bool IsLoopAppSource(string source)
            => !string.IsNullOrWhiteSpace(source)
               && source.StartsWith("https://" + VirtualHost + "/", StringComparison.OrdinalIgnoreCase);

        /// <summary>把 {args:{...}} 转成位置参数（按 action 方法签名的顺序取）。</summary>
        private static object[] BuildArgs(JsonElement root)
        {
            if (!root.TryGetProperty("args", out var argsEl) || argsEl.ValueKind != JsonValueKind.Object)
                return [];

            var values = new List<object>();
            foreach (var prop in argsEl.EnumerateObject())
            {
                values.Add(prop.Value.ValueKind switch
                {
                    JsonValueKind.String => prop.Value.GetString(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Number => prop.Value.TryGetInt64(out long l) ? l : prop.Value.GetDouble(),
                    _ => prop.Value.GetRawText()
                });
            }
            return [.. values];
        }

        private static (bool Ok, string Data, string Error) ParseAgentResult(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return (true, null, null);

            JsonDocument doc;
            try { doc = JsonDocument.Parse(body); }
            catch (JsonException) { return (true, body, null); }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return (true, body, null);

                if (Prop(root, "ok") is { ValueKind: JsonValueKind.False })
                    return (false, null, Str(root, "err") ?? "调用失败");

                if (Prop(root, "result") is not { } result) return (true, null, null);

                if (result.ValueKind == JsonValueKind.Object)
                {
                    // OperationResult → {Ok, Message, Data}（Puppet 用 JsonConvert 默认序列化，字段是 PascalCase）；
                    // 必须两种大小写都认：只认小写会把失败当成功、把数据吞成 null（2026-11-29 实测：
                    // 页面提交失败时既不报错也不提交，用户看到的是「点了没反应」）。
                    if (Prop(result, "ok") is { ValueKind: JsonValueKind.False })
                        return (false, null, Str(result, "message") ?? Str(result, "err") ?? "调用失败");
                    string data = Prop(result, "data") is { } d ? d.GetRawText() : null;
                    return (true, data, null);
                }

                return (true, result.ValueKind == JsonValueKind.String ? result.GetString() : result.GetRawText(), null);
            }
        }

        /// <summary>按名字取属性，camelCase / PascalCase 都认（Puppet 的 OperationResult 用 PascalCase）。</summary>
        private static JsonElement? Prop(JsonElement obj, string name)
        {
            if (obj.TryGetProperty(name, out var exact)) return exact;
            foreach (var p in obj.EnumerateObject())
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) return p.Value;
            return null;
        }

        private static string Str(JsonElement obj, string name)
            => Prop(obj, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

        private void Reply(string id, bool ok, string data, string error)
        {
            if (string.IsNullOrWhiteSpace(id) || !_ready) return;
            OnUi(() =>
            {
                if (IsDisposed || _web.CoreWebView2 == null) return;
                var sb = new StringBuilder("{\"id\":");
                sb.Append(JsonSerializer.Serialize(id)).Append(",\"ok\":").Append(ok ? "true" : "false");
                if (ok)
                {
                    sb.Append(",\"data\":").Append(string.IsNullOrEmpty(data) ? "null" : data);
                }
                else
                {
                    sb.Append(",\"error\":").Append(JsonSerializer.Serialize(error ?? ""));
                }
                sb.Append('}');
                try { _web.CoreWebView2.PostWebMessageAsJson(sb.ToString()); }
                catch (Exception) { /* 页面已销毁 */ }
            });
        }
    }
}
