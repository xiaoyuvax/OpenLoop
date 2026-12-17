using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenLoop.Service.Models;

namespace OpenLoop.Service.Config
{
    /// <summary>用户对一个模型的覆盖项：服务商 /models 不提供名称或上下文时用。</summary>
    public sealed class ModelProps
    {
        /// <summary>显示名称；空表示沿用目录里的名字或 id。</summary>
        public string Name { get; set; } = "";

        /// <summary>上下文窗口（token）；0 表示自动（目录 / 内置表 / 默认值）。</summary>
        public int ContextLimit { get; set; }

        /// <summary>
        /// 调用频率限制（次/分）：发请求前在一分钟窗口里排队，0 = 不限制。
        /// 默认不限制；只由用户在设置里手动填写。
        /// </summary>
        public int CallsPerMinute { get; set; }

        /// <summary>
        /// 模型类型：空 = 未判定（决策模型探测会试）；chat = 文本对话；decision = 决策模型。
        /// 用户手标的类型优先于探测结果，也用来跳过重复探测。
        /// </summary>
        public string Type { get; set; } = "";
    }

    /// <summary>
    /// 应用设置，存放在 %APPDATA%\OpenLoop\settings.json。
    /// 密钥用当前用户 DPAPI 保护后保存，绝不写进工作目录。
    /// </summary>
    public sealed class ProviderConfig
    {
        public string Name { get; set; } = "OpenRouter";
        public string Kind { get; set; } = "openrouter";
        public string BaseUrl { get; set; } = "https://openrouter.ai/api/v1";
        public string KeyProtected { get; set; } = "";
        public List<string> Models { get; set; } = [];

        /// <summary>内置支持的提供商可一键拉取模型；自定义提供商只手动添加。</summary>
        [JsonIgnore]
        public bool AutoModels => !string.Equals(Kind, "custom", StringComparison.OrdinalIgnoreCase);

        /// <summary>插件贡献的提供商：清单目录与 providers 下标，不写进 settings.json。</summary>
        [JsonIgnore]
        public string PluginDirectory { get; set; }
        [JsonIgnore]
        public int PluginProviderIndex { get; set; }
        [JsonIgnore]
        public string PluginId { get; set; }
        [JsonIgnore]
        public string PluginName { get; set; }
        [JsonIgnore]
        public string PluginRawBaseUrl { get; set; }
        [JsonIgnore]
        public string PluginRawModelsUrl { get; set; }
        [JsonIgnore]
        public string PluginRawModelPrefix { get; set; }

        /// <summary>插件清单里声明的模型；与下拉里看到的全量清单相减就得到 modelsUrl 发现的部分。</summary>
        [JsonIgnore]
        public List<string> PluginDeclaredModels { get; set; } = [];

        /// <summary>打开设置页时插件贡献的全量模型（写回时据此区分声明/发现）。</summary>
        [JsonIgnore]
        public List<string> PluginKnownModels { get; set; } = [];

        /// <summary>插件提供商当前是否可用（地址解析成功 / 服务已就绪）。</summary>
        [JsonIgnore]
        public bool PluginReady { get; set; }

        /// <summary>内置提供商（OpenCode / dsh）：只读展示，不写 settings.json，也不来自插件清单。</summary>
        [JsonIgnore]
        public bool Builtin { get; set; }

        [JsonIgnore]
        public string BuiltinStatus { get; set; }

        [JsonIgnore]
        public string BuiltinSource { get; set; }

        /// <summary>是否支持「重新探测」（目前只有 OpenCode）。</summary>
        [JsonIgnore]
        public bool CanProbe { get; set; }

        /// <summary>插件密钥只在内存里给拉取/测试用，绝不落盘。</summary>
        [JsonIgnore]
        public string RuntimeKey { get; set; }

        [JsonIgnore]
        public bool IsPlugin => !string.IsNullOrWhiteSpace(PluginDirectory);
    }

    /// <summary>外部 ACP agent 条目：命令 + 参数 + 模型 id 前缀。</summary>
    public sealed class AcpAgentEntry
    {
        public string Name { get; set; } = "";
        public string Command { get; set; } = "";
        public List<string> Args { get; set; } = [];
        public string ModelPrefix { get; set; } = "";
    }

    public sealed class AppSettings
    {
        public string BaseUrl { get; set; } = "https://openrouter.ai/api/v1";
        public string Model { get; set; } = "openrouter/free";
        public string KeyProtected { get; set; } = "";
        public string Workspace { get; set; } = "";

        /// <summary>
        /// OpenCode 兼容端点（同源 fork 如 devEco code）：手动 url（空 = 按发现链找 service.json）。
        /// </summary>
        public string OpenCodeUrl { get; set; } = "";

        /// <summary>OpenCode 兼容端点的 Basic 密码（DPAPI 保护，同 KeyProtected 口径）。</summary>
        public string OpenCodePasswordProtected { get; set; } = "";

