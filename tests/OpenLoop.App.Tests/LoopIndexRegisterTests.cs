using OpenLoop.Service.Loop;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// 壳侧从 I 的实时清单回补 loops.json（F-2fc11012）：账本被覆盖后，I 一退出会话不能整批消失。
    /// </summary>
    public class LoopIndexRegisterTests : IDisposable
    {
        private readonly string _previous;
        private readonly string _dir;

        public LoopIndexRegisterTests()
        {
            _previous = LoopLedger.FilePathOverride;
            _dir = Path.Combine(Path.GetTempPath(), "openloop-index-" + Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(_dir);
            LoopLedger.FilePathOverride = Path.Combine(_dir, "loops.json");
        }

        public void Dispose()
        {
            LoopLedger.FilePathOverride = _previous;
            try { Directory.Delete(_dir, true); } catch { }
        }

        [Fact]
        public void Register_adds_only_missing_sessions()
        {
            string workspace = _dir;
            LoopIndex.Rename(workspace, "I-keep", "已有登记");

            Assert.Equal(1, LoopIndex.Register([(workspace, "I-keep"), (workspace, "I-lost")]));
            Assert.True(LoopIndex.Contains(workspace, "I-keep"));
            Assert.True(LoopIndex.Contains(workspace, "I-lost"));

            Assert.Equal(0, LoopIndex.Register([(workspace, "I-lost")]));
        }
    }
}
