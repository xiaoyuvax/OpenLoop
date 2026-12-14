using OpenLoop.Core.Messages;
using OpenLoop.Service.Config;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 空闲释放（limit.session_idle，F-37d32f82）的回归：A/I 共用 SessionHostBase.SweepIdle，
    /// 释放前先落盘、释放期间 Persist 不写短表、任何动历史的入口先按对话文件重建。
    /// </summary>
    [Collection("chat-index")]
    public class SessionIdleReleaseTests : IDisposable
    {
        private readonly string _chats = Path.Combine(Path.GetTempPath(), "openloop-idle-" + Guid.NewGuid().ToString("N"));
        private readonly string _workspace = Path.Combine(Path.GetTempPath(), "openloop-idle-ws-" + Guid.NewGuid().ToString("N"));
        private readonly string _previousRoot;

        public SessionIdleReleaseTests()
        {
            _previousRoot = ChatHistory.Root;
            ChatHistory.Root = _chats;
            Directory.CreateDirectory(_workspace);
        }

        public void Dispose()
        {
            ChatHistory.Root = _previousRoot;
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

        private static WorkerSessionHost NewWorkerHost()
            => new((request, ct) => Task.FromResult(new WorkerRunResult
            {
                Outcome = "ok",
                FinalAnswer = "回复：" + request.Text,
                Steps = 1,
                Transcript = [new LlmMessage("user", request.Text), new LlmMessage("assistant", "回复：" + request.Text)]
            }));

        private async Task<(WorkerSessionHost Host, string Id)> RunWorkerTurnAsync(string id, string text)
        {
            var host = NewWorkerHost();
            var session = host.Create(_workspace, "m", "", () => new AppSettings(), id);
            Assert.True(host.Send(session.Id, "task", text));
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Done);
            await WaitAsync(() => ChatHistory.Read(_workspace, session.Id).Any(e => e.Assistant == "回复：" + text));
            return (host, session.Id);
        }

        [Fact]
        public async Task Released_session_persists_disk_first_and_snapshot_declares_it()
        {
            var (host, id) = await RunWorkerTurnAsync("idle0001", "第一轮");
            var before = host.Get(id);
            Assert.False(before.HistoryReleased);
            Assert.Single(before.Turns);

            Assert.True(host.ReleaseHistoryNow(id));

            var snap = host.Get(id);
            Assert.True(snap.HistoryReleased);
            Assert.Equal(1, snap.ReleasedTurns);
            Assert.Empty(snap.Turns);
            // 释放前先落盘：磁盘必须仍有完整历史
            var entries = ChatHistory.Read(_workspace, id);
            Assert.Single(entries);
            Assert.Equal("第一轮", entries[0].User);
            // 累计步数按释放时记下的值报，不因 Turns 清空归零
            Assert.Equal(before.TotalSteps, snap.TotalSteps);
        }

        [Fact]
        public async Task Persist_during_release_does_not_truncate_the_conversation_file()
        {
            var (host, id) = await RunWorkerTurnAsync("idle0002", "第一轮");
            Assert.True(host.ReleaseHistoryNow(id));

            // 释放态下发一条宿主提示：旧实现会先 EnsureHistory（这里没触发）或直接写空表把文件写短/删掉。
            // 任何动历史的入口都应重建后追加，磁盘上两轮齐全，不是只剩新的一轮。
            Assert.True(host.Send(id, "task", "第二轮"));
            await WaitAsync(() => host.Get(id).State == WorkerSessionHost.Done && ChatHistory.Read(_workspace, id).Count == 2);

            var entries = ChatHistory.Read(_workspace, id);
            Assert.Equal(2, entries.Count);
            Assert.Equal("第一轮", entries[0].User);
            Assert.Equal("第二轮", entries[1].User);
            Assert.False(host.Get(id).HistoryReleased);
        }

        [Fact]
        public async Task SweepIdle_uses_limit_session_idle_feature_from_ledger()
        {
            // 账本 limit.session_idle=0 关闭释放：写进工作区账本后不释放
            var (host, id) = await RunWorkerTurnAsync("idle0003", "第一轮");
            Assert.Equal(OpenLoop.Core.Store.FeatureCatalog.DefaultSessionIdleMinutes,
                OpenLoop.Core.Store.FeatureCatalog.SessionIdleMinutesOf(_workspace));

            host.SweepIdleNow();
            // 刚跑完，空闲时长 0 < 30 分钟：不释放
            Assert.False(host.Get(id).HistoryReleased);
            Assert.Single(host.Get(id).Turns);
        }

        [Fact]
        public async Task SessionIdle_feature_zero_disables_release()
        {
            var (host, id) = await RunWorkerTurnAsync("idle0005", "第一轮");
            var ledger = OpenLoop.Core.Store.Ledger.Open(_workspace);
            ledger.EnsureInitialized();
            var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
            var refs = ledger.Current.Features
                .Select(r => string.Equals(r.Id, OpenLoop.Core.Store.FeatureCatalog.SessionIdle, StringComparison.Ordinal)
                    ? new OpenLoop.Core.Store.FeatureRef
                    {
                        Id = r.Id,
                        Params = new() { ["value"] = System.Text.Json.JsonSerializer.SerializeToElement(0) }
                    }
                    : r)
                .ToList();
            features.Remove(OpenLoop.Core.Store.FeatureCatalog.SessionIdle);
            ledger.Activate(refs, "user", "关闭空闲释放");

            Assert.Equal(0, OpenLoop.Core.Store.FeatureCatalog.SessionIdleMinutesOf(_workspace));
            host.SweepIdleNow();
            Assert.False(host.Get(id).HistoryReleased);
            Assert.Single(host.Get(id).Turns);
        }

        [Fact]
        public async Task ReadSession_and_title_reading_rebuild_history_after_release()
        {
            var (host, id) = await RunWorkerTurnAsync("idle0004", "要读回来的问题");
            Assert.True(host.ReleaseHistoryNow(id));
            var snap = host.Get(id);
            Assert.Empty(snap.Turns);

            string text = host.ReadTurns(id, 0, 1, 0, 10, null);

            Assert.Contains("要读回来的问题", text);
            Assert.False(host.Get(id).HistoryReleased);
            Assert.Single(host.Get(id).Turns);
        }

        [Fact]
        public void Loop_host_release_and_hydrate_shares_the_same_contract()
        {
            var compactor = new Func<WorkerCompactRequest, CancellationToken, Task<List<LlmMessage>>>(
                (_, _) => Task.FromResult(new List<LlmMessage>()));

            // 先落一份历史文件模拟已跑过一轮的 Loop 会话
            ChatHistory.Write(_workspace, "idleloop1",
            [
                new ChatEntry { User = "Loop 的第一轮", Assistant = "Loop 的回复", Steps = 2, Model = "m" }
            ]);

            var host = new LoopSessionHost(compactor);
            host.Create(_workspace, "m", "", () => new AppSettings(), "idleloop1", autoTitle: false);
            Assert.Single(host.Get("idleloop1").Turns);

            Assert.True(host.ReleaseHistoryNow("idleloop1"));
            Assert.True(host.Get("idleloop1").HistoryReleased);
            Assert.Empty(host.Get("idleloop1").Turns);

            string read = host.ReadSession("idleloop1", "idleloop1", 0, 1, 0, 10, null);
            Assert.Contains("Loop 的第一轮", read);
            Assert.False(host.Get("idleloop1").HistoryReleased);
        }
    }
}
