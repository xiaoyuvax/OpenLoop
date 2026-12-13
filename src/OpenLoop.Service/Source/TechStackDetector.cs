using System.Text;

namespace OpenLoop.Service.Source
{
    /// <summary>识别到的技术栈：标签 + 构建/测试命令模板（可能为空，留给 agent 填）。</summary>
    public sealed record TechStack(string Label, string Build, string Test)
    {
        public override string ToString() => Label;
    }

    /// <summary>
    /// `/init` 用的技术栈探测：只看工作区根一层 + 一层子目录的信号文件，不做全树扫描
    /// （全树慢且会命中 node_modules / bin 里的假信号）。纯文件存在判断，不联网、不跑命令。
    /// 识别不到返回空列表——调用方写「未识别技术栈」，不乱猜。
    /// </summary>
    public static class TechStackDetector
    {
        private static readonly string[] SkipDirs =
        [
            "node_modules", "bin", "obj", "target", "dist", "build", "vendor",
            ".git", ".vs", ".openloop", "__pycache__", ".venv", "venv"
        ];

        /// <summary>探测工作区技术栈；多栈并存（monorepo）时全部返回。</summary>
        public static IReadOnlyList<TechStack> Detect(string workspace)
        {
            var found = new List<TechStack>();
            if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace)) return found;

            var files = TopAndSecondLevel(workspace);
            var names = files.Select(Path.GetFileName).Where(n => !string.IsNullOrWhiteSpace(n))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var paths = files.ToHashSet(StringComparer.OrdinalIgnoreCase);

            // .NET：解决方案或工程文件
            string sln = names.FirstOrDefault(n =>
                n.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
                || n.EndsWith(".sln", StringComparison.OrdinalIgnoreCase));
            bool hasProj = names.Any(n => n.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase));
            if (sln != null || hasProj)
            {
                string entry = sln ?? names.First(n => n.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase));
                found.Add(new TechStack(
                    $".NET / C#（{entry}）",
                    $"dotnet build {entry}",
                    "dotnet test（按实际测试工程补路径）"));
            }

            if (names.Contains("package.json"))
            {
                string hint = paths.Any(p => Path.GetFileName(p).StartsWith("vite.config", StringComparison.OrdinalIgnoreCase))
                    ? "Vite"
                    : names.Contains("tsconfig.json") ? "TypeScript" : "Node.js";
                found.Add(new TechStack(
                    $"Node.js / {hint}",
                    "npm run build（按 package.json 的 scripts 核对）",
                    "npm test（按 package.json 的 scripts 核对）"));
            }

            bool python = names.Contains("pyproject.toml") || names.Contains("requirements.txt")
                || names.Contains("setup.py");
            if (python)
            {
                string label = names.Contains("pyproject.toml") ? "Python（pyproject.toml）" : "Python";
                found.Add(new TechStack(label, "按项目约定（pip / poetry / uv）", "pytest（按项目约定）"));
            }

            if (names.Contains("Cargo.toml")) found.Add(new TechStack("Rust（Cargo.toml）", "cargo build", "cargo test"));
            if (names.Contains("go.mod")) found.Add(new TechStack("Go（go.mod）", "go build ./...", "go test ./..."));
            if (names.Contains("pom.xml")) found.Add(new TechStack("Java / Maven（pom.xml）", "mvn package", "mvn test"));
            else if (names.Any(n => n.StartsWith("build.gradle", StringComparison.OrdinalIgnoreCase)))
                found.Add(new TechStack("Java / Kotlin（Gradle）", "gradle build", "gradle test"));
            if (names.Contains("CMakeLists.txt")) found.Add(new TechStack("C / C++（CMake）", "cmake --build .", "ctest"));
            else if (names.Contains("Makefile")) found.Add(new TechStack("C / C++（Make）", "make", "make check（按实际目标）"));

            return found;
        }

        /// <summary>渲染 `AGENTS.md` 的「项目环境」小节（/init 写入，可手工改）。</summary>
        public static string RenderEnvironmentSection(IReadOnlyList<TechStack> stacks, EnvironmentFacts facts)
        {
            var sb = new StringBuilder();
            sb.Append("## 项目环境（/init 生成，可手工改）\r\n");
            if (stacks is { Count: > 0 })
            {
                sb.Append("- 技术栈：").Append(string.Join(" / ", stacks.Select(s => s.Label))).Append("\r\n");
                var build = stacks.Select(s => s.Build).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
                var test = stacks.Select(s => s.Test).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().ToList();
                if (build.Count > 0) sb.Append("- 构建：").Append(string.Join("；", build)).Append("\r\n");
                if (test.Count > 0) sb.Append("- 测试：").Append(string.Join("；", test)).Append("\r\n");
            }
            else
            {
                sb.Append("- 技术栈：未识别技术栈（请手工补充）\r\n");
                sb.Append("- 构建：待填\r\n");
                sb.Append("- 测试：待填\r\n");
            }

            if (facts != null)
            {
                var env = new List<string>
                {
                    facts.GitAvailable ? "git 可用" : "缺 git",
                    facts.DotnetAvailable ? "dotnet 可用" : "缺 dotnet SDK"
                };
                sb.Append("- 环境：").Append(string.Join(" / ", env)).Append("\r\n");
            }
            return sb.ToString();
        }

        /// <summary>根一层 + 每子目录一层的文件路径（跳过 bin/obj/node_modules 这类噪声目录）。</summary>
        private static List<string> TopAndSecondLevel(string workspace)
        {
            var files = new List<string>();
            try
            {
                files.AddRange(Directory.EnumerateFiles(workspace));
                foreach (string dir in Directory.EnumerateDirectories(workspace))
                {
                    string leaf = Path.GetFileName(dir);
                    if (SkipDirs.Any(s => string.Equals(s, leaf, StringComparison.OrdinalIgnoreCase))) continue;
                    try
                    {
                        files.AddRange(Directory.EnumerateFiles(dir));
                    }
                    catch
                    {
                        // 无权访问的目录跳过：探测是尽力而为
                    }
                }
            }
            catch
            {
                // 工作区读不了就当作未识别
            }
            return files;
        }
    }
}
