using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenLoop.Core.Store;

namespace OpenLoop.Core.Skills
{
    /// <summary>一个技能：name/description 用于提示词索引，正文由 ReadSkill 按需读取。</summary>
    public sealed class SkillInfo
    {
        public string Name { get; init; }
        public string Description { get; init; }
        public string Body { get; init; }
        public string Source { get; init; }
        public string Sha256 { get; init; }
        public string Directory { get; init; }

        /// <summary>来自全局技能库（而不是当前工作区）。同名时工作区那份优先。</summary>
        public bool Global { get; init; }
    }

    /// <summary>
    /// 扫描工作区 .openloop/skills、全局技能库（&lt;globalRoot&gt;/&lt;name&gt;/SKILL.md）、共享技能库（&lt;agentsRoot&gt;/&lt;name&gt;/SKILL.md）
    /// 与工作区 .opencode/skills；同名时按这个顺序取第一份。
    /// .opencode/skills 是 OpenCode agent 装技能的默认位置，.agents/skills 是用户级跨 agent 技能库，一并读入免得同一技能装两份。
    /// 只读取，不写账本；内容哈希随运行记录，保证同一版本可回指。
    /// </summary>
    public static class SkillCatalog
    {
        private const long MaxBytes = 1024 * 1024;
        public const string FeaturePrefix = "skill.";

        public static IReadOnlyList<SkillInfo> Load(string workspaceRoot, string globalRoot = null, string agentsRoot = null)
        {
            var list = new List<SkillInfo>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string workspace = string.IsNullOrWhiteSpace(workspaceRoot) ? null : workspaceRoot;

            Scan(workspace == null ? null : Path.Combine(workspace, ".openloop", "skills"),
                ".openloop/skills/", global: false, list, names);
            Scan(globalRoot, "skills/", global: true, list, names);
            Scan(agentsRoot, ".agents/skills/", global: true, list, names);
            Scan(workspace == null ? null : Path.Combine(workspace, ".opencode", "skills"),
                ".opencode/skills/", global: false, list, names);
            return list;
        }

        private static void Scan(string dir, string sourceRoot, bool global, List<SkillInfo> list, HashSet<string> names)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;

            foreach (string folder in Directory.GetDirectories(dir).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string file = new[] { "SKILL.md", "skill.md", "Skill.md" }
                    .Select(n => Path.Combine(folder, n))
                    .FirstOrDefault(File.Exists);
                if (file == null) continue;

                var info = TryLoad(file, folder, sourceRoot, global);
                if (info == null || !names.Add(info.Name)) continue;
                list.Add(info);
            }
        }

        private static SkillInfo TryLoad(string file, string folder, string sourceRoot, bool global)
        {
            try
            {
                var info = new FileInfo(file);
                if (info.Length > MaxBytes) return null;

                byte[] bytes = File.ReadAllBytes(file);
                string text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
                var (meta, body) = SplitFrontMatter(text);

                string name = meta.GetValueOrDefault("name");
                if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileName(folder);
                name = name.Trim();
                if (name.Length == 0) return null;

                string description = meta.GetValueOrDefault("description");
                if (string.IsNullOrWhiteSpace(description)) description = FirstLine(body);
                description = OneLine(description, 200);

                return new SkillInfo
                {
                    Name = name,
                    Description = description,
                    Body = body.Trim(),
                    Source = sourceRoot + Path.GetFileName(folder) + "/" + Path.GetFileName(file),
                    Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                    Directory = folder,
                    Global = global
                };
            }
            catch
            {
                return null;
            }
        }

