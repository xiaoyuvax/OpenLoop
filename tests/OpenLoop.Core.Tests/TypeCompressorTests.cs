using System.Text;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Tools;
using OpenLoop.Core.Tools.Builtin;
using Xunit;

namespace OpenLoop.Core.Tests
{
    /// <summary>
    /// 阶段 2：按内容类型抽提——JSON/日志/搜索/diff/配置抽骨架，源码/散文 passthrough。
    /// </summary>
    public class TypeCompressorTests
    {
        [Fact]
        public void JsonArray_CompressesAndKeepsHeadTail()
        {
            var items = Enumerable.Range(1, 100).Select(i => $"{{\"id\":{i},\"v\":{i * 10}}}");
            string input = "[\n" + string.Join(",\n", items) + "\n]";
            string c = TypeCompressor.Compress(input);
            Assert.NotNull(c);
            Assert.True(Encoding.UTF8.GetByteCount(c) < Encoding.UTF8.GetByteCount(input) * 0.8);
            Assert.Contains("[数组 100 项", c);
        }

        [Fact]
        public void Log_KeepsErrorsAndTrimsRepeats()
        {
            var lines = new List<string>();
            for (int i = 0; i < 300; i++)
                lines.Add($"INFO step {i} ok");
            lines.Add("ERROR disk full");
            string input = string.Join("\n", lines);
            string c = TypeCompressor.Compress(input);
            Assert.NotNull(c);
            Assert.Contains("ERROR disk full", c);
            Assert.True(Encoding.UTF8.GetByteCount(c) < Encoding.UTF8.GetByteCount(input) * 0.8);
        }

        [Fact]
        public void SearchStructure_KeepsMatches()
        {
            var lines = new List<string>();
            for (int i = 0; i < 200; i++)
                lines.Add($"file{i}.cs:{i + 1}: line {i} content");
            lines.Add("not a match line");
            string c = TypeCompressor.Compress(string.Join("\n", lines));
            Assert.NotNull(c);
            Assert.Contains("file0.cs:1:", c);
            Assert.DoesNotContain("not a match", c);
        }

        [Fact]
        public void Diff_KeepsHunkHeaders()
        {
            var sb = new StringBuilder();
            sb.AppendLine("diff --git a/f.cs b/f.cs");
            for (int i = 0; i < 8; i++)
            {
                sb.AppendLine($"--- a/f{i}.cs");
                sb.AppendLine($"+++ b/f{i}.cs");
                sb.AppendLine("@@ -1,30 +1,30 @@");
                for (int j = 0; j < 20; j++)
                {
                    sb.AppendLine(" context line");
                }
                sb.AppendLine("+new code");
                sb.AppendLine("-old code");
            }
            string c = TypeCompressor.Compress(sb.ToString());
            Assert.NotNull(c);
            Assert.Contains("@@", c);
        }

        [Fact]
        public void SourceCode_Passthrough()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < 60; i++)
                sb.AppendLine($"public void Method{i}() {{ int x = {i}; }}");
            string input = sb.ToString();
            Assert.Null(TypeCompressor.Compress(input));
        }
    }

    /// <summary>
    /// 阶段 0：ReadFile 内存缓存 + 骨架模式 + pattern 定向骨架。
    /// </summary>
    public class ReadFileBoostTests
    {
        private static string Root()
        {
            string root = Path.Combine(Path.GetTempPath(), "openloop-readfile-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private static ToolArgs Args(params (string, string)[] kv)
        {
            var dict = new Dictionary<string, object>();
            foreach (var (k, v) in kv) dict[k] = v;
            return new ToolArgs(dict);
        }

        [Fact]
        public async Task SkeletonMode_WhenOver800Lines()
        {
            string root = Root();
            await File.WriteAllLinesAsync(Path.Combine(root, "big.txt"),
                Enumerable.Range(1, 1000).Select(i => $"line {i} {new string('x', 50)}"));
            var tool = new ReadFileTool(new WorkspaceScope(root), boost: true);
            var result = await tool.ExecuteAsync(Args(("path", "big.txt")), default);
            Assert.True(result.Ok);
            Assert.Contains("骨架", result.Data);
            Assert.DoesNotContain("line 500", result.Data);
        }

        [Fact]
        public async Task Pattern_ReturnsHitFragmentsWithLineNumbers()
        {
            string root = Root();
            var lines = new List<string>();
            for (int i = 0; i < 400; i++)
                lines.Add($"line {i + 1}: ordinary content");
            lines[150] = "line 151: TODO fix me";
            lines[300] = "line 301: TODO another";
            await File.WriteAllLinesAsync(Path.Combine(root, "a.cs"), lines);
            var tool = new ReadFileTool(new WorkspaceScope(root), boost: true);

            var result = await tool.ExecuteAsync(Args(("path", "a.cs"), ("pattern", "TODO")), default);

            Assert.True(result.Ok);
            Assert.Contains("TODO fix me", result.Data);
            Assert.Contains("TODO another", result.Data);
            Assert.Contains("命中 2 处", result.Data);
            Assert.Contains("offset=151", result.Data);
        }

        [Fact]
        public async Task PatternInvalid_ReturnsError()
        {
            string root = Root();
            await File.WriteAllTextAsync(Path.Combine(root, "b.txt"), "hello");
            var tool = new ReadFileTool(new WorkspaceScope(root), boost: true);

            var result = await tool.ExecuteAsync(Args(("path", "b.txt"), ("pattern", "[")), default);

            Assert.False(result.Ok);
            Assert.Contains("正则无效", result.Error);
        }
    }
}