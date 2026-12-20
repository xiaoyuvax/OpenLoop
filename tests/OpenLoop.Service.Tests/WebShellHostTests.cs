using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using OpenLoop.Core.Store;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Config;
using OpenLoop.Service.Shell;
using OpenLoop.Service.Web;
using Puppet.Core;
using Puppet.Core.AppAgent;
using Puppet.Core.Web;
using Xunit;
using WebRequest = Puppet.Core.Web.WebRequest;
using WebResponse = Puppet.Core.Web.WebResponse;

namespace OpenLoop.Service.Tests
{
    [Collection("peer-delivery")]
    public sealed class WebShellHostTests : IDisposable
    {
        private const string Key = "test-bus-key";
        private readonly string _root;
        private readonly string _endpointFile;

        public WebShellHostTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "openloop-web-" + Guid.NewGuid().ToString("N"));
            _endpointFile = Path.Combine(_root, "runtime", "web.endpoint");
            Directory.CreateDirectory(_root);
            File.WriteAllText(Path.Combine(_root, "index.html"), "<html>shell ok</html>");
            File.WriteAllText(Path.Combine(_root, "app.js"), "console.log(1)");
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        private WebShellOptions Options(WebShellMode mode = WebShellMode.Formal)
            => new()
            {
                Mode = mode,
                Key = Key,
                WwwRoot = _root,
                EndpointFile = _endpointFile,
                WorkerAlive = () => false,
                LoopAlive = () => false,
                Workspace = mode == WebShellMode.Formal ? () => "" : null,
                BrowserIdle = _ => 0,
                WorkerEndpoint = () => null,
                LoopEndpoint = () => null
            };

        private static WebRequest Request(string method, string path, string headerKey = null,
            string cookie = null, string contentType = null, string body = null, string queryKey = null)
        {
            var req = new WebRequest
            {
                Method = method,
                InputStream = new MemoryStream(body == null ? [] : Encoding.UTF8.GetBytes(body))
            };
            req.Path = path;
            if (headerKey != null) req.Headers[BusProtocol.KeyHeader] = headerKey;
            if (cookie != null) req.Headers["Cookie"] = $"{WebUiHandler.CookieName}={cookie}";
            if (contentType != null) req.Headers["Content-Type"] = contentType;
            if (body != null) req.ContentLength = Encoding.UTF8.GetByteCount(body);
            if (queryKey != null) req.Queries["key"] = queryKey;
            req.Response = new WebResponse();
            return req;
        }

        private static string Body(WebRequest req) => Encoding.UTF8.GetString(req.Response.Buffer);

        private static JsonElement Json(WebRequest req) => JsonDocument.Parse(req.Response.Buffer).RootElement.Clone();

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        [Fact]
        public void Static_page_requires_key_and_query_key_sets_cookie()
        {
            using var host = new WebShellHost(Options());

            var denied = Request("GET", "/");
            Assert.True(host.Handle(denied));
            Assert.Equal(401, denied.Response.StatusCode);

            var viaQuery = Request("GET", "/", queryKey: Key);
            Assert.True(host.Handle(viaQuery));
            Assert.NotEqual(401, viaQuery.Response.StatusCode);
            Assert.Contains("<html>shell ok</html>", Body(viaQuery));
            Assert.Contains($"{WebUiHandler.CookieName}={Key}", viaQuery.Response.Headers["Set-Cookie"]);

            var viaCookie = Request("GET", "/app.js", cookie: Key);
            Assert.True(host.Handle(viaCookie));
            Assert.NotEqual(401, viaCookie.Response.StatusCode);
            Assert.Contains("console.log(1)", Body(viaCookie));

            var apiDenied = Request("GET", "/api/capabilities");
            Assert.True(host.Handle(apiDenied));
            Assert.Equal(404, apiDenied.Response.StatusCode);
        }

