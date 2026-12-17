using System.Reflection;
using System.Text.Json;
using OpenLoop.App;
using OpenLoop.Service.Config;
using Xunit;

namespace OpenLoop.App.Tests
{
    public class SettingsFormResultTests
    {
        [Fact]
        public void CloneSettings_preserves_every_AppSettings_field_and_deep_copies_collections()
        {
            var source = DistinctSettings();
            var result = SettingsForm.CloneSettings(source);

            Assert.Equal(JsonSerializer.Serialize(source), JsonSerializer.Serialize(result));
            Assert.NotSame(source, result);
            Assert.NotSame(source.RecentModels, result.RecentModels);
            Assert.NotSame(source.ModelProps, result.ModelProps);
            Assert.NotSame(source.Providers, result.Providers);
            Assert.NotSame(source.Providers[0], result.Providers[0]);
            Assert.NotSame(source.Providers[0].Models, result.Providers[0].Models);
            Assert.NotSame(source.ModelProps.Values.First(), result.ModelProps.Values.First());
            Assert.NotSame(source.AcpAgents[0], result.AcpAgents[0]);
            Assert.NotSame(source.AcpAgents[0].Args, result.AcpAgents[0].Args);
            Assert.Equal("runtime-key", result.Providers[0].RuntimeKey);

            result.RecentModels.Add("mutated");
            result.ModelProps.Values.First().Name = "mutated";
            result.Providers[0].Models.Add("mutated");
            result.AcpAgents[0].Args.Add("mutated");
            Assert.DoesNotContain("mutated", source.RecentModels);
            Assert.NotEqual("mutated", source.ModelProps.Values.First().Name);
            Assert.DoesNotContain("mutated", source.Providers[0].Models);
            Assert.DoesNotContain("mutated", source.AcpAgents[0].Args);
        }

        [Fact]
        public void BuildResult_preserves_fields_not_edited_by_SettingsForm()
        {
            var source = new AppSettings
            {
                RecentModels = ["a", "b"],
                ImageProfile = "16:9",
                AutoAdoptMinEvals = 9,
                AutoAdoptWinRate = 0.83,
                AutoAdoptCooldownMinutes = 120,
                AutoAdoptPerDay = 4,
                WindowX = 11,
                WindowY = 22,
                WindowWidth = 333,
                WindowHeight = 444,
                WindowMaximized = true,
                OpenTabs = ["w|t1"],
                ActiveTab = "w|t1",
                PinnedTabs = ["w|p1"],
                GraphShowPrivate = false,
                DshCommand = "custom-dsh",
                DshProfile = "custom-profile"
            };

            var result = SettingsForm.BuildResult(source, r =>
            {
                r.Theme = "dark";
                r.ModelProps = new Dictionary<string, ModelProps>(StringComparer.OrdinalIgnoreCase)
                {
                    ["m"] = new ModelProps { Type = "chat" }
                };
            });

            Assert.Equal("dark", result.Theme);
            Assert.Equal("chat", result.ModelProps["m"].Type);
            Assert.Equal(new[] { "a", "b" }, result.RecentModels);
            Assert.Equal("16:9", result.ImageProfile);
            Assert.Equal(9, result.AutoAdoptMinEvals);
            Assert.Equal(0.83, result.AutoAdoptWinRate);
            Assert.Equal(120, result.AutoAdoptCooldownMinutes);
            Assert.Equal(4, result.AutoAdoptPerDay);
            Assert.Equal(11, result.WindowX);
            Assert.Equal(22, result.WindowY);
            Assert.Equal(333, result.WindowWidth);
            Assert.Equal(444, result.WindowHeight);
            Assert.True(result.WindowMaximized);
            Assert.Equal(new[] { "w|t1" }, result.OpenTabs);
            Assert.Equal("w|t1", result.ActiveTab);
            Assert.Equal(new[] { "w|p1" }, result.PinnedTabs);
            Assert.False(result.GraphShowPrivate);
            Assert.Equal("custom-dsh", result.DshCommand);
            Assert.Equal("custom-profile", result.DshProfile);
        }

        private static AppSettings DistinctSettings()
        {
            var defaults = new AppSettings();
            var source = new AppSettings();
            foreach (var prop in typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!prop.CanWrite) continue;
                prop.SetValue(source, DistinctValue(prop.PropertyType, prop.GetValue(defaults), prop.Name));
            }
            source.Providers =
            [
                new ProviderConfig
                {
                    Name = "provider-1",
                    Kind = "openai",
                    BaseUrl = "https://example.invalid/v1",
                    KeyProtected = "protected-key",
                    Models = ["m-one", "m-two"],
                    RuntimeKey = "runtime-key"
                }
            ];
            source.ModelProps = new Dictionary<string, ModelProps>(StringComparer.OrdinalIgnoreCase)
            {
                ["model-x"] = new ModelProps
                {
                    Name = "Model X",
                    ContextLimit = 1234,
                    CallsPerMinute = 7,
                    Type = "chat"
                }
            };
            source.AcpAgents =
            [
                new AcpAgentEntry
                {
                    Name = "agent-1",
                    Command = "agent",
                    Args = ["--flag"],
                    ModelPrefix = "agent-1/"
                }
            ];
            return source;
        }

        private static object DistinctValue(Type type, object current, string name)
        {
            if (type == typeof(string)) return "value-" + name;
            if (type == typeof(bool)) return !(bool)(current ?? false);
            if (type == typeof(int)) return (int)current + 101;
            if (type == typeof(double)) return (double)current + 0.125;
            if (type == typeof(int?)) return 17;
            if (type == typeof(bool?)) return true;
            if (type == typeof(List<string>)) return new List<string> { "value-" + name };
            if (type == typeof(List<ProviderConfig>)) return new List<ProviderConfig> { new() { Name = "value-" + name } };
            if (type == typeof(List<AcpAgentEntry>))
                return new List<AcpAgentEntry> { new() { Name = "value-" + name, Command = "cmd" } };
            if (type == typeof(Dictionary<string, ModelProps>))
                return new Dictionary<string, ModelProps>(StringComparer.OrdinalIgnoreCase)
                {
                    ["value-" + name] = new ModelProps { Name = "value-" + name }
                };
            throw new NotSupportedException(type.FullName);
        }
    }
}
