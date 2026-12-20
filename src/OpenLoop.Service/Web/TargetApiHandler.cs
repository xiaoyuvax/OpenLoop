using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using OpenLoop.Core.Agent;
using OpenLoop.Core.Store;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Config;
using OpenLoop.Service.Logging;
using OpenLoop.Service.Storage;
using Puppet.Core.Web;

namespace OpenLoop.Service.Web
{
    public sealed class TargetApiHandler
    {
        private const int ChildLimit = 300;
        private const int MaxTextBytes = 8 * 1024 * 1024;
        private const string FolderKind = "folder";
        private const string FileKind = "file";
        private const string BotKind = "botsessions";
        private const string GlobalAgentsKind = "globalagents";
        private readonly string _key;

        public TargetApiHandler(string key)
        {
            _key = key ?? "";
        }

        public bool Handle(WebRequest req)
        {
            string path = req?.Path ?? "";
            if (!path.StartsWith("/api/target", StringComparison.OrdinalIgnoreCase)) return false;
            if (!BusAuth.IsAuthorized(req, _key, allowCookie: true)) return NotFound(req);
            string method = (req.Method ?? "GET").ToUpperInvariant();
            string tail = path.Length > "/api/target".Length ? path["/api/target".Length..].Trim('/') : "";
            switch (tail.ToLowerInvariant())
            {
                case "open":
                    return method == "GET" ? Open(req, true) : NotFound(req);
                case "check":
                    return method == "GET" ? Open(req, false) : NotFound(req);
                case "save":
                    return method == "POST" ? Save(req) : NotFound(req);
                case "folder":
                    if (method == "GET") return FolderList(req);
                    return method == "POST" ? FolderAction(req) : NotFound(req);
                case "bot":
                    return method == "GET" ? Bot(req) : NotFound(req);
                default:
                    return NotFound(req);
            }
        }

        private bool Open(WebRequest req, bool full)
        {
            string workspace = Query(req, "workspace").Trim();
            string kind = Query(req, "kind").Trim().ToLowerInvariant();
            string rawPath = Query(req, "path").Trim();
            bool outside = Query(req, "outside") == "1";
            if (kind.Length == 0) kind = PromptCatalog.AgentsKind;
            if (!TryResolve(workspace, kind, rawPath, outside, full, out var spec, out string code, out string error))
                return Bad(req, code, error);
            try
            {
                var state = StateOf(spec);
                if (!full)
                {
                    state.Remove("text");
                    state.Remove("actualText");
                    state.Remove("botEntries");
                }
                return Json(req, state);
            }
            catch (Exception ex)
            {
                return Bad(req, "read-failed", ex.Message);
            }
        }

