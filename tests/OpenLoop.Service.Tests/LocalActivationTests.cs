using OpenLoop.Service.Loop;
using Xunit;

namespace OpenLoop.Service.Tests;

/// <summary>
/// 激活集读写分离（§4.2）：A 的运行期读取必须**纯读**——不建目录、不写盘、不激活。
/// 这条是「A 不再依赖 I 在线」的前提：读路径要是会写，就又把「写要单点」的约束带回来了。
/// </summary>
public sealed class LocalActivationTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "openloop-local-activation", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void Read_does_not_create_directories()
    {
        Directory.CreateDirectory(_root);

        var payload = LocalActivation.Read(_root);

        Assert.Null(payload.Activation);
        Assert.False(Directory.Exists(Path.Combine(_root, ".openloop")));
    }

    [Fact]
    public void Sync_initializes_then_read_returns_the_same_activation()
    {
        Directory.CreateDirectory(_root);

        var synced = LocalActivation.Sync(_root);
        Assert.NotNull(synced.Activation);
        Assert.True(synced.Features.Count > 0);

        var read = LocalActivation.Read(_root);
        Assert.NotNull(read.Activation);
        Assert.Equal(synced.Activation.Version, read.Activation.Version);
        Assert.Equal(synced.Features.Count, read.Features.Count);
    }

    [Fact]
    public void Read_on_blank_workspace_is_quiet()
    {
        // 空工作区（连目录都没有）：返回空投影而不是抛，A 侧按「全部关闭」继续跑。
        var payload = LocalActivation.Read(_root);
        Assert.Null(payload.Activation);
        Assert.Empty(payload.Features);
        Assert.Empty(payload.Skills);
    }
}
