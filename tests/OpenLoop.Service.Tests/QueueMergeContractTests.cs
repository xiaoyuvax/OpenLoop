using System.Threading;
using OpenLoop.Service.Config;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Worker;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 方案 B 队列合并的契约层：pending 的 toggle/edit 与快照的 Immediate/Tag 投影。
    /// 用阻塞的 runner 把会话钉在 Running，避免真实模型调用。
    /// </summary>
    [Collection("chat-index")]
    public class QueueMergeContractTests : IDisposable
    {
        private readonly string _workspace =
            Path.Combine(Path.GetTempPath(), "openloop-queue-merge-" + Guid.NewGuid().ToString("N")[..8]);

        private readonly WorkerSessionHost _worker;
        private readonly LoopSessionHost _loop;
        private readonly ManualResetEventSlim _release = new(false);

        private Func<AppSettings> Settings => () => new AppSettings { AutoApprove = true };

        public QueueMergeContractTests()
        {
            Directory.CreateDirectory(_workspace);
            _worker = new WorkerSessionHost((_, _) =>
                Task.Run(() => { _release.Wait(TimeSpan.FromSeconds(10)); return new WorkerRunResult { Outcome = "ok" }; }));
            _loop = new LoopSessionHost();
        }

        public void Dispose()
        {
            _release.Set();
            try { Directory.Delete(_workspace, true); } catch { }
        }

        [Fact]
        public void TogglePending_flips_immediate_and_reorders_snapshot()
        {
            _worker.Create(_workspace, "m", "", Settings, id: "qm-w1");
            _worker.Send("qm-w1", "task", "先跑一轮");                 // 开轮，runner 阻塞 → Running
            _worker.Send("qm-w1", "task", "排队的");                   // 运行中入 Pending

            var before = _worker.Get("qm-w1");
            Assert.Single(before.Pending);
            Assert.False(before.PendingImmediate[0]);
            Assert.Equal("task", before.PendingTag[0]);

            Assert.True(_worker.TogglePending("qm-w1", 0));

            var after = _worker.Get("qm-w1");
            Assert.True(after.PendingImmediate[0]);
            Assert.Equal("排队的", after.Pending[0]);

            // 切回等本轮：标志收回，顺序不变
            Assert.True(_worker.TogglePending("qm-w1", 0));
            Assert.False(_worker.Get("qm-w1").PendingImmediate[0]);
        }

        [Fact]
        public void EditPending_replaces_text_keeps_tag_and_empty_removes()
        {
            _worker.Create(_workspace, "m", "", Settings, id: "qm-w2");
            _worker.Send("qm-w2", "criterion", "先跑一轮");
            _worker.Send("qm-w2", "task", "原文");

            Assert.True(_worker.EditPending("qm-w2", 0, "改后的"));

            var after = _worker.Get("qm-w2");
            Assert.Equal("改后的", after.Pending[0]);
            Assert.Equal("task", after.PendingTag[0]);

            // 空文本按撤回处理
            Assert.True(_worker.EditPending("qm-w2", 0, "   "));
            Assert.Empty(_worker.Get("qm-w2").Pending);
        }

        [Fact]
        public void Loop_snapshot_projects_immediate_and_tag()
        {
            _loop.Create(_workspace, "m", "", Settings, id: "qm-l1");
            _loop.Send("qm-l1", "task", "先跑一轮");
            _loop.Send("qm-l1", "criterion", "排队的一条");

            var snap = _loop.Get("qm-l1");
            Assert.Single(snap.Pending);
            Assert.Equal("排队的一条", snap.Pending[0]);
            Assert.Equal("criterion", snap.PendingTag[0]);
            Assert.False(snap.PendingImmediate[0]);

            Assert.True(_loop.TogglePending("qm-l1", 0));
            Assert.True(_loop.Get("qm-l1").PendingImmediate[0]);
        }

        [Fact]
        public void ToggleEdit_pending_on_missing_session_or_index_returns_false()
        {
            Assert.False(_worker.TogglePending("qm-nothing", 0));
            Assert.False(_worker.EditPending("qm-nothing", 0, "x"));

            _worker.Create(_workspace, "m", "", Settings, id: "qm-w3");
            Assert.False(_worker.TogglePending("qm-w3", 5));
            Assert.False(_worker.EditPending("qm-w3", -1, "x"));
        }
    }
}
