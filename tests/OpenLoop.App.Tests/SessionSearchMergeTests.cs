using OpenLoop.Core.Tools;
using Xunit;

namespace OpenLoop.App.Tests
{
    /// <summary>
    /// SessionSearchIndex.Loader 的活视图分支要把「内存快照 ∪ 对话文件」合并检索
    /// （F-b0eb4b41）：Loop 会话换壳/降级后从对话文件恢复的旧轮，只拍内存镜像会漏掉
    /// （视图 22 轮、文件 19 条都在，全文搜索 3 次返回空）。
    /// </summary>
    public class SessionSearchMergeTests
    {
        private static SessionTurnText T(string user, string assistant = "", string tools = "")
            => new() { User = user, Assistant = assistant, Tools = tools };

        [Fact]
        public void Memory_only_returns_memory()
        {
            var mem = new[] { T("问一"), T("问二") };
            Assert.Equal(2, SessionSearchIndex.Merge(mem, []).Count);
        }

        [Fact]
        public void File_only_returns_file()
        {
            var file = new[] { T("旧问一"), T("旧问二") };
            var merged = SessionSearchIndex.Merge([], file);
            Assert.Equal(2, merged.Count);
            Assert.Equal("旧问一", merged[0].User);
        }

        [Fact]
        public void Merges_file_turns_missing_from_memory()
        {
            // 内存只有换壳后恢复进来的新轮，文件里有更早的旧轮：旧轮在前、内存轮在后
            var mem = new[] { T("新问") };
            var file = new[] { T("旧问一"), T("旧问二") };
            var merged = SessionSearchIndex.Merge(mem, file);

            Assert.Equal(3, merged.Count);
            Assert.Equal("旧问一", merged[0].User);
            Assert.Equal("旧问二", merged[1].User);
            Assert.Equal("新问", merged[2].User);
        }

        [Fact]
        public void Dedupes_by_user_anchor_keeping_memory_version()
        {
            // 文件里与内存同正文的轮不重复（内存版更新、以内存为准），文件里独有的一轮补进来
            var mem = new[] { T("问一", "内存版回答"), T("问二") };
            var file = new[] { T("问一", "旧版回答"), T("文件独有旧轮") };
            var merged = SessionSearchIndex.Merge(mem, file);

            Assert.Equal(3, merged.Count);
            Assert.Equal("文件独有旧轮", merged[0].User);
            Assert.Equal("问一", merged[1].User);
            Assert.Equal("内存版回答", merged[1].Assistant);
            Assert.Equal("问二", merged[2].User);
        }

        [Fact]
        public void Null_or_empty_sides_are_safe()
        {
            Assert.Empty(SessionSearchIndex.Merge(null, null));
            Assert.Empty(SessionSearchIndex.Merge([], null));
            var mem = new[] { T("问一") };
            Assert.Same(mem, SessionSearchIndex.Merge(mem, null));
            Assert.Same(mem, SessionSearchIndex.Merge(mem, []));
        }
    }
}