        [Fact]
        public void Capabilities_formal_reports_worker_loop_workspace_and_browser_idle()
        {
            var options = Options();
            options.WorkerAlive = () => true;
            options.LoopAlive = () => true;
            options.Workspace = () => "/ws/formal";
            options.BrowserIdle = _ => 7;
            using var host = new WebShellHost(options);

            var req = Request("GET", "/api/capabilities", headerKey: Key);
            Assert.True(host.Handle(req));
            var json = Json(req);
            Assert.True(json.GetProperty("worker").GetBoolean());
            Assert.True(json.GetProperty("loop").GetBoolean());
            Assert.Equal("/ws/formal", json.GetProperty("workspace").GetString());
            Assert.False(json.GetProperty("bot").GetBoolean());
            Assert.Equal("", json.GetProperty("botWorkspace").GetString());
            Assert.Equal("", json.GetProperty("botName").GetString());
            Assert.Equal(7, json.GetProperty("browserIdle").GetInt32());
        }

        [Fact]
        public void Capabilities_bot_reports_bot_fields_and_never_claims_loop()
        {
            var options = Options(WebShellMode.Bot);
            options.BotWorkspace = "/ws/bot";
            options.BotName = "BotA";
            options.WorkerAlive = () => true;
            options.LoopAlive = () => true;
            options.BrowserIdle = _ => 3;
            using var host = new WebShellHost(options);

            var req = Request("GET", "/api/capabilities", headerKey: Key);
            Assert.True(host.Handle(req));
            var json = Json(req);
            Assert.True(json.GetProperty("worker").GetBoolean());
            Assert.False(json.GetProperty("loop").GetBoolean());
            Assert.Equal("/ws/bot", json.GetProperty("workspace").GetString());
            Assert.True(json.GetProperty("bot").GetBoolean());
            Assert.Equal("/ws/bot", json.GetProperty("botWorkspace").GetString());
            Assert.Equal("BotA", json.GetProperty("botName").GetString());
            Assert.Equal(3, json.GetProperty("browserIdle").GetInt32());
        }

        [Fact]
        public void Loop_paths_go_to_I_and_other_api_paths_go_to_A_without_cookie_forwarding()
        {
            using var targetA = new EchoTarget("A");
            using var targetI = new EchoTarget("I");
            var options = Options();
            options.WorkerEndpoint = () => targetA.Endpoint;
            options.LoopEndpoint = () => targetI.Endpoint;
            using var host = new WebShellHost(options);

            var toLoop = Request("POST", "/api/loop/evolve", headerKey: Key, cookie: "secret-cookie",
                contentType: "application/json; charset=utf-8", body: "{\"hello\":1}");
            toLoop.Queries["q"] = "hello world";
            Assert.True(host.Handle(toLoop));
            Assert.Equal(200, toLoop.Response.StatusCode);
            var loopJson = Json(toLoop);
            Assert.Equal("I", loopJson.GetProperty("target").GetString());
            Assert.Equal("POST", loopJson.GetProperty("method").GetString());
            Assert.Equal("/api/loop/evolve", loopJson.GetProperty("path").GetString());
            Assert.Equal("hello world", loopJson.GetProperty("query").GetString());
            Assert.Equal("", loopJson.GetProperty("cookie").GetString());
            Assert.Equal(Key, loopJson.GetProperty("key").GetString());
            Assert.Contains("application/json", loopJson.GetProperty("contentType").GetString());
            Assert.Equal("{\"hello\":1}", loopJson.GetProperty("body").GetString());

            var toWorker = Request("GET", "/api/sessions", headerKey: Key, cookie: "secret-cookie");
            Assert.True(host.Handle(toWorker));
            Assert.Equal(200, toWorker.Response.StatusCode);
            var workerJson = Json(toWorker);
            Assert.Equal("A", workerJson.GetProperty("target").GetString());
            Assert.Equal("/api/sessions", workerJson.GetProperty("path").GetString());
            Assert.Equal("", workerJson.GetProperty("cookie").GetString());
            Assert.Equal(Key, workerJson.GetProperty("key").GetString());
        }

