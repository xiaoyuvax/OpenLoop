using OpenLoop.Service.Loop;
using Xunit;

namespace OpenLoop.Service.Tests
{
    [Collection("chat-index")]
    public class LoopLedgerTests : IDisposable
    {
        private readonly string _previous;
        private readonly string _dir;
        private readonly string _file;

        public LoopLedgerTests()
        {
            _previous = LoopLedger.FilePathOverride;
            _dir = Path.Combine(Path.GetTempPath(), "openloop-ledger-" + Guid.NewGuid().ToString("N")[..12]);
            Directory.CreateDirectory(_dir);
            _file = Path.Combine(_dir, "loops.json");
            LoopLedger.FilePathOverride = _file;
        }

        public void Dispose()
        {
            LoopLedger.FilePathOverride = _previous;
            try { Directory.Delete(_dir, true); } catch { }
        }

        [Fact]
        public void Concurrent_mutates_keep_every_entry()
        {
            Parallel.For(0, 8, i => LoopLedger.Mutate(items =>
            {
                items.Add(new LoopLedgerEntry
                {
                    Workspace = @"C:\work\project",
                    UpdatedAt = DateTimeOffset.Now,
                    Id = "I-test" + i
                });
                return items;
            }));

            var items = LoopLedger.Read();
            Assert.NotNull(items);
            Assert.Equal(8, items.Select(i => i.Id).Distinct().Count());
        }

        [Fact]
        public void Corrupt_ledger_is_never_overwritten()
        {
            File.WriteAllText(_file, "{broken");

            LoopLedger.Mutate(items =>
            {
                items.Add(new LoopLedgerEntry { Workspace = @"C:\work\project", Id = "I-new" });
                return items;
            });

            Assert.Equal("{broken", File.ReadAllText(_file));
            Assert.Null(LoopLedger.Read());
        }
    }
}
