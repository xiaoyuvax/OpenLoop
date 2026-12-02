using System.Security.Cryptography;
using System.Text;

namespace OpenLoop.App
{
    /// <summary>
    /// TCF 预览资产（<c>src/TCF/runtime</c>：viewer.html / viewer.js / viewer.css 等）的内容指纹。
    ///
    /// 为什么要它：这套资产不是版本节点、也没有 &lt;Version&gt; 文件，改它不会让任何二进制升版，
    /// 版本图会把所有部件判成「不变」，迭代窗口直接不让跑——新预览就永远发不出去。
    /// 把指纹放进壳源码后，改 TCF 资产就必须同步改这里的 <see cref="Hash"/>，
    /// 壳的内容指纹（<c>VersionScan</c> 只扫 <c>src/OpenLoop.App</c>）随之变化 → 壳 patch 升版 →
    /// 迭代末尾把 <c>src/TCF/runtime</c> 同步进 <c>%APPDATA%\OpenLoop\tcf\runtime</c>（<c>TcfPaths.SyncRuntime</c>）。
    ///
    /// 漏改改不了：<c>OpenLoop.App.csproj</c> 的 <c>VerifyTcfAssetsGate</c> 目标用同一套算法核对，
    /// 不一致直接编译失败，并在错误里给出算出来的新值（复制过来替换 <see cref="Hash"/> 即可）。
    /// 那处内联任务与本文件是同一算法的镜像，与 <see cref="OpenUiAssets.Compute"/> 逐行等价。
    /// </summary>
    internal static class TcfAssets
    {
        /// <summary>
        /// <c>src/TCF/runtime</c> 整个目录的指纹，见 <see cref="Compute"/>。
        /// 改了该目录里任何文件（含新增/删除）都要重算并替换这个值。
        /// </summary>
        public const string Hash = "d457c46a2b72d1aa9de0632143ab8f3ac5a5895ae9c484da9d32523f9360082e";

        /// <summary>
        /// 目录指纹：文件按相对路径（'/' 分隔）Ordinal 排序，拼「相对路径\n文件 SHA256 小写 hex\n」，
        /// 再对整个字符串取 SHA256 的小写 hex。只看内容与路径，不看时间戳。
        /// </summary>
        public static string Compute(string root)
        {
            var sha = SHA256.Create();
            var text = new StringBuilder();
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                         .Select(full => new
                         {
                             Full = full,
                             Rel = Path.GetRelativePath(root, full).Replace('\\', '/')
                         })
                         .OrderBy(f => f.Rel, StringComparer.Ordinal))
            {
                text.Append(file.Rel).Append('\n')
                    .Append(Hex(sha.ComputeHash(File.ReadAllBytes(file.Full))))
                    .Append('\n');
            }
            return Hex(sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString())));
        }

        private static string Hex(byte[] bytes)
            => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }
}