        [Fact]
        public void Unready_targets_return_503_json()
        {
            var options = Options();
            options.WorkerEndpoint = () => "127.0.0.1:" + FreePort();
            options.LoopEndpoint = () => null;
            using var host = new WebShellHost(options);

            var worker = Request("GET", "/api/sessions", headerKey: Key);
            Assert.True(host.Handle(worker));
            Assert.Equal(503, worker.Response.StatusCode);
            Assert.Contains("application/json", worker.Response.Headers["Content-Type"]);
            Assert.Contains("Worker 未就绪", Json(worker).GetProperty("error").GetString());

            var loop = Request("GET", "/api/loop/evolve", headerKey: Key);
            Assert.True(host.Handle(loop));
            Assert.Equal(503, loop.Response.StatusCode);
            Assert.Contains("application/json", loop.Response.Headers["Content-Type"]);
            Assert.Contains("Loop 未就绪", Json(loop).GetProperty("error").GetString());
        }

        [Fact]
        public void Settings_api_is_handled_by_shell_and_bot_writes_only_overlay()
        {
            string previous = OpenLoop.Service.Config.SettingsMan.GlobalRootOverride;
            string baseDir = Path.Combine(Path.GetTempPath(), "openloop-web-settings-" + Guid.NewGuid().ToString("N"));
            string global = Path.Combine(baseDir, "global");
            string ws = Path.Combine(baseDir, "ws");
            Directory.CreateDirectory(global);
            Directory.CreateDirectory(ws);
            string globalFile = Path.Combine(global, "settings.json");
            File.WriteAllText(globalFile, "{\n  \"FullAccess\": false,\n  \"Language\": \"zh\"\n}", new UTF8Encoding(false));
            byte[] before = File.ReadAllBytes(globalFile);
            OpenLoop.Service.Config.SettingsMan.GlobalRootOverride = global;
            try
            {
                var botOptions = Options(WebShellMode.Bot);
                botOptions.BotWorkspace = ws;
                using (var bot = new WebShellHost(botOptions))
                {
                    var get = Request("GET", "/api/settings", headerKey: Key);
                    Assert.True(bot.Handle(get));
                    Assert.False(Json(get).GetProperty("fullAccess").GetBoolean());

                    var post = Request("POST", "/api/settings", headerKey: Key,
                        contentType: "application/json; charset=utf-8", body: "{\"fullAccess\":true}");
                    Assert.True(bot.Handle(post));
                    Assert.True(Json(post).GetProperty("ok").GetBoolean());
                }
                Assert.Equal(before, File.ReadAllBytes(globalFile));
                string overlay = Path.Combine(ws, ".openloop", "settings.json");
                Assert.True(File.Exists(overlay));
                string overlayText = File.ReadAllText(overlay);
                using (var doc = JsonDocument.Parse(overlayText))
                    Assert.True(doc.RootElement.GetProperty("fullAccess").GetBoolean(), overlayText);

                using var formal = new WebShellHost(Options());
                var formalPost = Request("POST", "/api/settings", headerKey: Key,
                    contentType: "application/json; charset=utf-8", body: "{\"fullAccess\":true}");
                Assert.True(formal.Handle(formalPost));
                Assert.True(Json(formalPost).GetProperty("ok").GetBoolean());
                using (var doc = JsonDocument.Parse(File.ReadAllText(globalFile)))
                    Assert.True(doc.RootElement.GetProperty("FullAccess").GetBoolean());
            }
            finally
            {
                OpenLoop.Service.Config.SettingsMan.GlobalRootOverride = previous;
                try { Directory.Delete(baseDir, true); } catch { }
            }
        }

