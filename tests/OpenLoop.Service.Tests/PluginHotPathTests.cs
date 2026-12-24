using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using OpenLoop.Service.Config;
using OpenLoop.Service.Plugins;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 界面热路径（BareModel / EndpointFor）只做清单静态归属匹配：不发 HTTP、不起子进程。
    /// 回归：d4731ceb 起 BareModel 走 TryProvider，对每个模型同步拉 modelsUrl（3s 超时）/ 起插件服务，
    /// 一次下拉重建把 UI 线程卡住数十秒（壳日志「插件模型目录不可用」+ 心跳 8~77s 停顿）。
    /// </summary>
    [Collection("plugin-root")]
    public class PluginHotPathTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "openloop-hotpath-" + Guid.NewGuid().ToString("N"));
        private readonly string _workspace;
        private readonly string _global;

        public PluginHotPathTests()
        {
            _workspace = Path.Combine(_root, "ws");
            _global = Path.Combine(_root, "global");
            Directory.CreateDirectory(Path.Combine(_workspace, ".openloop", "plugins", "slow"));
            Directory.CreateDirectory(_global);

            // 一个连不上的 modelsUrl：旧路径每次同步 GET 要等连接超时，新路径一次网络调用都不该发
            int port;
            using (var probe = new TcpListener(IPAddress.Loopback, 0))
            {
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
            }

            File.WriteAllText(Path.Combine(_workspace, ".openloop", "plugins", "slow", "plugin.json"), $$"""
            {
              "id": "slow",
              "contributions": {
                "providers": [{
                  "id": "slow",
                  "name": "slow",
                  "baseUrl": "http://127.0.0.1:{{port}}/v1",
                  "modelsUrl": "http://127.0.0.1:{{port}}/v1/models",
                  "modelPrefix": "slow/",
                  "models": ["slow-model"]
                }]
              }
            }
            """);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, true); } catch { }
        }

        /// <summary>Reasoners.Create 对设置里已登记的模型不该去探插件目录（连不上的 modelsUrl 会同步等几秒）。</summary>
        [Fact]
        public void Reasoner_for_a_registered_model_does_not_probe_plugin_catalog()
        {
            string old = Environment.GetEnvironmentVariable("OPENLOOP_PLUGINS_ROOT");
            Environment.SetEnvironmentVariable("OPENLOOP_PLUGINS_ROOT", _global);
            try
            {
                var settings = new AppSettings
                {
                    Workspace = _workspace,
                    Providers = [new ProviderConfig { Name = "AMD", BaseUrl = "https://amd/v1", Models = ["plain-model"] }]
                };

                var sw = Stopwatch.StartNew();
                var reasoner = OpenLoop.Service.Models.Reasoners.Create(settings, "plain-model", "", _workspace);
                sw.Stop();

                Assert.NotNull(reasoner);
                Assert.True(sw.ElapsedMilliseconds < 1000,
                    $"Reasoners.Create 不应同步探插件目录（实际 {sw.ElapsedMilliseconds}ms）");
            }
            finally
            {
                Environment.SetEnvironmentVariable("OPENLOOP_PLUGINS_ROOT", old);
            }
        }

        [Fact]
        public void Bare_model_and_endpoint_do_not_touch_network_or_start_services()
        {
            string old = Environment.GetEnvironmentVariable("OPENLOOP_PLUGINS_ROOT");
            Environment.SetEnvironmentVariable("OPENLOOP_PLUGINS_ROOT", _global);
            try
            {
                var settings = new AppSettings { Workspace = _workspace };

                var sw = Stopwatch.StartNew();
                Assert.Equal("slow-model", settings.BareModel("slow/slow-model"));
                // 前缀就是归属声明：目录没拉到（也不该去拉）照样认
                Assert.Equal("other-model", settings.BareModel("slow/other-model"));
                Assert.Equal("plain-model", settings.BareModel("plain-model"));
                Assert.StartsWith("http://127.0.0.1:", settings.EndpointFor("slow/other-model").BaseUrl);

                // 一次下拉重建会对每个模型调一次：400 个模型合计必须在毫秒级
                for (int i = 0; i < 400; i++) settings.BareModel(i % 2 == 0 ? "slow/model-" + i : "plain-" + i);
                sw.Stop();

                Assert.True(sw.ElapsedMilliseconds < 3000,
                    $"BareModel/EndpointFor 不应阻塞（实际 {sw.ElapsedMilliseconds}ms，多半又在同步拉 modelsUrl）");
            }
            finally
            {
                Environment.SetEnvironmentVariable("OPENLOOP_PLUGINS_ROOT", old);
            }
        }
    }
}
