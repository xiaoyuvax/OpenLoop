using OpenLoop.Service.Sessions;
using OpenLoop.Service.Storage;
using Xunit;

namespace OpenLoop.Service.Tests;

/// <summary>
/// Bot 会话的落盘位置（§13.3）：Bot 会话写在 <c>&lt;workspace&gt;/.openloop/chats</c>，
/// Worker 会话仍在 <c>%APPDATA%\OpenLoop\chats</c>。这是「工作区拷走就是全部 Bot 对话」的前提。
/// </summary>
/// <remarks>
/// 与 WorkerSessionHostTests 一样会改静态 <see cref="ChatHistory.Root"/>，
/// 必须进同一个集合串行跑，否则两个用例互相把对方的落盘根换掉。
/// </remarks>
[Collection("chat-index")]
public sealed class BotSessionStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-bot-storage", Guid.NewGuid().ToString("N"));
    private readonly string _workspace;
    private readonly string _previousRoot;

    public BotSessionStorageTests()
    {
        _workspace = Path.Combine(_root, "ws");
        Directory.CreateDirectory(_workspace);
        // 全局 chats 指到临时目录，别把用例写进用户运行态
        _previousRoot = ChatHistory.Root;
        ChatHistory.Root = Path.Combine(_root, "global-chats");
    }

    public void Dispose()
    {
        // 还原到上一个根（模块初始化的临时根），不能写 null：null = 真实 %APPDATA%\OpenLoop\chats，
        // 同集合后续用例（QueueMergeContractTests / LoopSessionHostTests…）会把测试会话写进真实索引
        ChatHistory.Root = _previousRoot;
        try { Directory.Delete(_root, true); } catch { }
    }

    private static ChatEntry Entry(string user, string assistant) => new()
    {
        User = user,
        Assistant = assistant,
        Steps = 1
    };

    [Fact]
    public void Bot_root_is_inside_the_workspace()
    {
        string root = ChatHistory.BotRoot(_workspace);
        Assert.Equal(Path.Combine(_workspace, ".openloop", "chats"), root);
    }

    [Fact]
    public void Bot_session_writes_to_workspace_and_not_global_chats()
    {
        string botRoot = ChatHistory.BotRoot(_workspace);

        ChatHistory.Write(_workspace, "A-bot1", [Entry("你好", "在")], botRoot);
        ChatHistory.Touch(_workspace, "A-bot1", "Bot 会话", 1, root: botRoot);

        Assert.True(File.Exists(ChatHistory.PathFor(_workspace, "A-bot1", botRoot)));
        Assert.False(File.Exists(ChatHistory.PathFor(_workspace, "A-bot1")));
        Assert.Contains(ChatHistory.Index(botRoot), e => e.Id == "A-bot1");
        Assert.DoesNotContain(ChatHistory.Index(), e => e.Id == "A-bot1");
    }

    [Fact]
    public void Worker_session_still_writes_to_global_chats()
    {
        ChatHistory.Write(_workspace, "A-worker1", [Entry("hi", "hello")]);
        ChatHistory.Touch(_workspace, "A-worker1", "Worker 会话", 1);

        Assert.True(File.Exists(ChatHistory.PathFor(_workspace, "A-worker1")));
        Assert.Contains(ChatHistory.Index(), e => e.Id == "A-worker1");
    }

    [Fact]
    public void Bot_root_survives_a_workspace_move()
    {
        // 搬迁语义：目录拷到别处，会话跟着走（哈希按工作区路径算，但文件在同一目录里）。
        string botRoot = ChatHistory.BotRoot(_workspace);
        ChatHistory.Write(_workspace, "A-bot2", [Entry("第一轮", "好")], botRoot);
        ChatHistory.Touch(_workspace, "A-bot2", "Bot 会话", 1, root: botRoot);

        string moved = Path.Combine(_root, "moved-ws");
        CopyDirectory(_workspace, moved);

        string movedRoot = ChatHistory.BotRoot(moved);
        var entries = ChatHistory.Read(moved, "A-bot2", movedRoot);

        Assert.Single(entries);
        Assert.Equal("第一轮", entries[0].User);
        Assert.Contains(ChatHistory.Index(movedRoot), e => e.Id == "A-bot2");
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            string dest = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
    }
}