        /// <summary>OpenCode 兼容端点的 discovery/service.json 路径（空 = 默认发现链）。</summary>
        public string OpenCodeDiscoveryFile { get; set; } = "";

        /// <summary>dsh 的命令（默认 PATH 里的 <c>dsh</c>）；模型 id 以 <c>dsh/</c> 开头时走 ACP。</summary>
        public string DshCommand { get; set; } = "dsh";

        /// <summary>dsh 的 profile 名（默认 <c>acp</c>）。</summary>
        public string DshProfile { get; set; } = "acp";

        /// <summary>
        /// 外部 ACP agent 条目列表（每条含命令、参数与模型 id 前缀）。空 = 沿用旧的
        /// <see cref="DshCommand"/> / <see cref="DshProfile"/> 作为默认 dsh 条目。
        /// </summary>
        public List<AcpAgentEntry> AcpAgents { get; set; } = [];

        /// <summary>
        /// 生效的 ACP 条目：显式列表优先；没配时由旧的 DshCommand/DshProfile 折算出一个 dsh 条目（args 含 --profile）。
        /// 条目字段缺省时补默认值（命令 dsh、名取命令文件名、前缀 &lt;name&gt;/）。
        /// </summary>
        public IReadOnlyList<AcpAgentEntry> ResolveAcpAgents()
        {
            var entries = new List<AcpAgentEntry>();
            foreach (var raw in AcpAgents ?? [])
            {
                if (raw == null) continue;
                string command = string.IsNullOrWhiteSpace(raw.Command) ? "dsh" : raw.Command.Trim();
                string name = string.IsNullOrWhiteSpace(raw.Name) ? CommandStem(command) : raw.Name.Trim();
                string prefix = string.IsNullOrWhiteSpace(raw.ModelPrefix) ? name + "/" : raw.ModelPrefix.Trim();
                if (!prefix.EndsWith('/')) prefix += "/";
                entries.Add(new AcpAgentEntry
                {
                    Name = name,
                    Command = command,
                    Args = (raw.Args ?? []).Where(a => a != null).ToList(),
                    ModelPrefix = prefix
                });
            }
            if (entries.Count > 0) return entries;

            string legacyCommand = string.IsNullOrWhiteSpace(DshCommand) ? "dsh" : DshCommand.Trim();
            string legacyProfile = string.IsNullOrWhiteSpace(DshProfile) ? "acp" : DshProfile.Trim();
            entries.Add(new AcpAgentEntry
            {
                Name = "dsh",
                Command = legacyCommand,
                Args = legacyProfile.Length == 0 ? [] : ["--profile", legacyProfile],
                ModelPrefix = "dsh/"
            });
            return entries;
        }

        private static string CommandStem(string command)
        {
            try
            {
                string stem = Path.GetFileNameWithoutExtension(command.Trim());
                if (!string.IsNullOrWhiteSpace(stem)) return stem;
            }
            catch
            {
            }
            return "acp";
        }

        /// <summary>
        /// 设置页文本格式 ↔ 条目列表：每行 <c>name | command arg1 arg2 | modelPrefix</c>（前缀可省，缺省 &lt;name&gt;/）。
        /// 参数里需要空格时用双引号包住。空行与 # 开头的行忽略。
        /// </summary>
        public static string FormatAcpAgents(IEnumerable<AcpAgentEntry> entries)
        {
            var lines = new List<string>();
            foreach (var entry in entries ?? [])
            {
                if (entry == null) continue;
                var args = string.Join(" ", (entry.Args ?? []).Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));
                string command = string.IsNullOrWhiteSpace(args) ? entry.Command ?? "" : (entry.Command ?? "") + " " + args;
                lines.Add($"{entry.Name} | {command} | {entry.ModelPrefix}");
            }
            return string.Join(Environment.NewLine, lines);
        }

        public static List<AcpAgentEntry> ParseAcpAgents(string text)
        {
            var list = new List<AcpAgentEntry>();
            if (string.IsNullOrWhiteSpace(text)) return list;
            foreach (string rawLine in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                string[] parts = line.Split('|');
                string name = parts.Length > 0 ? parts[0].Trim() : "";
                string commandLine = parts.Length > 1 ? parts[1].Trim() : "";
                string prefix = parts.Length > 2 ? parts[2].Trim() : "";
                var tokens = SplitArgs(commandLine);
                if (tokens.Count == 0) continue;
                string command = tokens[0];
                if (name.Length == 0) name = CommandStem(command);
                if (prefix.Length == 0) prefix = name + "/";
                if (!prefix.EndsWith('/')) prefix += "/";
                list.Add(new AcpAgentEntry
                {
                    Name = name,
                    Command = command,
                    Args = tokens.Skip(1).ToList(),
                    ModelPrefix = prefix
                });
            }
            return list;
        }

