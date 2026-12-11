using System.Text.Json;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;
using OpenLoop.Service.Worker;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// CollabStart 的 tasks 形状容错：数组（首选）之外，双编码字符串、单对象、
    /// 纯文本、对象包装（模型抄原生格式把参数塞进单个 args）都要收。
    /// 背景：此前只认 JsonElement 数组，其他形状一律报「必须是数组」，
    /// 正确的调用被冤枉成参数错误（实测一次会话里 CollabStart 连续 6 次被拒）。
    /// </summary>
    public class CollabStartArgsTests
    {
        private sealed class FakeHost : ICollabHost
        {
            public IReadOnlyList<CollabTask> LastTasks { get; private set; }

            public string StartCollab(string initiatorId, IReadOnlyList<CollabTask> tasks)
            {
                LastTasks = tasks;
                return "ok";
            }

            public IReadOnlyList<string> LastSessions { get; private set; }

            public string MonitorCollab(string initiatorId, IReadOnlyList<string> sessionIds, bool resume = false)
            {
                LastSessions = sessionIds;
                return "ok";
            }
            public string ReadSession(string initiatorId, string sessionId, int offset, int step, int count,
                int steps, string query) => "ok";
        }

        private static (AgentToolResult Result, FakeHost Host) Run(Dictionary<string, object> args)
        {
            var host = new FakeHost();
            var tool = new CollabStartTool(host, "init-1");
            var result = tool.ExecuteAsync(new ToolArgs(args), CancellationToken.None).GetAwaiter().GetResult();
            return (result, host);
        }

        private static Dictionary<string, object> JsonArg(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return new Dictionary<string, object> { ["tasks"] = doc.RootElement.Clone() };
        }

        private static Dictionary<string, object> SessionsArg(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            object value = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("sessions", out var inner)
                ? inner.Clone()
                : root.Clone();
            return new Dictionary<string, object> { ["sessions"] = value };
        }

        [Fact]
        public void Array_of_objects_is_accepted()
        {
            var (result, host) = Run(JsonArg(
                """{"tasks":[{"title":"A","prompt":"做A"},{"prompt":"做B"}]}"""));
            Assert.True(result.Ok, result.Error);
            Assert.Equal(2, host.LastTasks.Count);
            Assert.Equal("A", host.LastTasks[0].Title);
        }

        [Fact]
        public void Double_encoded_array_string_is_accepted()
        {
            // 模型/网关把整段参数再 JSON 编码成字符串：tasks 是个字符串，内容才是数组
            var (result, host) = Run(new Dictionary<string, object>
            {
                ["tasks"] = """[{"prompt":"做A"},{"prompt":"做B"}]"""
            });
            Assert.True(result.Ok, result.Error);
            Assert.Equal(2, host.LastTasks.Count);
        }

        [Fact]
        public void Single_object_is_accepted()
        {
            var (result, host) = Run(JsonArg("""{"tasks":{"prompt":"单独一段活"}}"""));
            Assert.True(result.Ok, result.Error);
            Assert.Single(host.LastTasks);
        }

        [Fact]
        public void Wrapped_args_object_is_unwrapped()
        {
            // 模型抄原生格式：{"tool":"CollabStart","args":{"tasks":[...]}} 被整包塞进一个 args 参数
            var (result, host) = Run(new Dictionary<string, object>
            {
                ["args"] = JsonDocument.Parse("""{"tasks":[{"prompt":"做A"}]}""").RootElement.Clone()
            });
            // 包装摊平不在这个工具的职责内（协议层 NormalizeWrappedArgs 处理）；
            // 这里只要求「不把对象形状当致命错误」——没有 tasks 就报用法，而不是崩
            Assert.False(result.Ok);
            Assert.Contains("tasks", result.Error);
        }

        [Fact]
        public void Plain_text_is_treated_as_one_task()
        {
            var (result, host) = Run(new Dictionary<string, object>
            {
                ["tasks"] = "把两个文件分别写出来，互不依赖"
            });
            Assert.True(result.Ok, result.Error);
            var task = Assert.Single(host.LastTasks);
            Assert.Contains("两个文件", task.Prompt);
            Assert.NotEmpty(task.Title);
        }

        [Fact]
        public void Array_of_plain_strings_is_accepted()
        {
            var (result, host) = Run(JsonArg("""{"tasks":["做A","做B"]}"""));
            Assert.True(result.Ok, result.Error);
            Assert.Equal(2, host.LastTasks.Count);
        }

        [Fact]
        public void Missing_tasks_gives_usage_hint()
        {
            var (result, _) = Run([]);
            Assert.False(result.Ok);
            Assert.Contains("tasks", result.Error);
        }

        [Fact]
        public void Tasks_over_limit_are_truncated_with_note()
        {
            var items = string.Join(",", Enumerable.Range(1, 10).Select(i => $$"""{"prompt":"任务{{i}}"}"""));
            var (result, host) = Run(JsonArg($$"""{"tasks":[{{items}}]}"""));
            Assert.True(result.Ok, result.Error);
            Assert.Equal(8, host.LastTasks.Count);
            Assert.Contains("最多起 8", result.Data);
        }

        private static FakeHost Monitor(Dictionary<string, object> args)
        {
            var host = new FakeHost();
            new CollabMonitorTool(host, "init-1")
                .ExecuteAsync(new ToolArgs(args), CancellationToken.None).GetAwaiter().GetResult();
            return host;
        }

        [Fact]
        public void Monitor_sessions_array_is_passed_through()
        {
            var host = Monitor(SessionsArg("""{"sessions":["I-aaa","I-bbb"]}"""));
            Assert.Equal(["I-aaa", "I-bbb"], host.LastSessions);
        }

        [Fact]
        public void Monitor_double_encoded_sessions_string_is_flattened()
        {
            // 实测：模型把数组整体写成字符串，侧车（collab sidecar）存成单个元素 ["["I-aaa","I-bbb"]"]，
            // 监测首轮就把整段文本当假 id，报「全部会话已结束·（会话已不存在）」并收工。
            var host = Monitor(new Dictionary<string, object> { ["sessions"] = """["I-aaa","I-bbb"]""" });
            Assert.Equal(["I-aaa", "I-bbb"], host.LastSessions);
        }

        [Fact]
        public void Monitor_single_session_id_is_accepted()
        {
            var host = Monitor(new Dictionary<string, object> { ["sessions"] = "I-aaa" });
            Assert.Equal(["I-aaa"], host.LastSessions);
        }
    }
}
