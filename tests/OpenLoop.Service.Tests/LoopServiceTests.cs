using OpenLoop.Core.Loop;
using OpenLoop.Core.Store;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Storage;
using Xunit;

namespace OpenLoop.Service.Tests
{
    public class LoopServiceTests
    {
        private static string NewWorkspace()
        {
            string dir = Path.Combine(Path.GetTempPath(), "openloop-loop-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static async Task<LoopEvolveState> WaitAsync(LoopService loop, string workspace, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            LoopEvolveState state = loop.GetState(workspace);
            while (DateTime.UtcNow < deadline && state.State == "running")
            {
                await Task.Delay(50);
                state = loop.GetState(workspace);
            }
            return state;
        }

        [Fact]
        public async Task Evolve_no_longer_requires_eval_tasks()
        {
            // 旧 Gate 下线（docs/DESIGN-HARNESS-EVOLUTION.md §10）：演进生成候选不再要求 eval/tasks。
            string workspace = NewWorkspace();
            try
            {
                var loop = new LoopService();
                loop.StartEvolve(workspace, "m", "");
                var state = await WaitAsync(loop, workspace);

                Assert.Equal("error", state.State);
                Assert.DoesNotContain("没有考核题", state.Error ?? "");
            }
            finally
            {
                try { Directory.Delete(workspace, true); } catch { }
            }
        }

        [Fact]
        public void Rollback_needs_an_older_version()
        {
            string workspace = NewWorkspace();
            try
            {
                Ledger.Open(workspace).EnsureInitialized();
                var error = Assert.Throws<InvalidOperationException>(() => new LoopService().Rollback(workspace));
                Assert.Contains("没有更早的版本", error.Message);
            }
            finally
            {
                try { Directory.Delete(workspace, true); } catch { }
            }
        }

        [Fact]
        public void DeleteVersion_removes_defs_retargets_pointer_and_cleans_referrers()
        {
            string workspace = NewWorkspace();
            try
            {
                var ledger = Ledger.Open(workspace);
                ledger.EnsureInitialized();
                var v1 = ledger.Current.Version;
                // 直改出新版本 v(major+1).0 并成为活跃基线
                var v2 = ledger.Activate(ledger.Current.Features, "test", "直改").Version;
                ledger.SetCurrent(v2);
                Assert.Equal(v2, ledger.Current.Version);

                // 引用 v2 的候选与报告（parent/baseline 都指向 v2）
                var meta = new CandidateMeta
                {
                    Id = "C-delver", Status = CandidateStore.StatusEvaluated,
                    ParentVersion = v2, Version = v2.NextMajor()
                };
                CandidateStore.Save(workspace, ledger.Current, meta);
                EvalReportStore.Save(workspace, new EvalReport
                {
                    Id = "r-delver", Kind = "task-eval", CandidateId = "C-delver", Status = "valid", Winner = "B",
                    BaselineVersion = v2, CandidateVersion = v2.NextMajor()
                });

                var loop = new LoopService();
                var active = loop.DeleteVersion(workspace, v2);

                Assert.Equal(v1, active);                                 // 指针指向被删版本 → 回退现存最高号
                Assert.Equal(v1, Ledger.Open(workspace).Current.Version);
                Assert.DoesNotContain(Ledger.Open(workspace).Activations(), a => a.Version == v2);
                Assert.Null(CandidateStore.ReadMeta(workspace, "C-delver"));   // 引用它的候选用缺号自愈口径清理
                Assert.DoesNotContain(EvalReportStore.List(workspace), r => r.Id == "r-delver");
            }
            finally
            {
                try { Directory.Delete(workspace, true); } catch { }
            }
        }

        [Fact]
        public void DeleteVersion_refuses_unknown_and_last_version()
        {
            string workspace = NewWorkspace();
            try
            {
                var ledger = Ledger.Open(workspace);
                ledger.EnsureInitialized();
                var loop = new LoopService();

                Assert.Throws<InvalidOperationException>(() => loop.DeleteVersion(workspace, new VersionNumber(9, 9)));
                var error = Assert.Throws<InvalidOperationException>(() => loop.DeleteVersion(workspace, ledger.Current.Version));
                Assert.Contains("最后一个版本", error.Message);
            }
            finally
            {
                try { Directory.Delete(workspace, true); } catch { }
            }
        }

        [Fact]
        public void AddRule_appends_the_feature()
        {
            string workspace = NewWorkspace();
            try
            {
                var feature = new LoopService().AddRule(workspace, "rule.test", "始终先看调用点");

                Assert.False(string.IsNullOrWhiteSpace(feature.Id));
                Assert.Contains(Ledger.Open(workspace).Features(), f => f.Id == feature.Id);
            }
            finally
            {
                try { Directory.Delete(workspace, true); } catch { }
            }
        }

        [Fact]
        public void SetObject_params_keeps_other_features_of_the_same_kind()
        {
            string workspace = NewWorkspace();
            try
            {
                var ledger = Ledger.Open(workspace);
                ledger.EnsureInitialized();
                var before = ledger.Current.Features.Select(f => f.Id).ToList();
                Assert.Contains(FeatureCatalog.Promise, before);
                Assert.Contains(FeatureCatalog.Claim, before);

                new LoopService().SetObject(workspace, HarnessObjects.Guard,
                    FeatureCatalog.Promise, "params", "enabled=true, max=3");

                var after = Ledger.Open(workspace).Current.Features.Select(f => f.Id).ToList();
                Assert.Contains(FeatureCatalog.Claim, after);
                Assert.Contains(FeatureCatalog.RepeatCall, after);
                Assert.Contains("rule.answer_first", after);
                Assert.Equal(before.Count, after.Count);
            }
            finally
            {
                try { Directory.Delete(workspace, true); } catch { }
            }
        }

        [Fact]
        public void LoadActivation_initializes_the_ledger()
        {
            string workspace = NewWorkspace();
            try
            {
                var payload = new LoopService().LoadActivation(workspace);

                Assert.NotNull(payload.Activation);
                Assert.True(payload.Activation.Version >= 1);
                Assert.NotEmpty(payload.Features);
                Assert.True(Directory.Exists(Path.Combine(workspace, ".openloop")));
            }
            finally
            {
                try { Directory.Delete(workspace, true); } catch { }
            }
        }

        [Fact]
        public void Spool_drains_into_the_ledger_once()
        {
            string workspace = NewWorkspace();
            try
            {
                var record = new RunRecord
                {
                    Id = "R-test-1",
                    ActivationVersion = 1,
                    Task = "hello",
                    Outcome = "ok",
                    At = DateTimeOffset.UtcNow.ToString("O")
                };
                RunSpool.Write(workspace, record);
                RunSpool.Write(workspace, new RunRecord { Id = "R-test-2", ActivationVersion = 1, Outcome = "ok" });

                var loop = new LoopService();
                Assert.Equal(2, loop.DrainSpool(workspace));
                Assert.Equal(0, loop.DrainSpool(workspace));
                Assert.Equal(2, Ledger.Open(workspace).Runs().Count);
                Assert.Empty(Directory.GetFiles(RunSpool.Dir(workspace), "*.json"));

                // 重复投递同一个 run id 不重复记账
                RunSpool.Write(workspace, record);
                Assert.Equal(0, loop.DrainSpool(workspace));
                Assert.Equal(2, Ledger.Open(workspace).Runs().Count);
            }
            finally
            {
                try { Directory.Delete(workspace, true); } catch { }
            }
        }
    }
}
