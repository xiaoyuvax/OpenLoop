using System;
using System.IO;
using System.Text;

namespace OpenLoop.Core.Tools
{
    /// <summary>
    /// 收编的大工具输出落盘（.openloop/tmp/cache/&lt;会话&gt;/&lt;n&gt;.txt）。
    /// 这是「还原的载体」：Shell/Grep/WebFetch 大输出存档后，模型用 ReadFile 按路径 + offset 取片段。
    /// 只由内建 OutputCompressHook 显式写盘（它是写入口）；只读方法不在这里建目录。
    /// </summary>
    public static class ToolOutputStore
    {
        /// <summary>收编阈值默认值：4096 字节（context-mode 同款，8.9-60KB 输出回填 152-190 字符且答案正确）。</summary>
        public const int DefaultCollectBytes = 4096;

        public static string SessionCacheDir(string workspaceRoot, string sessionId)
        {
            string safe = string.IsNullOrWhiteSpace(sessionId) ? "sess" : Sanitize(sessionId);
            return Path.Combine(workspaceRoot ?? "", ".openloop", "tmp", "cache", safe);
        }

        /// <summary>完整输出写入收编目录，返回落盘文件的绝对路径；失败返回 null（收编是可选增强，不许拖垮会话）。</summary>
        public static string Save(string workspaceRoot, string sessionId, string text)
        {
            try
            {
                string dir = SessionCacheDir(workspaceRoot, sessionId);
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, "out-" + DateTime.Now.ToString("HHmmssfff") + ".txt");
                File.WriteAllText(file, text ?? "", new UTF8Encoding(false));
                return file;
            }
            catch
            {
                return null;
            }
        }

        private static string Sanitize(string id)
        {
            var sb = new StringBuilder(id.Length);
            foreach (char c in id)
                sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
            return sb.Length == 0 ? "sess" : sb.ToString();
        }
    }
}