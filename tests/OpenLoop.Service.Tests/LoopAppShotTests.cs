using OpenLoop.Assets;
using OpenLoop.Service.OpenUI;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>
    /// LoopApp 截图：壳回的是 PuppetArtifact（base64 在 result.Data.Content 里），
    /// 必须落成文件并只回路径——走文本回执会被 4000 字符截断成打不开的碎片（F-df5c803c）。
    /// </summary>
    public sealed class LoopAppShotTests
    {
        private static string NewDir()
        {
            string dir = Path.Combine(Path.GetTempPath(), "openloop-shot-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Fact]
        public void Artifact_is_written_to_the_workspace_and_path_returned()
        {
            string dir = NewDir();
            try
            {
                byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
                string raw = "{\"ok\":true,\"result\":{\"Ok\":true,\"Message\":\"已截图\",\"Data\":"
                    + "{\"FileName\":\"loopapp-s.png\",\"ContentType\":\"image/png\",\"Content\":\""
                    + Convert.ToBase64String(png) + "\"}}}";

                string result = ShellLoopAppHost.SaveArtifact(raw, dir);

                Assert.StartsWith("已截图：", result);
                string path = result["已截图：".Length..];
                Assert.StartsWith(dir, path, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(png, File.ReadAllBytes(path));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void Truncated_artifact_is_reported_as_failure_not_success()
        {
            // 截断/解析不出来时绝不能回「已截图」：那正是这条 finding 的原始症状
            string dir = NewDir();
            try
            {
                string raw = """{"ok":true,"result":{"Ok":true,"Message":"已截图","Data":{"Content":"iVBORw0KG…"}}}""";
                Assert.StartsWith("截图失败：", ShellLoopAppHost.SaveArtifact(raw, dir));
                Assert.StartsWith("截图失败：", ShellLoopAppHost.SaveArtifact("", dir));
                Assert.False(Directory.EnumerateFiles(dir).Any(), "失败时不该留下半截文件");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
