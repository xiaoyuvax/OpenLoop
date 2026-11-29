using OpenLoop.Core.OpenCode;
using OpenLoop.Core.Tools.Builtin;
using Xunit;

namespace OpenLoop.Core.Tests
{
    public class BackgroundCommandTests
    {
        [Fact]
        public void Timed_out_command_says_it_keeps_running_and_will_not_come_back()
        {
            string text = BackgroundCommand.Describe("dotnet publish", null, timedOut: true, 600,
                "", "", 4321, "/w/.openloop/tmp/background/x.out", 600);

            Assert.Contains("超时", text);
            Assert.Contains("命令继续在后台运行", text);
            Assert.Contains("不会再自动回到本会话", text);
            Assert.Contains("4321", text);
        }

        [Fact]
        public void Finished_command_reports_exit_code_and_output_tails()
        {
            string text = BackgroundCommand.Describe("dotnet build", 1, timedOut: false, 42,
                "Build succeeded", "error CS0001", 0, "", 600);

            Assert.Contains("exit=1", text);
            Assert.Contains("Build succeeded", text);
            Assert.Contains("error CS0001", text);
            Assert.DoesNotContain("超时", text);
        }

        [Fact]
        public void Native_background_marker_is_located_but_plain_output_is_not()
        {
            string label = NativeBackground.Label("Bash",
                "Command moved to the background (shell ID: 42, PID: 1234)\noutput continues in the shell");
            Assert.NotNull(label);
            Assert.Contains("42", label);
            Assert.Contains("1234", label);

            Assert.Null(NativeBackground.Label("Bash", "exit=0\nBuild succeeded"));
        }

        [Fact]
        public void Warning_points_the_model_at_the_host_background_mode()
        {
            string text = NativeBackground.Warning("Bash（shell 42）");
            Assert.Contains("Bash（shell 42）", text);
            Assert.Contains("background=true", text);
        }
    }
}
