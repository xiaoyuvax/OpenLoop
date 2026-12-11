using OpenLoop.Service.Config;
using OpenLoop.Service.Storage;
using Puppet.Core;
using OpenLoop.Service.Worker;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 协作：发起方分解 → 起平级会话 → 监测汇报以「自动」消息进队列。
    /// 这里只测不依赖模型的部分：登记落盘、状态行、自动入队的标记与时机。
    /// </summary>
    [Collection("chat-index")]
    public class CollabTests : IDisposable
    {
        private readonly string _chats = Path.Combine(Path.GetTempPath(), "openloop-collab-" + Guid.NewGuid().ToString("N"));
        private readonly string _previousRoot;

        public CollabTests()
        {
            _previousRoot = ChatHistory.Root;
            ChatHistory.Root = _chats;
        }

        public void Dispose()
        {
            ChatHistory.Root = _previousRoot;
            AgentBook.Reset();
            try { Directory.Delete(_chats, true); } catch { }
        }

        private static async Task WaitAsync(Func<bool> condition, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                if (condition()) return;
                await Task.Delay(20);
            }
            Assert.True(condition(), "等待超时");
        }

        [Fact]
        public void Watch_round_trips_through_sidecar()
        {
            var watch = new CollabWatch
            {
                Initiator = "init1", Workspace = _chats, Sessions = ["a", "b"], Signature = "sig"
            };
            CollabSidecar.Save(watch);

            var loaded = CollabSidecar.Load(_chats, "init1");
            Assert.NotNull(loaded);
            Assert.Equal(["a", "b"], loaded.Sessions);
            Assert.Equal("sig", loaded.Signature);
            Assert.Contains(CollabSidecar.List(_chats), w => w.Initiator == "init1");

            CollabSidecar.Delete(_chats, "init1");
            Assert.Null(CollabSidecar.Load(_chats, "init1"));
        }

        [Fact]
        public void Loaded_sidecar_flattens_double_encoded_ids()
        {
            // 早期版本把整段数组文本当一个 id 存进 sidecar：读回来要继续盯真会话，不能把假 id 判成「已结束」
            CollabSidecar.Save(new CollabWatch
            {
                Initiator = "init1", Workspace = _chats,
                Sessions = ["""["I-aaa","I-bbb"]"""]
            });

            var loaded = CollabSidecar.Load(_chats, "init1");

            Assert.Equal(["I-aaa", "I-bbb"], loaded.Sessions);
        }

        [Fact]
        public void Signature_changes_with_state()
        {
            var running = new WorkerSessionSnapshot { Id = "a", State = WorkerSessionHost.Running, Steps = 1, Revision = 1 };
            var done = new WorkerSessionSnapshot { Id = "a", State = WorkerSessionHost.Done, Steps = 1, Revision = 2 };
            Assert.NotEqual(CollabStatus.Signature([running]), CollabStatus.Signature([done]));
        }

        [Fact]
        public void Effective_steps_sees_the_running_turn()
        {
            // 会话收尾才写 Steps：正在跑的一轮只看 session.Steps 会一直是 0，签名不动 → 监测再不出声
            var before = new WorkerSessionSnapshot { Id = "a", State = WorkerSessionHost.Running, Steps = 0 };
            var after = new WorkerSessionSnapshot { Id = "a", State = WorkerSessionHost.Running, Steps = 0 };
            before.Steps = CollabStatus.EffectiveSteps(before.Steps, 0);
            after.Steps = CollabStatus.EffectiveSteps(after.Steps, 7);
            Assert.Equal(7, after.Steps);
            Assert.NotEqual(CollabStatus.Signature([before]), CollabStatus.Signature([after]));
        }

        [Fact]
        public void Resume_restores_session_ids_from_lineage()
        {
            // 会话重建/监测循环丢失后内存表为空：resume=true 应从落盘的 collab 衍生关系恢复
            string source = "init-resume";
            SessionLineage.Link(new SessionLink
            {
                Id = "peer-a", SourceId = source, Workspace = _chats, Purpose = SessionLineage.Collab
            });
            SessionLineage.Link(new SessionLink
            {
                Id = "peer-b", SourceId = source, Workspace = _chats, Purpose = SessionLineage.Collab
            });

            var restored = SessionLineage.Derived(source)
                .Where(l => l.Purpose == SessionLineage.Collab)
                .Select(l => l.Id).ToList();
            Assert.Contains("peer-a", restored);
            Assert.Contains("peer-b", restored);

            var watch = new CollabWatch { Initiator = source, Workspace = _chats, Sessions = restored, Resumed = true };
            CollabSidecar.Save(watch);
            var loaded = CollabSidecar.Load(_chats, source);
            Assert.True(loaded.Resumed);
            Assert.Equal(["peer-a", "peer-b"], loaded.Sessions.OrderBy(s => s).ToList());
        }

        [Fact]
        public void Failed_turn_reports_the_error_text()
        {
            var snapshot = new WorkerSessionSnapshot
            {
                Id = "a",
                State = WorkerSessionHost.Interrupted,
                Steps = 2,
                Turns = [new WorkerTurn { Failed = true, Assistant = "执行失败：boom" }]
            };
            string line = CollabStatus.Line(snapshot);
            Assert.Contains("已停止/异常结束", line);
            Assert.Contains("boom", line);
        }

        [Fact]
        public async Task Diagnose_index_after_run()
        {
            var host = new WorkerSessionHost((r, ct) => Task.FromResult(new WorkerRunResult
            {
                Outcome = "ok",
                FinalAnswer = "done"
            }));
            var s = host.Create(_chats, "m", "", () => new AppSettings(), "diag1");
            host.Send(s.Id, "task", "hi");
            await WaitAsync(() => ChatHistory.Index().Any(e => e.Id == "diag1"));
            var index = ChatHistory.Index();
            Assert.True(index.Any(e => e.Id == "diag1"),
                "count=" + index.Count + " state=" + host.Get(s.Id)?.State + " file=" +
                File.Exists(ChatHistory.PathFor(_chats, "diag1")));
        }

        [Fact]
        public async Task Auto_message_jumps_the_queue_and_is_flagged()
        {
            var gate = new TaskCompletionSource<WorkerRunResult>();
            var texts = new List<string>();
            var host = new WorkerSessionHost((request, ct) =>
            {
                lock (texts) texts.Add(request.Text);
                return gate.Task;
            });
            var session = host.Create(_chats, "openrouter/free", "", () => new AppSettings());

            host.Send(session.Id, "task", "先跑一段");
            await WaitAsync(() => host.Get(session.Id).State == WorkerSessionHost.Running);

            Assert.True(host.EnqueueAuto(session.Id, "[协作监测] 有会话仍在进行"));
            host.Send(session.Id, "task", "用户排队的");
            // 队列里可能还有别的测试留下的「协作提示」，只看这两条的先后与标记
            var snapshot = host.Get(session.Id);
            int autoAt = snapshot.Pending.IndexOf("[协作监测] 有会话仍在进行");
            int userAt = snapshot.Pending.IndexOf("用户排队的");
            Assert.True(autoAt >= 0 && autoAt < userAt, "自动消息应排在用户排队消息之前");
            Assert.True(snapshot.PendingAuto[autoAt]);
            Assert.False(snapshot.PendingAuto[userAt]);

            gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            await WaitAsync(() => host.Get(session.Id).Pending.Count == 0);
            // 自动消息按「立即」入队：下一轮先发它，用户排队的后发
            await WaitAsync(() => { lock (texts) return texts.Any(t => t.Contains("用户排队的")); });
            lock (texts)
            {
                int auto = texts.FindIndex(t => t.Contains("[协作监测] 有会话仍在进行"));
                int user = texts.FindIndex(t => t.Contains("用户排队的"));
                Assert.True(auto >= 0 && auto < user, "自动消息应先于用户排队消息发出");
            }
        }
    }
}