        private static List<string> SplitArgs(string line)
        {
            var tokens = new List<string>();
            if (string.IsNullOrWhiteSpace(line)) return tokens;
            var current = new System.Text.StringBuilder();
            bool quoted = false;
            foreach (char c in line)
            {
                if (c == '"') { quoted = !quoted; continue; }
                if (char.IsWhiteSpace(c) && !quoted)
                {
                    if (current.Length > 0) { tokens.Add(current.ToString()); current.Clear(); }
                    continue;
                }
                current.Append(c);
            }
            if (current.Length > 0) tokens.Add(current.ToString());
            return tokens;
        }

        /// <summary>事件驱动：攒够新证据就自己开一轮演进（默认关，会花模型调用）。</summary>
        public bool AutoEvolve { get; set; }

        /// <summary>自动演进要攒多少条新的运行记录。</summary>
        public int AutoEvolveRuns { get; set; } = 5;

        /// <summary>两次自动演进之间的冷却分钟数。</summary>
        public int AutoEvolveCooldownMinutes { get; set; } = 60;

        /// <summary>每个工作区每天最多自动跑几轮。</summary>
        public int AutoEvolvePerDay { get; set; } = 3;

        /// <summary>自动采纳阈值（§7.3）：候选有效评测数下限。</summary>
        public int AutoAdoptMinEvals { get; set; } = 5;

        /// <summary>自动采纳阈值（§7.3）：胜率下限（胜/(胜+负)）。</summary>
        public double AutoAdoptWinRate { get; set; } = 0.70;

        /// <summary>两次自动采纳之间的冷却分钟数（§7.3）。</summary>
        public int AutoAdoptCooldownMinutes { get; set; } = 60;

        /// <summary>每个工作区每天最多自动采纳几次（§7.3）。</summary>
        public int AutoAdoptPerDay { get; set; } = 1;

        /// <summary>
        /// 自动迭代：源码提交攒够、工作树干净时，壳在启动安定后提示并倒计时换 A/I（有会话在跑先问）。
        /// 对象是二进制，和只改激活集的 <see cref="AutoEvolve"/> 是两件事；默认关，会中断正在跑的会话。
        /// </summary>
        public bool AutoIterate { get; set; }

        /// <summary>
        /// 自动核验：账本里可 Puppet 核验的回归项攒够 <see cref="AutoVerifyRuns"/> 条时，I 自动起一个核验 Loop 会话
        /// （用户可见、可中止），与自动迭代互斥排队。
        /// </summary>
        public bool AutoVerify { get; set; }

        /// <summary>自动核验要攒多少条可 Puppet 核验的回归项。</summary>
        public int AutoVerifyRuns { get; set; } = 16;

        /// <summary>多提供商配置；旧的单 BaseUrl/KeyProtected 仍作为回退。</summary>
        public List<ProviderConfig> Providers { get; set; } = [];

        /// <summary>按模型 id 的用户覆盖：显示名称、上下文上限（服务商接口不报这些值时用）。</summary>
        /// <remarks>
        /// 键 = 模型 id。同一模型登记在多个提供商（AMD/AMD2/AMD3 同放一个 id）时，
        /// 键必须带 @提供商 后缀（如 <c>d3@AMD2</c>）才各自独立；裸名键 = 全局兜底，
        /// 只对没有显式带后缀条目的模型生效（<see cref="PropsFor"/> / <see cref="ModelDisabled"/> 同口径）。
        /// </remarks>
        public Dictionary<string, ModelProps> ModelProps { get; set; } = [];

        /// <summary>用户在设置里停用的模型 id：仍保留配置，但不进模型下拉。</summary>
        public List<string> DisabledModels { get; set; } = [];

