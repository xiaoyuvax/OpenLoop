using System.Text;
using OpenLoop.Core.Store;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Config;
using OpenLoop.Service.Source;
using Puppet.Core.Web;

namespace OpenLoop.Service.Web
{
    public sealed class LedgerApiHandler
    {
        private readonly string _key;

        public LedgerApiHandler(string key)
        {
            _key = key ?? "";
        }

        public bool Handle(WebRequest req)
        {
            string path = req?.Path ?? "";
            if (!path.Equals("/api/ledger", StringComparison.OrdinalIgnoreCase)
                && !path.StartsWith("/api/ledger/", StringComparison.OrdinalIgnoreCase)) return false;
            if (!BusAuth.IsAuthorized(req, _key, allowCookie: true)) return NotFound(req);
            string method = (req.Method ?? "GET").ToUpperInvariant();
            string tail = path.Length > "/api/ledger".Length ? path["/api/ledger".Length..].Trim('/') : "";
            if (tail.Length == 0) return method == "GET" ? List(req) : NotFound(req);
            if (tail.Equals("action", StringComparison.OrdinalIgnoreCase) && method == "POST") return Action(req);
            return NotFound(req);
        }

        private bool List(WebRequest req)
        {
            string workspace = Query(req, "workspace").Trim();
            if (workspace.Length == 0) return Bad(req, "workspace missing");
            try
            {
                workspace = Path.GetFullPath(workspace);
            }
            catch
            {
                return Bad(req, "invalid workspace");
            }
            if (!Directory.Exists(workspace)) return Bad(req, "workspace not found");
            try
            {
                return Json(req, View(workspace));
            }
            catch (Exception ex)
            {
                return Bad(req, "read failed: " + ex.Message);
            }
        }

        private static Dictionary<string, object> View(string workspace)
        {
            var entries = FindingTriage.Entries(workspace)
                .Where(e => e.Status != FindingTriage.Dropped)
                .OrderByDescending(e => e.Finding.At ?? "", StringComparer.Ordinal)
                .ToList();
            var rows = entries.Select(e =>
            {
                var f = e.Finding;
                bool securityEntry = FindingTriage.IsSecurityEntry(e);
                bool memory = FindingTriage.IsMemory(f);
                bool regression = f.Regression;
                bool puppet = string.Equals(e.Verify, FindingTriage.VerifyPuppet, StringComparison.OrdinalIgnoreCase);
                bool closed = e.Status is FindingTriage.Verified or FindingTriage.Done;
                string verifyState = regression
                    ? (string.Equals(e.Status, FindingTriage.Processing, StringComparison.OrdinalIgnoreCase) ? FindingTriage.Processing
                        : string.Equals(e.Status, FindingTriage.Verified, StringComparison.OrdinalIgnoreCase) ? "verify-passed"
                        : string.Equals(e.Status, FindingTriage.Done, StringComparison.OrdinalIgnoreCase)
                          && string.Equals(e.Verify, FindingTriage.VerifyFailed, StringComparison.OrdinalIgnoreCase) ? "verify-failed"
                        : e.Status is null or FindingTriage.Open ? FindingTriage.Open : "")
                    : (e.Status ?? FindingTriage.Open);
                return (object)new Dictionary<string, object>
                {
                    ["id"] = f.Id,
                    ["at"] = f.At,
                    ["source"] = f.Source,
                    ["effectiveTarget"] = e.Target,
                    ["objectKind"] = f.Object ?? "other",
                    ["kind"] = f.Kind,
                    ["severity"] = f.Severity ?? "info",
                    ["security"] = f.Security,
                    ["summary"] = f.Summary,
                    ["evidence"] = f.Evidence,
                    ["suggestion"] = f.Suggestion,
                    ["regression"] = regression,
                    ["memory"] = memory,
                    ["topic"] = f.Topic,
                    ["status"] = e.Status,
                    ["triaged"] = e.Triaged,
                    ["batch"] = e.Batch,
                    ["note"] = e.Note,
                    ["verify"] = e.Verify,
                    ["verifyVersion"] = e.VerifyVersion,
                    ["verifyKind"] = e.VerifyKind,
                    ["verifyGate"] = e.VerifyGate,
                    ["isFinding"] = FindingTriage.IsFinding(e),
                    ["isSecurityEntry"] = securityEntry,
                    ["isPuppetVerify"] = puppet,
                    ["verifyClosed"] = closed,
                    ["verifyState"] = verifyState,
                    ["frozen"] = regression && IsFrozen(e)
                };
            }).ToList();
            string candidateText = "";
            try
            {
                var baseline = Ledger.Open(workspace).Current;
                var candidates = CandidateStore.List(workspace)
                    .Where(c => c.Status is not (CandidateStore.StatusStale or CandidateStore.StatusDropped))
                    .Where(c => !c.Orphan);
                if (baseline != null) candidates = candidates.Where(c => c.Version.Major == baseline.Version.Major);
                var latest = candidates.OrderByDescending(c => c.Version).FirstOrDefault();
                candidateText = latest == null ? "" : latest.Version.Display;
            }
            catch
            {
                candidateText = "";
            }
            return new Dictionary<string, object>
            {
                ["ok"] = true,
                ["workspace"] = workspace,
                ["entries"] = rows,
                ["candidate"] = candidateText,
                ["runningVersion"] = SourceSync.RunningVersion() ?? ""
            };
        }

