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

        /// <summary>hunk 里原样保留前 6 行：上下文行与 +/- 一起算，第 7 行起才省略（旧实现只留 +/-，看不出改动落在哪段代码里）。</summary>
        [Fact]
        public void Diff_KeepsFirstSixLinesOfEveryHunk()
        {
            var sb = new StringBuilder();
            for (int f = 0; f < 4; f++)
            {
                sb.AppendLine($"diff --git a/f{f}.cs b/f{f}.cs");
                sb.AppendLine($"--- a/f{f}.cs");
                sb.AppendLine($"+++ b/f{f}.cs");
                for (int h = 0; h < 3; h++)
                {
                    sb.AppendLine($"@@ -{h * 20 + 1},20 +{h * 20 + 1},20 @@");
                    for (int j = 0; j < 20; j++)
                        sb.AppendLine($" context f{f} h{h} line {j}");
                    sb.AppendLine("+added tail");
                }
            }

            string c = TypeCompressor.Compress(sb.ToString());

            Assert.NotNull(c);
            // hunk 头与文件头都在
            Assert.Contains("@@ -1,20 +1,20 @@", c);
            Assert.Contains("--- a/f0.cs", c);
            Assert.Contains("+++ b/f0.cs", c);
            // 每个 hunk 的前 6 行原样保留（第 7 行起省略），后续 hunk 同口径
            Assert.Contains(" context f0 h0 line 0", c);
            Assert.Contains(" context f0 h0 line 5", c);
            Assert.DoesNotContain(" context f0 h0 line 6", c);
            Assert.Contains(" context f0 h1 line 5", c);
            Assert.DoesNotContain(" context f0 h1 line 6", c);
            // 行数配额包含上下文行，末尾的增删行不再另算
            Assert.DoesNotContain("+added tail", c);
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
        public async Task ExplicitOffset_LargeFile_ReturnsRequestedRange()
        {
            string root = Root();
            await File.WriteAllLinesAsync(Path.Combine(root, "big.txt"),
                Enumerable.Range(1, 1000).Select(i => $"line {i}"));
            var tool = new ReadFileTool(new WorkspaceScope(root), boost: true);

            // offset 走字符串（模型常这样传）：续读必须按段返回，不能被骨架顶掉
            var result = await tool.ExecuteAsync(Args(("path", "big.txt"), ("offset", "529"), ("limit", "5")), default);

            Assert.True(result.Ok);
            Assert.DoesNotContain("骨架", result.Data);
            Assert.Contains("529: line 529", result.Data);
            Assert.Contains("533: line 533", result.Data);
            Assert.DoesNotContain("534: line 534", result.Data);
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

    /// <summary>
    /// 阶段 1b：大输出收编（全文落盘 + 首尾/错误行 + 缓存路径），小输出不动，开关关时不算 Applied。
    /// </summary>
    public class OutputCompressHookTests
    {
        private static string Root()
        {
            string root = Path.Combine(Path.GetTempPath(), "openloop-hook-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            return root;
        }

        private static string BigText()
            => string.Join("\n", Enumerable.Range(0, 400)
                .Select(i => $"line {i} {new string('y', 40)}")) + "\nERROR boom\n";

        [Fact]
        public async Task LargeOutput_CollectedWithCachePath()
        {
            string root = Root();
            var hook = new OutputCompressHook(root, "ses-test", enabled: true);
            string replaced = await hook.AfterAsync(
                new ToolHookCall { Tool = "Shell" }, AgentToolResult.Success(BigText()), default);

            Assert.NotNull(replaced);
            Assert.Contains("已收编", replaced);
            Assert.Contains("ERROR boom", replaced);
            Assert.DoesNotContain("line 200", replaced);

            var match = System.Text.RegularExpressions.Regex.Match(replaced, @"存 (.+?\.txt)）");
            Assert.True(match.Success);
            string cached = await File.ReadAllTextAsync(match.Groups[1].Value);
            Assert.Contains("line 200", cached);
        }

        [Fact]
        public async Task SmallOutput_Untouched()
        {
            var hook = new OutputCompressHook(Root(), "ses-test", enabled: true);
            string replaced = await hook.AfterAsync(
                new ToolHookCall { Tool = "Shell" }, AgentToolResult.Success("short"), default);
            Assert.Null(replaced);
        }

        [Fact]
        public async Task Disabled_DoesNotReplace()
        {
            string root = Root();
            var hook = new OutputCompressHook(root, "ses-test", enabled: false);
            string replaced = await hook.AfterAsync(
                new ToolHookCall { Tool = "Shell" }, AgentToolResult.Success(BigText()), default);
            Assert.Null(replaced);
            // 开关关也记探针：Applied=false（理论节省），供设置页对比
            string log = await File.ReadAllTextAsync(TokenSavingStats.LogPath(root));
            Assert.Contains("\"Applied\":false", log);
        }
    }

    /// <summary>阶段 0：内存缓存命中的键含 mtime/size，文件变了就换键。</summary>
    public class FileCacheStoreTests
    {
        [Fact]
        public void Key_ChangesWhenMtimeOrSizeChanges()
        {
            string a = FileCacheStore.Key(@"C:\ws", @"C:\ws\a.txt", 10, new DateTime(2026, 1, 1));
            string b = FileCacheStore.Key(@"C:\ws", @"C:\ws\a.txt", 10, new DateTime(2026, 1, 2));
            string c = FileCacheStore.Key(@"C:\ws", @"C:\ws\a.txt", 11, new DateTime(2026, 1, 1));
            Assert.NotEqual(a, b);
            Assert.NotEqual(a, c);

            FileCacheStore.Put(a, ["x"], true, "utf-8", 4);
            Assert.True(FileCacheStore.TryGet(a, out var lines, out bool isUtf8, out _));
            Assert.Equal("x", lines[0]);
            Assert.True(isUtf8);
            Assert.False(FileCacheStore.TryGet(b, out _, out _, out _));
        }
    }
}
