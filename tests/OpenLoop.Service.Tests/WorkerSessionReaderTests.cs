using OpenLoop.Service.Loop;
using OpenLoop.Service.Storage;
using OpenLoop.Service.Worker;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// Loop 的 ReadSession 要能找到跑在 A 里的 Worker 会话（/complain 的来源会话）：
    /// 内存优先、A 不在线退回对话文件、读范围外的只给标题（F-73bb7db9）。
    /// </summary>
    [Collection("chat-index")]
    public class WorkerSessionReaderTests : IDisposable
    {
        private sealed class FakeSource : IWorkerSessionSource
        {
            public List<WorkerSessionSnapshot> Rows { get; } = [];
            public Dictionary<string, WorkerSessionSnapshot> Full { get; } = new(StringComparer.OrdinalIgnoreCase);

            /// <summary>按轮窗口（A 侧渲染）；默认 null = 模拟没有这个端点，退回整份快照。</summary>
            public Func<string, string> Window { get; set; }

            public IReadOnlyList<WorkerSessionSnapshot> List() => Rows;

            public WorkerSessionSnapshot Get(string id)
                => Full.TryGetValue(id ?? "", out var snapshot) ? snapshot : null;

            public string ReadTurns(string id, int offset, int step, int count, int steps, string query)
                => Window?.Invoke(id);
        }

        private readonly string _previous;
        private readonly string _dir;
        private readonly string _workspace =
            Path.Combine(Path.GetTempPath(), "openloop-reader-" + Guid.NewGuid().ToString("N")[..8]);

        public WorkerSessionReaderTests()
        {
            _previous = ChatHistory.Root;
            _dir = Path.Combine(Path.GetTempPath(), "openloop-reader-chats-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            Directory.CreateDirectory(_workspace);
            ChatHistory.Root = _dir;
        }

        public void Dispose()
        {
            ChatHistory.Root = _previous;
            try { Directory.Delete(_dir, true); } catch { }
            try { Directory.Delete(_workspace, true); } catch { }
        }

        [Fact]
        public void Reads_live_worker_session_from_memory()
        {
            var source = new FakeSource();
            source.Rows.Add(new WorkerSessionSnapshot
            {
                Id = "w-live", Workspace = _workspace, Title = "发布并核对产物",
                State = WorkerSessionHost.Running, Live = true
            });
            source.Full["w-live"] = new WorkerSessionSnapshot
            {
                Id = "w-live", Workspace = _workspace, Title = "发布并核对产物",
                State = WorkerSessionHost.Running, Live = true,
                Turns = [new WorkerTurn { User = "后台回调怎么来的", Assistant = "正在查" }]
            };

            var reader = new WorkerSessionReader(source);
            string text = reader.Read("发布并核对产物", _ => true, 0, 1, 0, 10, null);

            Assert.NotNull(text);
            Assert.Contains("运行中", text);
            Assert.Contains("后台回调怎么来的", text);
        }

        [Fact]
        public void Falls_back_to_chat_file_when_a_forgot_the_session()
        {
            // A 冷启动后内存里没有它（Live=false），对话文件在：ReadSession 照样读得到
            ChatHistory.Write(_workspace, "w-cold", [new ChatEntry { User = "旧问题", Assistant = "旧回答" }]);
            var source = new FakeSource();
            source.Rows.Add(new WorkerSessionSnapshot
            {
                Id = "w-cold", Workspace = _workspace, State = WorkerSessionHost.Idle
            });

            var reader = new WorkerSessionReader(source);
            string text = reader.Read("w-cold", _ => true, 0, 1, 0, 10, null);

            Assert.NotNull(text);
            Assert.Contains("旧问题", text);
            Assert.Contains("旧回答", text);
        }

        [Fact]
        public void Out_of_scope_workspace_only_gets_the_title()
        {
            var source = new FakeSource();
            source.Rows.Add(new WorkerSessionSnapshot
            {
                Id = "w-other", Workspace = @"C:\elsewhere", Title = "别的项目"
            });

            var reader = new WorkerSessionReader(source);
            string text = reader.Read("别的项目", _ => false, 0, 1, 0, 10, null);

            Assert.NotNull(text);
            Assert.Contains("不在读范围", text);
            Assert.DoesNotContain("轮（", text);
        }

        [Fact]
        public void Unknown_title_returns_null_so_caller_can_try_loop_sessions()
        {
            var reader = new WorkerSessionReader(new FakeSource());
            Assert.Null(reader.Read("没有这条", _ => true, 0, 1, 0, 10, null));
        }

        [Fact]
        public void Window_from_a_is_used_instead_of_the_full_snapshot()
        {
            // F-419423b0：A 给了按轮窗口就用它，不再拉整份快照（Full 里故意放一条会暴露的正文）
            var source = new FakeSource();
            source.Rows.Add(new WorkerSessionSnapshot
            {
                Id = "w-window", Workspace = _workspace, Title = "窗口会话", State = WorkerSessionHost.Idle
            });
            source.Full["w-window"] = new WorkerSessionSnapshot
            {
                Id = "w-window", Workspace = _workspace, Title = "窗口会话",
                Turns = [new WorkerTurn { User = "整份快照里的正文" }]
            };
            source.Window = id => id == "w-window" ? "会话「窗口会话」第 1-1 轮（共 1 轮，空闲）：1. 用户：窗口渲染" : null;

            string text = new WorkerSessionReader(source).Read("窗口会话", _ => true, 0, 1, 0, 10, null);

            Assert.Equal("会话「窗口会话」第 1-1 轮（共 1 轮，空闲）：1. 用户：窗口渲染", text);
            Assert.DoesNotContain("整份快照里的正文", text);
        }

        [Fact]
        public void Falls_back_to_the_full_snapshot_when_a_has_no_window()
        {
            // 老版本 A 没有 /turns 端点：窗口返回 null 时照旧整份快照 + 本地裁剪
            var source = new FakeSource();
            source.Rows.Add(new WorkerSessionSnapshot
            {
                Id = "w-old", Workspace = _workspace, Title = "老 A", State = WorkerSessionHost.Running
            });
            source.Full["w-old"] = new WorkerSessionSnapshot
            {
                Id = "w-old", Workspace = _workspace, Title = "老 A", State = WorkerSessionHost.Running,
                Turns = [new WorkerTurn { User = "老路径读到的正文" }]
            };

            string text = new WorkerSessionReader(source).Read("老 A", _ => true, 0, 1, 0, 10, null);

            Assert.NotNull(text);
            Assert.Contains("老路径读到的正文", text);
        }

        [Fact]
        public void Bare_id_resolves_session_whose_id_keeps_the_board_prefix()
        {
            // 2026-12-10 实测：Loop 会话拿到的源会话 id 是板身份（A-59f5f8d5），宿主导航后先 Bare 成 59f5f8d5
            // 再进这里，而 A 的会话 id 仍带 A- 前缀 —— 直接比字符串永远不命中，ReadSession 报「没有找到会话」。
            var source = new FakeSource();
            source.Rows.Add(new WorkerSessionSnapshot
            {
                Id = "A-w-prefix", Workspace = _workspace, Title = "旁路",
                State = WorkerSessionHost.Idle, Live = true
            });
            source.Full["A-w-prefix"] = new WorkerSessionSnapshot
            {
                Id = "A-w-prefix", Workspace = _workspace, Title = "旁路", Live = true,
                Turns = [new WorkerTurn { User = "列一下当前目录" }]
            };

            var reader = new WorkerSessionReader(source);

            Assert.NotNull(reader.Read("w-prefix", _ => true, 0, 1, 0, 10, null));
            Assert.NotNull(reader.Read("A-w-prefix", _ => true, 0, 1, 0, 10, null));
        }

        [Fact]
        public void Rows_skip_loop_sessions_that_leaked_into_worker_index()
        {
            // 旧版 /fork 把 Loop 分叉会话（I-xxx）误写进 Worker 索引：它属于 loops.json，不该出现在 Worker 会话清单里
            ChatHistory.Write(_workspace, "I-leaked1", [new ChatEntry { User = "分叉" }]);
            var items = new List<ChatIndexEntry>
            {
                new() { Id = "I-leaked1", Workspace = _workspace, Title = "分叉 10:00",
                    UpdatedAt = DateTime.UtcNow, CreatedAt = DateTime.UtcNow }
            };
            File.WriteAllText(ChatHistory.IndexPath,
                System.Text.Json.JsonSerializer.Serialize(items, new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
                }));

            var rows = new WorkerSessionReader(new FakeSource()).Rows();

            Assert.DoesNotContain(rows, r => r.Id == "I-leaked1");
        }

        [Fact]
        public void Rows_merge_index_entries_a_does_not_know()
        {
            ChatHistory.Write(_workspace, "w-index", [new ChatEntry { User = "历史会话" }]);
            ChatHistory.Touch(_workspace, "w-index", "历史会话", steps: 3);

            var rows = new WorkerSessionReader(new FakeSource()).Rows();

            var row = Assert.Single(rows, r => r.Id == "w-index");
            Assert.False(row.Live);
            Assert.Equal(_workspace, row.Workspace);
        }
    }
}