        private bool Save(WebRequest req)
        {
            var body = ReadBody<SaveRequest>(req);
            if (body == null) return Bad(req, "invalid-body", "invalid body");
            string workspace = (body.Workspace ?? "").Trim();
            string kind = (body.Kind ?? "").Trim().ToLowerInvariant();
            if (kind.Length == 0) kind = PromptCatalog.AgentsKind;
            if (!TryResolve(workspace, kind, (body.Path ?? "").Trim(), body.Outside, true, out var spec, out string code, out string error))
                return Bad(req, code, error);
            if (spec.Folder || spec.Bot)
                return Bad(req, "not-editable", "该目标不能保存文本");
            try
            {
                var current = ReadRaw(spec.Path);
                string baseHash = body.BaseHash ?? "";
                if (baseHash.Length > 0 || current != null)
                {
                    string currentHash = current?.Hash ?? "";
                    if (baseHash.Length == 0 || !string.Equals(currentHash, baseHash, StringComparison.OrdinalIgnoreCase))
                        return Json(req, new { ok = false, code = "disk-changed", error = "磁盘已被外部改动，保存已拒绝；请先重载" }, 409);
                }
                string text = Normalize(body.Text ?? "");
                bool bom = body.Bom ?? current?.Bom ?? false;
                bool crlf = body.Crlf ?? current?.Crlf ?? true;
                string dir = Path.GetDirectoryName(spec.Path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                WriteRaw(spec.Path, text, bom, crlf);
                if (!spec.Candidate && !HarnessMode.IsEval(workspace))
                {
                    try
                    {
                        var ledger = Ledger.Open(workspace);
                        if (spec.Kind == PromptCatalog.SystemKind) PromptCatalog.Sync(ledger, workspace);
                        else if (spec.Kind == PromptCatalog.AgentsKind) PromptCatalog.SyncAgents(ledger, workspace);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("目标保存后同步账本失败：" + ex.Message);
                    }
                }
                return Json(req, StateOf(spec));
            }
            catch (Exception ex)
            {
                return Bad(req, "save-failed", "保存失败：" + ex.Message);
            }
        }

        private bool FolderList(WebRequest req)
        {
            string root = Query(req, "root").Trim();
            string dir = Query(req, "dir").Trim();
            bool force = Query(req, "force") == "1";
            try
            {
                root = Path.GetFullPath(root);
                if (!Directory.Exists(root)) return Bad(req, "root-missing", "目标文件夹不存在");
                dir = dir.Length == 0 ? root : Path.GetFullPath(dir);
                if (!Inside(root, dir)) return Bad(req, "outside-root", "只能列出目标文件夹内的路径");
                if (!Directory.Exists(dir)) return Bad(req, "dir-missing", "目录不存在");
                var git = TargetFolderGit.Load(root, force);
                var children = new List<object>();
                int count = 0;
                bool truncated = false;
                try
                {
                    foreach (string sub in Directory.EnumerateDirectories(dir).OrderBy(x => Path.GetFileName(x), StringComparer.OrdinalIgnoreCase))
                    {
                        if (count++ >= ChildLimit) { truncated = true; break; }
                        children.Add(new { name = Path.GetFileName(sub), path = sub, folder = true, state = git.State(sub) });
                    }
                    if (!truncated)
                    {
                        foreach (string file in Directory.EnumerateFiles(dir).OrderBy(x => Path.GetFileName(x), StringComparer.OrdinalIgnoreCase))
                        {
                            if (count++ >= ChildLimit) { truncated = true; break; }
                            children.Add(new { name = Path.GetFileName(file), path = file, folder = false, state = git.State(file) });
                        }
                    }
                }
                catch (Exception ex)
                {
                    return Bad(req, "list-failed", "列目录失败：" + ex.Message);
                }
                return Json(req, new { ok = true, root, dir, hasGit = git.HasRepo, children, truncated });
            }
            catch (Exception ex)
            {
                return Bad(req, "invalid-path", ex.Message);
            }
        }

        private bool FolderAction(WebRequest req)
        {
            var body = ReadBody<FolderRequest>(req);
            if (body == null) return Bad(req, "invalid-body", "invalid body");
            string root = (body.Root ?? "").Trim();
            try
            {
                root = Path.GetFullPath(root);
                if (!Directory.Exists(root)) return Bad(req, "root-missing", "目标文件夹不存在");
                string action = (body.Action ?? "").Trim().ToLowerInvariant();
                if (action == "create")
                {
                    string full = Path.GetFullPath(Path.IsPathRooted(body.Path) ? body.Path : Path.Combine(root, (body.Path ?? "").Trim()));
                    if (!Inside(root, full)) return Bad(req, "outside-root", "只能建在目标文件夹内");
                    if (Directory.Exists(full) || File.Exists(full)) return Bad(req, "exists", "已存在：" + full);
                    string parent = Path.GetDirectoryName(full);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    if (body.Folder) Directory.CreateDirectory(full);
                    else File.WriteAllText(full, "", new UTF8Encoding(false));
                    return Json(req, new { ok = true, path = full });
                }
                if (action == "rename")
                {
                    string source = Path.GetFullPath(Path.IsPathRooted(body.Path) ? body.Path : Path.Combine(root, (body.Path ?? "").Trim()));
                    if (string.Equals(source, root, StringComparison.OrdinalIgnoreCase)) return Bad(req, "root", "不能重命名目标文件夹本身");
                    if (!Inside(root, source)) return Bad(req, "outside-root", "只能操作目标文件夹内的路径");
                    if (!Directory.Exists(source) && !File.Exists(source)) return Bad(req, "missing", "路径不存在");
                    string name = (body.Name ?? "").Trim();
                    if (name.Length == 0) return Bad(req, "name", "新名字不能为空");
                    string target = name.Replace('\\', '/').Contains('/')
                        ? Path.GetFullPath(Path.Combine(root, name))
                        : Path.Combine(Path.GetDirectoryName(source) ?? root, name);
                    if (!Inside(root, target)) return Bad(req, "outside-root", "只能改到目标文件夹内");
                    if (Directory.Exists(target) || File.Exists(target)) return Bad(req, "exists", "已存在：" + target);
                    string parent = Path.GetDirectoryName(target);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    if (Directory.Exists(source)) Directory.Move(source, target);
                    else File.Move(source, target);
                    return Json(req, new { ok = true, path = target });
                }
                if (action == "delete")
                {
                    string full = Path.GetFullPath(Path.IsPathRooted(body.Path) ? body.Path : Path.Combine(root, (body.Path ?? "").Trim()));
                    if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase)) return Bad(req, "root", "不能删除目标文件夹本身");
                    if (!Inside(root, full)) return Bad(req, "outside-root", "只能操作目标文件夹内的路径");
                    if (Directory.Exists(full)) Directory.Delete(full, true);
                    else if (File.Exists(full)) File.Delete(full);
                    else return Bad(req, "missing", "路径不存在");
                    return Json(req, new { ok = true, path = full });
                }
                return Bad(req, "unknown-action", "未知文件夹操作");
            }
            catch (Exception ex)
            {
                return Bad(req, "folder-failed", ex.Message);
            }
        }

