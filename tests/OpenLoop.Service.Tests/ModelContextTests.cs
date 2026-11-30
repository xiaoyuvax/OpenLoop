using OpenLoop.Service.Config;
using OpenLoop.Service.Models;
using Xunit;

namespace OpenLoop.Service.Tests
{
    public class ModelContextTests
    {
        [Fact]
        public void KnownTableFillsModelsWithoutProviderMetadata()
        {
            Assert.Equal(1_000_000, KnownContext.Lookup("deepseek-flash-1017"));
            Assert.Equal(1_000_000, KnownContext.Lookup("ofm/deepseek-flash-1017"));
            Assert.Equal(1_000_000, KnownContext.Lookup("kimi-k3[1M]"));
            Assert.Equal(131072, KnownContext.Lookup("some-model[128k]"));
            Assert.Equal(0, KnownContext.Lookup("unknown-model"));
        }

        [Fact]
        public void UserOverrideBeatsCatalogAndTable()
        {
            var settings = new AppSettings
            {
                ModelProps = { ["deepseek-flash-1017"] = new ModelProps { ContextLimit = 200_000 } }
            };

            Assert.Equal(200_000, ModelCatalog.ContextLimit("deepseek-flash-1017", settings));
            Assert.Equal(1_000_000, ModelCatalog.ContextLimit("deepseek-flash-1017", null));
        }

        [Fact]
        public void UnknownModelFallsBackToDefault()
        {
            Assert.Equal(OpenLoop.Core.Agent.AgentContext.DefaultContextLimit,
                ModelCatalog.ContextLimit("no-such-model", new AppSettings()));
        }

        [Fact]
        public void AliasIsReadCaseInsensitively()
        {
            var settings = new AppSettings
            {
                ModelProps = { ["DeepSeek-Flash-1017"] = new ModelProps { ContextLimit = 64_000 } }
            };

            Assert.Equal(64_000, settings.PropsFor("deepseek-flash-1017")?.ContextLimit);
        }

        [Fact]
        public void LearnedStallBudgetCapsTheConfiguredWindow()
        {
            string model = "stall-clamp-" + System.Guid.NewGuid().ToString("N");
            var settings = new AppSettings
            {
                ModelProps = { [model] = new ModelProps { ContextLimit = 400_000 } }
            };
            OpenLoop.Core.OpenCode.OpenCodeStallBudget.Learn(model, 200_000);

            Assert.Equal(100_000, ModelCatalog.ContextLimit(model, settings));
        }

        [Fact]
        public void ProviderSuffixPicksTheNamedProvider()
        {
            var amd = new ProviderConfig { Name = "AMD", BaseUrl = "https://amd", Models = ["DeepSeek-V4.1-Flash"] };
            var amd2 = new ProviderConfig { Name = "AMD2", BaseUrl = "https://amd2", Models = ["DeepSeek-V4.1-Flash"] };
            var settings = new AppSettings { Providers = [amd, amd2] };

            Assert.Same(amd, settings.ProviderFor("DeepSeek-V4.1-Flash"));
            Assert.Same(amd2, settings.ProviderFor("DeepSeek-V4.1-Flash@AMD2"));
            Assert.Equal("https://amd2", settings.EndpointFor("DeepSeek-V4.1-Flash@AMD2").BaseUrl);
            Assert.Equal("DeepSeek-V4.1-Flash", settings.BareModel("DeepSeek-V4.1-Flash@AMD2"));
        }

        [Fact]
        public void UnknownSuffixIsNotTreatedAsProvider()
        {
            var settings = new AppSettings { Providers = [new ProviderConfig { Name = "AMD", Models = ["X"] }] };

            Assert.Equal("opencode/model@provider", settings.BareModel("opencode/model@provider"));
        }

        [Fact]
        public void ProviderSuffixedIdFallsBackToBareModelProps()
        {
            var settings = new AppSettings
            {
                Providers = [new ProviderConfig { Name = "AMD2", Models = ["DeepSeek-V4.1-Flash"] }],
                ModelProps = { ["DeepSeek-V4.1-Flash"] = new ModelProps { CallsPerMinute = 30 } }
            };

            Assert.Equal(30, settings.CallsPerMinuteFor("DeepSeek-V4.1-Flash@AMD2"));
        }

        [Fact]
        public void ModelPropsSurviveJsonRoundTrip()
        {
            var settings = new AppSettings
            {
                ModelProps = { ["deepseek-flash-1017"] = new ModelProps { Name = "DS 1017", ContextLimit = 1_000_000 } }
            };

            string json = System.Text.Json.JsonSerializer.Serialize(settings);
            var back = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            Assert.Equal("DS 1017", back.PropsFor("deepseek-flash-1017")?.Name);
            Assert.Equal(1_000_000, back.PropsFor("deepseek-flash-1017")?.ContextLimit);
        }
    }
}
