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
        public async Task HoldPending_keeps_item_after_turn_ends()
        {
            _worker.Create(_workspace, "m", "", Settings, id: "qm-w5");
            _worker.Send("qm-w5", "task", "先跑一轮");                  // 开轮，runner 阻塞
            _worker.Send("qm-w5", "task", "正在编辑");                  // 用户点了「编辑」前入队
            Assert.True(_worker.HoldPending("qm-w5", 0, true, "正在编辑"));
            // 冻结中的条目不能被「立即发送 / 插队发出」带走（点是编辑前的旧正文）
            Assert.False(_worker.SendSingle("qm-w5", 0));
            Assert.False(_worker.SendNow("qm-w5", 0));
            Assert.Equal("正在编辑", _worker.Get("qm-w5").Pending[0]);

            _release.Set();                                              // 这一轮跑完：未冻结的条目会被续发

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && _worker.Get("qm-w5").State == "running")
                await Task.Delay(20);
            // 冻结项不进轮后取批：仍留在队列里，等用户保存或撤回
            Assert.Equal(new[] { "正在编辑" }, _worker.Get("qm-w5").Pending);
        }

        [Fact]
        public async Task Saving_held_item_after_turn_ends_sends_it()
        {
            _worker.Create(_workspace, "m", "", Settings, id: "qm-w7");
            _worker.Send("qm-w7", "task", "先跑一轮");                  // 开轮，runner 阻塞
            _worker.Send("qm-w7", "task", "编辑中");
            Assert.True(_worker.HoldPending("qm-w7", 0, true, "编辑中"));

            _release.Set();                                              // 这一轮跑完：冻结项不进轮后取批
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && _worker.Get("qm-w7").State == "running")
                await Task.Delay(20);
            Assert.Equal(new[] { "编辑中" }, _worker.Get("qm-w7").Pending);

            // 保存编辑（保存即解冻）：会话已空闲，这条必须被取走，不能一直卡在队列里
            Assert.True(_worker.EditPending("qm-w7", 0, "改后的", "编辑中"));
            deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline && _worker.Get("qm-w7").Pending.Count > 0)
                await Task.Delay(20);
            Assert.Empty(_worker.Get("qm-w7").Pending);
        }

        [Fact]
        public void Pending_actions_find_item_by_text_after_index_shift()
        {
            _worker.Create(_workspace, "m", "", Settings, id: "qm-w6");
            _worker.Send("qm-w6", "task", "先跑一轮");
            _worker.Send("qm-w6", "task", "A");
            _worker.Send("qm-w6", "task", "B");

            Assert.True(_worker.RemovePending("qm-w6", 0));               // A 撤回：B 前移到 0
            Assert.True(_worker.HoldPending("qm-w6", 1, true, "B"));      // 旧下标 1：按正文找回
            Assert.True(_worker.EditPending("qm-w6", 1, "B2", "B"));
            Assert.Equal(new[] { "B2" }, _worker.Get("qm-w6").Pending);
            Assert.False(_worker.HoldPending("qm-w6", 0, true, "已经不在了"));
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
