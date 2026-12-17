using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace OpenLoop.Core.Store
{
    /// <summary>
    /// 宿主投递箱：Bot 这类「成品部署」里没有 OpenLoop 工作区（&lt;安装根&gt;/src/openloop 通常不存在），
    /// 直接往那儿写会凭空造目录、findings 落在没人处理的地方。所以先投到这里，
    /// 正式 OpenLoop 启动时扫一遍并入自己的账本。
    /// 目录由调用方给（Core 不引用 Service 的 AppPaths）：正式壳传 <c>%APPDATA%\OpenLoop\host-inbox</c>。
    /// </summary>
    public static class HostInbox
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = true
        };

        private static readonly object Gate = new();

        /// <summary>投一条：写 <c>&lt;dir&gt;/&lt;id&gt;.json</c>，返回条目 id。目录不可写时抛。</summary>
        public static string Write(
            string dir, string summary,
            string source = "worker", string target = "unknown", string objectKind = "other",
            string kind = "other", string severity = "info",
            string evidence = null, string suggestion = null, string originWorkspace = null)
        {
            if (string.IsNullOrWhiteSpace(dir)) throw new ArgumentException("投递箱目录不能为空", nameof(dir));
            if (string.IsNullOrWhiteSpace(summary)) throw new ArgumentException("发现摘要不能为空", nameof(summary));

            string id = "F-" + Guid.NewGuid().ToString("N")[..8];
            var record = new InboxRecord
            {
                Id = id,
                At = DateTimeOffset.UtcNow.ToString("O"),
                Source = Blank(source, "worker"),
                Target = Blank(target, "unknown"),
                Object = Blank(objectKind, "other"),
                Kind = Blank(kind, "other"),
                Severity = Blank(severity, "info"),
                Summary = summary.Trim(),
                Evidence = evidence?.Trim(),
                Suggestion = suggestion?.Trim(),
                OriginWorkspace = originWorkspace?.Trim()
            };

            lock (Gate)
            {
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, id + ".json");
                string temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(record, Json), new UTF8Encoding(false));
                File.Move(temp, path, overwrite: true);
            }
            return id;
        }

        /// <summary>还没被收走的条目（坏文件跳过，不阻塞队列）。</summary>
        public static IReadOnlyList<(string Path, InboxRecord Record)> Pending(string dir)
        {
            var list = new List<(string, InboxRecord)>();
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return list;

            foreach (string file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                InboxRecord record = null;
                try
                {
                    record = JsonSerializer.Deserialize<InboxRecord>(File.ReadAllText(file, Encoding.UTF8), Json);
                }
                catch (Exception)
                {
                    // 半份文件（写入被打断）跳过，下次再来
                }
                if (record == null || string.IsNullOrWhiteSpace(record.Id) || string.IsNullOrWhiteSpace(record.Summary))
                    continue;
                list.Add((file, record));
            }
            return list;
        }

        public static void Remove(string path)
        {
            try { File.Delete(path); } catch { }
        }

        private static string Blank(string value, string fallback)
            => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

        /// <summary>投递箱里一条待并入的观察：字段与 findings.jsonl 对齐，另带来源工作区便于追溯。</summary>
        public sealed class InboxRecord
        {
            public string Id { get; set; }
            public string At { get; set; }
            public string Source { get; set; }
            public string Target { get; set; }
            public string Object { get; set; }
            public string Kind { get; set; }
            public string Severity { get; set; }
            public string Summary { get; set; }
            public string Evidence { get; set; }
            public string Suggestion { get; set; }

            /// <summary>哪个工作区的 Bot 报的（并入时拼进 evidence，便于回溯）。</summary>
            public string OriginWorkspace { get; set; }
        }
    }
}