        private bool Bot(WebRequest req)
        {
            string workspace = Query(req, "workspace").Trim();
            string id = Query(req, "id").Trim();
            try
            {
                if (workspace.Length == 0 || !Directory.Exists(workspace)) return Bad(req, "workspace", "工作区不存在");
                string root = ChatHistory.BotRoot(Path.GetFullPath(workspace));
                if (root == null) return Json(req, new { ok = true, entries = Array.Empty<object>() });
                var index = ChatHistory.Index(root)
                    .OrderByDescending(e => e.UpdatedAt)
                    .Select(e => new
                    {
                        id = e.Id,
                        title = string.IsNullOrWhiteSpace(e.Title) ? e.Id : e.Title,
                        updatedAt = e.UpdatedAt.ToLocalTime().ToString("MM-dd HH:mm"),
                        steps = e.Steps
                    }).ToList();
                object turns = null;
                if (id.Length > 0)
                {
                    var list = ChatHistory.Read(Path.GetFullPath(workspace), id, root);
                    var sb = new StringBuilder();
                    sb.Append("会话 ").Append(id).Append(" · ").Append(list.Count).AppendLine(" 轮").AppendLine();
                    for (int i = 0; i < list.Count; i++)
                    {
                        var turn = list[i];
                        sb.Append("── ").Append(i + 1).AppendLine(" ──");
                        if (!string.IsNullOrWhiteSpace(turn.User)) sb.Append("用户：").AppendLine(turn.User).AppendLine();
                        if (!string.IsNullOrWhiteSpace(turn.ToolLines)) sb.Append("工具：").AppendLine(turn.ToolLines).AppendLine();
                        if (!string.IsNullOrWhiteSpace(turn.Assistant)) sb.Append("回复：").AppendLine(turn.Assistant).AppendLine();
                    }
                    turns = sb.ToString();
                }
                return Json(req, new { ok = true, entries = index, turns });
            }
            catch (Exception ex)
            {
                return Bad(req, "bot-failed", ex.Message);
            }
        }