        [Fact]
        public void Settings_side_effects_write_global_in_formal_and_only_overlay_in_bot()
        {
            string previous = SettingsMan.GlobalRootOverride;
            string baseDir = Path.Combine(Path.GetTempPath(), "openloop-web-side-" + Guid.NewGuid().ToString("N"));
            string global = Path.Combine(baseDir, "global");
            string ws = Path.Combine(baseDir, "ws");
            Directory.CreateDirectory(global);
            Directory.CreateDirectory(ws);
            string globalFile = Path.Combine(global, "settings.json");
            File.WriteAllText(globalFile, "{\n  \"AutoEvolve\": false,\n  \"ImageProfile\": \"low\"\n}", new UTF8Encoding(false));
            SettingsMan.GlobalRootOverride = global;
            try
            {
                using var targetA = new EchoTarget("A");
                using var targetI = new EchoTarget("I");
                var formalOptions = Options();
                formalOptions.WorkerEndpoint = () => targetA.Endpoint;
                formalOptions.LoopEndpoint = () => targetI.Endpoint;
                using (var formal = new WebShellHost(formalOptions))
                {
                    var profile = Request("POST", "/api/image-profile", headerKey: Key,
                        contentType: "application/json; charset=utf-8", body: "{\"profile\":\"high\"}");
                    Assert.True(formal.Handle(profile));
                    Assert.Equal(200, profile.Response.StatusCode);
                    Assert.Equal("A", Json(profile).GetProperty("target").GetString());
                    Assert.Equal("{\"profile\":\"high\"}", Json(profile).GetProperty("body").GetString());
                    Assert.Equal("high", SettingsMan.Read(SettingsScope.Global).Value.Values.ImageProfile);

                    var auto = Request("POST", "/api/loop/auto", headerKey: Key,
                        contentType: "application/json; charset=utf-8",
                        body: "{\"workspace\":\"/ws\",\"enabled\":true}");
                    Assert.True(formal.Handle(auto));
                    Assert.Equal(200, auto.Response.StatusCode);
                    Assert.Equal("I", Json(auto).GetProperty("target").GetString());
                    Assert.Equal("{\"workspace\":\"/ws\",\"enabled\":true}", Json(auto).GetProperty("body").GetString());
                    Assert.True(SettingsMan.Read(SettingsScope.Global).Value.Values.AutoEvolve);

                    var model = Request("POST", "/api/sessions/s1/model", headerKey: Key,
                        contentType: "application/json; charset=utf-8", body: "{\"model\":\"gpt-x\"}");
                    Assert.True(formal.Handle(model));
                    Assert.Equal(200, model.Response.StatusCode);
                    Assert.Equal("A", Json(model).GetProperty("target").GetString());
                    Assert.Contains("gpt-x", SettingsMan.Read(SettingsScope.Global).Value.Values.RecentModels);
                }

                byte[] before = File.ReadAllBytes(globalFile);
                var botOptions = Options(WebShellMode.Bot);
                botOptions.BotWorkspace = ws;
                botOptions.WorkerEndpoint = () => targetA.Endpoint;
                botOptions.LoopEndpoint = () => targetI.Endpoint;
                using (var bot = new WebShellHost(botOptions))
                {
                    var profile = Request("POST", "/api/image-profile", headerKey: Key,
                        contentType: "application/json; charset=utf-8", body: "{\"profile\":\"low\"}");
                    Assert.True(bot.Handle(profile));
                    Assert.Equal(200, profile.Response.StatusCode);
                    Assert.Equal("A", Json(profile).GetProperty("target").GetString());

                    var auto = Request("POST", "/api/loop/auto", headerKey: Key,
                        contentType: "application/json; charset=utf-8",
                        body: "{\"workspace\":\"/ws\",\"enabled\":false}");
                    Assert.True(bot.Handle(auto));
                    Assert.Equal(200, auto.Response.StatusCode);
                    Assert.Equal("I", Json(auto).GetProperty("target").GetString());

                    var model = Request("POST", "/api/sessions/s1/model", headerKey: Key,
                        contentType: "application/json; charset=utf-8", body: "{\"model\":\"bot-model\"}");
                    Assert.True(bot.Handle(model));
                    Assert.Equal(200, model.Response.StatusCode);
                    Assert.Equal("A", Json(model).GetProperty("target").GetString());
                }
                Assert.Equal(before, File.ReadAllBytes(globalFile));
                var overlay = SettingsMan.Read(SettingsScope.ForWorkspace(ws));
                Assert.True(overlay.Ok, overlay.Error);
                Assert.Equal("low", overlay.Value.Overlay.ImageProfile);
                string overlayText = File.ReadAllText(Path.Combine(ws, ".openloop", "settings.json"));
                Assert.DoesNotContain("\"autoEvolve\"", overlayText);
                Assert.DoesNotContain("\"recentModels\"", overlayText);
            }
            finally
            {
                SettingsMan.GlobalRootOverride = previous;
                try { Directory.Delete(baseDir, true); } catch { }
            }
        }

