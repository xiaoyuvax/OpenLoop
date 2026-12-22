using System.Diagnostics;
using System.Text;
using System.Text.Json;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Config;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Web;
using Puppet.Core.Web;
using Xunit;

namespace OpenLoop.Service.Tests
{
    [Collection("chat-index")]
    public class SettingsManTests : IDisposable
    {
        private readonly string _previousGlobal;
        private readonly string _previousRoot;
        private readonly string _previousGit;
        private readonly string _baseDir;
        private readonly string _global;
        private readonly string _workspace;

        public SettingsManTests()
        {
            _previousGlobal = SettingsMan.GlobalRootOverride;
            _previousRoot = StateHistory.RootOverride;
            _previousGit = StateHistory.GitDirRootOverride;
            _baseDir = Path.Combine(Path.GetTempPath(), "openloop-settings-" + Guid.NewGuid().ToString("N")[..12]);
            _global = Path.Combine(_baseDir, "global");
            _workspace = Path.Combine(_baseDir, "ws");
            Directory.CreateDirectory(_global);
            Directory.CreateDirectory(_workspace);
            SettingsMan.GlobalRootOverride = _global;
            StateHistory.RootOverride = _global;
            StateHistory.GitDirRootOverride = Path.Combine(_baseDir, "state-git");
        }

        public void Dispose()
        {
            SettingsMan.GlobalRootOverride = _previousGlobal;
            StateHistory.RootOverride = _previousRoot;
            StateHistory.GitDirRootOverride = _previousGit;
            try { Directory.Delete(_baseDir, true); } catch { }
        }

        private string GlobalFile => Path.Combine(_global, "settings.json");

        [Fact]
        public void Sequential_updates_of_different_scalars_are_preserved()
        {
            Assert.True(SettingsMan.Update(SettingsScope.Global, new SettingsPatch().SetScalar("Model", "a")).Ok);
            Assert.True(SettingsMan.Update(SettingsScope.Global, new SettingsPatch().SetScalar("Theme", "dark")).Ok);

            var snapshot = SettingsMan.Read(SettingsScope.Global);
            Assert.True(snapshot.Ok, snapshot.Error);
            Assert.Equal("a", snapshot.Value.Values.Model);
            Assert.Equal("dark", snapshot.Value.Values.Theme);
        }

        [Fact]
        public async Task Concurrent_updates_of_different_scalars_are_preserved()
        {
            var patches = new[]
            {
                new SettingsPatch().SetScalar("Model", "m"),
                new SettingsPatch().SetScalar("Theme", "dark"),
                new SettingsPatch().SetScalar("Language", "zh"),
                new SettingsPatch().SetScalar("WindowWidth", 1200),
                new SettingsPatch().SetScalar("OnlyFreeModels", false),
                new SettingsPatch().SetScalar("SecurityReview", false),
                new SettingsPatch().SetScalar("EnableCollab", true),
                new SettingsPatch().SetScalar("MarkdownMaxChars", 5000)
            };

            var results = await Task.WhenAll(patches.Select(patch =>
                Task.Run(() => SettingsMan.Update(SettingsScope.Global, patch))));
            Assert.All(results, result => Assert.True(result.Ok, result.Error));

            var values = SettingsMan.Read(SettingsScope.Global).Value.Values;
            Assert.Equal("m", values.Model);
            Assert.Equal("dark", values.Theme);
            Assert.Equal("zh", values.Language);
            Assert.Equal(1200, values.WindowWidth);
            Assert.False(values.OnlyFreeModels);
            Assert.False(values.SecurityReview);
            Assert.True(values.EnableCollab);
            Assert.Equal(5000, values.MarkdownMaxChars);
        }

