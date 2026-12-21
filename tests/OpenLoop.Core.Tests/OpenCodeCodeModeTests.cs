using System.Text.Json;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Messages;
using OpenLoop.Core.OpenCode;
using Xunit;

namespace OpenLoop.Core.Tests;

/// <summary>F-48a2b91a 回归：Code Mode 死胡同的判定与纠正提示。</summary>
public class OpenCodeCodeModeTests
{
    private static OpenCodeNativeTool Tool(string name) =>
        new("call_1", name, "{}", Ok: true, Output: "", Status: "completed", DurationMs: 10);

    [Fact]
    public void Execute_only_turn_without_text_call_is_code_mode_loop()
    {
        var native = new[] { Tool("execute"), Tool("execute") };
        Assert.True(OpenCodeReasoner.LooksLikeCodeModeLoop(native, "我在探索工具面"));
        Assert.True(OpenCodeReasoner.LooksLikeCodeModeLoop(native, ""));
    }

    [Fact]
    public void Turn_with_text_protocol_call_is_not_code_mode_loop()
    {
        var native = new[] { Tool("execute") };
        Assert.False(OpenCodeReasoner.LooksLikeCodeModeLoop(
            native, "tool-call: {\"tool\":\"ReadFile\",\"args\":{\"path\":\"a.cs\"}}"));
    }

    [Fact]
    public void Real_file_tools_are_not_code_mode_loop()
    {
        var native = new[] { Tool("read"), Tool("shell") };
        Assert.False(OpenCodeReasoner.LooksLikeCodeModeLoop(native, ""));
        Assert.False(OpenCodeReasoner.LooksLikeCodeModeLoop([], ""));
    }

    [Fact]
    public void Code_mode_hint_mentions_no_filesystem()
    {
        Assert.Contains("execute", OpenCodeReasoner.CodeModeHint, StringComparison.Ordinal);
        Assert.Contains("tool-call", OpenCodeReasoner.CodeModeHint, StringComparison.Ordinal);
    }

    private static OpenCodeNativeTool Call(string name, string input) =>
        new("call_1", name, input, Ok: true, Output: "", Status: "completed", DurationMs: 10);

    [Fact]
    public void Repeated_echo_probes_are_a_probe_loop()
    {
        var native = new[]
        {
            Call("shell", "{\"command\":\"echo ok\"}"),
            Call("shell", "{\"command\":\"echo probe\"}"),
            Call("shell", "{\"command\":\"echo ready\"}")
        };
        Assert.True(OpenCodeReasoner.LooksLikeProbeLoop(native, ""));
        Assert.True(OpenCodeReasoner.LooksLikeProbeLoop(
            [Call("execute", "{\"code\":\"return 1;\"}"), Call("execute", "{\"code\":\"return 2;\"}"),
             Call("shell", "{\"command\":\"echo x\"}")], ""));
    }

    [Fact]
    public void Few_or_real_calls_are_not_a_probe_loop()
    {
        Assert.False(OpenCodeReasoner.LooksLikeProbeLoop(
            [Call("shell", "{\"command\":\"echo ok\"}"), Call("shell", "{\"command\":\"echo probe\"}")], ""));
        Assert.False(OpenCodeReasoner.LooksLikeProbeLoop(
            [Call("shell", "{\"command\":\"rg -n ProposeTask src\"}"), Call("read", "{\"path\":\"a.cs\"}"),
             Call("read", "{\"path\":\"b.cs\"}")], ""));
        Assert.False(OpenCodeReasoner.LooksLikeProbeLoop([], ""));
    }

    [Fact]
    public void Probe_loop_with_text_protocol_call_is_left_alone()
    {
        var native = new[]
        {
            Call("shell", "{\"command\":\"echo ok\"}"), Call("shell", "{\"command\":\"echo probe\"}"),
            Call("shell", "{\"command\":\"echo ready\"}")
        };
        Assert.False(OpenCodeReasoner.LooksLikeProbeLoop(
            native, "tool-call: {\"tool\":\"ProposeTask\",\"args\":{}}"));
    }

    [Fact]
    public void Probe_hint_mentions_text_protocol()
    {
        Assert.Contains("tool-call", OpenCodeReasoner.ProbeHint, StringComparison.Ordinal);
        Assert.Contains("tool-result", OpenCodeReasoner.ProbeHint, StringComparison.Ordinal);
    }

