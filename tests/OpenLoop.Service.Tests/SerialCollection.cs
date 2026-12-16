using Xunit;

// 这套测试大量改「进程级静态状态」：ChatHistory.Root / ChatHistory.DefaultCheckpointInterval /
// AgentBook（留言板 + 登记）、LoopSessionHost.LoopLedgerPath、CallRate、ModelWindows。
// 每个用例类都在自己的构造/Dispose 里换根，两个类并行时就会互相换掉对方的根：
//   - A 类换根 → B 类的断言看到的是别人的索引（Assert.Single/Empty 随机失败）；
//   - A 类 Dispose 里 AgentBook.Reset() → B 类刚写的状态消息被抹掉；
//   - 会话落盘的收尾是后台 Task.Run，换根之后它写到新根，原类读不到。
// 实测（2026-12-02）全量连跑：同一命令两次的失败集合不同，--filter 单跑却都过。
// 处理办法不是全局关并行（5s → 22s），而是把「用这些静态根」的集合标成不与任何其他集合并行
// （CollectionDefinition.DisableParallelization），其余用例照旧并行。

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// 会话索引是进程级静态根（<c>ChatHistory.Root</c>）：用它的用例彼此串行，
    /// 且不与任何其他集合并行——否则别的类一换根，这里的断言就落到别人的索引上。
    /// </summary>
    [CollectionDefinition("chat-index", DisableParallelization = true)]
    public sealed class ChatIndexCollection
    {
    }

    /// <summary>
    /// 留言板 <c>AgentBook</c> 是进程级静态字典：读它、Reset 它的用例串行跑，
    /// 否则一个用例的 Reset 会把另一个用例刚写进去的状态消息清掉。
    /// </summary>
    [CollectionDefinition("agent-book", DisableParallelization = true)]
    public sealed class AgentBookCollection
    {
    }

    /// <summary>
    /// 学到的上下文上限与挂住预算是进程级静态（<c>LearnedContextLimit</c> / <c>OpenCodeStallBudget</c>），
    /// 且会被 <c>ModelCatalog.ContextLimit</c> 跨用例读到：同样不与任何其他集合并行。
    /// </summary>
    [CollectionDefinition("learned-context", DisableParallelization = true)]
    public sealed class LearnedContextCollection
    {
    }

    /// <summary>
    /// 在场壳清单与 <c>puppet.endpoint</c> 是进程/共享文件级状态（<c>ShellRegistry</c> / <c>PuppetBridge.PublishShellEndpoint</c>），
    /// 串行跑，避免与别的用例同时改写端点文件。
    /// </summary>
    [CollectionDefinition("shell-registry", DisableParallelization = true)]
    public sealed class ShellRegistryCollection
    {
    }

    /// <summary>工作区租约用例共用同一份文件约定（<c>workspace-lease.json</c>），单独成集合并串行。（此处补齐定义，避免引用了没有定义的集合名。）</summary>
    [CollectionDefinition("workspace-lease", DisableParallelization = true)]
    public sealed class WorkspaceLeaseCollection
    {
    }

    /// <summary>插件清单全局根可用环境变量 <c>OPENLOOP_PLUGINS_ROOT</c> 覆盖（进程级）：改它的用例串行跑，免得彼此或别的插件用例互相看到对方的根。</summary>
    [CollectionDefinition("plugin-root", DisableParallelization = true)]
    public sealed class PluginRootCollection
    {
    }
}