        [Fact]
        public void Corrupt_global_with_valid_archive_recovers_and_applies_patch()
        {
            if (!GitAvailable()) return;
            File.WriteAllText(GlobalFile, "{\r\n  \"Model\": \"old\"\r\n}\r\n");
            Assert.True(StateHistory.SnapshotNow("v1"));
            File.WriteAllText(GlobalFile, "{broken");

            var result = SettingsMan.Update(SettingsScope.Global, new SettingsPatch().SetScalar("Theme", "dark"));
            Assert.True(result.Ok, result.Error);

            var snapshot = SettingsMan.Read(SettingsScope.Global);
            Assert.True(snapshot.Ok, snapshot.Error);
            Assert.Equal("old", snapshot.Value.Values.Model);
            Assert.Equal("dark", snapshot.Value.Values.Theme);
            Assert.DoesNotContain("{broken", File.ReadAllText(GlobalFile));
            Assert.NotEmpty(Directory.GetFiles(_global, "settings.json.corrupt-*.bak"));
        }

        [Fact]
        public void Corrupt_global_without_archive_returns_corrupt_and_keeps_bytes()
        {
            byte[] bytes = Encoding.UTF8.GetBytes("{broken");
            File.WriteAllBytes(GlobalFile, bytes);

            var result = SettingsMan.Update(SettingsScope.Global, new SettingsPatch().SetScalar("Theme", "dark"));
            Assert.False(result.Ok);
            Assert.Equal(SettingsErrorKind.Corrupt, result.ErrorKind);
            Assert.Equal(bytes, File.ReadAllBytes(GlobalFile));
            Assert.Empty(Directory.GetFiles(_global, "settings.json.corrupt-*.bak"));
        }

        [Fact]
        public void ReplaceCollection_with_stale_revision_conflicts()
        {
            Assert.True(SettingsMan.Update(SettingsScope.Global, new SettingsPatch().SetScalar("Model", "a")).Ok);
            string stale = SettingsMan.Read(SettingsScope.Global).Value.Revision;
            Assert.True(SettingsMan.Update(SettingsScope.Global, new SettingsPatch().SetScalar("Theme", "dark")).Ok);

            var conflict = SettingsMan.Update(SettingsScope.Global,
                new SettingsPatch().ReplaceCollection("Projects", new List<string> { "p" }, stale));
            Assert.False(conflict.Ok);
            Assert.Equal(SettingsErrorKind.Conflict, conflict.ErrorKind);
            Assert.Empty(SettingsMan.Read(SettingsScope.Global).Value.Values.Projects);

            string fresh = SettingsMan.Read(SettingsScope.Global).Value.Revision;
            var ok = SettingsMan.Update(SettingsScope.Global,
                new SettingsPatch().ReplaceCollection("Projects", new List<string> { "p" }, fresh));
            Assert.True(ok.Ok, ok.Error);
            Assert.Contains("p", SettingsMan.Read(SettingsScope.Global).Value.Values.Projects);
        }

        [Fact]
        public void Workspace_rejects_non_overlay_field_and_leaves_global_untouched()
        {
            const string globalText = "{\"Language\":\"en\"}";
            File.WriteAllText(GlobalFile, globalText);

            var result = SettingsMan.Update(SettingsScope.ForWorkspace(_workspace),
                new SettingsPatch().SetScalar("Language", "zh"));

            Assert.False(result.Ok);
            Assert.Equal(SettingsErrorKind.Invalid, result.ErrorKind);
            Assert.False(File.Exists(Path.Combine(_workspace, ".openloop", "settings.json")));
            Assert.Equal(globalText, File.ReadAllText(GlobalFile));
        }

