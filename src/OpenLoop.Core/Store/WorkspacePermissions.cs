using System.Text;
using System.Text.Json;

namespace OpenLoop.Core.Store
{
    /// <summary>
    /// 工作区级的审批豁免（&lt;工作区&gt;/.openloop/permissions.json）：
    /// 侧栏详情页的两个开关只作用于本工作区；设置页的同名开关对所有工作区生效。
    /// </summary>
    public static class WorkspacePermissions
    {
        public static string PathFor(string workspace)
            => Path.Combine(Path.GetFullPath(workspace), ".openloop", "permissions.json");

        public static (bool Outside, bool Sensitive) Get(string workspace)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return (false, false);
            try
            {
                string path = PathFor(workspace);
                if (!File.Exists(path)) return (false, false);
                using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
                var root = doc.RootElement;
                return (Flag(root, "allowOutsideWorkspace"), Flag(root, "allowSensitiveActions"));
            }
            catch
            {
                return (false, false);   // 半截文件 / 手工改坏：按默认（都要审批），不阻塞界面
            }
        }

        public static void Set(string workspace, bool outside, bool sensitive)
        {
            if (string.IsNullOrWhiteSpace(workspace))
                throw new ArgumentException("工作区不能为空", nameof(workspace));
            string path = PathFor(workspace);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new
            {
                allowOutsideWorkspace = outside,
                allowSensitiveActions = sensitive
            }), new UTF8Encoding(false));
            File.Move(temp, path, true);
        }

        private static bool Flag(JsonElement root, string name)
            => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    }
}
