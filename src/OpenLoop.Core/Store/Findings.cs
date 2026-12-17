using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace OpenLoop.Core.Store
{
    /// <summary>
    /// 一条观察。只记「还没处置、且能分派到某个可改进对象」的问题；
    /// 当场修好的、环境故障、一次性事故不写进来；「测试未做」「视觉核对未做」
    /// 「二进制未替换等换版」这类有时效性、下次构建/换版即失效的进度项也不写。
    /// </summary>
    public sealed class FindingRecord
    {
        public string Id { get; init; }
        public string At { get; init; }

        /// <summary>谁报的：user | loop | worker。</summary>
        public string Source { get; init; }

        /// <summary>分派方向：harness | source | unknown。</summary>
        public string Target { get; init; }

        /// <summary>可改进对象：prompt | skill | rule | limit | guard | code | other。</summary>
        public string Object { get; init; }

        public string Kind { get; init; }
        public string Severity { get; init; }

        /// <summary>
        /// 安全审查等级：high / medium / low（空 = 不是安全审查项）。
        /// 安全审查项由宿主发起的安全回顾评估产出，单列进账本「安全审查」栏，不进 harness/source 分诊。
        /// </summary>
        public string Security { get; init; }
        public string Summary { get; init; }
        public string Evidence { get; init; }
        public string Suggestion { get; init; }

        /// <summary>
        /// 回归核验项（RecordRegression 记的）：改动已落盘、结果要构建/换版/真实操作后才能观察。
        /// 不进演进分诊与派单，只在账本的「人工核验 / Puppet 核验」两栏排队。
        /// </summary>
        public bool Regression { get; init; }

        /// <summary>
        /// 换版目标版本号（RecordRegression 落账时可选填）：当前运行版本低于它时该回归核验项被冻结，
        /// 不能核验、不能改状态（可删除放弃），直到换版达标才解冻。空 = 没有版本门槛。
        /// </summary>
        public string VerifyVersion { get; init; }

        /// <summary>
        /// 记忆类条目（M-）：finding 作为可寻址的记忆索引（见 docs/DESIGN-MEMORY.md）。
        /// 不参与 harness/source 分诊，也不进「未分诊」栏；topic 是可选短标签。
        /// </summary>
        public bool Memory { get; init; }
        public string Topic { get; init; }
    }

    /// <summary>
    /// 账本文件的跨进程锁：A 与 I 可能同时往同一个工作区的 findings.jsonl / triage.jsonl 追加，
    /// 清理又要整文件重写。用同目录下的 ledger.lock 把「读—改—写」串起来：
    /// 句柄独占、关掉即删（不在账本目录里留文件），拿不到锁最多等 2 秒，
    /// 之后按原样继续（清理侧还有长度校验兜底）。
    /// </summary>
    public static class LedgerFileLock
    {
        private const int WaitMs = 2000;
        private const int StepMs = 10;

        public static IDisposable Acquire(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return null;
            try
            {
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, "ledger.lock");
                for (int waited = 0; ; waited += StepMs)
                {
                    try
                    {
                        return new FileStream(path, FileMode.OpenOrCreate,
                            FileAccess.ReadWrite, FileShare.None, 1,
                            FileOptions.DeleteOnClose);
                    }
                    catch (IOException) when (waited < WaitMs)
                    {
                        Thread.Sleep(StepMs);
                    }
                    catch (Exception)
                    {
                        return null;
                    }
                }
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// findings 的 append-only 账：.openloop/loop/findings.jsonl。
    /// 只追加，不修改账本与 trace；Worker 与 Loop 各记本工作区（Loop 只记 OpenLoop 工作区）。
    /// 处置状态不原地改，另记在 <see cref="FindingTriage"/>。
    /// </summary>
    public static class FindingsLog
    {
        private static readonly object Gate = new();

        private static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string DirectoryPath(string workspace)
            => Path.Combine(workspace, ".openloop", "loop");

        public static string FilePath(string workspace)
            => Path.Combine(DirectoryPath(workspace), "findings.jsonl");

        public static string Append(
            string workspace, string summary,
            string source = "loop", string target = "unknown", string objectKind = "other",
            string kind = "other", string severity = "info",
            string evidence = null, string suggestion = null, bool regression = false,
            string security = null, string verifyVersion = null,
            bool memory = false, string topic = null)
        {
            if (string.IsNullOrWhiteSpace(workspace))
                throw new ArgumentException("工作区不能为空", nameof(workspace));
            if (string.IsNullOrWhiteSpace(summary))
                throw new ArgumentException("发现摘要不能为空", nameof(summary));

            // 前缀区分四类，避免账本里混在一起：F=普通 findings、V=回归核查项、S=安全回顾项、M=记忆类。
            // 读取端靠 Regression / Security / Memory 字段判类型，不认前缀，旧记录照常可用。
            string kindPrefix = memory ? "M-"
                : !string.IsNullOrWhiteSpace(security) ? "S-"
                : regression ? "V-" : "F-";
            string id = kindPrefix + Guid.NewGuid().ToString("N")[..8];
            string line = JsonSerializer.Serialize(new
            {
                id,
                at = DateTimeOffset.UtcNow.ToString("O"),
                source = string.IsNullOrWhiteSpace(source) ? "loop" : source.Trim(),
                target = string.IsNullOrWhiteSpace(target) ? "unknown" : target.Trim(),
                @object = string.IsNullOrWhiteSpace(objectKind) ? "other" : objectKind.Trim(),
                kind = string.IsNullOrWhiteSpace(kind) ? "other" : kind.Trim(),
                severity = string.IsNullOrWhiteSpace(severity) ? "info" : severity.Trim(),
                summary = summary.Trim(),
                evidence = evidence?.Trim(),
                suggestion = suggestion?.Trim(),
                regression,
                verifyVersion = string.IsNullOrWhiteSpace(verifyVersion) ? null : verifyVersion.Trim(),
                security = string.IsNullOrWhiteSpace(security) ? null : security.Trim().ToLowerInvariant(),
                memory,
                topic = string.IsNullOrWhiteSpace(topic) ? null : topic.Trim()
            }, Json);

            lock (Gate)
            {
                // 清理会整文件重写这本账：追加也走同一把跨进程锁，别在重写窗口里插一条进去
                using (LedgerFileLock.Acquire(DirectoryPath(workspace)))
                {
                    Directory.CreateDirectory(DirectoryPath(workspace));
                    File.AppendAllText(FilePath(workspace), line + "\n", new UTF8Encoding(false));
                }
            }
            StateWriteNotify.Raise(workspace, "findings");
            return id;
        }

        /// <summary>按落盘顺序读回；坏行跳过（旧行没有 source/target/object 时按默认值读）。</summary>
        public static IReadOnlyList<FindingRecord> Read(string workspace)
        {
            string path = FilePath(workspace);
            if (!File.Exists(path)) return [];
            var list = new List<FindingRecord>();
            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    var record = JsonSerializer.Deserialize<FindingRecord>(line, Json);
                    if (record?.Id != null) list.Add(record);
                }
                catch (JsonException)
                {
                    // 一条坏行不影响后面的证据
                }
            }
            return list;
        }
    }
}
