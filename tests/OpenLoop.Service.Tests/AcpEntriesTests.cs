using OpenLoop.Core.Acp;
using OpenLoop.Service.Config;
using OpenLoop.Service.Models;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>外部 ACP agent 条目：解析、前缀分发、旧 DshCommand/DshProfile 兼容（不启动任何 agent 进程）。</summary>
    public class AcpEntriesTests
    {
        [Fact]
        public void Legacy_dsh_settings_fall_back_to_default_entry()
        {
            var settings = new AppSettings();

            var entries = settings.ResolveAcpAgents();

            Assert.Single(entries);
            Assert.Equal("dsh", entries[0].Name);
            Assert.Equal("dsh", entries[0].Command);
            Assert.Equal(["--profile", "acp"], entries[0].Args);
            Assert.Equal("dsh/", entries[0].ModelPrefix);
        }

        [Fact]
        public void Legacy_custom_profile_and_command_are_kept_as_args()
        {
            var settings = new AppSettings { DshCommand = "D:/bin/dsh.exe", DshProfile = "web-desktop" };

            var entry = Assert.Single(settings.ResolveAcpAgents());

            Assert.Equal("D:/bin/dsh.exe", entry.Command);
            Assert.Equal(["--profile", "web-desktop"], entry.Args);
            Assert.Equal("dsh/", entry.ModelPrefix);
        }

        [Fact]
        public void Explicit_entries_win_and_missing_fields_get_defaults()
        {
            var settings = new AppSettings
            {
                DshProfile = "ignored",
                AcpAgents =
                [
                    new AcpAgentEntry { Command = "D:/tools/deveco.exe", Args = ["acp"] }
                ]
            };

            var entry = Assert.Single(settings.ResolveAcpAgents());

            Assert.Equal("deveco", entry.Name);
            Assert.Equal("D:/tools/deveco.exe", entry.Command);
            Assert.Equal(["acp"], entry.Args);
            Assert.Equal("deveco/", entry.ModelPrefix);
        }

        [Fact]
        public void Entry_without_profile_arg_is_allowed()
        {
            var settings = new AppSettings
            {
                AcpAgents = [new AcpAgentEntry { Name = "deveco", Command = "deveco", Args = ["acp"], ModelPrefix = "deveco/" }]
            };

            var entry = Assert.Single(settings.ResolveAcpAgents());

            Assert.Equal(["acp"], entry.Args);
            Assert.DoesNotContain("--profile", entry.Args);
            Assert.Equal("deveco/", entry.ModelPrefix);
        }

        [Fact]
        public void Model_prefix_dispatch_picks_matching_entry()
        {
            var settings = new AppSettings
            {
                AcpAgents =
                [
                    new AcpAgentEntry { Name = "dsh", Command = "dsh", Args = ["--profile", "acp"], ModelPrefix = "dsh/" },
                    new AcpAgentEntry { Name = "deveco", Command = "deveco", Args = ["acp"], ModelPrefix = "deveco/" }
                ]
            };

            Assert.Equal("deveco", DshAcpHub.EntryFor(settings, "deveco/deepseek/v4")?.Name);
            Assert.Equal("dsh", DshAcpHub.EntryFor(settings, "dsh/p/m1")?.Name);
            Assert.Null(DshAcpHub.EntryFor(settings, "openrouter/free"));
            Assert.True(DshAcpHub.IsAcp(settings, "deveco/deepseek/v4"));
            Assert.False(DshAcpHub.IsAcp(settings, "openrouter/free"));
        }

        [Fact]
        public void Longest_prefix_wins_when_two_entries_share_a_prefix()
        {
            var settings = new AppSettings
            {
                AcpAgents =
                [
                    new AcpAgentEntry { Name = "a", Command = "a", ModelPrefix = "acp/" },
                    new AcpAgentEntry { Name = "b", Command = "b", ModelPrefix = "acp/team/" }
                ]
            };

            Assert.Equal("b", DshAcpHub.EntryFor(settings, "acp/team/model")?.Name);
            Assert.Equal("a", DshAcpHub.EntryFor(settings, "acp/other/model")?.Name);
        }

        [Fact]
        public void Agent_line_format_round_trips()
        {
            string text = "# comment\n"
                        + "deveco | deveco acp --cwd \"D:/my ws\" | deveco/\n"
                        + "dsh | dsh --profile acp\n";

            var entries = AppSettings.ParseAcpAgents(text);

            Assert.Equal(2, entries.Count);
            Assert.Equal("deveco", entries[0].Command);
            Assert.Equal(["acp", "--cwd", "D:/my ws"], entries[0].Args);
            Assert.Equal("deveco/", entries[0].ModelPrefix);
            Assert.Equal("dsh", entries[1].Name);
            Assert.Equal(["--profile", "acp"], entries[1].Args);
            Assert.Equal("dsh/", entries[1].ModelPrefix);

            string formatted = AppSettings.FormatAcpAgents(entries);
            var again = AppSettings.ParseAcpAgents(formatted);
            Assert.Equal(2, again.Count);
            Assert.Equal(entries[0].Args, again[0].Args);
            Assert.Equal(entries[1].Args, again[1].Args);
        }

        [Fact]
        public void Empty_agent_text_means_no_explicit_entries()
        {
            Assert.Empty(AppSettings.ParseAcpAgents(""));
            Assert.Empty(AppSettings.ParseAcpAgents("  \n # only comment\n"));
        }

        [Fact]
        public void Missing_command_is_not_installed()
        {
            var settings = new AppSettings
            {
                DshCommand = Path.Combine(Path.GetTempPath(), "no-dsh-" + Guid.NewGuid().ToString("N") + ".exe")
            };

            Assert.False(DshAcpHub.Installed(settings));
            Assert.Empty(DshAcpHub.UiProviders(settings));
            Assert.Null(DshAcpHub.UiProvider(settings));
        }

        [Fact]
        public void Entry_keys_differ_by_args_and_prefix()
        {
            var a = new AcpAgentEntry { Name = "x", Command = "dsh", Args = ["--profile", "acp"], ModelPrefix = "dsh/" };
            var b = new AcpAgentEntry { Name = "x", Command = "dsh", Args = ["--profile", "other"], ModelPrefix = "dsh/" };
            var c = new AcpAgentEntry { Name = "x", Command = "dsh", Args = ["--profile", "acp"], ModelPrefix = "dsh2/" };

            Assert.Equal(DshAcpHub.KeyOf(a), DshAcpHub.KeyOf(new AcpAgentEntry
            {
                Name = "y", Command = "dsh", Args = ["--profile", "acp"], ModelPrefix = "dsh/"
            }));
            Assert.NotEqual(DshAcpHub.KeyOf(a), DshAcpHub.KeyOf(b));
            Assert.NotEqual(DshAcpHub.KeyOf(a), DshAcpHub.KeyOf(c));
        }

        [Fact]
        public void Missing_models_message_tells_the_user_to_log_in()
        {
            string message = DshAcpHost.MissingModelsMessage("model options 为空，currentValue=unknown/unknown");

            Assert.Contains("未返回模型清单", message);
            Assert.Contains("登录", message);
            Assert.Contains("unknown/unknown", message);
        }

        [Fact]
        public void HasPrefix_requires_a_separator()
        {
            Assert.True(DshAcpIds.HasPrefix("deveco/p/m", "deveco/"));
            Assert.True(DshAcpIds.HasPrefix("deveco/p/m", "deveco"));
            Assert.False(DshAcpIds.HasPrefix("deveco2/p/m", "deveco/"));
            Assert.False(DshAcpIds.HasPrefix("", "deveco/"));
            Assert.False(DshAcpIds.HasPrefix("deveco/p/m", ""));
        }
    }
}