        private static (Dictionary<string, string> Meta, string Body) SplitFrontMatter(string text)
        {
            var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            if (lines.Length == 0 || lines[0].Trim() != "---") return (meta, text);

            int end = -1;
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "---") { end = i; break; }
            }
            if (end < 0) return (meta, text);

            for (int i = 1; i < end; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon <= 0) continue;
                string key = lines[i][..colon].Trim();
                string value = lines[i][(colon + 1)..].Trim().Trim('"', '\'');
                //折叠/字面块（`description: >` 这类写法）：把缩进续行收进来，否则描述只剩一个 ">"
                if (IsBlockScalar(value))
                {
                    bool literal = value[0] == '|';
                    var block = new List<string>();
                    while (i + 1 < end && (lines[i + 1].Length == 0 || char.IsWhiteSpace(lines[i + 1][0])))
                        block.Add(lines[++i].Trim());
                    value = literal
                        ? string.Join("\n", block).Trim()
                        : string.Join(" ", block.Where(line => line.Length > 0)).Trim();
                }
                if (key.Length > 0) meta[key] = value;
            }

            return (meta, string.Join("\n", lines.Skip(end + 1)));
        }

        private static bool IsBlockScalar(string value)
            => value is ">" or ">-" or ">+" or "|" or "|-" or "|+";

        private static string FirstLine(string body)
        {
            foreach (string raw in (body ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim().TrimStart('#').Trim();
                if (line.Length > 0) return line;
            }
            return "";
        }

        private static string OneLine(string text, int max)
        {
            string flat = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
            return flat.Length <= max ? flat : flat[..max] + "…";
        }

        /// <summary>技能特征是快照：id 带内容哈希，内容变更即新特征，激活不会悄悄指向新内容。</summary>
        public static string FeatureId(SkillInfo skill)
            => FeaturePrefix + skill.Name + "@" + (skill.Sha256 ?? "")[..Math.Min(8, skill.Sha256?.Length ?? 0)];

        /// <summary>
        /// Harness 配置页的技能行：只留当前装着的版本。技能特征 id 带内容哈希，
        /// 内容每改一次账本就多一条旧版本特征，不过滤同一个技能会显示成好几行。
        /// </summary>
        public static IReadOnlyList<HarnessItem> CurrentRows(
            IReadOnlyList<SkillInfo> catalog, IReadOnlyList<HarnessItem> items)
        {
            var installed = new HashSet<string>(
                (catalog ?? []).Select(FeatureId), StringComparer.Ordinal);
            return (items ?? []).Where(item => installed.Contains(item.Id)).ToList();
        }

        /// <summary>把发现的技能登记为休眠特征（不激活）。已存在的 id 跳过。</summary>
        public static void RegisterFeatures(Ledger ledger, IReadOnlyList<SkillInfo> skills)
        {
            if (ledger == null || skills == null) return;
            foreach (var skill in skills)
            {
                string id = FeatureId(skill);
                if (ledger.FindFeature(id) != null) continue;
                try
                {
                    ledger.AppendFeature(new FeatureRecord
                    {
                        Id = id,
                        Kind = "skill",
                        Problem = string.IsNullOrWhiteSpace(skill.Description) ? skill.Name : skill.Description,
                        Payload = JsonSerializer.SerializeToElement(new { name = skill.Name, sha256 = skill.Sha256 }),
                        Source = "user",
                        CreatedAt = DateTimeOffset.UtcNow.ToString("O")
                    });
                }
                catch (InvalidOperationException)
                {
                    // id 已被并发登记：视为已存在
                }
            }
        }

        /// <summary>
        /// 发现即启用：登记新技能，并把「从没启用过」的技能并进当前激活集。
        /// 用户停用过的（历史激活里出现过）不会自动重开；全局关掉的只挡「项目里没配置过」的技能。
        /// 技能目录被删掉的引用顺手清掉，否则每轮都报「技能文件已删除」。
        /// </summary>
        public static IReadOnlyList<SkillInfo> Sync(
            Ledger ledger, IReadOnlyList<SkillInfo> catalog, out IReadOnlyList<string> problems,
            IEnumerable<string> globallyDisabled = null)
        {
            problems = [];
            if (ledger == null || catalog == null) return catalog ?? [];

            RegisterFeatures(ledger, catalog);
            var installed = new HashSet<string>(catalog.Select(s => s.Name), StringComparer.OrdinalIgnoreCase);
            var disabled = new HashSet<string>(globallyDisabled ?? [], StringComparer.OrdinalIgnoreCase);

            // 「读 Current → 算 refs → 写下一版」整段在写锁里做（ActivateWith）：
            // 否则两个写者并发时，后写者会拿旧快照覆盖前者的改动（版本号不撞，改动却丢了）。
            ActivationRecord current = null;
            bool changed = false;
            current = ledger.ActivateWith(activation =>
            {
                var featuresNow = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
                var refs = (activation?.Features ?? []).ToList();
                var everActive = EverActiveSkillNames(ledger, featuresNow);

                bool dirty = refs.RemoveAll(r => r?.Id != null
                    && featuresNow.TryGetValue(r.Id, out var feature)
                    && feature.Kind == "skill"
                    && !installed.Contains(PayloadText(feature, "name"))) > 0;

                foreach (var skill in catalog)
                {
                    string id = FeatureId(skill);
                    if (refs.Any(r => string.Equals(r.Id, id, StringComparison.Ordinal))) continue;
                    //同一技能的旧版本引用还在激活集里 = 内容改过：直接换成新版本
                    bool hasOldVersion = refs.Any(r => IsSkillNamed(featuresNow, r.Id, skill.Name));
                    //用户停用过的技能不自动重开（含它改了内容后的新版本）；全局关掉的只影响没配置过的项目
                    if (!hasOldVersion && (everActive.Contains(skill.Name) || disabled.Contains(skill.Name))) continue;

                    refs.RemoveAll(r => IsSkillNamed(featuresNow, r.Id, skill.Name));
                    refs.Add(new FeatureRef { Id = id });
                    dirty = true;
                }

                changed = dirty && refs.Count > 0;
                return changed ? refs : null;
            }, "user", "自动启用新技能") ?? ledger.Current;

            var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
            return Active(current, features, catalog, out problems);
        }

        /// <summary>启用/停用单个技能：写一个新的激活版本（内容哈希不变才能继续用）。</summary>
        public static void SetEnabled(
            Ledger ledger, IReadOnlyList<SkillInfo> catalog, string name, bool enabled)
        {
            var skill = catalog?.FirstOrDefault(s =>
                string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (ledger == null || skill == null) return;

            RegisterFeatures(ledger, catalog);
            var features = ledger.Features().ToDictionary(f => f.Id, StringComparer.Ordinal);
            string id = FeatureId(skill);
            var refs = (ledger.Current?.Features ?? []).ToList();
            bool present = refs.Any(r => string.Equals(r.Id, id, StringComparison.Ordinal));
            if (enabled == present) return;

            refs.RemoveAll(r => IsSkillNamed(features, r.Id, skill.Name));
            if (enabled) refs.Add(new FeatureRef { Id = id });
            if (refs.Count == 0) return;

            ledger.Activate(refs, "user", enabled ? $"启用技能 {skill.Name}" : $"停用技能 {skill.Name}");
        }

        private static HashSet<string> EverActiveSkillNames(
            Ledger ledger, IReadOnlyDictionary<string, FeatureRecord> features)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var activation in ledger.Activations())
            {
                foreach (var reference in activation.Features ?? [])
                {
                    if (reference?.Id == null) continue;
                    if (!features.TryGetValue(reference.Id, out var feature)) continue;
                    if (feature.Kind != "skill") continue;
                    names.Add(PayloadText(feature, "name"));
                }
            }
            return names;
        }

        private static bool IsSkillNamed(
            IReadOnlyDictionary<string, FeatureRecord> features, string id, string name)
            => id != null
               && features.TryGetValue(id, out var feature)
               && feature.Kind == "skill"
               && string.Equals(PayloadText(feature, "name"), name, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// 解析激活集里启用的技能；内容哈希与登记不一致时拒绝该技能并给出问题。
        /// </summary>
        public static IReadOnlyList<SkillInfo> Active(
            ActivationRecord activation, IReadOnlyDictionary<string, FeatureRecord> features,
            IReadOnlyList<SkillInfo> skills, out IReadOnlyList<string> problems)
        {
            var active = new List<SkillInfo>();
            var issues = new List<string>();

            foreach (var reference in activation?.Features ?? [])
            {
                if (reference?.Id == null
                    || !reference.Id.StartsWith(FeaturePrefix, StringComparison.Ordinal))
                    continue;

                if (features == null
                    || !features.TryGetValue(reference.Id, out var feature)
                    || feature.Kind != "skill")
                {
                    issues.Add($"{reference.Id}：账本里没有对应的技能特征");
                    continue;
                }

                string name = PayloadText(feature, "name");
                string sha = PayloadText(feature, "sha256");
                var skill = skills?.FirstOrDefault(s =>
                    string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
                if (skill == null)
                {
                    issues.Add($"{name}：技能文件已删除");
                    continue;
                }
                if (!string.IsNullOrEmpty(sha)
                    && !string.Equals(skill.Sha256, sha, StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add($"{name}：技能内容已变更，需重新登记并激活新版本");
                    continue;
                }

                active.Add(skill);
            }

            problems = issues;
            return active;
        }

        private static string PayloadText(FeatureRecord feature, string name)
            => feature.Payload.ValueKind == JsonValueKind.Object
               && feature.Payload.TryGetProperty(name, out var value)
               && value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? ""
                : "";
    }
}