        private sealed class ResolvedTarget
        {
            public string Kind { get; init; }
            public string Title { get; init; }
            public string Path { get; init; }
            public string Workspace { get; init; }
            public string Editor { get; init; } = "text";
            public bool Persistent { get; init; }
            public bool Candidate { get; init; }
            public bool IsMarkdown { get; init; }
            public bool Folder { get; init; }
            public bool Bot { get; init; }
            public bool Web { get; init; }
            public string Asset { get; init; }
            public string Sidecar { get; init; }
            public bool IsPrompt { get; init; }
        }

        private bool TryResolve(string workspace, string kind, string rawPath, bool outsideApproved, bool ensure,
            out ResolvedTarget spec, out string code, out string error)
        {
            spec = null;
            code = "invalid";
            error = "";
            if (workspace.Length > 0)
            {
                try { workspace = Path.GetFullPath(workspace); }
                catch { workspace = ""; }
            }
            if (kind == GlobalAgentsKind)
            {
                string path = AppSettings.GlobalAgentsPath;
                spec = new ResolvedTarget
                {
                    Kind = kind, Title = "全局 AGENTS.md", Path = path, Workspace = workspace,
                    Editor = "text", IsMarkdown = true
                };
                return true;
            }
            if (workspace.Length == 0 || !Directory.Exists(workspace))
            {
                code = "workspace-missing";
                error = "工作区不存在：" + workspace;
                return false;
            }
            bool eval = HarnessMode.IsEval(workspace);
            if (kind == PromptCatalog.SystemKind)
            {
                string path = PromptCatalog.FilePath(workspace);
                if (ensure) path = PromptCatalog.EditingPath(workspace, PromptCatalog.SystemKind);
                else if (eval) path = PromptCatalog.CandidatePath(workspace, PromptCatalog.SystemKind);
                spec = new ResolvedTarget
                {
                    Kind = kind,
                    Title = eval ? "系统提示词（候选包）" : "系统提示词模板",
                    Path = path, Workspace = workspace, Editor = "text", Candidate = eval, IsMarkdown = true, IsPrompt = true
                };
                return true;
            }
            if (kind == PromptCatalog.AgentsKind)
            {
                string path = PromptCatalog.AgentsPath(workspace);
                if (ensure) path = PromptCatalog.EditingPath(workspace, PromptCatalog.AgentsKind);
                else if (eval) path = PromptCatalog.CandidatePath(workspace, PromptCatalog.AgentsKind);
                spec = new ResolvedTarget
                {
                    Kind = kind,
                    Title = eval ? "AGENTS.md（候选包）" : "AGENTS.md",
                    Path = path, Workspace = workspace, Editor = "text", Candidate = eval, IsMarkdown = true
                };
                return true;
            }
            if (kind == PromptCatalog.AgentsNotesKind)
            {
                string path = PromptCatalog.AgentsNotesPath(workspace);
                if (ensure)
                {
                    try
                    {
                        if (!File.Exists(path))
                        {
                            Directory.CreateDirectory(workspace);
                            File.WriteAllText(path, OpenLoop.Service.Shell.WorkspaceInit.AgentsNotesTemplate(), new UTF8Encoding(false));
                        }
                    }
                    catch (Exception ex)
                    {
                        code = "write-failed";
                        error = ex.Message;
                        return false;
                    }
                }
                spec = new ResolvedTarget
                {
                    Kind = kind, Title = "AGENTS.2.md", Path = path, Workspace = workspace, Editor = "text", IsMarkdown = true
                };
                return true;
            }
            if (kind == BotKind || kind == "bot")
            {
                string name = Path.GetFileName(workspace.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                spec = new ResolvedTarget
                {
                    Kind = BotKind, Title = "Bot 历史" + (name.Length > 0 ? " · " + name : ""),
                    Path = workspace, Workspace = workspace, Editor = "list", Bot = true
                };
                return true;
            }
            var hit = TargetPathResolver.Resolve(workspace, rawPath, out var suggestions);
            if (hit == null)
            {
                code = "not-found";
                error = "找不到路径：" + rawPath
                    + (suggestions.Count > 0 ? "；可能想开：" + string.Join("、", suggestions) : "");
                return false;
            }
            if (hit.OutsideWorkspace && !outsideApproved)
            {
                code = "outside";
                error = hit.FullPath;
                return false;
            }
            if (hit.IsFolder)
            {
                string trimmed = hit.FullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string name = Path.GetFileName(trimmed);
                spec = new ResolvedTarget
                {
                    Kind = FolderKind, Title = string.IsNullOrEmpty(name) ? trimmed : name, Path = trimmed,
                    Workspace = workspace, Editor = "tree", Persistent = true, Folder = true
                };
                return true;
            }
            string ext = Path.GetExtension(hit.FullPath).ToLowerInvariant();
            string editor = ext switch
            {
                ".svg" => "svg",
                ".html" or ".htm" => "html",
                ".gltf" or ".glb" => "gltf",
                _ => "text"
            };
            bool gltf = editor == "gltf";
            bool isPackage = gltf || (editor == "html" && IsHtmlPackage(ReadProbe(hit.FullPath)));
            string editingPath = gltf ? SidecarPath(workspace, hit.FullPath) : hit.FullPath;
            spec = new ResolvedTarget
            {
                Kind = FileKind, Title = Path.GetFileName(hit.FullPath), Path = editingPath, Workspace = workspace,
                Editor = editor, Persistent = isPackage, IsMarkdown = ext is ".md" or ".markdown",
                Web = editor is "svg" or "html" or "gltf", Asset = gltf ? hit.FullPath : null,
                Sidecar = gltf ? editingPath : null
            };
            return true;
        }

        private static Dictionary<string, object> StateOf(ResolvedTarget spec)
        {
            var raw = spec.Folder || spec.Bot ? null : ReadRaw(spec.Path);
            string text = raw?.Text ?? "";
            var state = new Dictionary<string, object>
            {
                ["ok"] = true,
                ["kind"] = spec.Kind,
                ["title"] = spec.Title,
                ["path"] = spec.Path,
                ["requestPath"] = spec.Asset ?? spec.Path,
                ["workspace"] = spec.Workspace,
                ["editor"] = spec.Editor,
                ["web"] = spec.Web,
                ["folder"] = spec.Folder,
                ["bot"] = spec.Bot,
                ["isMarkdown"] = spec.IsMarkdown,
                ["candidate"] = spec.Candidate,
                ["persistent"] = spec.Persistent,
                ["asset"] = spec.Asset ?? "",
                ["sidecar"] = spec.Sidecar ?? "",
                ["missing"] = !spec.Folder && !spec.Bot && raw == null,
                ["exists"] = raw != null,
                ["hash"] = raw?.Hash ?? "",
                ["bom"] = raw?.Bom ?? false,
                ["crlf"] = raw?.Crlf ?? true,
                ["text"] = text,
                ["lines"] = text.Split('\n').Length,
                ["chars"] = text.Length
            };
            if (spec.IsPrompt)
            {
                string actual = NewestTracePrompt(spec.Workspace);
                state["hasActual"] = true;
                state["actualText"] = actual ?? "";
                state["actualExists"] = actual != null;
            }
            else
            {
                state["hasActual"] = false;
                state["actualText"] = "";
                state["actualExists"] = false;
            }
            if (spec.Bot)
            {
                try
                {
                    string root = ChatHistory.BotRoot(spec.Path);
                    var entries = root == null
                        ? []
                        : ChatHistory.Index(root).OrderByDescending(e => e.UpdatedAt).Select(e => new
                        {
                            id = e.Id,
                            title = string.IsNullOrWhiteSpace(e.Title) ? e.Id : e.Title,
                            updatedAt = e.UpdatedAt.ToLocalTime().ToString("MM-dd HH:mm"),
                            steps = e.Steps
                        }).ToList();
                    state["botEntries"] = entries;
                }
                catch
                {
                    state["botEntries"] = Array.Empty<object>();
                }
            }
            return state;
        }

        private sealed class RawText
        {
            public string Text { get; init; }
            public bool Bom { get; init; }
            public bool Crlf { get; init; }
            public string Hash { get; init; }
        }

        private static RawText ReadRaw(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            var info = new FileInfo(path);
            if (info.Length > MaxTextBytes) throw new InvalidOperationException("文件过大（超过 8 MB）");
            byte[] bytes = File.ReadAllBytes(path);
            bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            string text = Encoding.UTF8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
            bool crlf = text.Contains("\r\n");
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            return new RawText { Text = Normalize(text), Bom = bom, Crlf = crlf, Hash = hash };
        }

        private static void WriteRaw(string path, string text, bool bom, bool crlf)
        {
            string body = crlf ? text.Replace("\n", "\r\n") : text;
            byte[] payload = new UTF8Encoding(bom).GetPreamble().Concat(Encoding.UTF8.GetBytes(body)).ToArray();
            File.WriteAllBytes(path, payload);
        }

        private static string Normalize(string value)
            => (value ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

        private static string NewestTracePrompt(string workspace)
        {
            try
            {
                string dir = Path.Combine(workspace, ".openloop", "traces");
                if (!Directory.Exists(dir)) return null;
                var latest = Directory.GetDirectories(dir)
                    .OrderByDescending(d => Path.GetFileName(d), StringComparer.Ordinal)
                    .FirstOrDefault(d => File.Exists(Path.Combine(d, "system.md")));
                return latest == null ? null : File.ReadAllText(Path.Combine(latest, "system.md"), Encoding.UTF8);
            }
            catch
            {
                return null;
            }
        }

        private static string SidecarPath(string workspace, string asset)
        {
            string root = Path.GetFullPath(workspace ?? "");
            string relative = Path.GetRelativePath(root, asset);
            return Path.Combine(root, ".openloop", "tcf", relative.Replace('\\', '_').Replace('/', '_') + ".json");
        }

        private static bool IsHtmlPackage(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (Match m in Regex.Matches(text, @"(?:src|href)\s*=\s*[""'](?<u>[^""']+)[""']", RegexOptions.IgnoreCase))
            {
                string url = m.Groups["u"].Value.Trim();
                if (url.Length == 0) continue;
                if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
                    || url.StartsWith("//", StringComparison.Ordinal)
                    || url.StartsWith("#", StringComparison.Ordinal)
                    || url.StartsWith("/", StringComparison.Ordinal))
                    continue;
                return true;
            }
            return false;
        }

        private static string ReadProbe(string path)
        {
            try
            {
                if (!File.Exists(path)) return "";
                using var reader = new StreamReader(path, Encoding.UTF8, true);
                var buffer = new char[64 * 1024];
                int read = reader.Read(buffer, 0, buffer.Length);
                return read <= 0 ? "" : new string(buffer, 0, read);
            }
            catch
            {
                return "";
            }
        }

        private static bool Inside(string root, string path)
        {
            string r = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string p = Path.GetFullPath(path);
            return string.Equals(p, r, StringComparison.OrdinalIgnoreCase)
                || p.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static string Query(WebRequest req, string name) => req.Queries?[name] ?? "";

        private static T ReadBody<T>(WebRequest req) where T : class
        {
            try
            {
                if (req.InputStream == null || !req.InputStream.CanRead) return null;
                using var buffer = new MemoryStream();
                req.InputStream.CopyTo(buffer);
                byte[] bytes = buffer.ToArray();
                req.InputStream = new MemoryStream(bytes);
                return bytes.Length == 0 ? null : JsonSerializer.Deserialize<T>(bytes, BusProtocol.Json);
            }
            catch
            {
                return null;
            }
        }

        private static bool Json(WebRequest req, object value, int status = 0)
        {
            req.Response.Headers.Set("Content-Type", "application/json; charset=utf-8");
            req.Response.Headers.Set("Cache-Control", "no-store");
            req.Response.Buffer = JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), BusProtocol.Json);
            if (status != 0) req.Response.StatusCode = status;
            return true;
        }