    [Fact]
    public void Single_echo_per_step_is_a_probe_step()
    {
        // 分诊会话实测：每步一个 echo + 一个 read，没有文本协议调用（38 步烧完整轮）。
        var native = new[]
        {
            Call("shell", "{\"command\":\"echo ok\"}"),
            Call("read", "{\"path\":\"src/OpenLoop.Core/Store/TaskDrafts.cs\"}")
        };
        Assert.True(OpenCodeReasoner.IsProbeStep(native, ""));
        Assert.False(OpenCodeReasoner.LooksLikeProbeLoop(native, ""));
        Assert.False(OpenCodeReasoner.IsProbeStep(
            native, "tool-call: {\"tool\":\"ProposeTask\",\"args\":{}}"));
        Assert.False(OpenCodeReasoner.IsProbeStep([Call("read", "{\"path\":\"a.cs\"}")], ""));
    }

    [Fact]
    public void Consecutive_probe_steps_are_nudged_on_third_and_every_third()
    {
        Assert.False(OpenCodeReasoner.ShouldNudgeProbeSteps(0));
        Assert.False(OpenCodeReasoner.ShouldNudgeProbeSteps(2));
        Assert.True(OpenCodeReasoner.ShouldNudgeProbeSteps(3));
        Assert.False(OpenCodeReasoner.ShouldNudgeProbeSteps(4));
        Assert.True(OpenCodeReasoner.ShouldNudgeProbeSteps(6));
    }

    [Fact]
    public void Only_echo_and_noop_native_calls_count_as_probes()
    {
        Assert.True(OpenCodeReasoner.IsProbeCall(Call("shell", "{\"command\":\"echo ok\"}")));
        Assert.True(OpenCodeReasoner.IsProbeCall(Call("execute", "{\"code\":\"return 1;\"}")));
        Assert.False(OpenCodeReasoner.IsProbeCall(Call("shell", "{\"command\":\"rg -n ProposeTask src\"}")));
        Assert.False(OpenCodeReasoner.IsProbeCall(Call("read", "{\"path\":\"a.cs\"}")));
        Assert.False(OpenCodeReasoner.IsProbeCall(null));
    }

    [Fact]
    public void Host_rejected_native_call_is_recognized()
    {
        // 实测（I-537f8efe）：原生 shell/读文件被宿主拒绝后模型原地重试，一轮烧掉几十步。
        var rejected = new OpenCodeNativeTool("call_1", "shell", "{\"command\":\"git status\"}",
            Ok: false, Output: "permission.rejected：" + OpenCodeClient.NativeToolHint, Status: "error", DurationMs: 5);
        Assert.True(OpenCodeReasoner.IsRejectedCall(rejected));
        // 工具自己执行失败（不是宿主拒绝）不算，别把真实的失败当循环
        Assert.False(OpenCodeReasoner.IsRejectedCall(new OpenCodeNativeTool(
            "call_1", "shell", "{}", Ok: false, Output: "exit code 1", Status: "error", DurationMs: 5)));
        Assert.False(OpenCodeReasoner.IsRejectedCall(Call("shell", "{\"command\":\"git status\"}")));
    }

    [Fact]
    public void Rejected_hint_mentions_text_protocol()
    {
        Assert.Contains("tool-call", OpenCodeReasoner.RejectedHint, StringComparison.Ordinal);
        Assert.Contains("tool-result", OpenCodeReasoner.RejectedHint, StringComparison.Ordinal);
    }

    [Fact]
    public void Single_rejected_call_per_step_counts_as_streak_step()
    {
        // 实测（I-2d41c1d6）：每步只有一次被拒原生调用，单步阈值不触发，一轮烧掉近百步。
        var rejected = new OpenCodeNativeTool("call_1", "shell", "{\"command\":\"git status\"}",
            Ok: false, Output: "permission.rejected：" + OpenCodeClient.NativeToolHint, Status: "error", DurationMs: 5);
        Assert.True(OpenCodeReasoner.IsRejectedStep([rejected], ""));
        // 已经按文本协议发出调用的步骤不算退化
        Assert.False(OpenCodeReasoner.IsRejectedStep([rejected], "tool-call: {\"tool\":\"Shell\",\"args\":{}}"));
        // 工具自己执行失败不算
        Assert.False(OpenCodeReasoner.IsRejectedStep([new OpenCodeNativeTool(
            "call_1", "shell", "{}", Ok: false, Output: "exit code 1", Status: "error", DurationMs: 5)], ""));
    }

