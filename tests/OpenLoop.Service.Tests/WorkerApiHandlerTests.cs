using System.Text;
using System.Text.Json;
using Puppet.Core.Web;
using OpenLoop.Core.Safety;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Config;
using OpenLoop.Service.Web;
using OpenLoop.Service.Worker;
using Puppet.Core;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>界面客户端依赖的 API 形状：显式 id、404、审批回传。</summary>
    [Collection("chat-index")]
    public class WorkerApiHandlerTests : IDisposable
    {
        // 独立工作区：避免共享工作区的登记在看板上互相触发协作提示
        private readonly string _workspace = Path.Combine(Path.GetTempPath(), "openloop-ws-" + Guid.NewGuid().ToString("N")).Replace('\\', '/');

        public void Dispose() => AgentBook.Reset();

        private const string Key = "test-key";

        private static readonly JsonSerializerOptions Json = BusProtocol.Json;

        private static WorkerApiHandler Handler(WorkerSessionHost host) => new(host, Key);

        private static WebRequest Call(WorkerApiHandler handler, string method, string path, string body = null,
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

        private static WorkerSessionSnapshot Snapshot(WebRequest req)
            => JsonSerializer.Deserialize<WorkerSessionSnapshot>(req.Response.Buffer, Json);

        [Fact]
        public void Create_honours_the_id_supplied_by_the_ui()
        {
            var host = new WorkerSessionHost((_, _) => Task.FromResult(new WorkerRunResult { Outcome = "ok" }));
            var handler = Handler(host);

            var created = Call(handler, "POST", "/api/sessions",
                $$"""{"id":"abc12345","workspace":"{{_workspace}}","model":"openrouter/free","effort":""}""");

            Assert.Equal(201, created.Response.StatusCode);
            Assert.Equal("abc12345", Snapshot(created).Id);

            var fetched = Call(handler, "GET", "/api/sessions/abc12345");
            Assert.Equal("abc12345", Snapshot(fetched).Id);

            var missing = Call(handler, "GET", "/api/sessions/nope");
            Assert.Equal(404, missing.Response.StatusCode);
        }

        [Fact]
        public void Delete_removes_the_session_so_the_shell_stops_listing_it()
        {
            var host = new WorkerSessionHost((_, _) => Task.FromResult(new WorkerRunResult { Outcome = "ok" }));
            var handler = Handler(host);

            Call(handler, "POST", "/api/sessions",
                $$"""{"id":"del00001","workspace":"{{_workspace}}","model":"m","effort":""}""");

            var deleted = Call(handler, "DELETE", "/api/sessions/del00001");
            Assert.Equal(200, deleted.Response.StatusCode);
            Assert.Null(host.Get("del00001"));
            Assert.Equal(404, Call(handler, "DELETE", "/api/sessions/del00001").Response.StatusCode);
        }

        [Fact]
        public void Summary_list_stays_small_but_keeps_state()
        {
            var host = new WorkerSessionHost((_, _) => Task.FromResult(new WorkerRunResult { Outcome = "ok" }));
            var handler = Handler(host);
            Call(handler, "POST", "/api/sessions",
                $$"""{"id":"sum00001","workspace":"{{_workspace}}","model":"m","effort":""}""");

            var summary = Call(handler, "GET", "/api/sessions", null, "summary=1");
            var list = JsonSerializer.Deserialize<List<WorkerSessionSnapshot>>(summary.Response.Buffer, Json);
            // chat-index 集合共用进程级 chats 根：并发测试的异步收尾可能往索引里补登一条，
            // List() 会把它也列出来。断言只看本测试创建的会话，别把别人的尾巴算进来。
            var one = Assert.Single(list, s => s.Id == "sum00001");
            Assert.Equal("sum00001", one.Id);
            Assert.Equal(WorkerSessionHost.Idle, one.State);
            Assert.Empty(one.Turns);
        }

        [Fact]
        public async Task Approval_posted_through_the_api_reaches_the_running_turn()
        {
            var decisions = new List<ApprovalDecision>();
            var host = new WorkerSessionHost((request, ct) =>
            {
                var decision = request.Approve(new ApprovalRequest(
                    ApprovalKind.OutsideWorkspace, "ReadFile", "C:/other/a.txt", ""));
                lock (decisions) decisions.Add(decision);
                return Task.FromResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            });
            var handler = Handler(host);
            var session = host.Create(_workspace, "m", "", () => new AppSettings(), "sess0001");

            Call(handler, "POST", "/api/sessions/sess0001/messages", """{"tag":"task","text":"hi"}""");

            WorkerPromptView prompt = null;
            for (int i = 0; i < 100 && prompt == null; i++)
            {
                await Task.Delay(20);
                prompt = Snapshot(Call(handler, "GET", "/api/sessions/sess0001")).Prompts.FirstOrDefault();
            }

            Assert.NotNull(prompt);
            Assert.Equal("approval", prompt.Kind);
            Assert.Equal("outside", prompt.Category);

            Call(handler, "POST", "/api/sessions/sess0001/approval",
                $$"""{"id":"{{prompt.Id}}","decision":1}""");

            for (int i = 0; i < 100 && host.Get("sess0001").State == WorkerSessionHost.Running; i++)
                await Task.Delay(20);

            Assert.Equal(WorkerSessionHost.Done, host.Get("sess0001").State);
            lock (decisions) Assert.Equal(ApprovalDecision.AllowOnce, Assert.Single(decisions));
        }

        [Fact]
        public async Task Pending_send_and_remove_act_on_the_real_queue()
        {
            var seen = new List<string>();
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = new WorkerSessionHost((request, ct) =>
            {
                lock (seen) seen.Add(request.Text);
                return gate.Task;
            });
            var handler = Handler(host);
            host.Create(_workspace, "m", "", () => new AppSettings(), "pend0001");

            // 第一项跑着（gate 卡住），第二项排进队列
            Call(handler, "POST", "/api/sessions/pend0001/messages", """{"tag":"task","text":"first"}""");
            for (int i = 0; i < 100 && host.Get("pend0001").Pending.Count == 0; i++) await Task.Delay(20);
            Call(handler, "POST", "/api/sessions/pend0001/messages", """{"tag":"task","text":"queued"}""");
            for (int i = 0; i < 100 && host.Get("pend0001").Pending.Count == 0; i++) await Task.Delay(20);
            Assert.Equal("queued", Assert.Single(host.Get("pend0001").Pending));

            // remove：真实删掉这一项（A 队列里不再有）
            var removed = Call(handler, "POST", "/api/sessions/pend0001/pending", """{"index":0,"action":"remove"}""");
            Assert.Equal(0, removed.Response.StatusCode); // Json 默认 0 = HTTP 200
            Assert.Empty(host.Get("pend0001").Pending);

            gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
        }

        [Fact]
        public async Task Pending_actions_bump_revision_so_stale_polls_cannot_restore_queue()
        {
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = new WorkerSessionHost((_, _) => gate.Task);
            var handler = Handler(host);
            host.Create(_workspace, "m", "", () => new AppSettings(), "rev00001");

            Call(handler, "POST", "/api/sessions/rev00001/messages", """{"tag":"task","text":"first"}""");
            for (int i = 0; i < 100 && host.Get("rev00001").Pending.Count == 0; i++) await Task.Delay(20);
            Call(handler, "POST", "/api/sessions/rev00001/messages", """{"tag":"task","text":"second"}""");
            for (int i = 0; i < 100 && host.Get("rev00001").Pending.Count == 0; i++) await Task.Delay(20);

            // 每个 pending 操作的回包 revision 必须严格递增：壳端据此丢弃乱序到达的旧轮询快照，
            // 否则「删掉的又恢复 / 切蓝的回弹灰色」（2026-12-09 用户反馈）。
            long before = host.Get("rev00001").Revision;
            var toggled = Snapshot(Call(handler, "POST", "/api/sessions/rev00001/pending", """{"index":0,"action":"toggle"}"""));
            Assert.True(toggled.Revision > before, $"toggle 未推进 revision: {before} -> {toggled.Revision}");

            before = toggled.Revision;
            var removed = Snapshot(Call(handler, "POST", "/api/sessions/rev00001/pending", """{"index":0,"action":"remove"}"""));
            Assert.True(removed.Revision > before, $"remove 未推进 revision: {before} -> {removed.Revision}");

            gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
        }

        [Fact]
        public async Task Pending_toggle_and_edit_change_the_real_queue()
        {
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = new WorkerSessionHost((_, _) => gate.Task);
            var handler = Handler(host);
            host.Create(_workspace, "m", "", () => new AppSettings(), "togedit01");

            Call(handler, "POST", "/api/sessions/togedit01/messages", """{"tag":"task","text":"first"}""");
            for (int i = 0; i < 100 && host.Get("togedit01").Pending.Count == 0; i++) await Task.Delay(20);
            Call(handler, "POST", "/api/sessions/togedit01/messages", """{"tag":"task","text":"second"}""");
            for (int i = 0; i < 100 && host.Get("togedit01").Pending.Count == 0; i++) await Task.Delay(20);

            // ⚡ toggle：切模式；A 侧立即项会挪到队首
            var toggled = Call(handler, "POST", "/api/sessions/togedit01/pending", """{"index":0,"action":"toggle"}""");
            Assert.Equal(0, toggled.Response.StatusCode);
            var afterToggle = Snapshot(toggled);
            Assert.True(afterToggle.PendingImmediate[0], "切换后应为「立即」");

            // ✎ edit：改正文，标签保留
            var edited = Call(handler, "POST", "/api/sessions/togedit01/pending",
                """{"index":0,"action":"edit","text":"second-edited"}""");
            Assert.Equal(0, edited.Response.StatusCode);
            var afterEdit = Snapshot(edited);
            Assert.Contains("second-edited", afterEdit.Pending);
            Assert.Contains("task", afterEdit.PendingTag);

            gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
        }

        [Fact]
        public async Task Pending_send_while_running_cancels_current_turn_and_sends_only_that_item()
        {
            var seen = new List<string>();
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = new WorkerSessionHost((request, ct) =>
            {
                lock (seen) seen.Add(request.Text);
                // 第一条跑着时返回一个可取消的长任务；后续「立即发送」的那条立刻完成
                return request.Text == "first" ? gate.Task : Task.FromResult(new WorkerRunResult { Outcome = "ok" });
            });
            var handler = Handler(host);
            host.Create(_workspace, "m", "", () => new AppSettings(), "send0001");

            Call(handler, "POST", "/api/sessions/send0001/messages", """{"tag":"task","text":"first"}""");
            for (int i = 0; i < 100 && host.Get("send0001").Pending.Count == 0; i++) await Task.Delay(20);
            Call(handler, "POST", "/api/sessions/send0001/messages", """{"tag":"task","text":"second"}""");
            for (int i = 0; i < 100 && host.Get("send0001").Pending.Count == 0; i++) await Task.Delay(20);
            Assert.Equal("second", Assert.Single(host.Get("send0001").Pending));

            // ✈：send action 应把这一项从队列摘出，硬停当前轮，停稳后单独发出
            var sent = Call(handler, "POST", "/api/sessions/send0001/pending", """{"index":0,"action":"send"}""");
            Assert.Equal(0, sent.Response.StatusCode);
            Assert.Empty(host.Get("send0001").Pending);

            // 让被硬停的第一轮收尾，停稳后第二项应被单独发出
            gate.SetResult(new WorkerRunResult { Outcome = "stopped", FinalAnswer = "stopped" });
            for (int i = 0; i < 100 && !seen.Contains("second"); i++) await Task.Delay(20);
            lock (seen) Assert.Contains("second", seen);
        }

        [Fact]
        public async Task Pending_send_still_fires_when_the_displaced_turn_ends_in_error()
        {
            var seen = new List<string>();
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = new WorkerSessionHost((request, ct) =>
            {
                lock (seen) seen.Add(request.Text);
                return request.Text == "first" ? gate.Task : Task.FromResult(new WorkerRunResult { Outcome = "ok" });
            });
            var handler = Handler(host);
            host.Create(_workspace, "m", "", () => new AppSettings(), "senderr01");

            Call(handler, "POST", "/api/sessions/senderr01/messages", """{"tag":"task","text":"first"}""");
            for (int i = 0; i < 100 && host.Get("senderr01").Pending.Count == 0; i++) await Task.Delay(20);
            Call(handler, "POST", "/api/sessions/senderr01/messages", """{"tag":"task","text":"second"}""");
            for (int i = 0; i < 100 && host.Get("senderr01").Pending.Count == 0; i++) await Task.Delay(20);

            Call(handler, "POST", "/api/sessions/senderr01/pending", """{"index":0,"action":"send"}""");
            // 被顶替的那轮以 error 收尾（额度/接口错误）——用户点的这条仍必须发出
            gate.SetResult(new WorkerRunResult { Outcome = "error", ErrorMessage = "boom" });
            for (int i = 0; i < 100 && !seen.Contains("second"); i++) await Task.Delay(20);
            lock (seen) Assert.Contains("second", seen);
        }

        [Fact]
        public async Task Interrupt_can_be_retracted_through_the_api()
        {
            WorkerRunRequest seen = null;
            var gate = new TaskCompletionSource<WorkerRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var host = new WorkerSessionHost((request, ct) => { seen = request; return gate.Task; });
            var handler = Handler(host);
            host.Create(_workspace, "m", "", () => new AppSettings(), "sess0002");

            Call(handler, "POST", "/api/sessions/sess0002/messages", """{"tag":"task","text":"hi"}""");
            for (int i = 0; i < 100 && seen == null; i++) await Task.Delay(20);
            Assert.NotNull(seen);

            Call(handler, "POST", "/api/sessions/sess0002/interrupt", "{}");
            Assert.True(seen.ShouldStop());
            Call(handler, "POST", "/api/sessions/sess0002/interrupt", """{"on":false}""");
            Assert.False(seen.ShouldStop());

            gate.SetResult(new WorkerRunResult { Outcome = "ok", FinalAnswer = "done" });
            for (int i = 0; i < 100 && host.Get("sess0002").State == WorkerSessionHost.Running; i++)
                await Task.Delay(20);
            Assert.Equal(WorkerSessionHost.Done, host.Get("sess0002").State);
        }

        [Fact]
        public void Get_missing_session_returns_404_even_with_since()
        {
            // F-385b457f：GetIfChanged 对不存在的 id 返回 (null, true)，不能因 changed=true 就落到 200
            var host = new WorkerSessionHost((_, _) => Task.FromResult(new WorkerRunResult { Outcome = "ok" }));
            var handler = Handler(host);

            Assert.Equal(404, Call(handler, "GET", "/api/sessions/nope").Response.StatusCode);
            Assert.Equal(404, Call(handler, "GET", "/api/sessions/nope", null, "since=0").Response.StatusCode);
        }

        [Fact]
        public void Get_existing_session_with_current_revision_returns_304_not_404()
        {
            // 2026-12-09 用户反馈：会话正常运行时每 3 秒弹一次「Worker 上找不到这个会话」。
            // 根因：GetIfChanged 对「版本未变」返回 (null,false)，旧 handler 先判 snapshot==null 就回 404，
            // 壳误判会话消失。这里钉住：已存在的会话带当前 revision 轮询必须回 304。
            var host = new WorkerSessionHost((_, _) => Task.FromResult(new WorkerRunResult { Outcome = "ok" }));
            var handler = Handler(host);
            var created = Call(handler, "POST", "/api/sessions",
                $$"""{"id":"since001","workspace":"{{_workspace}}","model":"m","effort":""}""");
            long revision = Snapshot(created).Revision;

            var unchanged = Call(handler, "GET", "/api/sessions/since001", null, "since=" + revision);
            Assert.Equal(304, unchanged.Response.StatusCode);
            Assert.Empty(unchanged.Response.Buffer);

            // 版本落后则正常回整份快照（Json 默认 status=0 由 HTTP 层当 200，这里只验形状）
            var changed = Call(handler, "GET", "/api/sessions/since001", null, "since=" + (revision - 1));
            Assert.Equal("since001", Snapshot(changed).Id);
        }

        [Fact]
        public void Turns_window_returns_only_the_requested_slice()
        {
            // F-419423b0：/api/sessions/{id}/turns 在 A 侧渲染成文本，只回这几轮
            var host = new WorkerSessionHost((_, _) => Task.FromResult(new WorkerRunResult { Outcome = "ok" }));
            var handler = Handler(host);
            host.Create(_workspace, "m", "", () => new AppSettings(), "turns001");

            var req = Call(handler, "GET", "/api/sessions/turns001/turns", null, "offset=0&count=6&steps=10");
            Assert.Equal(200, req.Response.StatusCode);
            var body = JsonSerializer.Deserialize<TurnsResponse>(req.Response.Buffer, Json);
            Assert.True(body.Ok);
            Assert.Equal("turns001", body.Id);
            // 新会话没有轮次：SessionQuery 给一句明确说明，不是空串
            Assert.Contains("还没有轮次", body.Text);

            Assert.Equal(404, Call(handler, "GET", "/api/sessions/nope/turns").Response.StatusCode);
        }

        private sealed class TurnsResponse
        {
            public bool Ok { get; set; }
            public string Id { get; set; }
            public string Text { get; set; }
        }

        [Fact]
        public void Wrong_key_is_not_served()
        {
            var host = new WorkerSessionHost((_, _) => Task.FromResult(new WorkerRunResult { Outcome = "ok" }));
            var req = new WebRequest { Method = "GET", InputStream = new MemoryStream() };
            req.Path = "/api/sessions";
            req.Headers[BusProtocol.KeyHeader] = "wrong";
            req.Response = new WebResponse();

            Assert.True(Handler(host).Handle(req));
            Assert.Equal(404, req.Response.StatusCode);
        }
    }
}