        private bool Action(WebRequest req)
        {
            var body = ReadBody<ActionRequest>(req);
            if (body == null) return Bad(req, "invalid body");
            string workspace = (body.Workspace ?? "").Trim();
            if (workspace.Length == 0) return Bad(req, "workspace missing");
            try
            {
                workspace = Path.GetFullPath(workspace);
            }
            catch
            {
                return Bad(req, "invalid workspace");
            }
            if (!Directory.Exists(workspace)) return Bad(req, "workspace not found");
            var ids = (body.Ids ?? []).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList();
            string action = (body.Action ?? "").Trim().ToLowerInvariant();
            if (action == "refresh") return Json(req, View(workspace));
            if (action == "cleanup")
            {
                string target = string.Equals(body.Target, FindingTriage.Harness, StringComparison.OrdinalIgnoreCase)
                    ? FindingTriage.Harness : FindingTriage.Source;
                var done = FindingTriage.Entries(workspace)
                    .Where(e => e.Status == FindingTriage.Done && FindingTriage.IsFinding(e)
                        && string.Equals(e.Target, target, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                foreach (var entry in done)
                    FindingTriage.Append(workspace, entry.Finding.Id, FindingTriage.Dropped,
                        note: "用户清理已处理条目", by: "user");
                return Json(req, new Dictionary<string, object>
                {
                    ["ok"] = true,
                    ["done"] = done.Count,
                    ["view"] = View(workspace)
                });
            }
            if (ids.Count == 0) return Bad(req, "没有勾选条目");
            var entries = FindingTriage.Entries(workspace)
                .Where(e => ids.Contains(e.Finding.Id, StringComparer.OrdinalIgnoreCase))
                .ToList();
            int skipped = 0;
            switch (action)
            {
                case "delete":
                    foreach (string id in ids)
                        FindingTriage.Append(workspace, id, FindingTriage.Dropped, note: "用户删除", by: "user");
                    break;
                case "reset":
                    foreach (string id in ids)
                        FindingTriage.Append(workspace, id, status: null, target: FindingTriage.Unknown,
                            note: "用户重置为未分诊", by: "user");
                    break;
                case "retarget":
                case "manual":
                    string target = string.Equals(body.Target, FindingTriage.Harness, StringComparison.OrdinalIgnoreCase)
                        ? FindingTriage.Harness : FindingTriage.Source;
                    foreach (string id in ids)
                        FindingTriage.Append(workspace, id, status: null, target: target,
                            note: action == "manual" ? "用户手动分诊" : "用户手动调整分类", by: "user");
                    break;
                case "verifyset":
                    string verify = string.Equals(body.Verify, FindingTriage.VerifyPuppet, StringComparison.OrdinalIgnoreCase)
                        ? FindingTriage.VerifyPuppet : FindingTriage.VerifyManual;
                    foreach (var entry in entries)
                    {
                        if (IsFrozen(entry)) { skipped++; continue; }
                        FindingTriage.Append(workspace, entry.Finding.Id, status: null, verify: verify,
                            note: "用户手动分类", by: "user");
                    }
                    break;
                case "verifypass":
                    foreach (var entry in entries)
                    {
                        if (IsFrozen(entry)) { skipped++; continue; }
                        FindingTriage.Append(workspace, entry.Finding.Id, FindingTriage.Verified,
                            verify: FindingTriage.VerifyPassed, note: "用户核验通过", by: "user");
                    }
                    break;
                case "verifyfail":
                    string reason = (body.Reason ?? "").Trim();
                    if (reason.Length == 0) reason = "未说明";
                    foreach (var entry in entries)
                    {
                        if (IsFrozen(entry)) { skipped++; continue; }
                        FindingTriage.Append(workspace, entry.Finding.Id, FindingTriage.Done,
                            verify: FindingTriage.VerifyFailed, note: "核验未通过：" + reason, by: "user");
                        string id = FindingsLog.Append(workspace,
                            "回归核验未通过：" + (entry.Finding.Summary ?? entry.Finding.Id),
                            source: "user", target: FindingTriage.Source, objectKind: "code",
                            kind: "quality", severity: "warn",
                            evidence: $"回归核验 {entry.Finding.Id} 未通过：{reason}",
                            suggestion: entry.Finding.Suggestion);
                        FindingTriage.Append(workspace, id, FindingTriage.Open, target: FindingTriage.Source,
                            note: "回归核验未通过，自动转源码", by: "user");
                    }
                    break;
                case "verifyversion":
                    string version = (body.Version ?? "").Trim();
                    if (version.Length > 0 && !Version.TryParse(FindingTriage.CleanVersion(version), out _))
                        return Bad(req, "版本号格式不对：" + version + "（应为 1.2.3 这类数字点分段）");
                    foreach (var entry in entries)
                        FindingTriage.Append(workspace, entry.Finding.Id, status: null,
                            verifyVersion: version.Length == 0 ? null : version,
                            note: version.Length == 0 ? "清除换版目标版本号" : $"设置换版目标版本号 {version}", by: "user");
                    break;
                case "memorystate":
                    string status = string.Equals(body.Status, FindingTriage.Expired, StringComparison.OrdinalIgnoreCase)
                        ? FindingTriage.Expired : FindingTriage.Open;
                    foreach (string id in ids)
                        FindingTriage.Append(workspace, id, status,
                            note: status == FindingTriage.Expired ? "用户标记过期" : "用户恢复有效", by: "user");
                    break;
                default:
                    return Bad(req, "unknown action");
            }
            return Json(req, new Dictionary<string, object>
            {
                ["ok"] = true,
                ["skipped"] = skipped,
                ["view"] = View(workspace)
            });
        }

        private static bool IsFrozen(FindingEntry entry)
            => entry.Finding.Regression
               && FindingTriage.FrozenByVersion(entry.VerifyVersion, SourceSync.RunningVersion());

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

        private static bool Bad(WebRequest req, string error) => Json(req, new { ok = false, error }, 400);

        private static bool NotFound(WebRequest req)
        {
            req.Response.StatusCode = 404;
            req.Response.Buffer = Encoding.UTF8.GetBytes("not found");
            return true;
        }

        private sealed class ActionRequest
        {
            public string Workspace { get; set; }
            public string Action { get; set; }
            public List<string> Ids { get; set; }
            public string Target { get; set; }
            public string Verify { get; set; }
            public string Reason { get; set; }
            public string Version { get; set; }
            public string Status { get; set; }
        }
    }
}