    [Fact]
    public void Shell_blocked_hint_points_at_the_host_shell_tool()
    {
        Assert.Contains("rejected", OpenCodeReasoner.ShellBlockedHint, StringComparison.Ordinal);
        Assert.Contains("Shell tool", OpenCodeReasoner.ShellBlockedHint, StringComparison.Ordinal);
        // 工具表里 shell/bash 仍然列着：提示必须先承认这点，否则模型必然去试一次（I-cb334b69）
        Assert.Contains("listed in your tool table", OpenCodeReasoner.ShellBlockedHint, StringComparison.Ordinal);
        // 宿主 Shell 收 argv 数组：示例写 command 会让模型每次都被参数校验打回（2026-12-16 实测）
        Assert.Contains("\"argv\"", OpenCodeReasoner.ShellBlockedHint, StringComparison.Ordinal);
        Assert.DoesNotContain("\"args\":{\"command\"", OpenCodeReasoner.ShellBlockedHint, StringComparison.Ordinal);
        Assert.Contains("\"argv\"", OpenCodeClient.NativeToolHint, StringComparison.Ordinal);
        Assert.DoesNotContain("\"args\":{\"command\"", OpenCodeClient.NativeToolHint, StringComparison.Ordinal);
    }

    [Fact]
    public void Protocol_forbids_native_question_and_points_to_AskUser()
    {
        // 原生 Question 等的是 OpenCode 侧的用户回答，宿主不接这条通道：调它整轮挂到超时（I-49752a26 实测 275s 后失败）
        string text = OpenCodeReasoner.Flatten([new LlmMessage("user", "hi")]);

        Assert.Contains("`question`/`ask`", text, StringComparison.Ordinal);
        Assert.Contains("AskUser", text, StringComparison.Ordinal);
        Assert.Contains("hangs until timeout", text, StringComparison.Ordinal);
    }

    private static OpenCodeMessage Message(params OpenCodeNativeTool[] tools)
        => new("", "", [], tools);

    [Fact]
    public void Protocol_line_wrapped_in_native_tool_is_recovered()
    {
        // 实测（I-84bd0ff5）：模型把协议行当成原生工具调用，运行时回 "No tool named tool-call"，
        // 宿主什么也没收到，编译和回归记录都做不了。
        var wrapped = new OpenCodeNativeTool("call_1", "Tool-call",
            "{\"content\":\"{\\\"tool\\\":\\\"Shell\\\",\\\"args\\\":{\\\"command\\\":\\\"git status --short\\\"}}\"}",
            Ok: false, Output: "No tool named tool-call", Status: "error", DurationMs: 5);

        string line = OpenCodeReasoner.RecoverProtocolCalls([Message(wrapped)], "");

        Assert.True(AgentToolCallParser.TryParse(line, out var call));
        Assert.Equal("Shell", call.Tool);
        Assert.Equal("git status --short", call.Args["command"].ToString());

        // 整行协议连同 marker 一起塞进 content
        var marked = new OpenCodeNativeTool("call_2", "tool-call",
            "{\"content\":\"tool-call: {\\\"tool\\\":\\\"Shell\\\",\\\"args\\\":{\\\"command\\\":\\\"git status\\\"}}\"}",
            Ok: false, Output: "No tool named tool-call", Status: "error", DurationMs: 5);
        string markedLine = OpenCodeReasoner.RecoverProtocolCalls([Message(marked)], "");
        Assert.True(AgentToolCallParser.TryParse(markedLine, out var markedCall));
        Assert.Equal("Shell", markedCall.Tool);
    }

    [Fact]
    public void Wrapper_native_tool_with_direct_protocol_json_is_recovered()
    {
        var wrapped = new OpenCodeNativeTool("call_1", "tool_call",
            "{\"tool\":\"ReadFile\",\"args\":{\"path\":\"a.cs\"}}",
            Ok: false, Output: "No tool named tool_call", Status: "error", DurationMs: 5);

        string line = OpenCodeReasoner.RecoverProtocolCalls([Message(wrapped)], "");

        Assert.True(AgentToolCallParser.TryParse(line, out var call));
        Assert.Equal("ReadFile", call.Tool);
    }

