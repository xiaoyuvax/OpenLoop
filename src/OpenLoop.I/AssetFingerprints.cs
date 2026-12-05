using System.Security.Cryptography;
using System.Text;

namespace OpenLoop.I
{
    /// <summary>
    /// 可迭代资产（openui 技能、Web 壳 wwwroot、TCF 预览）的内容指纹算法。
    /// 目录指纹：文件按相对路径（'/' 分隔）Ordinal 排序，拼「相对路径\n文件 SHA256 小写 hex\n」，
    /// 再对整个字符串取 SHA256 的小写 hex。只看内容与路径，不看时间戳。
    /// 与 <c>OpenLoop.I.csproj</c> 里的 VerifyAssetTask 内联任务逐行等价，改一处要同步改另一处。
    /// </summary>
    internal static class AssetFingerprints
    {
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

        internal static string Hex(byte[] bytes)
            => BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }
}