        /// <summary>
        /// 该模型是否被用户停用（id 不区分大小写；带 @提供商 的写法与裸名视为同一个）。
        /// </summary>
        public bool ModelDisabled(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return false;
            string key = id.Trim();
            // 同一模型登记在多个提供商时停用必须逐家独立：带 @提供商 后缀的 id 只匹配同后缀条目，
            // 不再回落到裸名（否则 AMD 停用会把 AMD2/AMD3 的同名模型一起关掉）。
            if (key.IndexOf('@') > 0 && HasProviderSuffix(key)) return (DisabledModels ?? []).Any(m =>
                string.Equals(m?.Trim(), key, StringComparison.OrdinalIgnoreCase));
            return (DisabledModels ?? []).Any(m =>
            {
                string other = m?.Trim();
                return string.Equals(other, key, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(other, BareModel(key), StringComparison.OrdinalIgnoreCase);
            });
        }

        /// <summary>工具栏选中的生图档位（"1:1" / "16:9" / "9:16"；空 = 自动，不注入参数）。</summary>
        public string ImageProfile { get; set; } = "";

        /// <summary>最近用过的模型 id，最近在前（下拉置顶用）。</summary>
        public List<string> RecentModels { get; set; } = [];

        /// <summary>登记为决策模型的模型 id（记忆账本「决策引擎」下拉的候选；空 = 没有候选，分诊回落文本模型）。</summary>
        public List<string> DecisionModels { get; set; } = [];

        /// <summary>记忆账本分诊用的决策模型（用户手动选过的最后一次选择；空 = 没选过，走程序默认）。</summary>
        public string DecisionModel { get; set; } = "";

        /// <summary>取一个模型的覆盖项（id 不区分大小写）；没有则返回 null。</summary>
        public ModelProps PropsFor(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || ModelProps == null || ModelProps.Count == 0) return null;
            string key = id.Trim();
            if (ModelProps.TryGetValue(key, out var exact)) return exact;
            foreach (var pair in ModelProps)
                if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase)) return pair.Value;
            // 同一模型登记在多个提供商时，配置页按「模型@提供商」落键（见 SettingsForm），
            // 但历史上/设置里仍可能只有裸名键（全局默认）：只在没有带后缀条目时回落到裸名，
            // 避免 AMD2 的用户覆盖被 AMD 的同名模型吃走（AMD/AMD2/AMD3 同放一个 id 的场景）。
            if (HasProviderSuffix(key))
            {
                // 共享模型必须逐家独立：这一家没有自己的条目就是没有，不回落裸名（裸名键属于另一家）。
                if (SharedModel(BareModel(key))) return null;
                string suffixed = Suffixed(key);
                if (HasExactEntry(suffixed)) return null;   // 这一家有自己的条目：不回落裸名，别串台
            }
            string bare = BareModel(key);
            if (string.Equals(bare, key, StringComparison.Ordinal)) return null;
            if (ModelProps.TryGetValue(bare, out var byBare)) return byBare;
            foreach (var pair in ModelProps)
                if (string.Equals(pair.Key, bare, StringComparison.OrdinalIgnoreCase)) return pair.Value;
            return null;
        }

        /// <summary>按当前提供商给模型 id 加 @提供商 后缀（模型名本身不含 @ 时才有意义）；没有提供商则原样返回。</summary>
        public string Suffixed(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return model;
            string key = model.Trim();
            string bare = BareModel(key);
            if (!string.Equals(bare, key, StringComparison.Ordinal)) return key;   // 已带后缀
            var owner = ProviderFor(key);
            return owner == null ? key : bare + "@" + owner.Name;
        }

        /// <summary>配置页/决策引擎落逐模型覆盖与停用用的规范键：同名模型在多个提供商时 = 裸名@提供商，否则裸名。</summary>
        public string PropsKey(string model, string providerName)
        {
            string bare = BareModel(model);
            if (string.IsNullOrWhiteSpace(providerName) || !SharedModel(bare)) return bare;
            return bare + "@" + providerName;
        }

        /// <summary>该模型是否登记在多个提供商（同名模型，需要按提供商分键）。</summary>
        public bool SharedModel(string model)
        {
            string bare = BareModel(model);
            int owners = 0;
            foreach (var provider in Providers ?? [])
                if ((provider.Models ?? []).Contains(bare, StringComparer.OrdinalIgnoreCase))
                    if (++owners > 1) return true;
            return false;
        }

        private bool HasProviderSuffix(string id) => !string.Equals(BareModel(id), id, StringComparison.Ordinal);

        private bool HasExactEntry(string key)
            => ModelProps?.ContainsKey(key) == true
                || ModelProps?.Keys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) == true;

        /// <summary>该模型的调用频率限制（次/分）；0 = 不限制（默认）。</summary>
        public int CallsPerMinuteFor(string id) => Math.Max(0, PropsFor(id)?.CallsPerMinute ?? 0);

        /// <summary>记住的最近用过的模型条数上限（够排满各提供商的前三个）。</summary>
        private const int RecentLimit = 60;

        /// <summary>记一次模型使用：挪到最前、去重、超上限截掉最早的。调用方负责 Save。</summary>
        public void RecordRecentModel(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return;
            string trimmed = id.Trim();
            var recent = RecentModels ??= [];
            recent.RemoveAll(m => string.Equals(m, trimmed, StringComparison.OrdinalIgnoreCase));
            recent.Insert(0, trimmed);
            if (recent.Count > RecentLimit) recent.RemoveRange(RecentLimit, recent.Count - RecentLimit);
        }

        /// <summary>启用协作会话：发起方可以分解任务、启动并监测同工作区的平级协作会话。</summary>
        public bool EnableCollab { get; set; }

        /// <summary>协作监测的轮询间隔（秒）：会话状态有变化才插消息，没变化不打扰。</summary>
        public int CollabPollSeconds { get; set; } = 30;

        /// <summary>协作会话默认沿用发起方上下文（复用前缀缓存）；单个任务可用 reuse 覆盖。</summary>
        public bool CollabReuseContext { get; set; } = true;

        /// <summary>已使用的项目（工作区路径），用于启动时恢复项目列表。</summary>
        public List<string> Projects { get; set; } = [];

        /// <summary>上次打开的标签页：w|会话id / l|工作区|Loop会话id，启动时按顺序摆回。</summary>
        public List<string> OpenTabs { get; set; } = [];

        /// <summary>上次选中的标签页键（OpenTabs 里的一个）；空 = 会话总览。</summary>
        public string ActiveTab { get; set; } = "";

        /// <summary>固定到页签栏头部的会话（键同 OpenTabs：w|会话id / l|工作区|Loop会话id）。</summary>
        public List<string> PinnedTabs { get; set; } = [];

        /// <summary>配色：light / dark / grayblue。</summary>
        public string Theme { get; set; } = "light";

        /// <summary>界面字体档位：default = 当前默认（9pt）/ large = 大号（12pt）。空 = default。</summary>
        public string UiFontScale { get; set; } = "";

        /// <summary>界面语言：zh / en（卫星程序集）。</summary>
        public string Language { get; set; } = "";

        /// <summary>模型下拉默认只列免费模型。</summary>
        public bool OnlyFreeModels { get; set; } = true;

        /// <summary>新会话的「思考与工具过程」默认展开。</summary>
        public bool ThinkingExpandedByDefault { get; set; }

        /// <summary>
        /// 流式输出样式：round（按轮，工具行在思维区）/ step（按步，工具行在思维区）/
        /// step-tools（按步，工具行在正文）。空 = round。
        /// </summary>
        public string StreamStyle { get; set; } = "";

        /// <summary>正文按 markdown 渲染的字符上限；超过改用纯文本（默认 3000）。</summary>
        public int MarkdownMaxChars { get; set; } = 3000;

        /// <summary>
        /// 宽模式：聊天区（聊天流 + 输入框 + 工具条）铺满可用宽度，不居中留白，滚动条正常；
        /// 打开左右侧栏时聊天区跟着压缩。默认 false = 窄模式（聊天区收窄到工具条排满的宽度，
        /// 居中两侧留白，隐藏原生滚动条只剩滚轮滚动）。
        /// </summary>
        public bool WideMode { get; set; }

        /// <summary>
        /// 壳侧闲置对象回收分钟数（设置 → 普通 →「闲置对象回收」）：5 / 15 / 30，0 = 不回收。
        /// null = 未设置，按工作区账本 limit.browser_idle（默认 30）。
        /// </summary>
        public int? IdleRecycleMinutes { get; set; }

        /// <summary>
        /// 旧版窄模式开关（设置键 <c>NarrowMode</c>）：开 = 聊天区收窄 = 宽模式关。
        /// 只用于读旧 settings.json，加载时经 <see cref="Migrate"/> 折进 <see cref="WideMode"/> 后置回 null，
        /// 不再写回旧键。文件里没有该键（null）= 从未设置过，保持新默认（窄）。
        /// </summary>
        [JsonPropertyName("NarrowMode")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? NarrowMode { get; set; }

        /// <summary>完全许可：关闭路径边界、命令审批与环境隔离（仅交互 Worker）。</summary>
        public bool FullAccess { get; set; }

        /// <summary>自动审批：一切工具调用都不再询问（路径/环境隔离仍按设置生效）。</summary>
        public bool AutoApprove { get; set; }

        /// <summary>安全回顾：会话收尾时若本轮有安全相关动作，插入一轮回顾（工作区可在详情页覆盖）。</summary>
        public bool SecurityReview { get; set; } = true;

        /// <summary>
        /// Agent 问题记账：是否给会话提供 findings 记录工具（RecordFinding / RecordRegression /
        /// MarkFinding / ReportHost）与对应的操作原则。关闭后这些工具不出现、系统提示词也不再提。
        /// 安全回顾依赖它落账：关掉记账时安全回顾条目无处可写（仍会发回顾通知，结论只能写正文）。
        /// </summary>
        public bool EnableFindings { get; set; } = true;

        /// <summary>WebFetch 的联网策略：off（不提供）/ ask（每次审批）/ allow（直接抓取，默认）。</summary>
        public string WebFetchMode { get; set; } = "allow";

        /// <summary>ReadFile 工具强化（骨架 + pattern 定向 + 内存缓存）。默认开。</summary>
        public bool ReadFileBoost { get; set; } = true;

        /// <summary>工具输出压缩（大输出收编 + 按类型抽提）。默认开。</summary>
        public bool ToolOutputCompress { get; set; } = true;

        /// <summary>
        /// 禁用原生 Shell：内置通道（OpenCode）的会话不提供运行时自带的 shell 工具，
        /// 命令只走宿主 Shell（超时/后台/输出上限受控）。默认开；关掉后原生 shell 按审批执行。
        /// </summary>
        public bool DisableNativeShell { get; set; } = true;

        /// <summary>记住的审批（全局）：所有工作区的工作目录外访问都许可；工作区级豁免见 WorkspacePermissions。</summary>
        public bool AllowOutsideWorkspace { get; set; }

        /// <summary>记住的审批（全局）：所有工作区的风险操作都许可；工作区级豁免见 WorkspacePermissions。</summary>
        public bool AllowSensitiveActions { get; set; }

        /// <summary>是否把 AGENTS.md（全局 + 项目）注入系统提示词。</summary>
        public bool UseAgentsMd { get; set; } = true;

        /// <summary>推理强度：low / medium / high，空表示交给模型默认。</summary>
        public string ReasoningEffort { get; set; } = "";

        /// <summary>非空时，Loop 的构思交给这个外部进程（argv 数组，stdin 收提示词）。</summary>
        public List<string> LoopCommand { get; set; } = [];

        /// <summary>上次窗口位置/尺寸（多屏下用于重启后回到同一屏幕）。</summary>
        public int WindowX { get; set; } = int.MinValue;
        public int WindowY { get; set; } = int.MinValue;
        public int WindowWidth { get; set; }
        public int WindowHeight { get; set; }
        public bool WindowMaximized { get; set; }

        /// <summary>关系视图是否画留言板私信（虚线）；默认开。</summary>
        public bool GraphShowPrivate { get; set; } = true;

        private static string Dir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenLoop");

        /// <summary>SettingsMan 解析全局设置文件的目录（测试可重定向）。</summary>
        internal static string GlobalDir => Dir;

        private static string FilePath => Path.Combine(Dir, "settings.json");

        /// <summary>用户级全局约定：%APPDATA%\OpenLoop\AGENTS.md。</summary>
        public static string GlobalAgentsPath => Path.Combine(Dir, "AGENTS.md");

        /// <summary>用户级全局技能库：%APPDATA%\OpenLoop\skills（同名时工作区技能优先）。</summary>
        public static string GlobalSkillsPath => Path.Combine(Dir, "skills");

        /// <summary>全局技能的启用开关：%APPDATA%\OpenLoop\skills.json（disabled 名单，未列出=启用）。</summary>
        public static string GlobalSkillsStatePath => Path.Combine(Dir, "skills.json");

        public static AppSettings Load()
        {
            try
            {
                string path = FilePath;
                if (!File.Exists(path)) return Migrate(new AppSettings());
                var settings = JsonSerializer.Deserialize<AppSettings>(ReadText(path),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new AppSettings();
                return Migrate(settings);
            }
            catch
            {
                return new AppSettings();
            }
        }

        /// <summary>
        /// 某个工作区**生效的**设置：全局 + 工作区覆盖层（<c>&lt;workspace&gt;/.openloop/settings.json</c>）。
        /// 没有覆盖层就与 <see cref="Load"/> 等价。只读，不建目录。
        /// </summary>
        public static AppSettings For(string workspace)
        {
            var global = Load();
            var overlay = WorkspaceSettings.Load(workspace);
            return overlay == null ? global : overlay.Apply(global);
        }

        private static AppSettings Migrate(AppSettings settings)
        {
            settings.Providers ??= [];
            foreach (var provider in settings.Providers) provider.Models ??= [];
            settings.ModelProps ??= [];
            settings.RecentModels ??= [];
            settings.DecisionModels ??= [];
            settings.DecisionModel ??= "";
            settings.DisabledModels ??= [];
            settings.OpenTabs ??= [];
            settings.PinnedTabs ??= [];
            settings.AcpAgents ??= [];
            foreach (var entry in settings.AcpAgents)
            {
                if (entry == null) continue;
                entry.Args ??= [];
            }

            // 旧版「窄模式」开关（NarrowMode）语义反转成「宽模式」（WideMode）：
            // 旧开（窄）→ 宽关；旧关（宽）→ 宽开；从未设置（null）→ 保持新默认（窄 = 宽关）。
            // 折完置回 null，之后保存只写 WideMode、不再写旧键。
            if (settings.NarrowMode.HasValue)
            {
                settings.WideMode = !settings.NarrowMode.Value;
                settings.NarrowMode = null;
            }

            if (settings.Providers.Count == 0 && !string.IsNullOrWhiteSpace(settings.BaseUrl))
            {
                var preset = ProviderPresets.Match(settings.BaseUrl);
                settings.Providers.Add(new ProviderConfig
                {
                    Name = preset?.Name ?? "默认",
                    Kind = preset?.Kind ?? "custom",
                    BaseUrl = settings.BaseUrl,
                    KeyProtected = settings.KeyProtected,
                    Models = string.IsNullOrWhiteSpace(settings.Model) ? [] : [settings.Model]
                });
            }

            // 同一模型登记在多个提供商时，逐模型覆盖/停用必须按「模型@提供商」独立（AMD/AMD2/AMD3 同放一个 id）。
            // 旧设置里只可能有裸名键（全局默认）：把共享模型的裸名键展开成各提供商的带后缀键，
            // 只共享键保留原样；这样修复后 AMD 的属性不会把 AMD2 的同名模型一起改掉。
            SplitSharedBareKeys(settings);
            return settings;
        }

        /// <summary>把「多个提供商共有、且只有裸名键」的模型覆盖/停用展开成逐家带后缀键。</summary>
        private static void SplitSharedBareKeys(AppSettings settings)
        {
            var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ownerCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var provider in settings.Providers)
                foreach (string raw in provider.Models ?? [])
                {
                    string bare = raw?.Trim();
                    if (string.IsNullOrWhiteSpace(bare)) continue;
                    ownerCount[bare] = ownerCount.GetValueOrDefault(bare) + 1;
                    if (ownerCount[bare] > 1) shared.Add(bare);
                }
            if (shared.Count == 0) return;

            foreach (string bare in shared)
            {
                // 键可能是裸名，也可能是 @另一提供商 的旧键；两者都算同一个模型条目的历史形态。
                // 新形态只认「裸名@本提供商」：逐家生成，原先的裸名键去掉。
                settings.ModelProps ??= [];
                if (settings.ModelProps.ContainsKey(bare))
                {
                    var props = settings.ModelProps[bare];
                    foreach (var provider in settings.Providers)
                        if ((provider.Models ?? []).Contains(bare, StringComparer.OrdinalIgnoreCase))
                            settings.ModelProps[$"{bare}@{provider.Name}"] = CloneProps(props);
                    settings.ModelProps.Remove(bare);
                }

                // 停用名单同样展开；带 @后缀 的旧键保持原样（匹配已按后缀精确化）。
                var off = (settings.DisabledModels ?? [])
                    .Where(m => string.Equals(m?.Trim(), bare, StringComparison.OrdinalIgnoreCase))
                    .Select(m => m.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (off.Count > 0)
                {
                    foreach (var provider in settings.Providers)
                        if ((provider.Models ?? []).Contains(bare, StringComparer.OrdinalIgnoreCase)
                            && !settings.DisabledModels.Any(m => string.Equals(m?.Trim(), $"{bare}@{provider.Name}",
                                StringComparison.OrdinalIgnoreCase)))
                            settings.DisabledModels.Add($"{bare}@{provider.Name}");
                    settings.DisabledModels.RemoveAll(m => off.Contains(m?.Trim(), StringComparer.OrdinalIgnoreCase));
                }
            }
        }

        private static ModelProps CloneProps(ModelProps props) => props == null ? new ModelProps() : new ModelProps
        {
            Name = props.Name ?? "",
            ContextLimit = props.ContextLimit,
            CallsPerMinute = props.CallsPerMinute,
            Type = props.Type ?? ""
        };

        /// <summary>
        /// settings.json 的进程内读缓存：文件路径 + 最后写入时间 + 长度没变就直接用上次的文本。
        /// 会话快照会反复取设置（/api/sessions 每次轮询、每个打开着的会话每 250ms 一次），
        /// 每拍都 File.Exists + ReadAllText 是热路径上的同步磁盘 IO；写入口（Save）与文件变化都会失效。
        /// 只缓存文本、每次仍反序列化成新对象：调用方会就地改字段再 Save，不能共享实例。
        /// </summary>
        private static readonly object FileTextGate = new();
        private static (string Path, DateTime WriteAt, long Length, string Text) _fileText;

        private static string ReadText(string path)
        {
            DateTime writeAt;
            long length;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return File.ReadAllText(path);
                writeAt = info.LastWriteTimeUtc;
                length = info.Length;
            }
            catch (IOException)
            {
                return File.ReadAllText(path);
            }

            lock (FileTextGate)
            {
                if (_fileText.Path != null && _fileText.Path == path
                    && _fileText.WriteAt == writeAt && _fileText.Length == length)
                    return _fileText.Text;
            }

            string text = File.ReadAllText(path);
            lock (FileTextGate) _fileText = (path, writeAt, length, text);
            return text;
        }

        /// <summary>写完盘让读缓存立刻失效：紧接着的 Load 不该再读到旧文本。</summary>
        private static void InvalidateText()
        {
            lock (FileTextGate) _fileText = default;
        }

        /// <summary>SettingsMan 原子写盘后让本进程读缓存失效（不经 Save 的写路径）。</summary>
        internal static void InvalidateCache() => InvalidateText();

        /// <summary>去掉模型 id 末尾的 @提供商（同一模型登记在多个提供商时用来区分端点）；后缀不是提供商名时原样返回。</summary>
        public string BareModel(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return id;
            string text = id.Trim();
            int at = text.LastIndexOf('@');
            if (at <= 0 || at >= text.Length - 1) return text;
            string suffix = text[(at + 1)..];
            return (Providers ?? []).Any(p => string.Equals(p.Name, suffix, StringComparison.OrdinalIgnoreCase))
                ? text[..at]
                : text;
        }

        /// <summary>找到该模型的提供商：@提供商 后缀优先，否则取第一个包含该模型的提供商。</summary>
        public ProviderConfig ProviderFor(string model)
        {
            if (string.IsNullOrWhiteSpace(model)) return null;
            string id = model.Trim();
            string bare = BareModel(id);
            if (!string.Equals(bare, id, StringComparison.Ordinal))
            {
                string suffix = id[(bare.Length + 1)..];
                var named = (Providers ?? []).FirstOrDefault(p =>
                    string.Equals(p.Name, suffix, StringComparison.OrdinalIgnoreCase));
                if (named != null) return named;
            }
            return (Providers ?? []).FirstOrDefault(p =>
                (p.Models ?? []).Any(m => string.Equals(m, bare, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>该模型应使用的接口地址与密钥（找不到提供商时回退旧字段）。</summary>
        public (string BaseUrl, string Key) EndpointFor(string model)
        {
            if (OpenCodeHub.IsModel(model)) return (OpenCodeHub.Url, "");

            var provider = ProviderFor(model)
                ?? Providers.FirstOrDefault(p =>
                    string.Equals(p.Kind, "openrouter", StringComparison.OrdinalIgnoreCase));
            if (provider == null) return (BaseUrl, ResolveKey(this));
            return (provider.BaseUrl, ResolveKey(provider));
        }

        public static string ResolveKey(ProviderConfig provider)
        {
            if (!string.IsNullOrWhiteSpace(provider?.RuntimeKey)) return provider.RuntimeKey;
            string key = Unprotect(provider?.KeyProtected);
            if (!string.IsNullOrWhiteSpace(key)) return key;
            return (provider?.Kind ?? "").Trim().ToLowerInvariant() switch
            {
                "openrouter" => Environment.GetEnvironmentVariable("OPENROUTER_API_KEY") ?? "",
                "openai" => Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? "",
                "teamorouter" => Environment.GetEnvironmentVariable("TEAMOROUTER_API_KEY")
                    ?? Environment.GetEnvironmentVariable("TEMOROUTER_API_KEY") ?? "",
                _ => ""
            };
        }

        private static readonly object SaveGate = new();
        private const string SaveMutexName = "OpenLoop.settings";
        private static Mutex _saveMutex;

        /// <summary>
        /// 壳与 A/I 都会存这份设置（设置页、Web 设置端点、各 handler）。写必须是「唯一临时名 + 替换」：
        /// 直接覆盖写在中途崩掉会留下半截 JSON，下一次 Load 解析失败退回默认值，用户所有配置一次清空。
        /// </summary>
        public void Save()
        {
            Directory.CreateDirectory(Dir);
            lock (SaveGate)
            {
                bool locked = false;
                try
                {
                    try
                    {
                        _saveMutex ??= new Mutex(false, SaveMutexName);
                        locked = _saveMutex.WaitOne(TimeSpan.FromSeconds(5));
                    }
                    catch (AbandonedMutexException)
                    {
                        locked = true;   // 上个进程没释放就退了，锁现在归我们
                    }
                    catch
                    {
                        // 环境不支持命名锁：退回进程内锁，总比不写强
                    }

                    string temp = $"{FilePath}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
                    try
                    {
                        File.WriteAllText(temp,
                            JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }),
                            new UTF8Encoding(false));
                        File.Move(temp, FilePath, true);
                    }
                    finally
                    {
                        try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                    }
                }
                finally
                {
                    if (locked)
                    {
                        try { _saveMutex.ReleaseMutex(); } catch { }
                    }
                }
            }
            InvalidateText();
            // shortcut: Unix 无 DPAPI，密钥退化为 0600 设置文件；等接入系统 keyring 再换。
            if (!OperatingSystem.IsWindows())
            {
                try
                {
                    File.SetUnixFileMode(FilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
                catch
                {
                    // 文件系统不支持 unix 权限时只能放弃收紧
                }
            }
        }

        /// <summary>界面用的密钥：优先 DPAPI 存的那份，其次环境变量。</summary>
        public static string ResolveKey(AppSettings settings)
        {
            string key = Unprotect(settings?.KeyProtected);
            if (!string.IsNullOrWhiteSpace(key)) return key;
            return Environment.GetEnvironmentVariable("OPENROUTER_API_KEY")
                ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY")
                ?? "";
        }

        public static string Protect(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";

            // 非 Windows：DPAPI 不可用，落成明文字段（Save 时把设置文件收紧到 0600）
            if (!OperatingSystem.IsWindows())
                return PlainPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(plain));

            try
            {
                byte[] bytes = ProtectedData.Protect(
                    Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
                return Convert.ToBase64String(bytes);
            }
            catch
            {
                return "";
            }
        }

        public static string Unprotect(string protectedBase64)
        {
            if (string.IsNullOrEmpty(protectedBase64)) return "";
            if (protectedBase64.StartsWith(PlainPrefix, StringComparison.Ordinal))
            {
                try { return Encoding.UTF8.GetString(Convert.FromBase64String(protectedBase64[PlainPrefix.Length..])); }
                catch { return ""; }
            }

            if (!OperatingSystem.IsWindows()) return "";
            try
            {
                byte[] bytes = ProtectedData.Unprotect(
                    Convert.FromBase64String(protectedBase64), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch
            {
                return "";
            }
        }

        private const string PlainPrefix = "plain:";
    }
}
