using System.Text;
using System.Text.Json;
using Puppet.Core.Web;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Config;
using OpenLoop.Service.Loop;
using OpenLoop.Service.Web;
using Puppet.Core;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>Loop 会话 API（/api/loop/sessions/*）的形状：显式 id、304、审批回传——镜像 WorkerApiHandlerTests。</summary>
    [Collection("chat-index")]
    public class LoopApiHandlerTests : IDisposable
    {
        // 独立工作区：避免共享工作区的登记在看板上互相触发协作提示
        private readonly string _workspace = Path.Combine(Path.GetTempPath(), "openloop-loopws-" + Guid.NewGuid().ToString("N")).Replace('\\', '/');

        public void Dispose() => AgentBook.Reset();

        private const string Key = "test-key";

        private static readonly JsonSerializerOptions Json = BusProtocol.Json;

        private static LoopApiHandler Handler(LoopSessionHost host, LoopService loop = null)
            => new(loop, null, Key, host);

        private static WebRequest Call(LoopApiHandler handler, string method, string path, string body = null,
            string query = null)
        {
            var req = new WebRequest
            {
                Method = method,
                InputStream = new MemoryStream(body == null ? [] : Encoding.UTF8.GetBytes(body))
            };
            req.Path = path;
            if (!string.IsNullOrEmpty(query))
            {
                var pair = query.Split('=', 2);
                req.Queries[pair[0]] = pair.Length > 1 ? pair[1] : "";
            }
            req.Headers[BusProtocol.KeyHeader] = Key;
            req.Response = new WebResponse();
            Assert.True(handler.Handle(req), $"{method} {path} 未被处理");
            return req;
        }

        private static LoopSessionSnapshot Snapshot(WebRequest req)
            => JsonSerializer.Deserialize<LoopSessionSnapshot>(req.Response.Buffer, Json);

        [Fact]
        public void Create_honours_the_id_supplied_by_the_ui()
        {
            var handler = Handler(new LoopSessionHost());

            var created = Call(handler, "POST", "/api/loop/sessions",
                $$"""{"id":"loop-abc123","workspace":"{{_workspace}}","model":"m","effort":""}""");

            Assert.Equal(201, created.Response.StatusCode);
            Assert.Equal("loop-abc123", Snapshot(created).Id);

            var fetched = Call(handler, "GET", "/api/loop/sessions/loop-abc123");
            Assert.Equal("loop-abc123", Snapshot(fetched).Id);

            Assert.Equal(404, Call(handler, "GET", "/api/loop/sessions/nope").Response.StatusCode);
        }

        [Fact]
        public void Get_supports_since_revision_304()
        {
            var handler = Handler(new LoopSessionHost());
            Call(handler, "POST", "/api/loop/sessions",
                $$"""{"id":"loop-since01","workspace":"{{_workspace}}","model":"m","effort":""}""");

            // 新会话 Revision 是 0：先动一次（SetModel 推 Revision）才有可比较的版本
            Call(handler, "POST", "/api/loop/sessions/loop-since01/model",
                """{"model":"m2","effort":""}""");
            var first = Call(handler, "GET", "/api/loop/sessions/loop-since01");
            var snapshot = Snapshot(first);
            Assert.True(snapshot.Revision > 0);

            // 同版本再取：304，无正文
            var unchanged = Call(handler, "GET", "/api/loop/sessions/loop-since01", null,
                "since=" + snapshot.Revision);
            Assert.Equal(304, unchanged.Response.StatusCode);
            Assert.Empty(unchanged.Response.Buffer);

            // 版本变了（再改模型推 Revision）：回正文。Json() 不显式设状态码（按 Buffer 补 200）
            Call(handler, "POST", "/api/loop/sessions/loop-since01/model",
                """{"model":"m3","effort":"high"}""");
            var changed = Call(handler, "GET", "/api/loop/sessions/loop-since01", null,
                "since=" + snapshot.Revision);
            Assert.True(changed.Response.StatusCode is 0 or 200,
                "expected 200, got " + changed.Response.StatusCode);
            Assert.Equal("m3", Snapshot(changed).Model);
        }

        [Fact]
        public void Delete_removes_the_session()
        {
            var handler = Handler(new LoopSessionHost());
            Call(handler, "POST", "/api/loop/sessions",
                $$"""{"id":"loop-del001","workspace":"{{_workspace}}","model":"m","effort":""}""");

            Assert.Equal(200, Call(handler, "DELETE", "/api/loop/sessions/loop-del001").Response.StatusCode);
            Assert.Equal(404, Call(handler, "GET", "/api/loop/sessions/loop-del001").Response.StatusCode);
        }

        [Fact]
        public void Summary_list_keeps_live_and_indexed_rows()
        {
            var handler = Handler(new LoopSessionHost());
            Call(handler, "POST", "/api/loop/sessions",
                $$"""{"id":"loop-sum001","workspace":"{{_workspace}}","model":"m","effort":""}""");

            var summary = Call(handler, "GET", "/api/loop/sessions", null, "summary=1");
            var list = JsonSerializer.Deserialize<List<LoopSessionSnapshot>>(summary.Response.Buffer, Json);
            var one = Assert.Single(list, s => s.Id == "loop-sum001");
            Assert.True(one.Live);
            Assert.Equal(LoopSessionHost.Idle, one.State);
        }

        [Fact]
        public void Compact_route_returns_the_compact_result()
        {
            // /compact 现在在 I 侧做（壳内本地运行时已退役）：路由必须把压缩结果原样回给壳
            var host = new LoopSessionHost((_, _) => Task.FromResult(new List<OpenLoop.Core.Messages.LlmMessage>
            {
                new("user", "摘要")
            }));
            var handler = Handler(host);
            Call(handler, "POST", "/api/loop/sessions",
                $$"""{"id":"loop-cmp002","workspace":"{{_workspace}}","model":"m","effort":""}""");
            OpenLoop.Service.Storage.ChatHistory.Write(_workspace, "loop-cmp002",
            [
                new OpenLoop.Service.Storage.ChatEntry { User = "u1", Assistant = "a1" },
                new OpenLoop.Service.Storage.ChatEntry { User = "u2", Assistant = "a2" }
            ]);
            // 会话已建在内存里：重建一次让它把对话文件读进来
            host.Create(_workspace, "m", "", () => new AppSettings(), "loop-cmp002");

            var response = Call(handler, "POST", "/api/loop/sessions/loop-cmp002/compact", "{}");

            // 成功路由用默认 200（WebResponse.StatusCode 只在显式给状态码时才置位）
            Assert.Equal(0, response.Response.StatusCode);
            var result = JsonSerializer.Deserialize<OpenLoop.Service.Worker.WorkerCompactResult>(
                response.Response.Buffer, Json);
            Assert.NotNull(result);
            Assert.True(result.Ok, result.Error);
            Assert.Equal("摘要", result.Messages[0].Content);
        }

        [Fact]
        public void Stop_on_missing_session_returns_404()
        {
            var handler = Handler(new LoopSessionHost());
            Assert.Equal(404, Call(handler, "POST", "/api/loop/sessions/loop-nothing/stop", "{}").Response.StatusCode);
        }

        [Fact]
        public void Notice_enqueues_auto_message()
        {
            var handler = Handler(new LoopSessionHost());
            Call(handler, "POST", "/api/loop/sessions",
                $$"""{"id":"loop-ntc001","workspace":"{{_workspace}}","model":"m","effort":""}""");

            var after = Call(handler, "POST", "/api/loop/sessions/loop-ntc001/notice",
                """{"text":"[协作监测] 测试","tag":"collab"}""");
            var snapshot = Snapshot(after);
            // 空闲会话被 EnqueueAuto 直接触发开跑（无 reasoner 会失败收尾，但消息确实进了轮次）
            Assert.Single(snapshot.Turns);
            Assert.Contains("[协作监测]", snapshot.Turns[0].User);
        }

        [Fact]
        public void Interrupt_route_flips_the_host_soft_stop_flag()
        {
            // 壳的「立即」在远端模式靠这个端点把打断推给 I：没有它，排队项永远等不到 step 边界，
            // 只能等整轮跑完才发（用户反馈：步数一直涨，步后立即消息一直不发出）。
            var host = new LoopSessionHost();
            var handler = Handler(host);
            Call(handler, "POST", "/api/loop/sessions",
                $$"""{"id":"loop-int001","workspace":"{{_workspace}}","model":"m","effort":""}""");

            // 空闲会话：打断只是置标记，不改状态（I 开下一轮会自己清）
            // Json() 不显式设状态码（按 Buffer 补 200），与 Get_supports_since_revision_304 同一口径
            var on = Call(handler, "POST", "/api/loop/sessions/loop-int001/interrupt", """{"on":true}""");
            Assert.True(on.Response.StatusCode is 0 or 200, "expected 200, got " + on.Response.StatusCode);
            Assert.Equal("loop-int001", Snapshot(on).Id);

            var off = Call(handler, "POST", "/api/loop/sessions/loop-int001/interrupt", """{"on":false}""");
            Assert.True(off.Response.StatusCode is 0 or 200, "expected 200, got " + off.Response.StatusCode);
            Assert.Equal("loop-int001", Snapshot(off).Id);
        }

        [Fact]
        public void Reconnect_uses_the_workspace_registered_for_the_session()
        {
            // 重连（客户端带了 workspace）不能把既有会话挪到别的工作区：以会话自己登记的为准。
            // 这条防的是「Loop 会话被客户端传来的项目工作区改写」。
            var host = new LoopSessionHost();
            var handler = Handler(host);
            Call(handler, "POST", "/api/loop/sessions",
                $$"""{"id":"loop-ws0001","workspace":"{{_workspace}}","model":"m","effort":""}""");

            // 客户端再用别的工作区来重连（例如网页 localStorage 里留着别的项目）
            var again = Call(handler, "POST", "/api/loop/sessions",
                """{"id":"loop-ws0001","workspace":"D:\\some\\other\\project","model":"m","effort":""}""");

            Assert.Equal(_workspace, Snapshot(again).Workspace);
        }

        [Fact]
        public void Without_session_host_the_routes_return_404()
        {
            // LoopApiHandler 兼容旧构造（无会话宿主）：会话路由整体 404，演进路由不受影响
            var handler = Handler(null, new LoopService());
            Assert.Equal(404, Call(handler, "GET", "/api/loop/sessions").Response.StatusCode);
        }
    }
}
