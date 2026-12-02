namespace OpenLoop.Service.OpenUI
{
    /// <summary>
    /// TCF 预览页资产（<c>src/TCF/runtime</c>：viewer.html / viewer.js / viewer.css）的发布：
    /// 迭代末尾与 openui 技能同步一起拷进 <c>%APPDATA%\OpenLoop\tcf\runtime</c>。
    /// 壳的预览页从那里加载（<c>AppPaths.TcfRuntimeDir</c>），不从仓库读。
    /// </summary>
    public static class TcfPaths
    {
        /// <summary>覆盖同名文件，不删目标里多出来的文件（与 <see cref="LoopAppPaths.SyncSkill"/> 同口径）。</summary>
        public static int SyncRuntime(string sourceDir, string targetDir, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
            {
                error = "TCF 资产目录不存在：" + sourceDir;
                return 0;
            }
            if (!File.Exists(Path.Combine(sourceDir, "viewer.html")))
            {
                error = "TCF 资产目录里没有 viewer.html：" + sourceDir;
                return 0;
            }

            int copied = 0;
            try
            {
                foreach (string file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
                {
                    string dest = Path.Combine(targetDir, Path.GetRelativePath(sourceDir, file));
                    string parent = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    File.Copy(file, dest, overwrite: true);
                    copied++;
                }
            }
            catch (Exception ex)
            {
                error = "同步 TCF 资产失败：" + ex.Message;
            }
            return copied;
        }
    }
}
