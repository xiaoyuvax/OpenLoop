using System.IO;
using OpenLoop.Service.Shell;
using Xunit;

namespace OpenLoop.Service.Tests;

/// <summary>
/// <c>/bot-init</c>（<see cref="BotInit.Run"/>）的落盘契约：不建会话，只体检 +
/// 写身份/安装根 + 生成启动脚本，且重复执行幂等。
/// </summary>
public sealed class BotInitCommandTests
{
    private static string NewWorkspace()
    {
        string path = Path.Combine(Path.GetTempPath(), "openloop-bot-init-cmd", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void Run_creates_identity_script_and_install_root()
    {
        string ws = NewWorkspace();
        try
        {
            var output = new StringWriter();
            int code = BotInit.Run(ws, portable: false, output);

            Assert.Equal(0, code);
            Assert.True(File.Exists(Path.Combine(ws, ".openloop", "bot.json")));
            Assert.True(File.Exists(Path.Combine(ws, ".openloop", "install-root.txt")));
            Assert.True(File.Exists(Path.Combine(ws, BotLauncher.WindowsName)));
            Assert.Contains("Bot 身份", output.ToString());
        }
        finally
        {
            try { Directory.Delete(ws, true); } catch { }
        }
    }

    [Fact]
    public void Run_is_idempotent_and_does_not_overwrite_existing_script()
    {
        string ws = NewWorkspace();
        try
        {
            BotInit.Run(ws, portable: false, new StringWriter());
            string script = Path.Combine(ws, BotLauncher.WindowsName);
            string custom = "@echo custom\r\n";
            File.WriteAllText(script, custom);

            var output = new StringWriter();
            int code = BotInit.Run(ws, portable: false, output);

            Assert.Equal(0, code);
            Assert.Equal(custom, File.ReadAllText(script));
            Assert.Contains("未覆盖", output.ToString());
        }
        finally
        {
            try { Directory.Delete(ws, true); } catch { }
        }
    }

    [Fact]
    public void Run_does_not_create_a_session()
    {
        string ws = NewWorkspace();
        try
        {
            BotInit.Run(ws, portable: false, new StringWriter());

            Assert.False(Directory.Exists(Path.Combine(ws, ".openloop", "chats")));
            Assert.Equal("", BotIdentity.Load(ws)?.LastSessionId ?? "");
        }
        finally
        {
            try { Directory.Delete(ws, true); } catch { }
        }
    }
}