        [Fact]
        public void Workspace_update_writes_overlay_and_read_merges_global()
        {
            const string globalText = "{\"Model\":\"g\",\"ModelProps\":{\"a\":{\"ContextLimit\":1},\"b\":{\"ContextLimit\":2}}}";
            File.WriteAllText(GlobalFile, globalText);

            var scope = SettingsScope.ForWorkspace(_workspace);
            var model = SettingsMan.Update(scope, new SettingsPatch().SetScalar("Model", "w"));
            Assert.True(model.Ok, model.Error);
            var keyed = SettingsMan.Update(scope,
                new SettingsPatch().SetKeyed("ModelProps", "a", new ModelProps { ContextLimit = 9 }));
            Assert.True(keyed.Ok, keyed.Error);

            var snapshot = SettingsMan.Read(scope);
            Assert.True(snapshot.Ok, snapshot.Error);
            Assert.Equal("w", snapshot.Value.Values.Model);
            Assert.Equal(9, snapshot.Value.Values.ModelProps["a"].ContextLimit);
            Assert.Equal(2, snapshot.Value.Values.ModelProps["b"].ContextLimit);
            Assert.Equal(globalText, File.ReadAllText(GlobalFile));
        }

        [Fact]
        public void Read_does_not_create_missing_directories()
        {
            string missing = Path.Combine(_baseDir, "missing");
            SettingsMan.GlobalRootOverride = missing;

            var snapshot = SettingsMan.Read(SettingsScope.Global);
            Assert.True(snapshot.Ok);
            Assert.Equal("", snapshot.Value.Revision);
            Assert.False(Directory.Exists(missing));
        }

        private static WebRequest SettingsPost(string body, SettingsApiHandler handler)
        {
            var req = new WebRequest
            {
                Method = "POST",
                InputStream = new MemoryStream(Encoding.UTF8.GetBytes(body))
            };
            req.Path = "/api/settings";
            req.Response = new WebResponse();
            req.Headers[BusProtocol.KeyHeader] = "k";
            Assert.True(handler.Handle(req));
            return req;
        }

        [Fact]
        public void Web_settings_save_patches_only_sent_fields()
        {
            Assert.True(SettingsMan.Update(SettingsScope.Global,
                new SettingsPatch().SetScalar("Theme", "dark").SetScalar("AutoApprove", true)).Ok);

            var req = SettingsPost("{\"language\":\"zh\"}", new SettingsApiHandler("k"));
            using var doc = JsonDocument.Parse(req.Response.Buffer);
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());

            var saved = SettingsMan.Read(SettingsScope.Global);
            Assert.True(saved.Ok, saved.Error);
            Assert.Equal("zh", saved.Value.Values.Language);
            Assert.Equal("dark", saved.Value.Values.Theme);
            Assert.True(saved.Value.Values.AutoApprove);
        }

        [Fact]
        public void Web_settings_default_publish_mode_round_trips_and_clears()
        {
            var handler = new SettingsApiHandler("k");

            SettingsPost("{\"defaultPublishMode\":\"SelfContained\"}", handler);
            var saved = SettingsMan.Read(SettingsScope.Global);
            Assert.True(saved.Ok, saved.Error);
            Assert.Equal("selfcontained", saved.Value.Values.DefaultPublishMode);

            var view = new WebRequest { Method = "GET", InputStream = new MemoryStream() };
            view.Path = "/api/settings";
            view.Response = new WebResponse();
            view.Headers[BusProtocol.KeyHeader] = "k";
            Assert.True(handler.Handle(view));
            using (var doc = JsonDocument.Parse(view.Response.Buffer))
                Assert.Equal("selfcontained", doc.RootElement.GetProperty("defaultPublishMode").GetString());

            // 空串 = 取消「设为默认」：清回空
            SettingsPost("{\"defaultPublishMode\":\"\"}", handler);
            Assert.Equal("", SettingsMan.Read(SettingsScope.Global).Value.Values.DefaultPublishMode);

            // 不认识的形态一律清回空，不写脏值
            SettingsPost("{\"defaultPublishMode\":\"bogus\"}", handler);
            Assert.Equal("", SettingsMan.Read(SettingsScope.Global).Value.Values.DefaultPublishMode);
        }