        [Fact]
        public void Context_limit_writes_model_props_before_forwarding_unchanged_body()
        {
            string previous = SettingsMan.GlobalRootOverride;
            string baseDir = Path.Combine(Path.GetTempPath(), "openloop-web-context-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(baseDir);
            SettingsMan.GlobalRootOverride = baseDir;
            try
            {
                using var targetA = new EchoTarget("A", "model-from-session");
                var options = Options();
                options.WorkerEndpoint = () => targetA.Endpoint;
                using var host = new WebShellHost(options);
                var context = Request("POST", "/api/sessions/s1/context", headerKey: Key,
                    contentType: "application/json; charset=utf-8", body: "{\"limit\":64000}");
                Assert.True(host.Handle(context));
                Assert.Equal(200, context.Response.StatusCode);
                Assert.Equal("A", Json(context).GetProperty("target").GetString());
                Assert.Equal("{\"limit\":64000}", Json(context).GetProperty("body").GetString());
                var props = SettingsMan.Read(SettingsScope.Global).Value.Values.PropsFor("model-from-session");
                Assert.NotNull(props);
                Assert.Equal(64000, props.ContextLimit);
            }
            finally
            {
                SettingsMan.GlobalRootOverride = previous;
                try { Directory.Delete(baseDir, true); } catch { }
            }
        }

        [Fact]
        public void File_and_finding_endpoints_require_key_and_serve_web_preview_data()
        {
            using var host = new WebShellHost(Options());

            string note = Path.Combine(_root, "note.md");
            File.WriteAllText(note, "# 标题", new UTF8Encoding(false));
            string relative = Path.Combine(_root, "rel.txt");
            File.WriteAllText(relative, "relative body", new UTF8Encoding(false));

            var denied = Request("GET", "/api/file");
            denied.Queries["path"] = note;
            Assert.True(host.Handle(denied));
            Assert.Equal(404, denied.Response.StatusCode);

            var file = Request("GET", "/api/file", headerKey: Key);
            file.Queries["path"] = note;
            Assert.True(host.Handle(file));
            Assert.Equal(200, file.Response.StatusCode);
            Assert.Contains("text/plain", file.Response.Headers["Content-Type"]);
            Assert.Contains("# 标题", Body(file));

            var rel = Request("GET", "/api/file", headerKey: Key);
            rel.Queries["path"] = "rel.txt";
            rel.Queries["workspace"] = _root;
            Assert.True(host.Handle(rel));
            Assert.Equal(200, rel.Response.StatusCode);
            Assert.Equal("relative body", Body(rel));

            string ws = Path.Combine(_root, "ws");
            Directory.CreateDirectory(ws);
            string id = FindingsLog.Append(ws, "测试摘要", evidence: "src/a.cs:1", suggestion: "改成 B");
            var finding = Request("GET", "/api/finding", headerKey: Key);
            finding.Queries["id"] = id;
            finding.Queries["workspace"] = ws;
            Assert.True(host.Handle(finding));
            Assert.Equal(200, finding.Response.StatusCode);
            var json = Json(finding);
            Assert.True(json.GetProperty("found").GetBoolean());
            Assert.Contains("测试摘要", json.GetProperty("text").GetString());
            Assert.Contains("src/a.cs:1", json.GetProperty("text").GetString());

            var missing = Request("GET", "/api/finding", headerKey: Key);
            missing.Queries["id"] = "F-00000000";
            missing.Queries["workspace"] = ws;
            Assert.True(host.Handle(missing));
            Assert.False(Json(missing).GetProperty("found").GetBoolean());
        }

        [Fact]
        public void Start_writes_web_endpoint_and_stop_only_clears_its_own()
        {
            string previousPuppetKey = Environment.GetEnvironmentVariable(WebPuppet.KeyVariable);
            Environment.SetEnvironmentVariable(WebPuppet.KeyVariable, "test-puppet-key");
            try
            {
                var options = Options();
                options.Ports = [FreePort()];
                using var host = new WebShellHost(options);
                Assert.True(host.Start());
                Assert.False(string.IsNullOrWhiteSpace(host.Endpoint));
                Assert.Equal(host.Endpoint, File.ReadAllText(_endpointFile).Trim());

                // 文件被别的壳改写成它的端点：退出不能删
                File.WriteAllText(_endpointFile, "127.0.0.1:1");
                host.Stop();
                Assert.True(File.Exists(_endpointFile));
                Assert.Equal("127.0.0.1:1", File.ReadAllText(_endpointFile).Trim());

                // 文件仍是自己的：退出清掉
                var second = new WebShellHost(options);
                Assert.True(second.Start());
                Assert.Equal(second.Endpoint, File.ReadAllText(_endpointFile).Trim());
                second.Stop();
                Assert.False(File.Exists(_endpointFile));
            }
            finally
            {
                Environment.SetEnvironmentVariable(WebPuppet.KeyVariable, previousPuppetKey);
                PuppetRegistry.Unregister(WebPuppet.InstanceName);
            }
        }

        private sealed class EchoTarget : IDisposable
        {
            private readonly PuppetWebServer _server;
            private readonly string _sessionModel;

            public EchoTarget(string name, string sessionModel = null)
            {
                _sessionModel = sessionModel;
                _server = new PuppetWebServer().UseHandler(req =>
                {
                    if (sessionModel != null && req.Method == "GET"
                        && (req.Path.StartsWith("/api/sessions/", StringComparison.OrdinalIgnoreCase)
                            || req.Path.StartsWith("/api/loop/sessions/", StringComparison.OrdinalIgnoreCase)))
                    {
                        req.Response.Headers.Set("Content-Type", "application/json; charset=utf-8");
                        req.Response.Buffer = Puppet.Core.Serialization.Json.SerializeToUtf8Bytes(
                            new { model = sessionModel }, BusProtocol.Json);
                        return true;
                    }
                    string body;
                    using (var reader = new StreamReader(req.InputStream ?? Stream.Null, Encoding.UTF8, false, 4096, leaveOpen: true))
                        body = reader.ReadToEnd();
                    req.Response.Headers.Set("Content-Type", "application/json; charset=utf-8");
                    req.Response.Buffer = Puppet.Core.Serialization.Json.SerializeToUtf8Bytes(new
                    {
                        target = name,
                        method = req.Method,
                        path = req.Path,
                        query = req.Queries["q"] ?? "",
                        cookie = req.Headers["Cookie"] ?? "",
                        key = req.Headers[BusProtocol.KeyHeader] ?? "",
                        contentType = req.Headers["Content-Type"] ?? "",
                        body
                    }, BusProtocol.Json);
                    return true;
                });
                if (!_server.Start("127.0.0.1:" + FreePort()))
                    throw new InvalidOperationException("echo target start failed");
                Endpoint = _server.Endpoint;
            }

            public string Endpoint { get; }

            public void Dispose() => _server.Stop();
        }
    }

