using System.Text;

namespace OpenLoop.Service.Shell
{
    /// <summary>
    /// Bot 启动脚本的生成（纯函数，便于单测）：按平台出 cmd 或 sh，不写死安装根。
    ///
    /// 探测顺序（脚本里按序试，第一条命中就用）：
    /// 1. 同目录有 OpenLoop.exe → 便携包形态（整目录拷走就能跑）；
    /// 2. `.openloop/install-root.txt` → 共享安装，由 --bot-init 写入；
    /// 3. 环境变量 OPENLOOP_HOME；
    /// 都没有就报错退出（不猜）。
    /// </summary>
    public static class BotLauncher
    {
        public const string WindowsName = "start-bot.cmd";
        public const string UnixName = "start-bot.sh";

        /// <summary>该平台的脚本文件名。</summary>
        public static string FileNameFor(bool windows) => windows ? WindowsName : UnixName;

        /// <summary>该平台的脚本内容。</summary>
        public static string ContentFor(bool windows) => windows ? WindowsScript() : UnixScript();

        /// <summary>便携包形态的壳文件名（与 VersionStore 同口径）。</summary>
        public static string ShellExeFor(bool windows) => windows ? "OpenLoop.exe" : "OpenLoop";

        private static string WindowsScript() =>
            "@echo off\r\n" +
            "rem 由 OpenLoop -BotMode --bot-init 生成；手工改也没问题。\r\n" +
            "rem 探测顺序：便携包（同目录 exe）→ .openloop\\install-root.txt → OPENLOOP_HOME\r\n" +
            "setlocal\r\n" +
            "set \"HERE=%~dp0\"\r\n" +
            "set \"LOOP=\"\r\n" +
            "if exist \"%HERE%OpenLoop.exe\" set \"LOOP=%HERE%OpenLoop.exe\"\r\n" +
            "if not defined LOOP if exist \"%HERE%.openloop\\install-root.txt\" (\r\n" +
            "  for /f \"usebackq delims=\" %%i in (\"%HERE%.openloop\\install-root.txt\") do (\r\n" +
            "    if exist \"%%i\\OpenLoop.exe\" set \"LOOP=%%i\\OpenLoop.exe\"\r\n" +
            "  )\r\n" +
            ")\r\n" +
            "if not defined LOOP if defined OPENLOOP_HOME if exist \"%OPENLOOP_HOME%\\OpenLoop.exe\" set \"LOOP=%OPENLOOP_HOME%\\OpenLoop.exe\"\r\n" +
            "if not defined LOOP (\r\n" +
            "  echo 找不到 OpenLoop.exe：把 OpenLoop.exe 与 backends\\ 放进本目录，\r\n" +
            "  echo 或设置 OPENLOOP_HOME，或重跑一次 -BotMode --bot-init 生成 install-root.txt\r\n" +
            "  pause\r\n" +
            "  exit /b 1\r\n" +
            ")\r\n" +
            "start \"\" \"%LOOP%\" -BotMode --workspace \"%HERE%.\"\r\n";

        private static string UnixScript() =>
            "#!/bin/sh\n" +
            "# 由 OpenLoop -BotMode --bot-init 生成；手工改也没问题。\n" +
            "# 探测顺序：便携包（同目录 exe）→ .openloop/install-root.txt → OPENLOOP_HOME\n" +
            "HERE=$(CDPATH= cd -- \"$(dirname -- \"$0\")\" && pwd)\n" +
            "LOOP=\"\"\n" +
            "[ -x \"$HERE/OpenLoop\" ] && LOOP=\"$HERE/OpenLoop\"\n" +
            "if [ -z \"$LOOP\" ] && [ -f \"$HERE/.openloop/install-root.txt\" ]; then\n" +
            "  root=$(head -n 1 \"$HERE/.openloop/install-root.txt\")\n" +
            "  [ -n \"$root\" ] && [ -x \"$root/OpenLoop\" ] && LOOP=\"$root/OpenLoop\"\n" +
            "fi\n" +
            "if [ -z \"$LOOP\" ] && [ -n \"$OPENLOOP_HOME\" ] && [ -x \"$OPENLOOP_HOME/OpenLoop\" ]; then\n" +
            "  LOOP=\"$OPENLOOP_HOME/OpenLoop\"\n" +
            "fi\n" +
            "if [ -z \"$LOOP\" ]; then\n" +
            "  echo \"找不到 OpenLoop：把 OpenLoop 与 backends/ 放进本目录，或设置 OPENLOOP_HOME，或重跑一次 -BotMode --bot-init\" >&2\n" +
            "  exit 1\n" +
            "fi\n" +
            "exec \"$LOOP\" -BotMode --workspace \"$HERE\"\n";

        /// <summary>写脚本（已存在且非 force 则跳过）；返回实际写入的路径，跳过返回 null。</summary>
        public static string WriteIfMissing(string workspace, bool windows, bool force = false)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return null;
            string path = Path.Combine(workspace, FileNameFor(windows));
            if (File.Exists(path) && !force) return null;

            File.WriteAllText(path, ContentFor(windows),
                new UTF8Encoding(false));
            // 可执行位：Unix 下脚本必须 +x 才能双击/直接跑
            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetUnixFileMode(path,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
                catch
                {
                    // 文件系统不支持：忽略（用户可自行 chmod）
                }
            }
            return path;
        }
    }
}