        private static bool Bad(WebRequest req, string code, string error)
            => Json(req, new { ok = false, code, error }, 400);

        private static bool NotFound(WebRequest req)
        {
            req.Response.StatusCode = 404;
            req.Response.Buffer = Encoding.UTF8.GetBytes("not found");
            return true;
        }

        private sealed class SaveRequest
        {
            public string Workspace { get; set; }
            public string Kind { get; set; }
            public string Path { get; set; }
            public bool Outside { get; set; }
            public string Text { get; set; }
            public string BaseHash { get; set; }
            public bool? Bom { get; set; }
            public bool? Crlf { get; set; }
        }

        private sealed class FolderRequest
        {
            public string Action { get; set; }
            public string Root { get; set; }
            public string Path { get; set; }
            public string Name { get; set; }
            public bool Folder { get; set; }
        }
    }

    internal sealed class TargetFolderGit
    {
        private const int ChildLimit = 300;
        private static readonly TimeSpan Throttle = TimeSpan.FromSeconds(3);
        private static readonly object Gate = new();
        private static string _cacheRoot = "";
        private static DateTime _cacheAtUtc = DateTime.MinValue;
        private static TargetFolderGit _cache;

        private readonly Dictionary<string, string> _states = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _trackedDirs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _dirtyDirs = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _ignoredDirs = new(StringComparer.OrdinalIgnoreCase);
        private string _repoRoot = "";

        public bool HasRepo => _repoRoot.Length > 0;

        public static TargetFolderGit Load(string root, bool force = false)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return new TargetFolderGit();
            lock (Gate)
            {
                if (!force && string.Equals(_cacheRoot, root, StringComparison.OrdinalIgnoreCase)
                    && DateTime.UtcNow - _cacheAtUtc < Throttle && _cache != null)
                    return _cache;
            }
            var result = Build(root);
            lock (Gate)
            {
                _cacheRoot = root;
                _cacheAtUtc = DateTime.UtcNow;
                _cache = result;
            }
            return result;
        }

        private static TargetFolderGit Build(string root)
        {
            var result = new TargetFolderGit();
            if (!string.Equals(Git(root, ["rev-parse", "--is-inside-work-tree"]).Trim(), "true", StringComparison.OrdinalIgnoreCase))
                return result;
            result._repoRoot = Git(root, ["rev-parse", "--show-toplevel"]).Trim();
            if (result._repoRoot.Length == 0) return result;
            result.LoadCore(root);
            return result;
        }

        private void LoadCore(string root)
        {
            foreach (string path in SplitZ(Git(root, ["ls-files", "-z", "--cached"])))
            {
                _states[Key(Full(path))] = "tracked";
                AddAncestors(path, _trackedDirs);
            }
            bool skipNext = false;
            foreach (string entry in SplitZ(Git(root,
                         ["status", "--porcelain=v1", "-z", "--ignored=matching", "--untracked-files=all"])))
            {
                if (skipNext) { skipNext = false; continue; }
                if (entry.Length < 3) continue;
                string xy = entry[..2];
                char x = xy[0], y = xy[1];
                string path = entry[2..].TrimStart(' ');
                if (path.Length == 0) continue;
                bool dir = path.EndsWith('/');
                string normalized = path.TrimEnd('/');
                string key = Key(Full(normalized));
                string state = Classify(xy);
                _states[key] = state;
                if (state == "ignored") AddAncestors(normalized, _ignoredDirs);
                else if (state != "tracked") AddAncestors(normalized, _dirtyDirs);
                _trackedDirs.Remove(key);
                if (dir && state == "untracked") _trackedDirs.Remove(key);
                skipNext = x == 'R' || x == 'C' || y == 'R' || y == 'C';
            }
            foreach (string dir in _ignoredDirs) _dirtyDirs.Remove(dir);
        }

        public string State(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return "none";
            string key = Key(fullPath);
            if (_states.TryGetValue(key, out var state)) return state;
            if (_repoRoot.Length == 0 || !Directory.Exists(fullPath)) return "none";
            if (string.Equals(key, Key(_repoRoot), StringComparison.OrdinalIgnoreCase)) return "tracked";
            string rel = key.Replace('\\', '/').TrimEnd('/');
            string root = Key(_repoRoot).Replace('\\', '/').TrimEnd('/');
            if (rel.StartsWith(root, StringComparison.OrdinalIgnoreCase) && rel.Length > root.Length)
                rel = rel[(root.Length + 1)..];
            for (int i = rel.LastIndexOf('/'); i > 0; i = rel.LastIndexOf('/', i - 1))
            {
                string ancestor = Key(Full(rel[..i]));
                if (_states.TryGetValue(ancestor, out var parent) && parent == "ignored") return "ignored";
                if (_dirtyDirs.Contains(ancestor)) return "modified";
                if (_trackedDirs.Contains(ancestor)) return "tracked";
                if (_ignoredDirs.Contains(ancestor)) return "ignored";
            }
            return "untracked";
        }

        private static string Classify(string xy)
        {
            char x = xy[0], y = xy[1];
            if (x == '!' || y == '!') return "ignored";
            if (x == '?' && y == '?') return "untracked";
            if (x == 'U' || y == 'U' || x == 'A' && y == 'A' || x == 'D' && y == 'D') return "conflict";
            if (x == 'A' || y == 'A') return "added";
            if (x == 'R' || y == 'R') return "renamed";
            if (x == 'D' || y == 'D') return "deleted";
            if (x != ' ' || y != ' ') return "modified";
            return "tracked";
        }

        private void AddAncestors(string path, HashSet<string> set)
        {
            for (int i = path.IndexOf('/'); i > 0; i = path.IndexOf('/', i + 1))
                set.Add(Key(Full(path[..i])));
        }

        private string Full(string repoRelative) => Path.GetFullPath(Path.Combine(_repoRoot, repoRelative));

        private static IEnumerable<string> SplitZ(string output)
        {
            if (string.IsNullOrEmpty(output)) yield break;
            foreach (string item in output.Split('\0'))
            {
                string path = item.TrimEnd('\r', '\n').Replace('\\', '/');
                if (path.Length > 0) yield return path;
            }
        }

        private static string Key(string path) => Path.GetFullPath(path).Replace('\\', '/').TrimEnd('/');

        private static string Git(string root, string[] args)
        {
            var info = new ProcessStartInfo("git")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in args) info.ArgumentList.Add(arg);
            info.Environment["GIT_TERMINAL_PROMPT"] = "0";
            info.Environment["GCM_INTERACTIVE"] = "never";
            try
            {
                using var process = Process.Start(info);
                if (process == null) return "";
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(3000))
                {
                    try { process.Kill(true); } catch { }
                    return "";
                }
                process.WaitForExit();
                stderr.GetAwaiter().GetResult();
                return process.ExitCode == 0 ? stdout.GetAwaiter().GetResult() : "";
            }
            catch
            {
                return "";
            }
        }
    }
}