    [Collection("shell-registry")]
    public sealed class WebShellHostSettingsWritesTests : IDisposable
    {
        private readonly string _root;

        public WebShellHostSettingsWritesTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "openloop-settings-live-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        [Fact]
        public void Settings_writes_are_skipped_when_a_live_shell_web_endpoint_exists()
        {
            string previous = SettingsMan.GlobalRootOverride;
            int previousParent = PuppetBridge.ParentShellPid;
            SettingsMan.GlobalRootOverride = _root;
            ShellRegistry.Register("shell", "", "OpenLoop", "127.0.0.1:1", "127.0.0.1:9190");
            PuppetBridge.ParentShellPid = Environment.ProcessId;
            try
            {
                string file = Path.Combine(_root, "settings.json");
                Assert.False(File.Exists(file));
                SettingsWrites.SetImageProfile("low");
                SettingsWrites.SetAutoEvolve(true);
                SettingsWrites.RecordRecent("m1");
                Assert.True(SettingsWrites.SetContextLimit("m1", 64000));
                Assert.False(File.Exists(file));
            }
            finally
            {
                ShellRegistry.Unregister();
                PuppetBridge.ParentShellPid = previousParent;
                SettingsMan.GlobalRootOverride = previous;
            }
        }
    }

    [Collection("peer-delivery")]
    public sealed class WebPuppetChainTests
    {
        [Fact]
        public void CaptureResolver_chains_previous_resolver_and_restores_it_on_dispose()
        {
            var previous = PuppetUiActions.CaptureResolver;
            string previousKey = Environment.GetEnvironmentVariable(WebPuppet.KeyVariable);
            var marker = new StubCapture();
            Func<object, IPuppetCapture> old = instance => ReferenceEquals(instance, "old") ? marker : null;
            PuppetUiActions.CaptureResolver = old;
            Environment.SetEnvironmentVariable(WebPuppet.KeyVariable, "test-puppet-key");
            var page = new WebPuppet("test-bus-key");
            try
            {
                page.Start();
                var chained = PuppetUiActions.CaptureResolver;
                Assert.NotNull(chained);
                Assert.Same(marker, chained("old"));
                var pageCapture = chained(page);
                Assert.NotNull(pageCapture);
                Assert.NotSame(marker, pageCapture);
                Assert.Null(chained("other"));

                page.Dispose();
                Assert.Same(old, PuppetUiActions.CaptureResolver);
            }
            finally
            {
                PuppetUiActions.CaptureResolver = previous;
                Environment.SetEnvironmentVariable(WebPuppet.KeyVariable, previousKey);
                PuppetRegistry.Unregister(WebPuppet.InstanceName);
            }
        }

        [Fact]
        public void Console_shell_without_puppet_returns_empty_action_manifest()
        {
            string previousRole = PuppetBridge.SelfRole;
            var previousHub = PuppetBridge.LocalHub;
            try
            {
                PuppetBridge.SelfRole = "shell";
                PuppetBridge.LocalHub = null;
                var page = new WebPuppet("test-bus-key");
                var req = new WebRequest { Method = "GET", InputStream = new MemoryStream() };
                req.Path = "/api/puppet/actions";
                req.Headers[BusProtocol.KeyHeader] = "test-bus-key";
                req.Response = new WebResponse();

                Assert.True(page.HandleApi(req));
                Assert.Equal(0, req.Response.StatusCode);
                var json = JsonDocument.Parse(req.Response.Buffer).RootElement;
                Assert.Equal(0, json.GetProperty("actions").GetArrayLength());
                Assert.Equal(0, json.GetProperty("state").GetArrayLength());
            }
            finally
            {
                PuppetBridge.SelfRole = previousRole;
                PuppetBridge.LocalHub = previousHub;
            }
        }

        private sealed class StubCapture : IPuppetCapture
        {
            public PuppetArtifact Capture(int x, int y, int width, int height)
                => new("stub.png", "image/png", []);
        }
    }
}
