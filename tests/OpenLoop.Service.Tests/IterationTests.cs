using OpenLoop.Service.Loop;
using OpenLoop.Service.Source;
using System.Text;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>迭代轮次的纯函数部分（目录命名、日志裁剪、只换壳的计划与 promote 口径）。</summary>
    public class IterationTests
    {
        private static readonly List<RolePlan> Plan =
        [
            new("shell", "壳", "0.2.0", "0.2.1", true, ""),
            new("a", "Worker", "0.2.0", "0.2.1", true, ""),
            new("i", "Loop", "0.2.0", "0.2.1", true, ""),
            new("core", "Core", "0.2.0", "0.2.0", false, "")
        ];

        [Fact]
        public void ShellOnlyPlan_keeps_shell_and_clears_every_other_node()
        {
            var plan = IterationService.ShellOnlyPlan(Plan);

            Assert.True(plan.First(p => p.Role == "shell").Update);
            Assert.All(plan.Where(p => p.Role != "shell"), p => Assert.False(p.Update));
            // 版本号照旧带出去：报告头还要用它
            Assert.Equal("0.2.1", plan.First(p => p.Role == "shell").Target);
            Assert.Equal(4, plan.Count);
        }

        [Fact]
        public void ShellOnlyPlan_does_not_touch_the_original_list()
        {
            IterationService.ShellOnlyPlan(Plan);

            Assert.All(Plan.Where(p => p.Role is "a" or "i"), p => Assert.True(p.Update));
        }

        [Fact]
        public void SkipPromote_keeps_the_old_baseline_for_untouched_nodes()
        {
            // 壳永远跳过（换版由壳自己异步执行、I 无法确认结果，见 IterationService.SkipPromote 的注释），
            // 所以全量一轮也返回 ["shell"]，不再返回空数组。
            Assert.Equal(["shell"], IterationService.SkipPromote(includeShell: true, shellOnly: false, Plan));
            Assert.Equal(["shell"], IterationService.SkipPromote(includeShell: false, shellOnly: false, Plan));
            Assert.Equal(["a", "i", "core"], IterationService.SkipPromote(includeShell: true, shellOnly: true, Plan));
        }

        [Fact]
        public void VersionDirName_uses_version_and_sha8()
            => Assert.Equal("0.2.0-01234567", Iteration.VersionDirName("0.2.0", "0123456789abcdef"));

        [Fact]
        public void VersionDirName_falls_back_when_version_is_unusable()
            => Assert.Equal("adhoc-01234567", Iteration.VersionDirName(" ", "0123456789abcdef"));

        [Fact]
        public void Tail_keeps_last_lines_and_skips_blanks()
            => Assert.Equal("b | c", Iteration.Tail("a\n\nb\nc\n", 2));

        [Fact]
        public void ParseStepLine_keeps_multiword_action_name_so_role_stays_out_of_detail()
        {
            var publish = IterationService.ParseStepLine("OK publish a C:\\versions\\a\\0.1.166");
            Assert.Equal("publish a", publish.Name);
            Assert.Equal("C:\\versions\\a\\0.1.166", publish.Detail);

            var stage = IterationService.ParseStepLine("OK stage i 200");
            Assert.Equal("stage i", stage.Name);
            Assert.Equal("200", stage.Detail);

            var update = IterationService.ParseStepLine("OK update i 已登记并重启 I（pid=1）");
            Assert.Equal("update i", update.Name);
            Assert.Equal("已登记并重启 I（pid=1）", update.Detail);

            var plain = IterationService.ParseStepLine("OK build 0 错误");
            Assert.Equal("build", plain.Name);
            Assert.Equal("0 错误", plain.Detail);
        }

        [Fact]
        public void ProbeMode_reads_runtimeconfig_embedded_in_single_file_exe()
        {
            // 单文件发布的 runtimeconfig.json 嵌在 exe 里，磁盘上没有散装文件；
            // 不能因为找不到散装文件就判成 AOT（否则框架依赖迭代被记成 aot，「关于」窗口显示错）。
            string root = Path.Combine(Path.GetTempPath(), "ol-probe-" + Guid.NewGuid().ToString("N"));
            try
            {
                string dir = Path.Combine(root, "framework");
                Directory.CreateDirectory(dir);
                string exe = OpenLoop.Service.Shell.VersionStore.ExePath(dir, "a");
                File.WriteAllBytes(exe, Pad(Encoding.UTF8.GetBytes(
                    "{\"runtimeOptions\":{\"tfm\":\"net10.0\",\"frameworks\":[{\"name\":\"Microsoft.NETCore.App\"}]}}")));
                Assert.Equal(Iteration.FrameworkMode, Iteration.ProbeMode(dir, "a"));

                string self = Path.Combine(root, "selfcontained");
                Directory.CreateDirectory(self);
                string selfExe = OpenLoop.Service.Shell.VersionStore.ExePath(self, "a");
                File.WriteAllBytes(selfExe, Pad(Encoding.UTF8.GetBytes(
                    "{\"runtimeOptions\":{\"includedFrameworks\":[{\"name\":\"Microsoft.NETCore.App\"}]}}")));
                Assert.Equal(Iteration.SelfContainedMode, Iteration.ProbeMode(self, "a"));

                // 没有 runtimeconfig 段、体积够大才是原生 AOT
                string aot = Path.Combine(root, "aot");
                Directory.CreateDirectory(aot);
                string aotExe = OpenLoop.Service.Shell.VersionStore.ExePath(aot, "a");
                File.WriteAllBytes(aotExe, Pad(Encoding.UTF8.GetBytes("native")));
                Assert.Equal(Iteration.AotMode, Iteration.ProbeMode(aot, "a"));
            }
            finally
            {
                try { Directory.Delete(root, true); } catch { }
            }
        }

        private static byte[] Pad(byte[] payload)
        {
            byte[] data = new byte[2 * 1024 * 1024];
            Buffer.BlockCopy(payload, 0, data, 1024, payload.Length);
            return data;
        }
    }
}
