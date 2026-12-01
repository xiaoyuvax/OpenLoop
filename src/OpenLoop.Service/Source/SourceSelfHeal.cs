using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenLoop.Service.Source
{
    /// <summary>一次自愈盘点：报告路径 + 一句话结论；失败时带上原因。</summary>
    public sealed record SelfHealReport(string ReportPath, string Summary, int Missing, string Error = null);

    /// <summary>
    /// 「以当前二进制为参考自愈补源码」的执行侧（只报告，不改源码）。
    ///
    /// 步骤：先按 <see cref="SourceSync.CheckAsync"/> 判状态（内部已 git fetch，上游有更新会标出来）→
    /// 只在源码确实落后时才用 ilspycmd 列出运行中二进制里的类型 → 与源码树里声明的类型做差集 →
    /// 把缺的类型逐个反编译到 <c>.openloop/tmp/selfheal</c>，生成一份带体积与 token 估算的报告。
    ///
    /// 差集先在本地算完，只把清单与结论交给模型：整个反编译产物进上下文会把一轮撑爆。
    /// 反编译产物只是参考——先 git pull，确认上游确实没有这段代码再补。
    /// </summary>
    public static class SourceSelfHeal
    {
        public const int DefaultLimit = 20;

        private static readonly Regex TypeDeclaration = new(
            @"\b(?:class|struct|interface|enum|record)\s+(?:class\s+|struct\s+)?([A-Za-z_][A-Za-z0-9_]*)",
            RegexOptions.Compiled);

        private static readonly string[] ListedPrefixes = ["Class ", "Interface ", "Struct ", "Enum ", "Delegate "];

        private sealed record Target(string Label, string File, string BundleEntry);

        public static async Task<SelfHealReport> RunAsync(
            string workspace, int limit = DefaultLimit, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(workspace))
                return new(null, "", 0, "工作区为空：自愈报告要落在本会话工作区的 .openloop/tmp 下");

            int cap = limit > 0 ? limit : DefaultLimit;
            string dir = Path.Combine(workspace, ".openloop", "tmp", "selfheal");
            string reportPath = Path.Combine(dir, "selfheal-report.md");
            var text = new StringBuilder();

            SelfHealReport Finish(string summary, int missing = 0, string error = null)
            {
                text.AppendLine();
                text.AppendLine("> 反编译产物只是参考：先 `git pull` 更新源码，确认上游确实没有这段代码再补；不要整段贴回源码。");
                try
                {
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(reportPath, text.ToString(), new UTF8Encoding(false));
                }
                catch (Exception ex)
                {
                    error ??= "写报告失败：" + ex.Message;
                }
                return new(reportPath, summary, missing, error);
            }

            text.AppendLine("# 源码自愈报告（只报告，不改源码）");
            text.AppendLine();
            text.AppendLine("- 生成时间：" + DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            text.AppendLine("- 源码根：`" + SourceSync.SourceRoot + "`");

            SourceCheck check;
            try
            {
                // 内部会 git fetch：先看远端有没有更新的源码，再谈反编译
                check = await SourceSync.CheckAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                text.AppendLine("- 读取源码状态失败：" + ex.Message);
                return Finish("读取源码状态失败：" + ex.Message, 0, ex.Message);
            }

            text.AppendLine($"- 源码版本：{Show(check.SourceVersion)}；运行版本：{Show(check.RunningVersion)}（{check.State}）");
            text.AppendLine("- 状态说明：" + check.Detail);
            if (check.UpstreamNewer)
            {
                text.AppendLine();
                text.AppendLine("**上游有更新的源码：先 `git pull` 更新本地工作树，再跑一次本报告。**" +
                                "更新后多半就一致了，不要用反编译产物覆盖上游代码。");
            }

            if (check.State != SourceState.Older)
            {
                text.AppendLine();
                text.AppendLine("源码不落后于运行版本，不需要反编译补源码。");
                return Finish($"源码状态 {check.State}：不需要自愈");
            }

            string ilspy = FindIlspy();
            if (ilspy == null)
            {
                const string why = "找不到 ilspycmd：先 `dotnet tool install --global ilspycmd`，装好后重试";
                text.AppendLine();
                text.AppendLine(why);
                return Finish(why, 0, why);
            }

            var targets = FindTargets();
            if (targets.Count == 0)
            {
                const string why = "找不到运行中的二进制（backends\\OpenLoop.A.exe 或同目录的 OpenLoop.*.dll）";
                text.AppendLine();
                text.AppendLine(why);
                return Finish(why, 0, why);
            }

            var declared = ReadDeclaredTypes(SourceSync.SourceRoot, out int files);
            text.AppendLine($"- 源码已声明的类型：{declared.Count} 个（扫了 {files} 个 .cs 文件）");
            text.AppendLine($"- 参与比对的二进制：{string.Join("、", targets.Select(t => t.Label))}");
            text.AppendLine();

            var missingByTarget = new List<(Target Target, List<string> Missing)>();
            foreach (var target in targets)
            {
                var listed = await RunAsync(ilspy, BuildArgs(target, "-l", "csie"), ct).ConfigureAwait(false);
                if (!listed.Ok)
                {
                    missingByTarget.Add((target, []));
                    text.AppendLine($"- {target.Label}：列类型失败（{FirstLine(listed.Error)}）");
                    continue;
                }

                var types = ParseTypes(listed.Out);
                //shortcut: 只比类型名（不看成员签名）；同一个类缺了几个方法也查不出来。
                //要连成员一起补再上「范围 2」（自动修补已有文件），那属于代码迁移工具，先不做。
                var missing = types.Where(full => !declared.Contains(SimpleName(full))).ToList();
                missingByTarget.Add((target, missing));
                text.AppendLine($"- {target.Label}：{types.Count} 个类型，源码里缺 {missing.Count} 个");
            }

            int total = missingByTarget.Sum(m => m.Missing.Count);
            text.AppendLine();
            if (total == 0)
            {
                text.AppendLine("二进制里的类型源码里都有：版本号落后不是缺代码（多半是本地快照没更新）。");
                text.AppendLine("直接更新源码或按需升版本号即可，不要反编译覆盖。");
                return Finish("类型齐全：不是缺代码，先更新源码/升版本号");
            }

            text.AppendLine("## 源码缺失的类型");
            text.AppendLine();
            text.AppendLine("| 程序集 | 类型 | 反编译 |");
            text.AppendLine("| --- | --- | --- |");

            string codeDir = Path.Combine(dir, "code");
            int dumped = 0;
            long chars = 0;
            foreach (var (target, missing) in missingByTarget)
            {
                int shown = 0;
                foreach (string full in missing)
                {
                    string dumpedNote = "";
                    if (dumped < cap)
                    {
                        var code = await RunAsync(ilspy, BuildArgs(target, "-t", full), ct).ConfigureAwait(false);
                        if (code.Ok && !string.IsNullOrWhiteSpace(code.Out))
                        {
                            string file = Path.Combine(codeDir, target.Label, SafeFileName(full) + ".cs");
                            try
                            {
                                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                                File.WriteAllText(file, code.Out, new UTF8Encoding(false));
                                dumped++;
                                chars += code.Out.Length;
                                dumpedNote = "`" + Path.GetRelativePath(dir, file).Replace('\\', '/') + "`";
                            }
                            catch (Exception ex)
                            {
                                dumpedNote = "写文件失败：" + FirstLine(ex.Message);
                            }
                        }
                        else
                        {
                            dumpedNote = "失败：" + FirstLine(code.Error);
                        }
                    }

                    if (shown++ < 60) text.AppendLine($"| {target.Label} | `{full}` | {dumpedNote} |");
                }

                if (missing.Count > 60)
                    text.AppendLine($"| {target.Label} | …还有 {missing.Count - 60} 个（见程序集清单） | |");
            }

            if (total > cap)
                text.AppendLine($"\n只反编译了前 {cap} 个（limit 参数可调）；其余按类型名在报告里留档。");

            long tokens = chars / 3;
            text.AppendLine();
            text.AppendLine($"- 缺失类型合计：{total} 个");
            text.AppendLine($"- 已反编译：{dumped} 个，合计 {chars:N0} 字符（≈{tokens:N0} tokens，按 3 字符/token 粗估）");
            text.AppendLine($"- 反编译产物：`{codeDir}`");

            return Finish(
                $"报告：{reportPath}；{total} 个类型在二进制里有、源码里没有（已反编译 {dumped} 个，≈{tokens:N0} tokens）",
                total);
        }

        /// <summary>ilspycmd <c>-l</c> 的每行形如 <c>Class Namespace.Type</c>；取完整类型名。</summary>
        internal static IReadOnlyList<string> ParseTypes(string output)
        {
            var list = new List<string>();
            if (string.IsNullOrWhiteSpace(output)) return list;
            foreach (string raw in output.Split('\n'))
            {
                string line = raw.Trim();
                string prefix = ListedPrefixes.FirstOrDefault(p => line.StartsWith(p, StringComparison.Ordinal));
                if (prefix == null) continue;
                string full = line[prefix.Length..].Trim();
                if (full.Length == 0 || full.Contains('<') || full.Contains('>')) continue;   // 编译器生成
                list.Add(full);
            }
            return list;
        }

        /// <summary>源码里用的类型名（取最后一段，去掉泛型参数与嵌套前缀）。</summary>
        internal static string SimpleName(string fullName)
        {
            string text = (fullName ?? "").Trim();
            int plus = text.LastIndexOf('+');
            if (plus >= 0) text = text[(plus + 1)..];
            else text = text[(text.LastIndexOf('.') + 1)..];
            int tick = text.IndexOf('`');
            return tick >= 0 ? text[..tick] : text;
        }

        private static HashSet<string> ReadDeclaredTypes(string root, out int files)
        {
            var declared = new HashSet<string>(StringComparer.Ordinal);
            files = 0;
            string src = Path.Combine(root ?? "", "src");
            if (!Directory.Exists(src)) return declared;
            try
            {
                foreach (string file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
                {
                    files++;
                    foreach (Match match in TypeDeclaration.Matches(File.ReadAllText(file)))
                        declared.Add(match.Groups[1].Value);
                }
            }
            catch
            {
                // 读不动就按已读到的算：差集偏大只会多报，不会漏报
            }
            return declared;
        }

        /// <summary>运行中的二进制目录：先看本进程目录（I 就在 backends\ 里），再看安装根的 backends\。</summary>
        private static string BinariesDir()
        {
            foreach (string dir in new[] { AppContext.BaseDirectory, Path.Combine(SourceSync.InstallRoot, "backends") })
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    if (File.Exists(Path.Combine(dir, "OpenLoop.A.exe")) ||
                        File.Exists(Path.Combine(dir, "OpenLoop.Core.dll")))
                        return dir;
                }
                catch
                {
                    // 路径不合法就试下一个
                }
            }
            return null;
        }

        /// <summary>要比对的程序集：单文件发布走 <c>--bundle-entry</c>，散装布局直接用同目录的 dll。</summary>
        private static List<Target> FindTargets()
        {
            var list = new List<Target>();
            string dir = BinariesDir();
            if (dir == null) return list;

            void Add(string label, string exe, string entry)
            {
                string dll = Path.Combine(dir, entry);
                if (File.Exists(dll)) list.Add(new Target(label, dll, null));
                else if (File.Exists(exe)) list.Add(new Target(label, exe, entry));
            }

            string a = Path.Combine(dir, "OpenLoop.A.exe");
            string i = Path.Combine(dir, "OpenLoop.I.exe");
            Add("OpenLoop.A", a, "OpenLoop.A.dll");
            Add("OpenLoop.Core", a, "OpenLoop.Core.dll");
            Add("OpenLoop.Service", a, "OpenLoop.Service.dll");
            Add("OpenLoop.I", i, "OpenLoop.I.dll");
            return list;
        }

        private static List<string> BuildArgs(Target target, params string[] leading)
        {
            var args = new List<string>(leading) { "--disable-updatecheck" };
            if (!string.IsNullOrEmpty(target.BundleEntry))
            {
                args.Add("--bundle-entry");
                args.Add(target.BundleEntry);
            }
            args.Add(target.File);
            return args;
        }

        private static string FindIlspy()
        {
            foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                foreach (string name in new[] { "ilspycmd.exe", "ilspycmd.cmd", "ilspycmd.bat", "ilspycmd" })
                {
                    try
                    {
                        string full = Path.Combine(dir.Trim(), name);
                        if (File.Exists(full)) return full;
                    }
                    catch
                    {
                        // PATH 里有非法条目就跳过
                    }
                }
            }
            return null;
        }

        private static async Task<(bool Ok, string Out, string Error)> RunAsync(
            string exe, IReadOnlyList<string> args, CancellationToken ct)
        {
            bool viaCmd = OperatingSystem.IsWindows()
                          && (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                              || exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase));
            var info = new ProcessStartInfo(viaCmd ? "cmd.exe" : exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            if (viaCmd)
            {
                info.ArgumentList.Add("/c");
                info.ArgumentList.Add(exe);
            }
            foreach (string arg in args) info.ArgumentList.Add(arg);

            using var process = new Process { StartInfo = info };
            try
            {
                if (!process.Start()) return (false, "", "ilspycmd 启动失败");
            }
            catch (Exception ex)
            {
                return (false, "", ex.Message);
            }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(90));
            Task<string> stdout = process.StandardOutput.ReadToEndAsync(cts.Token);
            Task<string> stderr = process.StandardError.ReadToEndAsync(cts.Token);
            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(true); } catch { }
                if (ct.IsCancellationRequested) throw;
                return (false, "", "ilspycmd 超时");
            }
            return (process.ExitCode == 0, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
        }

        private static string SafeFileName(string typeName)
        {
            var sb = new StringBuilder(typeName.Length);
            foreach (char c in typeName)
                sb.Append(char.IsLetterOrDigit(c) || c is '.' or '_' or '-' ? c : '_');
            return sb.ToString();
        }

        private static string FirstLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "";
            string line = text.Split('\n', 2)[0].Trim();
            return line.Length > 200 ? line[..200] : line;
        }

        private static string Show(string value) => string.IsNullOrWhiteSpace(value) ? "未知" : value;
    }
}
