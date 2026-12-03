using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace OpenLoop.App
{
    /// <summary>
    /// 目标面板的预览面（TCF 的 Web 呈现）：一个薄 WebView2，只渲染宿主推进来的内容。
    /// 页面 → 宿主没有通道（不装 shim、不收消息、不注册 Puppet 实例）；
    /// 宿主 → 页面只走 ExecuteScriptAsync。初始化与脚本调用用消息泵同步等待（与 BrowserView 同一做法）。
    /// 预览页本身来自运行时资产目录（tcf.local），目标目录挂在 tcf-asset.local（供 html 的同目录资源取用）。
    /// </summary>
    internal sealed class TargetPreviewView : UserControl
    {
        private const int WaitTimeoutMs = 20000;
        private const string Host = "tcf.local";
        private const string AssetHost = "tcf-asset.local";

        private readonly WebView2 _web;
        private readonly Label _overlay;
        private bool _ready;
        private bool _failed;
        private string _assetDir;
        private bool? _webgl;
        private bool _gltfReady;
        private string _gltfUrl;
        private string _pendingAssetDir;   // 容器还没尺寸时记下要映射的资产目录，尺寸就绪后补做
        private string _lastSvg;           // 最后一次要展示的 svg（尺寸就绪后重放）
        private (string Dir, string File) _lastHtml;
        private string _lastHtmlInline;    // 单文件 html 的 srcdoc 内容（尺寸就绪后重放用）

        internal TargetPreviewView()
        {
            BackColor = UiStyle.Surface;
            _web = new WebView2 { Dock = DockStyle.Fill };
            _overlay = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter,
                ForeColor = UiStyle.Muted,
                BackColor = UiStyle.Surface,
                Visible = false
            };
            Controls.Add(_web);
            Controls.Add(_overlay);
            // 面板展开是延后一拍完成的：容器从 0 尺寸变成真实尺寸时补做之前被推迟的加载，
            // 并把推迟期间收到的内容重放一次（否则核心建好了页面还是空的）。
            SizeChanged += (_, _) =>
            {
                if (_ready || _pendingAssetDir == null) return;
                if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
                AppLog.Info($"TCF 预览：容器有尺寸了（{ClientSize.Width}x{ClientSize.Height}），补做加载");
                string assetDir = _pendingAssetDir;
                _pendingAssetDir = null;
                EnsureCore(assetDir, out string error);
                if (error != null) AppLog.Warn("TCF 预览：补做 EnsureCore 失败（" + error + "）");
                ReplayPending();
            };
        }

        /// <summary>预览页与脚本的源（%APPDATA%\OpenLoop\tcf\runtime，由迭代末尾的同步步骤发布）。</summary>
        internal static string RuntimeDir => OpenLoop.Service.Runtime.AppPaths.TcfRuntimeDir;

        /// <summary>WebView2 核心与预览页是否已就绪（面板据此决定要不要延后补一次加载）。</summary>
        internal bool Ready => _ready;

        /// <summary>
        /// 预览页内部的真实状态（排查空白画面用）：就绪标志、容器尺寸、页面 readyState、
        /// 三个展示元素的显示与尺寸。空白画面靠它定位是哪一层出的问题。
        /// </summary>
        internal string PreviewDiagnostics
        {
            get
            {
                if (!_ready || _web.CoreWebView2 == null)
                    return $"ready=false failed={_failed} overlay={( _overlay.Visible ? _overlay.Text : "")} size={ClientSize.Width}x{ClientSize.Height}";
                string probe =
                    "JSON.stringify({"
                    + "state:document.readyState,"
                    + "hasTcf:typeof window.tcf!=='undefined',"
                    + "svg:(e=>e?{d:getComputedStyle(e).display,w:e.clientWidth,h:e.clientHeight,src:(e.src||'').slice(0,24)}:null)(document.getElementById('tcf-svg')),"
                    + "msg:(e=>e?{d:getComputedStyle(e).display,t:e.textContent}:null)(document.getElementById('tcf-msg')),"
                    // 页面内被 ExecuteScriptAsync 吞掉的异常（含结构缺失）：由 viewer.js 记在窗口上
                    + "lastError:window.__tcfLastError||null,"
                    + "body:document.body.clientWidth+'x'+document.body.clientHeight"
                    + "})";
                Eval(probe, out string value, out string error);
                return $"ready={_ready} size={ClientSize.Width}x{ClientSize.Height} err={error ?? ""} page={value}";
            }
        }

        /// <summary>WebView2 是否提供 WebGL2（three.js r187 起只支持 WebGL2）；只在初始化后查询一次。</summary>
        internal bool WebGl2
        {
            get
            {
                if (_webgl.HasValue) return _webgl.Value;
                if (!_ready) return false;
                _webgl = Eval(
                    "typeof WebGL2RenderingContext !== 'undefined' && !!document.createElement('canvas').getContext('webgl2')",
                    out string value, out _) && value == "true";
                return _webgl.Value;
            }
        }

        /// <summary>按 svg 文本重绘（每次改动都调；内容只在内存里，不落盘）。</summary>
        internal bool ShowSvg(string svg, out string error)
        {
            error = null;
            _lastSvg = svg ?? "";
            // 推迟（容器还没尺寸）不是成功：内容已记进 _lastSvg，等尺寸就绪后由 ReplayPending 重放，
            // 这里必须返回 false，否则调用方以为画好了（实测空白画面的成因之一）。
            if (!EnsureCore(null, out error)) return false;
            // shortcut: 整段脚本一次送进页面，受 WebView2 单次脚本体积上限约束（约 2MB 文本）；
            // 更大的 svg 需要分块注入，真遇到再改。
            string b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(_lastSvg));
            // 不能写成 `window.tcf && window.tcf.showSvg(..)`：桥还没定义时短路，脚本照样返回成功，
            // 页面却什么都没画（实测：诊断里 #tcf-svg 的 src 为空、其余全部正常）。这里显式报错。
            string script =
                "(function(){ if(!window.tcf) return 'no-bridge';"
                + " window.tcf.showSvg(" + JsonSerializer.Serialize(b64) + ");"
                + " var e=document.getElementById('tcf-svg'); return (e && e.src) ? 'ok' : 'not-applied'; })()";
            if (!Eval(script, out string value, out error)) return false;
            string status = Unquote(value);
            if (status == "ok") return true;
            error = status switch
            {
                "no-bridge" => "预览页的桥还没就绪（window.tcf 未定义）",
                "not-applied" => "svg 已送出但页面没有应用（src 为空）",
                _ => "预览返回：" + status
            };
            return false;
        }

        /// <summary>用目标目录里的入口文件做 html 预览（同目录 css/js/图由虚拟域取，只读）。</summary>
        internal bool ShowHtml(string assetDir, string fileName, out string error)
        {
            error = null;
            _lastHtml = (assetDir, fileName);
            _lastHtmlInline = null;   // 换回磁盘模式：重放不再走 srcdoc
            if (!EnsureCore(assetDir, out error)) return error == null;
            string url = "https://" + AssetHost + "/" + Uri.EscapeDataString(fileName ?? "index.html");
            // 同 ShowSvg：不能靠 `window.tcf && ...` 短路，桥没就绪要明确报错而不是静默成功
            string script =
                "(function(){ if(!window.tcf) return 'no-bridge';"
                + " window.tcf.showHtml(" + JsonSerializer.Serialize(url) + ");"
                + " var e=document.getElementById('tcf-html'); return (e && e.src) ? 'ok' : 'not-applied'; })()";
            if (!Eval(script, out string value, out error)) return false;
            string status = Unquote(value);
            if (status == "ok") return true;
            error = status == "no-bridge" ? "预览页的桥还没就绪（window.tcf 未定义）" : "html 预览返回：" + status;
            return false;
        }

        /// <summary>
        /// 单文件 html 的内存态预览：把缓冲文本直接写进 iframe（srcdoc），不读磁盘、不需要 URL 拦截。
        /// 只有「不引用同目录资源」的单文件 html 能这么走；带外部引用的包必须走 <see cref="ShowHtml"/>
        /// 从磁盘按相对路径解析，否则样式与脚本全断。
        /// </summary>
        internal bool ShowHtmlInline(string htmlText, out string error)
        {
            error = null;
            if (!EnsureCore(null, out error)) return error == null;
            _lastHtml = (null, null);   // 换回单文件模式：重放不再走磁盘
            _lastHtmlInline = htmlText ?? "";
            // srcdoc 里的内容按 HTML 解析，直接塞字符串即可（JSON 序列化负责转义）
            string script =
                "(function(){ if(!window.tcf) return 'no-bridge';"
                + " window.tcf.showHtmlInline(" + JsonSerializer.Serialize(_lastHtmlInline) + ");"
                + " var e=document.getElementById('tcf-html'); return e ? 'ok' : 'not-applied'; })()";
            if (!Eval(script, out string value, out error)) return false;
            string status = Unquote(value);
            if (status == "ok") return true;
            error = status == "no-bridge" ? "预览页的桥还没就绪（window.tcf 未定义）" : "html 预览返回：" + status;
            return false;
        }

        /// <summary>加载 gltf/glb 资产（只读，同目录 .bin/贴图由虚拟域取），等页面报就绪。</summary>
        internal bool ShowGltf(string assetDir, string fileName, out string error)
        {
            error = null;
            if (!EnsureCore(assetDir, out error)) return false;
            if (!WebGl2)
            {
                error = "当前 WebView2 不支持 WebGL2，3D 预览不可用";
                return false;
            }
            string url = "https://" + AssetHost + "/" + Uri.EscapeDataString(fileName ?? "");
            if (_gltfReady && string.Equals(url, _gltfUrl, StringComparison.Ordinal)) return true;
            _gltfReady = false;
            _gltfUrl = null;
            if (!Eval("window.tcf.showGltf(" + JsonSerializer.Serialize(url) + ");'ok'", out _, out error))
                return false;
            long start = Environment.TickCount64;
            while (Environment.TickCount64 - start < WaitTimeoutMs)
            {
                if (!Eval("window.tcf.sceneState", out string value, out error)) return false;
                if (value == "\"ready\"")
                {
                    _gltfReady = true;
                    _gltfUrl = url;
                    return true;
                }
                if (value != null && value.StartsWith("\"error:", StringComparison.Ordinal))
                {
                    error = value.Trim('"')[7..];
                    return false;
                }
                Thread.Sleep(20);
            }
            error = "3D 预览加载超时（模型过大或缺解码器）";
            return false;
        }

        /// <summary>把覆盖层 JSON 叠到已加载的模型上（内存实时，不重读资产）。</summary>
        internal bool ApplyGltfOverlay(string json, out string error)
        {
            error = null;
            if (!_gltfReady) { error = "3D 预览尚未就绪"; return false; }
            if (string.IsNullOrWhiteSpace(json)) return true;
            if (!Eval("window.tcf.applyOverlay(" + JsonSerializer.Serialize(json ?? "") + ")", out string value, out error))
                return false;
            string status = Unquote(value);
            if (status == "ok") return true;
            error = status ?? "覆盖层无效";
            return false;
        }

        /// <summary>首开 dump：全量节点骨架 + 材质 + 相机 + 背景（覆盖层 JSON 文本）。</summary>
        internal bool DumpScene(out string json, out string error)
        {
            json = null;
            error = null;
            if (!_gltfReady) { error = "3D 预览尚未就绪"; return false; }
            if (!Eval("window.tcf.dumpScene()", out string value, out error)) return false;
            json = Unquote(value);
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "模型里没有可枚举的节点";
                return false;
            }
            return true;
        }

        private static string Unquote(string json)
        {
            if (string.IsNullOrEmpty(json) || json == "null") return null;
            try { return JsonSerializer.Deserialize<string>(json); }
            catch (JsonException) { return null; }
        }

        /// <summary>截当前画面（PNG 的 base64）；预览页没摆在前台时 CapturePreviewAsync 会挂到超时。</summary>
        internal bool Shot(out string base64Png, out string error)
        {
            base64Png = null;
            error = null;
            if (!EnsureCore(_assetDir, out error)) return false;
            try
            {
                using var stream = new MemoryStream();
                var task = _web.CoreWebView2.CapturePreviewAsync(
                    CoreWebView2CapturePreviewImageFormat.Png, stream);
                if (!Pump(task)) { error = PumpFailure(task) ?? "截图超时（预览页没显示在前台）"; return false; }
                base64Png = Convert.ToBase64String(stream.ToArray());
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        /// <summary>容器有尺寸后把推迟期间收到的内容重放一次（核心刚建好时页面还是空的）。</summary>
        private void ReplayPending()
        {
            if (!_ready) { AppLog.Warn("TCF 预览：ReplayPending 时核心未就绪，跳过"); return; }
            if (!string.IsNullOrEmpty(_lastSvg))
            {
                if (!ShowSvg(_lastSvg, out string error))
                    AppLog.Warn("TCF 预览：重放 svg 失败（" + error + "）");
            }
            else if (_lastHtml.File != null)
            {
                if (!ShowHtml(_lastHtml.Dir, _lastHtml.File, out string error))
                    AppLog.Warn("TCF 预览：重放 html 失败（" + error + "）");
            }
            else if (_lastHtmlInline != null)
            {
                if (!ShowHtmlInline(_lastHtmlInline, out string error))
                    AppLog.Warn("TCF 预览：重放单文件 html 失败（" + error + "）");
            }
        }

        /// <summary>排查用：在页面里执行 JS 并返回结果（正常业务不走这条路）。</summary>
        internal bool EvalForDebug(string js, out string value, out string error)
        {
            if (!_ready) { value = null; error = "预览页尚未就绪"; return false; }
            return Eval(js ?? "", out value, out error);
        }

        private bool EnsureCore(string assetDir, out string error)
        {
            error = null;
            if (!_ready && _failed) { error = _overlay.Text; return false; }

            if (_ready)
            {
                MapAsset(assetDir, out error);
                return error == null;
            }

            // WebView2 在零尺寸容器里建起来，合成器拿不到有效视口，之后即使容器变大也只画一片空白
            // （实测：控件树 vis/on、尺寸 1050x1743，截图却是整片空）。先记下待办，等真有尺寸再建。
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0)
            {
                _pendingAssetDir = assetDir;
                error = "预览容器还没有尺寸，等布局完成后再加载";   // 推迟：调用方据此延后重试
                return false;
            }

            try
            {
                if (!File.Exists(Path.Combine(RuntimeDir, "viewer.html")))
                {
                    _failed = true;
                    _overlay.Text = "缺少 TCF 预览资产（" + RuntimeDir + "）：迭代换版后会同步。";
                    _overlay.Visible = true;
                    error = _overlay.Text;
                    return false;
                }

                var task = _web.EnsureCoreWebView2Async(null);
                if (!Pump(task))
                {
                    _failed = true;
                    _overlay.Text = Localization.T("WebView2 初始化超时：检查是否装了 WebView2 Runtime");
                    _overlay.Visible = true;
                    error = _overlay.Text;
                    return false;
                }

                var core = _web.CoreWebView2;
                try
                {
                    core.Profile.PreferredColorScheme = UiStyle.Theme == AppTheme.Dark
                        ? CoreWebView2PreferredColorScheme.Dark
                        : CoreWebView2PreferredColorScheme.Light;
                }
                catch (Exception ex)
                {
                    AppLog.Warn("设置预览页配色失败：" + ex.Message);
                }

                // 预览页只渲染宿主推来的内容：不给页面任何出口
                core.Settings.IsWebMessageEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsStatusBarEnabled = false;
                core.Settings.IsSwipeNavigationEnabled = false;
                core.NewWindowRequested += (_, e) => e.Handled = true;
                core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;

                // 只放行两个虚拟域与空白页：页面（含 html 预览里的脚本）不能把 WebView 导到外网
                core.NavigationStarting += (_, e) => { if (!Allowed(e.Uri)) e.Cancel = true; };
                core.FrameNavigationStarting += (_, e) => { if (!Allowed(e.Uri)) e.Cancel = true; };

                core.SetVirtualHostNameToFolderMapping(Host, RuntimeDir,
                    CoreWebView2HostResourceAccessKind.Allow);
                if (!string.IsNullOrWhiteSpace(assetDir))
                    core.SetVirtualHostNameToFolderMapping(AssetHost, assetDir,
                        CoreWebView2HostResourceAccessKind.Allow);
                _assetDir = assetDir;

                core.Navigate("https://" + Host + "/viewer.html");
                if (!WaitReady(out error))
                {
                    _failed = true;
                    _overlay.Text = error;
                    _overlay.Visible = true;
                    return false;
                }

                _ready = true;
                _overlay.Visible = false;
                return true;
            }
            catch (Exception ex)
            {
                _failed = true;
                _overlay.Text = Localization.T("WebView2 初始化失败：") + ex.Message;
                _overlay.Visible = true;
                error = _overlay.Text;
                return false;
            }
        }

        /// <summary>目标换了目录就换映射（同一 WebView2 不重建）。</summary>
        private void MapAsset(string assetDir, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(assetDir) || string.Equals(assetDir, _assetDir, StringComparison.OrdinalIgnoreCase))
                return;
            try
            {
                _web.CoreWebView2.SetVirtualHostNameToFolderMapping(AssetHost, assetDir,
                    CoreWebView2HostResourceAccessKind.Allow);
                _assetDir = assetDir;
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
        }

        private static bool Allowed(string uri)
            => string.IsNullOrEmpty(uri)
               || uri == "about:blank"
               || uri.StartsWith("https://" + Host + "/", StringComparison.OrdinalIgnoreCase)
               || uri.StartsWith("https://" + AssetHost + "/", StringComparison.OrdinalIgnoreCase)
               || uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase);

        /// <summary>导航是异步的，脚本要等文档与预览桥就绪才能跑。</summary>
        private bool WaitReady(out string error)
        {
            error = null;
            long start = Environment.TickCount64;
            while (Environment.TickCount64 - start < WaitTimeoutMs)
            {
                if (Eval("document.readyState + '|' + (window.tcf ? '1' : '0')", out string value, out _)
                    && value == "\"complete|1\"")
                    return true;
                Thread.Sleep(10);
            }
            error = "预览页加载超时（缺运行时资产？" + RuntimeDir + "）";
            return false;
        }

        private bool Eval(string script, out string value, out string error)
        {
            value = null;
            error = null;
            try
            {
                var task = _web.CoreWebView2.ExecuteScriptAsync(script);
                if (!Pump(task)) { error = PumpFailure(task) ?? "预览脚本超时"; return false; }
                value = task.Result;
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // WebView2 的 await 要回到 UI 线程，而 Puppet 调用是同步等待的：这里抽一下消息，等任务自己跑完。
        private static bool Pump(Task task)
        {
            long start = Environment.TickCount64;
            while (!task.IsCompleted && Environment.TickCount64 - start < WaitTimeoutMs)
            {
                Application.DoEvents();
                Thread.Sleep(5);
            }
            return task.IsCompletedSuccessfully;
        }

        /// <summary>判失败后取真实原因：faulted / canceled 不是「超时」。</summary>
        private static string PumpFailure(Task task)
        {
            if (task.IsFaulted)
            {
                var ex = task.Exception?.InnerException ?? task.Exception;
                return ex?.Message ?? "task faulted";
            }
            return task.IsCanceled ? "task canceled" : null;
        }
    }
}
