using OpenLoop.Service.Storage;
using Xunit;

namespace OpenLoop.Service.Tests;

/// <summary>
/// 对话文件的内存缓存有上限（按最久未用淘汰）：开过的会话不再永久驻留整份文本。
/// 淘汰只影响缓存，重读仍走文件、内容一致；删除会话要顺手把缓存那份也扔掉。
/// </summary>
/// <remarks>与其它改静态 <see cref="ChatHistory.Root"/> 的用例进同一集合串行跑。</remarks>
[Collection("chat-index")]
public sealed class ChatHistoryReadCacheTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-read-cache", Guid.NewGuid().ToString("N"));
    private readonly long _limit = ChatHistory.ReadCacheLimit;
    private readonly string _previousRoot;

    public ChatHistoryReadCacheTests()
    {
        Directory.CreateDirectory(_root);
        _previousRoot = ChatHistory.Root;
        ChatHistory.Root = _root;
    }

    public void Dispose()
    {
        // 还原到上一个根（模块初始化的临时根），不能写 null：null = 真实 %APPDATA%\OpenLoop\chats
        ChatHistory.Root = _previousRoot;
        ChatHistory.ReadCacheLimit = _limit;
        try { Directory.Delete(_root, true); } catch { }
    }

    private string Write(string id, int chars)
    {
        string workspace = Path.Combine(_root, "ws-" + id);
        Directory.CreateDirectory(workspace);
        ChatHistory.Write(workspace, id, [new ChatEntry { User = "q", Assistant = new string('x', chars), Steps = 1 }]);
        return ChatHistory.PathFor(workspace, id);
    }

    [Fact]
    public void Cache_stays_under_the_limit_and_reloads_evicted_files()
    {
        string a = Write("A-a", 60_000);
        string b = Write("A-b", 60_000);
        string c = Write("A-c", 60_000);
        ChatHistory.ReadCacheLimit = new FileInfo(a).Length * 2;   // 只放得下两份

        ChatHistory.ReadEntries(a);
        ChatHistory.ReadEntries(b);
        ChatHistory.ReadEntries(c);

        Assert.True(ChatHistory.IsCached(c));
        Assert.False(ChatHistory.IsCached(a));   // 最久未用的被淘汰
        Assert.True(ChatHistory.ReadCacheStats.Bytes <= ChatHistory.ReadCacheLimit);

        // 淘汰不等于丢数据：重读走文件，内容与原来一致
        Assert.Equal(new string('x', 60_000), Assert.Single(ChatHistory.ReadEntries(a)).Assistant);
    }

    [Fact]
    public void Delete_drops_the_cached_copy()
    {
        string workspace = Path.Combine(_root, "ws-del");
        Directory.CreateDirectory(workspace);
        ChatHistory.Write(workspace, "A-del", [new ChatEntry { User = "q", Assistant = "a", Steps = 1 }]);
        string path = ChatHistory.PathFor(workspace, "A-del");
        ChatHistory.ReadEntries(path);
        Assert.True(ChatHistory.IsCached(path));

        ChatHistory.Delete(workspace, "A-del");

        Assert.False(ChatHistory.IsCached(path));
    }

    [Fact]
    public void Failed_reads_are_not_cached()
    {
        string workspace = Path.Combine(_root, "ws-bad");
        Directory.CreateDirectory(workspace);
        ChatHistory.Write(workspace, "A-bad", [new ChatEntry { User = "q", Assistant = "a", Steps = 1 }]);
        string path = ChatHistory.PathFor(workspace, "A-bad");

        // 文件损坏（被并发写截断等）：解析失败返回空表但不进缓存——
        // 缓存住空结果会把会话钉成「无历史」，直到下次写盘才解除
        File.WriteAllText(path, "{ broken json");
        Assert.Empty(ChatHistory.ReadEntries(path));
        Assert.False(ChatHistory.IsCached(path));

        // 文件恢复后重读即得真内容
        ChatHistory.Write(workspace, "A-bad", [new ChatEntry { User = "q2", Assistant = "a2", Steps = 1 }]);
        var entries = ChatHistory.ReadEntries(path);
        Assert.Single(entries);
        Assert.Equal("q2", entries[0].User);
    }

    [Fact]
    public void Another_process_writing_the_file_invalidates_the_cached_copy()
    {
        string workspace = Path.Combine(_root, "ws-x");
        Directory.CreateDirectory(workspace);
        string path = ChatHistory.PathFor(workspace, "I-x");

        // 壳在 I 落盘之前读过一次：拿到空表并进了缓存（文件还不存在）
        Assert.Empty(ChatHistory.ReadEntries(path));

        // I 进程随后写入这份对话（这里直接写文件，绕开 ChatHistory.Write，模拟跨进程写）
        string json = System.Text.Json.JsonSerializer.Serialize(
            new[] { new ChatEntry { User = "q", Assistant = "a", Steps = 1 } },
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                WriteIndented = true
            });
        File.WriteAllText(path, json);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));   // 抢在同一时钟刻度内也不要靠巧合

        // 重开这个会话：必须读到真内容，不能命中那份「文件还不存在」时缓存的空表
        var reloaded = ChatHistory.ReadEntries(path);
        Assert.Single(reloaded);
        Assert.Equal("q", reloaded[0].User);
    }
}
