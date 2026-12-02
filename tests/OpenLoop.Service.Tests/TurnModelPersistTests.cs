using OpenLoop.Core.Messages;
using OpenLoop.Service.Config;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;
using Puppet.Core;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 每一轮的模型/强度要按「这一轮实际用的」落盘，不是写会话当前值：
    /// 写当前值会让换模型前后的轮次全被记成同一个，重开时 ModelChanged 也永远判不出来。
    /// 另含「额度已耗尽就别再自愈」的判定（换节点解决不了额度问题）。
    /// </summary>
    public class TurnModelPersistTests : IDisposable
    {
        private readonly string _chats = Path.Combine(Path.GetTempPath(), "openloop-turnmodel-" + Guid.NewGuid().ToString("N"));
        private readonly string _workspace = Path.Combine(Path.GetTempPath(), "openloop-ws-" + Guid.NewGuid().ToString("N"));
        private readonly string _previousRoot;

        public TurnModelPersistTests()
        {
            _previousRoot = ChatHistory.Root;
            ChatHistory.Root = _chats;
        }

        public void Dispose()
        {
            ChatHistory.Root = _previousRoot;
            AgentBook.Reset();
            try { Directory.Delete(_chats, true); } catch { }
            try { Directory.Delete(_workspace, true); } catch { }
        }

        private static async Task WaitAsync(Func<bool> condition, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition()) return;
                await Task.Delay(25);
            }

            Assert.True(condition(), "等条件成立超时");
        }

        private static WorkerSessionHost EchoHost()
            => new((request, ct) => Task.FromResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = request.Text }));

        [Fact]
        public async Task Persist_writes_each_turns_own_model_not_the_current_one()
        {
            var host = EchoHost();
            var session = host.Create(_workspace, "opencode/model-a", "low", () => new AppSettings());

            Assert.True(host.Send(session.Id, "task", "第一轮"));
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);

            Assert.True(host.SetModel(session.Id, "opencode/model-b", "high"));
            Assert.True(host.Send(session.Id, "task", "第二轮"));
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);

            var entries = ChatHistory.Read(_workspace, session.Id);

            // 换模型那条宿主提示自己也是一轮（noticeKind=host，不进模型上下文）：把它剔掉只看真实轮次
            entries = entries.Where(e => !e.Notice).ToList();
            Assert.Equal(2, entries.Count);
            // 换模型前后各记各的：写会话当前值的话两条都会是 model-b
            Assert.Equal("opencode/model-a", entries[0].Model);
            Assert.Equal("low", entries[0].Effort);
            Assert.Equal("opencode/model-b", entries[1].Model);
            Assert.Equal("high", entries[1].Effort);
        }

        [Fact]
        public async Task Reopening_keeps_turn_models_and_repersisting_does_not_blank_them()
        {
            var host = EchoHost();
            var session = host.Create(_workspace, "opencode/model-a", "", () => new AppSettings());

            Assert.True(host.Send(session.Id, "task", "第一轮"));
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
            Assert.True(host.SetModel(session.Id, "opencode/model-b"));
            Assert.True(host.Send(session.Id, "task", "第二轮"));
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);

            // 冷启动读回后再落盘：历史轮次的模型不能被抹成空值（读回时没填回 turn.Model 就会这样）
            var reopened = host.Create(_workspace, "opencode/model-b", "", () => new AppSettings(), session.Id);
            // ModelChanged 的判据就是「历史里有轮次的模型与当前不同」（WorkerSessionHost.cs:269）：
            // 读回的条目必须能撑起这条判据，否则重开后永远判不出换过模型
            Assert.Contains(ChatHistory.Read(_workspace, session.Id),
                e => !string.IsNullOrWhiteSpace(e.Model)
                     && !string.Equals(e.Model, reopened.Model, StringComparison.OrdinalIgnoreCase));

            Assert.True(host.Send(session.Id, "task", "第三轮"));
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);

            var entries = ChatHistory.Read(_workspace, session.Id).Where(e => !e.Notice).ToList();
            Assert.Equal(3, entries.Count);
            Assert.Equal("opencode/model-a", entries[0].Model);
            Assert.Equal("opencode/model-b", entries[1].Model);
            Assert.Equal("opencode/model-b", entries[2].Model);
        }

        [Fact]
        public async Task Switching_model_leaves_one_host_notice_and_repeating_it_does_not()
        {
            var host = EchoHost();
            var session = host.Create(_workspace, "opencode/model-a", "low", () => new AppSettings());
            host.Send(session.Id, "task", "hi");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
            int turns = host.Get(session.Id).Turns.Count;

            Assert.True(host.SetModel(session.Id, "opencode/model-b", "high"));
            var snapshot = host.Get(session.Id);
            var note = Assert.Single(snapshot.Turns.SelectMany(t => t.Notes));

            Assert.Contains("opencode/model-a", note.Text);
            Assert.Contains("opencode/model-b", note.Text);
            Assert.Equal("host", note.Kind);
            // 说明只落提示行：不新开真实轮次（多开一轮就要白打一次模型），也不排进队列
            Assert.Equal(turns, snapshot.Turns.Count(t => !t.Notice));
            Assert.Empty(snapshot.Pending);

            // 同一值重复设置（下拉框刷新会反复调）不插提示
            Assert.True(host.SetModel(session.Id, "opencode/model-b", "high"));
            Assert.Single(host.Get(session.Id).Turns.SelectMany(t => t.Notes));
        }

        [Fact]
        public void Switch_notice_names_only_the_part_that_changed()
        {
            string effort = WorkerSessionHost.ModelSwitchNotice("opencode/a", "opencode/a", "low", "high");
            string model = WorkerSessionHost.ModelSwitchNotice("opencode/a", "opencode/b", "low", "low");

            Assert.Contains("推理强度", effort);
            Assert.DoesNotContain("模型已从", effort);
            Assert.Contains("模型已从", model);
            Assert.DoesNotContain("推理强度", model);
            Assert.Null(WorkerSessionHost.ModelSwitchNotice("opencode/a", "opencode/a", "low", "low"));
        }

        /// <summary>配额类错误 + 上游说「很久以后」重置 = 额度真的耗尽：不换节点、不发「继续」。</summary>
        [Theory]
        [InlineData("provider.free-limit：Free usage limit reached.（上游建议 21.7 小时后重试）", true)]
        [InlineData("provider.free-limit：Free usage limit reached.（上游建议 5 分钟后重试）", false)]
        [InlineData("provider.free-limit：Free usage limit reached.", false)]
        [InlineData("HTTP 429 Too Many Requests（上游建议 2 小时后重试）", false)]
        [InlineData("connection refused", false)]
        public void Quota_is_exhausted_only_when_upstream_suggests_a_long_wait(string text, bool expected)
            => Assert.Equal(expected, FreeLimitRecovery.QuotaExhausted(text));

        [Fact]
        public void Exhausted_quota_notice_tells_the_user_when_it_resets()
        {
            string verdict = FreeLimitRecovery.QuotaVerdict(
                "provider.free-limit：Free usage limit reached.（上游建议 21.7 小时后重试）");

            Assert.Contains("21.7", verdict);
            Assert.Contains("重置", verdict);
            Assert.Contains("不再自动重试", verdict);
            Assert.Null(FreeLimitRecovery.QuotaVerdict("provider.free-limit：Free usage limit reached."));
        }

        /// <summary>额度耗尽时连 ConnMan 都不该请：只留一条宿主提示，不发「继续」。</summary>
        [Fact]
        public void Exhausted_quota_does_not_start_any_recovery()
        {
            string notice = null;
            string continued = null;

            FreeLimitRecovery.TryStart("sess-1", "opencode/model-a",
                ServerNotice.FailedPrefix + "provider.free-limit：Free usage limit reached.（上游建议 21.7 小时后重试）",
                () => 1, text => { continued = text; return true; }, text => notice = text,
                "turn-model-persist-quota");

            Assert.Null(continued);
            Assert.NotNull(notice);
            Assert.Contains("重置", notice);
        }

        /// <summary>
        /// 同一会话连续自动恢复有上限（换节点救不回额度，不能无限换）。
        /// 自愈发「继续」自己会把 UserEpoch 加一，那不能被当成「用户动过会话」而清零计数。
        /// </summary>
        [Fact]
        public void Auto_recovery_stops_after_the_attempt_limit_even_though_continue_bumps_the_epoch()
        {
            string key = "turn-model-persist-limit-" + Guid.NewGuid().ToString("N");
            int epoch = 0;

            // 每一次「失败 → 自愈发继续」都会让计数 +1
            Assert.False(FreeLimitRecovery.CountAttempt(key, () => epoch));
            epoch++;
            Assert.False(FreeLimitRecovery.CountAttempt(key, () => epoch));
            epoch++;
            // 第三次失败：到上限
            Assert.True(FreeLimitRecovery.CountAttempt(key, () => epoch));

            // 用户真动过会话（计数再涨）：重新给一次机会
            epoch += 5;
            Assert.False(FreeLimitRecovery.CountAttempt(key, () => epoch));
        }

        [Fact]
        public void Auto_recovery_counter_resets_when_the_user_touches_the_session()
        {
            string key = "turn-model-persist-reset-" + Guid.NewGuid().ToString("N");

            Assert.False(FreeLimitRecovery.CountAttempt(key, () => 0));
            Assert.False(FreeLimitRecovery.CountAttempt(key, () => 1));
            Assert.True(FreeLimitRecovery.CountAttempt(key, () => 2));
            // 会话已不存在：直接收工
            Assert.True(FreeLimitRecovery.CountAttempt(key, () => null));
        }
    }
}
