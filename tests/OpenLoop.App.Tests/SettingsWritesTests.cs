using OpenLoop.App;
using OpenLoop.Service.Config;
using Xunit;

namespace OpenLoop.App.Tests
{
    public class SettingsWritesTests : IDisposable
    {
        private readonly string _baseDir = Path.Combine(Path.GetTempPath(), "OpenLoop.App.Tests", "settings-" + Guid.NewGuid().ToString("N"));
        private readonly string _global;
        private readonly string _workspace;
        private readonly string _previousGlobal;

        public SettingsWritesTests()
        {
            _global = Path.Combine(_baseDir, "global");
            _workspace = Path.Combine(_baseDir, "ws");
            Directory.CreateDirectory(_global);
            Directory.CreateDirectory(_workspace);
            _previousGlobal = SettingsMan.GlobalRootOverride;
            SettingsMan.GlobalRootOverride = _global;
        }

        public void Dispose()
        {
            SettingsMan.GlobalRootOverride = _previousGlobal;
            try { Directory.Delete(_baseDir, true); } catch { }
        }

        private string GlobalFile => Path.Combine(_global, "settings.json");

        [Fact]
        public void Diff_is_empty_when_nothing_changed()
        {
            var source = new AppSettings { Model = "m", Theme = "dark", Projects = ["p1"] };
            var patch = SettingsWrites.Diff(source, SettingsWrites.Clone(source));
            Assert.True(patch.IsEmpty);
        }

        [Fact]
        public void Diff_emits_only_changed_field_and_keeps_other_file_fields()
        {
            Assert.True(SettingsMan.Update(SettingsScope.Global,
                new SettingsPatch().SetScalar("Theme", "dark").SetScalar("Language", "zh")).Ok);

            var snapshot = SettingsMan.Read(SettingsScope.Global).Value.Values;
            var changed = SettingsWrites.Clone(snapshot);
            changed.Model = "new-model";
            var patch = SettingsWrites.Diff(snapshot, changed);
            Assert.False(patch.IsEmpty);
            var result = SettingsMan.Update(SettingsScope.Global, patch);
            Assert.True(result.Ok, result.Error);

            var values = SettingsMan.Read(SettingsScope.Global).Value.Values;
            Assert.Equal("new-model", values.Model);
            Assert.Equal("dark", values.Theme);
            Assert.Equal("zh", values.Language);
        }

        [Fact]
        public void Diff_clears_nullable_field_to_null_and_skips_unchanged_fields()
        {
            Assert.True(SettingsMan.Update(SettingsScope.Global,
                new SettingsPatch().SetScalar("IdleRecycleMinutes", 30).SetScalar("Theme", "dark")).Ok);

            var before = SettingsMan.Read(SettingsScope.Global).Value.Values;
            var after = SettingsWrites.Clone(before);
            after.IdleRecycleMinutes = null;
            after.Theme = "light";
            var patch = SettingsWrites.Diff(before, after);
            var result = SettingsMan.Update(SettingsScope.Global, patch);
            Assert.True(result.Ok, result.Error);

            var values = SettingsMan.Read(SettingsScope.Global).Value.Values;
            Assert.Null(values.IdleRecycleMinutes);
            Assert.Equal("light", values.Theme);
        }

        [Fact]
        public void Diff_with_workspace_filter_keeps_only_whitelisted_fields()
        {
            var before = new AppSettings { Model = "a", Theme = "light", Language = "zh" };
            var after = SettingsWrites.Clone(before);
            after.Model = "b";
            after.Theme = "dark";
            after.Language = "en";
            var patch = SettingsWrites.Diff(before, after, allow: SettingsMan.CanWriteWorkspace);

            Assert.True(SettingsMan.Update(SettingsScope.ForWorkspace(_workspace), patch).Ok);
            var overlay = SettingsMan.Read(SettingsScope.ForWorkspace(_workspace)).Value.Overlay;
            Assert.NotNull(overlay);
            Assert.Equal("b", overlay.Model);
            string overlayText = File.ReadAllText(Path.Combine(_workspace, ".openloop", "settings.json"));
            Assert.DoesNotContain("\"theme\"", overlayText);
            Assert.DoesNotContain("\"language\"", overlayText);
            Assert.False(File.Exists(GlobalFile));
        }

        [Fact]
        public void ApplyBot_writes_workspace_overlay_only_and_never_global()
        {
            Assert.True(SettingsMan.Update(SettingsScope.Global,
                new SettingsPatch().SetScalar("Theme", "dark").SetScalar("Model", "g")).Ok);
            string globalBefore = File.ReadAllText(GlobalFile);

            var result = SettingsWrites.Apply(SettingsScope.ForWorkspace(_workspace),
                () => SettingsMan.Read(SettingsScope.ForWorkspace(_workspace)).Value.Values,
                s =>
                {
                    s.Model = "overlay-model";
                    s.Theme = "light";
                }, allow: SettingsMan.CanWriteWorkspace);
            Assert.True(result.Ok, result.Error);

            Assert.Equal(globalBefore, File.ReadAllText(GlobalFile));
            var snapshot = SettingsMan.Read(SettingsScope.ForWorkspace(_workspace));
            Assert.Equal("overlay-model", snapshot.Value.Overlay.Model);
            Assert.Equal("dark", snapshot.Value.Values.Theme);
        }

        [Fact]
        public void Apply_with_clear_writes_ClearScalar_for_nullable_field()
        {
            Assert.True(SettingsMan.Update(SettingsScope.Global,
                new SettingsPatch().SetScalar("IdleRecycleMinutes", 15)).Ok);

            var result = SettingsWrites.Apply(SettingsScope.Global,
                () => SettingsMan.Read(SettingsScope.Global).Value.Values,
                s => s.Theme = "dark",
                allow: null, revision: null,
                clearChange: (s, clear) => clear("IdleRecycleMinutes"));
            Assert.True(result.Ok, result.Error);

            var values = SettingsMan.Read(SettingsScope.Global).Value.Values;
            Assert.Null(values.IdleRecycleMinutes);
            Assert.Equal("dark", values.Theme);
        }
    }
}