        [Fact]
        public void Web_settings_save_in_workspace_scope_writes_overlay_and_leaves_global_untouched()
        {
            Assert.True(SettingsMan.Update(SettingsScope.Global,
                new SettingsPatch().SetScalar("Theme", "dark")).Ok);
            string globalBefore = File.ReadAllText(GlobalFile);

            var handler = new SettingsApiHandler("k", () => SettingsScope.ForWorkspace(_workspace));
            var req = SettingsPost(
                "{\"theme\":\"light\",\"fullAccess\":true,\"disabledModels\":[\"x\"],\"modelProps\":{\"m\":{\"contextLimit\":64000}}}",
                handler);
            using var doc = JsonDocument.Parse(req.Response.Buffer);
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());

            Assert.Equal(globalBefore, File.ReadAllText(GlobalFile));
            var snapshot = SettingsMan.Read(SettingsScope.ForWorkspace(_workspace));
            Assert.True(snapshot.Ok, snapshot.Error);
            Assert.NotNull(snapshot.Value.Overlay);
            Assert.True(snapshot.Value.Overlay.FullAccess);
            Assert.DoesNotContain("\"theme\"", File.ReadAllText(
                Path.Combine(_workspace, ".openloop", "settings.json")));
            Assert.Equal(64000, snapshot.Value.Values.ModelProps["m"].ContextLimit);
        }

        [Fact]
        public void Bot_settings_writes_go_to_workspace_overlay_and_never_global()
        {
            Assert.True(SettingsMan.Update(SettingsScope.Global,
                new SettingsPatch().SetScalar("Theme", "dark")).Ok);
            string globalBefore = File.ReadAllText(GlobalFile);

            Worker.BotRuntime.Parse(["--bot-workspace", _workspace]);
            try
            {
                SettingsWrites.SetImageProfile("low");
                SettingsWrites.RecordRecent("gpt-x");
                SettingsWrites.SetAutoEvolve(false);
                Assert.True(SettingsWrites.SetContextLimit("m", 32000));
            }
            finally
            {
                Worker.BotRuntime.Parse([]);
            }

            Assert.Equal(globalBefore, File.ReadAllText(GlobalFile));
            var snapshot = SettingsMan.Read(SettingsScope.ForWorkspace(_workspace));
            Assert.True(snapshot.Ok, snapshot.Error);
            Assert.Equal("low", snapshot.Value.Overlay.ImageProfile);
            Assert.Equal(32000, snapshot.Value.Values.ModelProps["m"].ContextLimit);
            Assert.Equal("dark", snapshot.Value.Values.Theme);
            string overlayText = File.ReadAllText(Path.Combine(_workspace, ".openloop", "settings.json"));
            Assert.DoesNotContain("\"recentModels\"", overlayText);
            Assert.DoesNotContain("\"autoEvolve\"", overlayText);
        }

        [Fact]
        public void ClearScalar_resets_nullable_field_to_null_and_keeps_others()
        {
            Assert.True(SettingsMan.Update(SettingsScope.Global,
                new SettingsPatch().SetScalar("IdleRecycleMinutes", 15).SetScalar("Theme", "dark")).Ok);
            Assert.Equal(15, SettingsMan.Read(SettingsScope.Global).Value.Values.IdleRecycleMinutes);

            var result = SettingsMan.Update(SettingsScope.Global, new SettingsPatch().ClearScalar("IdleRecycleMinutes"));
            Assert.True(result.Ok, result.Error);
            var values = SettingsMan.Read(SettingsScope.Global).Value.Values;
            Assert.Null(values.IdleRecycleMinutes);
            Assert.Equal("dark", values.Theme);
        }

        [Fact]
        public void ClearScalar_rejects_non_nullable_field()
        {
            var result = SettingsMan.Update(SettingsScope.Global, new SettingsPatch().ClearScalar("MarkdownMaxChars"));
            Assert.False(result.Ok);
            Assert.Equal(SettingsErrorKind.Invalid, result.ErrorKind);
        }

        private static bool GitAvailable()
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "git",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("--version");
                using var process = Process.Start(psi);
                if (process == null) return false;
                process.WaitForExit(5000);
                return process.ExitCode == 0;
            }
            catch
            {
                return false;
            }
        }
    }
}
