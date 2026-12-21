using OpenLoop.Core.Tools;
using OpenLoop.Service.Config;
using OpenLoop.Service.Media;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>CONFORMANCE §5.1：工具名一律 PascalCase、不带下划线（生图工具曾写成 image_generate/image_edit）。</summary>
    public class ToolNamingTests
    {
        [Fact]
        public void Tool_names_are_pascal_case()
        {
            // 隔离插件根：本机全局插件里的工具名不该让这条约定检查时好时坏
            string iso = Path.Combine(Path.GetTempPath(), "openloop-noplugins-" + Guid.NewGuid().ToString("N"));
            string oldRoot = Environment.GetEnvironmentVariable("OPENLOOP_PLUGINS_ROOT");
            Directory.CreateDirectory(iso);
            Environment.SetEnvironmentVariable("OPENLOOP_PLUGINS_ROOT", iso);
            try
            {
                var settings = new AppSettings
                {
                    Providers =
                    [
                        new ProviderConfig { Name = "X", Kind = "custom", Models = ["seedream-v5-pro"] }
                    ]
                };
                var tools = ToolRegistry.Workspace(new WorkspaceScope(iso), null, null, false,
                    ImageTools.For(iso, settings, "seedream-v5-pro", [])).Tools;
                Assert.NotEmpty(tools);
                foreach (var tool in tools)
                    Assert.Matches("^[A-Z][A-Za-z0-9]*$", tool.Name);
            }
            finally
            {
                Environment.SetEnvironmentVariable("OPENLOOP_PLUGINS_ROOT", oldRoot);
                if (Directory.Exists(iso)) Directory.Delete(iso, true);
            }
        }
    }
}
