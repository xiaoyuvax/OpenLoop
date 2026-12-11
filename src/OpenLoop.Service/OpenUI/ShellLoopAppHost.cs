using System.Text.Json;
using OpenLoop.Service.Web;

namespace OpenLoop.Service.OpenUI
{
    /// <summary>
    /// agent 侧宿主：把动作送到壳里「某个会话自己的浏览器」。
    ///
    /// 走壳 <c>MainForm</c> 上的 <c>LoopApp*For</c> 动作，而不是会话级实例 <c>LoopApp-&lt;id&gt;</c>：
    /// 后者只在那个会话的「网页」页建出来后存在，而 agent 的第一次 open 恰恰发生在页面还不存在的时候。
    /// 壳按 sessionId 找到会话、建页、接线，再转给它的实例。
    ///
    /// 这里传的 sessionId 是**本 agent 自己的会话 id**（工具构造时注入），不是模型给的参数，
    /// 所以跨会话依旧不可表达。
    /// </summary>
    public sealed class ShellLoopAppHost : ILoopAppHost
    {
        private readonly string _owner;
        private readonly string _imagesDir;

        public ShellLoopAppHost(string owner, string imagesDir = null)
        {
            _owner = owner ?? "";
            _imagesDir = imagesDir;
        }

        public Task<string> OpenAsync(string owner, string url, string window, string closeKey, CancellationToken ct)
            => CallAsync("LoopAppOpenFor", ct, _owner, url, window ?? "", closeKey ?? "");

        public Task<string> EvalAsync(string owner, string js, CancellationToken ct)
            => CallAsync("LoopAppEvalFor", ct, _owner, js);

        public Task<string> TableAsync(string owner, string markdown, string window, CancellationToken ct)
            => CallAsync("LoopAppTableFor", ct, _owner, markdown, window ?? "");

        public Task<string> ReloadAsync(string owner, CancellationToken ct)
            => CallAsync("LoopAppReloadFor", ct, _owner);

        public async Task<string> ShotAsync(string owner, CancellationToken ct)
        {
            // 截图是二进制产物：不能走 4000 字符的文本截断（截断后仍是「成功」，图片却打不开）
            string raw = await ShellPuppet.InvokeAsync(PuppetBridge.ShellInstance, "LoopAppShotFor", [_owner], ct, clip: false);
            return SaveArtifact(raw, _imagesDir);
        }

        /// <summary>
        /// 把回执里的 <c>Content</c>（base64）落成 PNG 并回传路径。
        /// 图片不能走文本回执：base64 一旦被截断，调用方拿到的就是打不开的碎片，
        /// 所以落成可下载的文件、只回路径（F-df5c803c）。
        /// </summary>
        internal static string SaveArtifact(string raw, string imagesDir)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "截图失败：壳没有返回内容";
            try
            {
                using var doc = JsonDocument.Parse(raw);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("result", out var result)
                    || result.ValueKind != JsonValueKind.Object
                    || !result.TryGetProperty("Data", out var data) || data.ValueKind != JsonValueKind.Object
                    || !data.TryGetProperty("Content", out var content) || content.ValueKind != JsonValueKind.String)
                    return "截图失败：回执里没有图片内容";

                byte[] bytes = Convert.FromBase64String(content.GetString() ?? "");
                if (bytes.Length == 0) return "截图失败：图片内容为空";
                string name = data.TryGetProperty("FileName", out var f) && f.ValueKind == JsonValueKind.String
                    ? f.GetString()
                    : "loopapp-shot.png";
                if (string.IsNullOrWhiteSpace(name)) name = "loopapp-shot.png";
                string dir = string.IsNullOrWhiteSpace(imagesDir) ? Path.GetTempPath() : imagesDir;
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, name);
                File.WriteAllBytes(path, bytes);
                return $"已截图：{path}";
            }
            catch (Exception ex)
            {
                return "截图失败：回执无法解析（" + ex.Message + "）";
            }
        }

        public Task<string> StateAsync(string owner, CancellationToken ct)
            => CallAsync("LoopAppStateFor", ct, _owner);

        public Task<string> UndockAsync(string owner, string closeKey, CancellationToken ct)
            => CallAsync("LoopAppUndockFor", ct, _owner, closeKey ?? "");

        public Task<string> DockAsync(string owner, CancellationToken ct)
            => CallAsync("LoopAppDockFor", ct, _owner);

        public Task<string> InteractAsync(string owner, bool enabled, CancellationToken ct)
            => CallAsync("LoopAppInteractFor", ct, _owner, enabled ? "true" : "false");

        public Task<string> CloseAsync(string owner, CancellationToken ct)
            => CallAsync("LoopAppCloseFor", ct, _owner);

        /// <summary>会话级实例名（页面直接调的 <c>LoopApp-&lt;owner&gt;</c>）；这里保留给状态核对用。</summary>
        public static string InstanceName(string owner)
            => "LoopApp-" + (string.IsNullOrWhiteSpace(owner) ? "unknown" : owner.Trim());

        private static Task<string> CallAsync(string method, CancellationToken ct, params object[] args)
            => ShellPuppet.InvokeAsync(PuppetBridge.ShellInstance, method, args, ct);
    }
}
