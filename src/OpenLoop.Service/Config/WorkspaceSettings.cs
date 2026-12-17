using System.Text;
using System.Text.Json;

namespace OpenLoop.Service.Config
{
    /// <summary>
    /// 工作区级运行参数覆盖（<c>&lt;workspace&gt;/.openloop/settings.json</c>）。
    ///
    /// 只覆盖运行参数：模型 / 强度 / 生图模型 / 只看免费 / 工具开关 / 工作区权限。
    /// **密钥与提供商清单不进这里**——密钥只在全局那份 settings.json（DPAPI 按用户加密），
    /// 免得散落到每个项目目录。
    ///
    /// 不存在就是「没有覆盖」：读取时退回全局，且**不创建**该文件（只读方法不写盘）。
    /// 由用户显式保存（设置窗口）时才写。
    /// </summary>
    public sealed class WorkspaceSettings
    {
        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        /// <summary>SettingsMan 写覆盖层时复用同一份序列化设置（字段名与读取侧一致）。</summary>
        internal static JsonSerializerOptions JsonOptions => Json;

        public static string PathFor(string workspace)
            => string.IsNullOrWhiteSpace(workspace)
                ? null
                : Path.Combine(Path.GetFullPath(workspace.Trim()), ".openloop", "settings.json");

        public static bool Exists(string workspace)
        {
            string path = PathFor(workspace);
            return path != null && File.Exists(path);
        }

        // ---- 可覆盖的运行参数（null = 不覆盖，用全局）----
        public string Model { get; set; }
        public string ReasoningEffort { get; set; }
        public bool? OnlyFreeModels { get; set; }
        public bool? FullAccess { get; set; }
        public bool? AllowOutsideWorkspace { get; set; }
        public bool? AllowSensitiveActions { get; set; }
        public bool? SecurityReview { get; set; }
        public string WebFetchMode { get; set; }
        public string ImageProfile { get; set; }

        public bool? ReadFileBoost { get; set; }
        public bool? ToolOutputCompress { get; set; }
        public bool? UseAgentsMd { get; set; }

        /// <summary>按模型覆盖上下文上限等属性（键级合并：覆盖层有的键覆盖全局，其它全局键保留）。</summary>
        public Dictionary<string, ModelProps> ModelProps { get; set; }

        /// <summary>读工作区覆盖层；没有/坏文件都返回 null（调用方用全局）。只读，不建目录。</summary>
        public static WorkspaceSettings Load(string workspace)
        {
            string path = PathFor(workspace);
            if (path == null || !File.Exists(path)) return null;
            try
            {
                return JsonSerializer.Deserialize<WorkspaceSettings>(
                    File.ReadAllText(path, Encoding.UTF8), Json);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>写工作区覆盖层（用户显式保存时调用）。原子写，失败抛给调用方。</summary>
        public void Save(string workspace)
        {
            string path = PathFor(workspace);
            if (path == null) throw new ArgumentException("工作区不能为空", nameof(workspace));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // 正式壳与 Bot 壳可能同时保存同一个工作区的覆盖层：临时名不能共用
            string temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json), new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
        }

        /// <summary>
        /// 把覆盖层叠到全局设置上，返回合并后的**副本**（绝不改动传进来的全局那份）。
        /// 这就是「工作区配置覆盖或叠加全局配置」的唯一实现点；
        /// 改副本而不是原地改，是为了让「Bot 换模型」不可能污染正式 OpenLoop 的全局设置。
        /// </summary>
        public AppSettings Apply(AppSettings global)
        {
            var merged = Copy(global ?? new AppSettings());
            if (!string.IsNullOrWhiteSpace(Model)) merged.Model = Model.Trim();
            if (!string.IsNullOrWhiteSpace(ReasoningEffort)) merged.ReasoningEffort = ReasoningEffort.Trim();
            if (OnlyFreeModels.HasValue) merged.OnlyFreeModels = OnlyFreeModels.Value;
            if (FullAccess.HasValue) merged.FullAccess = FullAccess.Value;
            if (AllowOutsideWorkspace.HasValue) merged.AllowOutsideWorkspace = AllowOutsideWorkspace.Value;
            if (AllowSensitiveActions.HasValue) merged.AllowSensitiveActions = AllowSensitiveActions.Value;
            if (SecurityReview.HasValue) merged.SecurityReview = SecurityReview.Value;
            if (!string.IsNullOrWhiteSpace(WebFetchMode)) merged.WebFetchMode = WebFetchMode.Trim();
            if (ReadFileBoost.HasValue) merged.ReadFileBoost = ReadFileBoost.Value;
            if (ToolOutputCompress.HasValue) merged.ToolOutputCompress = ToolOutputCompress.Value;
            if (!string.IsNullOrWhiteSpace(ImageProfile)) merged.ImageProfile = ImageProfile.Trim();
            if (UseAgentsMd.HasValue) merged.UseAgentsMd = UseAgentsMd.Value;
            if (ModelProps != null)
            {
                merged.ModelProps ??= [];
                foreach (var pair in ModelProps)
                {
                    if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                    merged.ModelProps[pair.Key] = pair.Value ?? new ModelProps();
                }
            }
            return merged;
        }

        /// <summary>
        /// 深拷贝一份设置（覆盖层只改运行参数，但合并结果会被调用方继续改，
        /// 不能与全局那份共享同一个对象——ProviderConfig / Models 这类列表也得断开）。
        /// </summary>
        private static AppSettings Copy(AppSettings source)
        {
            var json = JsonSerializer.Serialize(source);
            var copy = JsonSerializer.Deserialize<AppSettings>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new AppSettings();
            return copy;
        }

        /// <summary>从当前生效设置里抠出覆盖层（设置窗口保存 Bot 参数时用）。</summary>
        public static WorkspaceSettings Capture(AppSettings settings)
        {
            var s = settings ?? new AppSettings();
            return new WorkspaceSettings
            {
                Model = s.Model,
                ReasoningEffort = s.ReasoningEffort,
                OnlyFreeModels = s.OnlyFreeModels,
                FullAccess = s.FullAccess,
                AllowOutsideWorkspace = s.AllowOutsideWorkspace,
                AllowSensitiveActions = s.AllowSensitiveActions,
                SecurityReview = s.SecurityReview,
                WebFetchMode = s.WebFetchMode,
                ReadFileBoost = s.ReadFileBoost,
                ToolOutputCompress = s.ToolOutputCompress,
                UseAgentsMd = s.UseAgentsMd
            };
        }
    }
}
