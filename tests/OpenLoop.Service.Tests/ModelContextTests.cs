using OpenLoop.Service.Config;
using OpenLoop.Service.Models;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 模型上下文上限的查表与覆盖逻辑。
    /// 与写 "context-learned.json" 的用例串行：LearnedContextLimit 的 StoreDir / _loaded 是进程级静态，
    /// 并行跑时别的用例会把缓存换成它自己的目录，本类就会读到脏数据（既有 flaky）。
    /// </summary>
    [Collection("learned-context")]
    public class ModelContextTests
    {
        // 学到的上限会落盘：测试指到临时目录，别把用例的假模型 id 写进用户运行态。
        // 每个用例前都重置：只用静态构造不够——并行时别的用例可能在这之后又换过目录。
        public ModelContextTests()
        {
            OpenLoop.Core.Agent.LearnedContextLimit.StoreDir =
                Path.Combine(Path.GetTempPath(), "openloop-learned-tests");
            OpenLoop.Core.Agent.LearnedContextLimit.Reset();
            // 挂住学到的上限也是进程级静态：别的用例学过 deepseek-v4.1-flash 就会把这里的 1M 压成一半。
            OpenLoop.Core.OpenCode.OpenCodeStallBudget.Reset();
            // ModelWindows.Reported 也是进程级静态：别的测试/后台插件目录刷新把 real /models 的窗口报进来
            // （如 deepseek-v4.1-flash=116000），这里要验的是「无声明/无报告时回退内置表」，先钉回内置值。
            ModelWindows.Report("deepseek-v4.1-flash", 1_000_000);
        }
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
        public void VariantSuffixStillHitsTheKnownTable()
        {
            // 100MillionSeek 的 deepseek-v4.1-flash-free：表里记的是没有 -free 的那条，靠规范形对上。
            Assert.Equal(1_000_000, KnownContext.Lookup("deepseek-v4.1-flash-free"));
            Assert.Equal(1_000_000, KnownContext.Lookup("deepseek-v4.1-flash-free@100MillionSeek"));
            Assert.Equal(1_000_000, KnownContext.Lookup("deepseek-v4.1-flash"));
            Assert.Equal(0, KnownContext.Lookup("deepseek-v5.1-flash"));
            // 同样的兜底在 ModelCatalog 里也生效（用不带别名的 id 断言，避开目录/窗口表的跨用例干扰）
            Assert.Equal(1_000_000, ModelCatalog.ContextLimit("deepseek-v4.1-flash", new AppSettings()));
        }

        [Fact]
        public void CanonicalOnlyStripsKnownVariantSuffixes()
        {
            Assert.Equal("deepseek-v4.1-flash", ModelIdKey.Canonical("DeepSeek-V4.1-Flash@AMD2"));
            Assert.Equal("deepseek-v4.1-flash", ModelIdKey.Canonical("deepseek-v4.1-flash-free"));
            Assert.Equal("deepseek-v4.1-flash", ModelIdKey.Canonical("deepseek-v4.1-flash:batch"));
            Assert.True(ModelIdKey.Same("deepseek-v4.1-flash-free", "deepseek-v4.1-flash@AMD"));
            // 不确定的差异不当成同一个模型
            Assert.False(ModelIdKey.Same("deepseek-v4.1-flash", "deepseek-v4.1-pro"));
            Assert.False(ModelIdKey.Same("deepseek-v4", "deepseek-v4-turbo"));
            Assert.Equal("", ModelIdKey.Canonical("-free"));
            Assert.Equal("", ModelIdKey.Canonical(""));
        }

        [Fact]
        public void UserOverrideMatchesTheVariantOfTheSameProviderOnly()
        {
            var settings = new AppSettings
            {
                Providers = [new ProviderConfig { Name = "AMD", Models = ["d4"] },
                             new ProviderConfig { Name = "AMD2", Models = ["d4"] }],
                ModelProps = { ["d4@AMD"] = new ModelProps { ContextLimit = 128_000 } }
            };

            // 同一家换了变体写法：仍然认那条覆盖
            Assert.Equal(128_000, ModelCatalog.ContextLimit("d4-free@AMD", settings));
            // 另一家没有自己的条目，也不借这家的窗口
            Assert.Equal(OpenLoop.Core.Agent.AgentContext.DefaultContextLimit,
                ModelCatalog.ContextLimit("d4-free@AMD2", settings));
        }

        [Fact]
        public void LearnedLimitCapsAutoWindowOnlyButStallCapsBoth()
        {
            string model = "learn-clamp-" + System.Guid.NewGuid().ToString("N");
            var settings = new AppSettings
            {
                ModelProps = { [model] = new ModelProps { ContextLimit = 400_000 } }
            };

            Assert.Equal(400_000, ModelCatalog.ContextLimit(model, settings));

            // 用户显式选的窗口优先：学到的值不改下拉里的档位
            OpenLoop.Core.Agent.LearnedContextLimit.Learn(model, 200_000);
            Assert.Equal(400_000, ModelCatalog.ContextLimit(model, settings));

            // 自动档位仍按学到的值收紧
            Assert.Equal(200_000, ModelCatalog.ContextLimit(model, new AppSettings()));

            // 挂住学到的（实测 × 95% = 285_000）明显低于声明窗口（400_000）才认；
            // 300_000 的 95% 是 285_000 < 400_000 * 0.6 不成立 → 不算规模问题，不参与（F-602996f7）。
            OpenLoop.Core.OpenCode.OpenCodeStallBudget.Learn(model, 300_000);
            Assert.Equal(200_000, ModelCatalog.ContextLimit(model, new AppSettings()));

            // 更大的报错值不会把窗口放大
            OpenLoop.Core.Agent.LearnedContextLimit.Learn(model, 900_000);
            Assert.Equal(200_000, OpenLoop.Core.Agent.LearnedContextLimit.Limit(model));
            // 自动档：错误文案学到的 200_000 比 stall 的 285_000 更小，取小
            Assert.Equal(200_000, ModelCatalog.ContextLimit(model, new AppSettings()));
            // 上游实际压过/挂过是事实：显式覆盖的生效窗口也要被它收紧（下拉仍显示覆盖值）
            Assert.Equal(285_000, ModelCatalog.ContextLimit(model, settings));
            Assert.Equal(400_000, ModelCatalog.OverriddenLimit(model, settings));
        }

        [Fact]
        public void StallLearnedForAnUnrelatedSmallPromptDoesNotHalveTheWindow()
        {
            // 自动档位的模型（声明窗口 1M）：一次 100k 的 prompt 挂住多半是排队/额度，
            // 没到本地压缩线（1M × 0.8）就不该记规模——否则之后每轮都在这个腰斩值上触发压缩（F-602996f7）。
            string model = "stall-small-" + System.Guid.NewGuid().ToString("N");
            var settings = new AppSettings();
            int declared = ModelCatalog.ContextLimit(model, settings);
            Assert.True(declared > 200_000);

            // Learn 带声明窗口：100k < 声明窗口 × CompressAt → 不记规模，只收紧空闲
            OpenLoop.Core.OpenCode.OpenCodeStallBudget.Learn(model, 100_000, declared);
            Assert.Equal(0, OpenLoop.Core.OpenCode.OpenCodeStallBudget.Limit(model));
            Assert.Equal(declared, ModelCatalog.ContextLimit(model, settings));
            Assert.Equal(OpenLoop.Core.OpenCode.OpenCodeStallBudget.StallIdleSeconds,
                OpenLoop.Core.OpenCode.OpenCodeStallBudget.IdleSeconds(model));

            // prompt 真到压缩线了（已超过窗口本身）才记规模
            OpenLoop.Core.OpenCode.OpenCodeStallBudget.Learn(model, declared + 100_000, declared);
            Assert.True(OpenLoop.Core.OpenCode.OpenCodeStallBudget.Limit(model) > 0);
            Assert.True(ModelCatalog.ContextLimit(model, settings)
                < (int)Math.Round((declared + 100_000) / OpenLoop.Core.OpenCode.OpenCodeStallBudget.StallFloorRatio) + 1);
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
        public void StallFarBelowDeclaredDoesNotCap()
        {
            // 学到的上限明显低于实际生效窗口（< 窗口 × StallFloorRatio）时，多半是一次额度/排队挂住，
            // 不当窗口用——否则一次挂住就把整条模型窗口永久压低（F-602996f7）。自动档与显式覆盖都适用。
            string model = "stall-floor-" + System.Guid.NewGuid().ToString("N");
            var settings = new AppSettings
            {
                ModelProps = { [model] = new ModelProps { ContextLimit = 400_000 } }
            };
            OpenLoop.Core.OpenCode.OpenCodeStallBudget.Learn(model, 200_000);

            // 200_000 × 0.95 = 190_000，明显低于覆盖窗口 400_000（< 400_000 × 0.6 = 240_000）→ 不参与
            Assert.Equal(400_000, ModelCatalog.ContextLimit(model, settings));
            Assert.Equal(400_000, ModelCatalog.OverriddenLimit(model, settings));
        }

        [Fact]
        public void StallNearDeclaredStillCapsTheWindow()
        {
            // 学到的上限没有明显低于声明窗口（≥ 窗口 × StallFloorRatio）：是真实规模问题，照常收紧。
            // 声明窗口取实际生效值（显式覆盖优先），见 ModelCatalog.ContextLimit。
            string model = "stall-near-" + System.Guid.NewGuid().ToString("N");
            int declared = ModelCatalog.ContextLimit(model, new AppSettings());
            OpenLoop.Core.OpenCode.OpenCodeStallBudget.Learn(model, 700_000);

            // 700_000 × 0.95 = 665_000，665_000 ≥ 声明窗口 × 0.6 → 认，自动档与覆盖档都被收紧
            int expected = (int)Math.Round(700_000 * OpenLoop.Core.OpenCode.OpenCodeStallBudget.LearnedRatio);
            Assert.Equal(expected, ModelCatalog.ContextLimit(model, new AppSettings()));
            Assert.Equal(expected, ModelCatalog.ContextLimit(model,
                new AppSettings { ModelProps = { [model] = new ModelProps { ContextLimit = 800_000 } } }));
            Assert.Equal(800_000, ModelCatalog.OverriddenLimit(model,
                new AppSettings { ModelProps = { [model] = new ModelProps { ContextLimit = 800_000 } } }));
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
        public void ProviderSuffixedIdReadsBareOnlyWhenNoProviderSpecificEntry()
        {
            var settings = new AppSettings
            {
                Providers = [new ProviderConfig { Name = "AMD2", Models = ["DeepSeek-V4.1-Flash"] }],
                ModelProps = { ["DeepSeek-V4.1-Flash"] = new ModelProps { CallsPerMinute = 30 } }
            };

            // 只有裸名键：带后缀 id 仍能读到（历史/全局默认兜底）
            Assert.Equal(30, settings.CallsPerMinuteFor("DeepSeek-V4.1-Flash@AMD2"));
        }

        [Fact]
        public void ProviderSuffixedIdPrefersItsOwnEntry()
        {
            var amd = new ProviderConfig { Name = "AMD", Models = ["DeepSeek-V4.1-Flash"] };
            var amd2 = new ProviderConfig { Name = "AMD2", Models = ["DeepSeek-V4.1-Flash"] };
            var settings = new AppSettings
            {
                Providers = [amd, amd2],
                ModelProps =
                {
                    ["DeepSeek-V4.1-Flash@AMD"] = new ModelProps { CallsPerMinute = 10 },
                    ["DeepSeek-V4.1-Flash@AMD2"] = new ModelProps { CallsPerMinute = 50 }
                }
            };

            // 同一模型登记在两家：各自属性互不串台
            Assert.Equal(10, settings.CallsPerMinuteFor("DeepSeek-V4.1-Flash@AMD"));
            Assert.Equal(50, settings.CallsPerMinuteFor("DeepSeek-V4.1-Flash@AMD2"));
        }

        [Fact]
        public void ContextLimitReadsPerProviderEntry()
        {
            var settings = new AppSettings
            {
                Providers = [new ProviderConfig { Name = "AMD", Models = ["d3"] },
                             new ProviderConfig { Name = "AMD2", Models = ["d3"] }],
                ModelProps =
                {
                    ["d3@AMD"] = new ModelProps { ContextLimit = 128_000 },
                    ["d3@AMD2"] = new ModelProps { ContextLimit = 64_000 }
                }
            };

            Assert.Equal(128_000, ModelCatalog.ContextLimit("d3@AMD", settings));
            Assert.Equal(64_000, ModelCatalog.ContextLimit("d3@AMD2", settings));
        }

        [Fact]
        public void DisabledIsIndependentPerProvider()
        {
            var settings = new AppSettings
            {
                Providers = [new ProviderConfig { Name = "AMD", Models = ["d3"] },
                             new ProviderConfig { Name = "AMD2", Models = ["d3"] }],
                DisabledModels = ["d3@AMD2"]
            };

            Assert.False(settings.ModelDisabled("d3@AMD"));
            Assert.True(settings.ModelDisabled("d3@AMD2"));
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