    [Fact]
    public void Real_native_tools_are_not_turned_into_protocol_calls()
    {
        var read = new OpenCodeNativeTool("call_1", "read", "{\"path\":\"a.cs\"}",
            Ok: true, Output: "x", Status: "completed", DurationMs: 5);
        var shell = new OpenCodeNativeTool("call_2", "shell", "{\"command\":\"git status\"}",
            Ok: false, Output: "permission.rejected", Status: "error", DurationMs: 5);

        Assert.Equal("", OpenCodeReasoner.RecoverProtocolCalls([Message(read, shell)], ""));
        // 包装名但参数解析不出协议 JSON：不还原，避免拿空参数执行
        var broken = new OpenCodeNativeTool("call_3", "tool-call", "{\"content\":\"not json\"}",
            Ok: false, Output: "No tool named tool-call", Status: "error", DurationMs: 5);
        Assert.Equal("", OpenCodeReasoner.RecoverProtocolCalls([Message(broken)], ""));
    }

    [Fact]
    public void Recovered_call_is_not_duplicated_when_text_already_has_it()
    {
        var wrapped = new OpenCodeNativeTool("call_1", "tool-call",
            "{\"tool\":\"Shell\",\"args\":{\"command\":\"git status\"}}",
            Ok: false, Output: "No tool named tool-call", Status: "error", DurationMs: 5);

        Assert.Equal("", OpenCodeReasoner.RecoverProtocolCalls(
            [Message(wrapped)], "tool-call: {\"tool\":\"Shell\",\"args\":{\"command\":\"git status\"}}"));
        // 正文里同一调用的空白排布不同也算已写
        Assert.Equal("", OpenCodeReasoner.RecoverProtocolCalls(
            [Message(wrapped)], "tool-call: { \"tool\": \"Shell\", \"args\": { \"command\": \"git status\" } }"));
    }

    [Fact]
    public void Runtime_no_such_native_tool_is_recognized_as_rejected()
    {
        // 模型把协议行塞进原生通道时运行时回的是这句，不是模拟器那句「工具由调用方执行」：
        // 同样要计入被拒累计，避免坏 JSON 时原地重试烧完整轮。
        var wrapped = new OpenCodeNativeTool("call_1", "tool-call", "{\"content\":\"not json\"}",
            Ok: false, Output: "No tool named tool-call", Status: "error", DurationMs: 5);
        Assert.True(OpenCodeReasoner.IsRejectedCall(wrapped));
        Assert.True(OpenCodeReasoner.IsRejectedStep([wrapped], ""));
    }

    [Fact]
    public void Recoverable_wrapper_call_is_not_counted_as_rejected()
    {
        // 模型把协议行塞进原生 Tool-call 通道、内层是合法协议 JSON：按 RecoverProtocolCalls 还原执行，
        // 不该计入被拒阈值（否则连续三次就把正要成功的那一轮砍掉，2026-12-16 I-66e76989 实测）。
        var recoverable = new OpenCodeNativeTool("call_1", "Tool-call",
            "{\"content\":\"{\\\"tool\\\":\\\"Shell\\\",\\\"args\\\":{\\\"argv\\\":[\\\"git\\\",\\\"status\\\"]}}\"}",
            Ok: false, Output: "No tool named tool-call", Status: "error", DurationMs: 5);
        Assert.False(OpenCodeReasoner.IsRejectedCall(recoverable));
        Assert.False(OpenCodeReasoner.IsRejectedStep([recoverable], ""));
        // 内层解析不出协议 JSON：照旧是死路，要计入
        var broken = new OpenCodeNativeTool("call_2", "Tool-call", "{\"content\":\"not json\"}",
            Ok: false, Output: "No tool named tool-call", Status: "error", DurationMs: 5);
        Assert.True(OpenCodeReasoner.IsRejectedCall(broken));
    }

    [Fact]
    public void Wrapper_native_calls_are_left_out_of_history()
    {
        var wrapped = new OpenCodeNativeTool("call_1", "tool-call",
            "{\"tool\":\"Shell\",\"args\":{\"command\":\"git status\"}}",
            Ok: false, Output: "No tool named tool-call", Status: "error", DurationMs: 5);

        Assert.Empty(OpenCodeReasoner.BuildExtraMessages([Message(wrapped)]));
    }
}
