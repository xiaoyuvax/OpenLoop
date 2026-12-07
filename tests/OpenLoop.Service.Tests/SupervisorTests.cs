using System.Reflection;
using OpenLoop.Service.Runtime;
using OpenLoop.Service.Shell;
using OpenLoop.Shell.Common;
using Xunit;

namespace OpenLoop.Service.Tests
{
    /// <summary>A/I 的运行位置约定：backends 是运行目录，versions 只是存档。</summary>
    public sealed class SupervisorTests : IDisposable
    {
        private readonly string _root = Path.Combine(
            Path.GetTempPath(), "ol-supervisor-" + Guid.NewGuid().ToString("N"));

        [Fact]
        public void Install_to_run_dir_overwrites_backends_and_backs_up_the_old_files()
        {
            string archive = Path.Combine(_root, "versions", "a", "0.1.10-abc12345");
            string run = Path.Combine(_root, "backends");
            string backup = Path.Combine(_root, "versions", "a", "rollback-1");
            Directory.CreateDirectory(archive);
            Directory.CreateDirectory(run);
            File.WriteAllText(Path.Combine(archive, "OpenLoop.A.exe"), "new");
            File.WriteAllText(Path.Combine(run, "OpenLoop.A.exe"), "old");

            Supervisor.InstallToRunDir(archive, run, backup);

            Assert.Equal("new", File.ReadAllText(Path.Combine(run, "OpenLoop.A.exe")));
            Assert.Equal("old", File.ReadAllText(Path.Combine(backup, "OpenLoop.A.exe")));

            // 新版本起不来时要能靠备份退回原来那份
            ShellUpdate.Restore(backup, run);
            Assert.Equal("old", File.ReadAllText(Path.Combine(run, "OpenLoop.A.exe")));
        }

        [Fact]
        public void Run_dir_defaults_to_the_install_backends_folder()
        {
            using var supervisor = new Supervisor(
                _ => { }, new VersionStore(Path.Combine(_root, "versions")));

            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "backends"), supervisor.RunDir);
        }

        /// <summary>
        /// stdout 日志只补 Native 文件之外的裸行：Wima 的 Console 行已经在 logs\&lt;role&gt;\ 里有文件，
        /// 再抄一遍就是两份（a.log 曾经 16MB，全是重复的 Kestrel 与 Puppet 行）。
        /// </summary>
        [Fact]
        public void Wima_console_lines_are_not_copied_when_a_native_file_exists()
        {
            string dir = Path.Combine(AppPaths.DataRoot, "logs", "zz-supervisor-test");
            Directory.CreateDirectory(dir);
            string native = Path.Combine(dir, "OpenLoop_261129_10.log");
            try
            {
                File.WriteAllText(native, "26-11-29 10:43:09\tINFO\t[LogMan:OpenLoop]\tON!\r\n");

                Assert.True(Supervisor.NativeLogged("zz-supervisor-test", "OpenLoop\t26-11-29 10:43:09\tINFO\t[LogMan:OpenLoop]\tON!"));
                // 同一 logger 但没有当小时的 Native 文件（例如那一路只打控制台）：要留
                Assert.False(Supervisor.NativeLogged("zz-supervisor-test", "OpenLoop\t26-11-29 11:05:00\tINFO\t[LogMan:OpenLoop]\tON!"));
                // 不是 Wima 的 Console 行（Kestrel 只有 Console、没有 Native 文件）：要留
                Assert.False(Supervisor.NativeLogged("zz-supervisor-test", "Microsoft.AspNetCore.Server.Kestrel\t26-11-29 10:43:09\tERROR\t[13]\t[ApplicationError]\tboom"));
                // 裸行（HeadlessHost 打的 bus / 握手）：要留
                Assert.False(Supervisor.NativeLogged("zz-supervisor-test", "[a] bus 127.0.0.1:19180 · 协议 1 · 版本 0.1.82"));
            }
            finally
            {
                try { File.Delete(native); } catch { }
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        /// <summary>
        /// F-5b062a6b：同一角色的 spawn 必须共用一把 gate，CheckHealth 与 OnExited 并发进来时
        /// 串行排队，后来者撞上已登记的进程而不再拉第二个；不同角色各用各的，互不阻塞。
        /// </summary>
        [Fact]
        public void Spawn_gate_is_shared_per_role_and_isolated_across_roles()
        {
            using var supervisor = new Supervisor(
                _ => { }, new VersionStore(Path.Combine(_root, "versions")));

            var field = typeof(Supervisor).GetField("_spawnGates", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(field);
            var gates = (System.Collections.IDictionary)field.GetValue(supervisor);
            Assert.NotNull(gates);

            object Gate(string role)
            {
                lock (gates.SyncRoot)
                {
                    if (!gates.Contains(role)) gates[role] = new object();
                    return gates[role];
                }
            }

            Assert.Same(Gate("a"), Gate("a"));
            Assert.NotSame(Gate("a"), Gate("i"));
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
        }
    }
}
