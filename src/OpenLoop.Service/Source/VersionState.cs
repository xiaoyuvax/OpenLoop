using System.Text.Json;
using OpenLoop.Service.Bus;
using OpenLoop.Service.Runtime;

namespace OpenLoop.Service.Source
{
    /// <summary>一个节点上次「成功发布时」的号与指纹；这是升版判断的基准，不是 git 提交。</summary>
    public sealed class NodeState
    {
        public string Version { get; set; }
        public string Fingerprint { get; set; }
        public List<NodeDep> Deps { get; set; } = [];
        public string At { get; set; }
    }

    /// <summary>
    /// 运行态版本基准：<c>versions/state.json</c>，只有 I 写。
    /// 计划阶段把本轮指纹写成 <c>state.pending.json</c>，整轮成功后由 <see cref="Promote"/> 提升；
    /// 失败不提升，下一轮按同样的指纹重试同一个号（号不会连跳）。
    /// </summary>
    public static class VersionState
    {
        public static string FilePath => Path.Combine(AppPaths.VersionsDir, "state.json");
        public static string PendingPath => Path.Combine(AppPaths.VersionsDir, "state.pending.json");

        /// <summary>读基准；文件不存在或读不动返回 null（调用方按「全部污染」处理）。</summary>
        public static Dictionary<string, NodeState> Read() => ReadFile(FilePath);

        public static Dictionary<string, NodeState> ReadFile(string path)
        {
            try
            {
                if (!File.Exists(path)) return null;
                var state = JsonSerializer.Deserialize<Dictionary<string, NodeState>>(
                    File.ReadAllBytes(path), BusProtocol.Json);
                return state == null || state.Count == 0 ? null : state;
            }
            catch
            {
                return null;
            }
        }

        public static void SavePending(Dictionary<string, NodeState> state) => WriteFile(PendingPath, state);

        /// <summary>
        /// 手动回退后把这些角色从基准里去掉：下一轮按「未发布」重编当前源码版本。
        /// 由壳在用户点「退回上一版本」后调用——被退回的 I 可能是旧版，认不了新标记，只能改共享基准。
        /// </summary>
        public static bool Forget(IEnumerable<string> roles, string path = null)
        {
            try
            {
                var state = ReadFile(path ?? FilePath);
                if (state == null) return false;
                bool changed = false;
                foreach (string role in roles ?? [])
                    if (!string.IsNullOrWhiteSpace(role)) changed |= state.Remove(role.Trim());
                if (!changed) return false;
                WriteFile(path ?? FilePath, state);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 整轮成功：pending → state.json。没有 pending 时什么也不做。
        /// <paramref name="keepOld"/> 里的节点这轮没让它参与（比如不换壳的一轮），沿用旧基准——
        /// 记成「已发布」会让下一轮以为壳已经换过了，从此不再升它。
        /// </summary>
        public static bool Promote(params string[] keepOld)
        {
            try
            {
                if (!File.Exists(PendingPath)) return false;
                Directory.CreateDirectory(AppPaths.VersionsDir);
                if (keepOld is { Length: > 0 })
                {
                    var pending = ReadFile(PendingPath);
                    if (pending != null)
                    {
                        KeepOldNodes(pending, ReadFile(FilePath), keepOld);
                        WriteFile(PendingPath, pending);
                    }
                }
                File.Move(PendingPath, FilePath, true);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>把 <paramref name="keepOld"/> 里的节点还原成旧基准（旧基准里没有的就整条去掉）。</summary>
        internal static Dictionary<string, NodeState> KeepOldNodes(
            Dictionary<string, NodeState> pending, Dictionary<string, NodeState> old, string[] keepOld)
        {
            foreach (string role in keepOld ?? [])
            {
                if (old != null && old.TryGetValue(role, out var entry)) pending[role] = entry;
                else pending.Remove(role);
            }
            return pending;
        }

        internal static void WriteFile(string path, Dictionary<string, NodeState> state)
        {
            try
            {
                if (state == null) return;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                string temp = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(state, BusProtocol.Json));
                File.Move(temp, path, true);
            }
            catch
            {
            }
        }
    }
}
