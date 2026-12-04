using OpenLoop.Core.Agent;

namespace OpenLoop.Service.Web
{
    /// <summary>
    /// 留言板私信（say 带 to，或在正文里 @ 一个会话）的目标解析：只认同工作区的会话。
    /// 私信写在目标会话所在的板上（Worker→@A、Loop→@I），由目标进程自己的 <see cref="PeerInbox"/>
    /// 在进程内取出并推进队列——不走 /api/*，也不经端口。
    /// </summary>
    public static class PeerDelivery
    {
        /// <summary>
        /// 把 to 解析成同工作区的会话 id：全 id 命中直接用；否则按前缀唯一命中，把完整 id 带回来；
        /// 第二个返回值非空 = 不投递的原因（给发言方看）。
        /// 拿不到工作区（会话没登记工作区）或读不到留言板时不做限制，照原样投。
        /// </summary>
        internal static (string Id, string Refusal) Resolve(string to)
        {
            string target = (to ?? "").Trim().TrimStart('@');
            if (target.Length == 0) return (target, null);

            string workspace = AgentIdentity.Workspace;
            if (string.IsNullOrWhiteSpace(workspace)) return (target, null);

            var peers = SameWorkspacePeers(workspace, AgentIdentity.Id);
            if (peers.Count == 0) return (target, null);   // 留言板读不到：不拿它当拒绝理由

            var exact = peers.FirstOrDefault(p => Matches(p.Id, target));
            if (exact != null) return (exact.Id, null);

            var prefixed = peers.Where(p => Matches(p.Id, target)).ToList();
            if (prefixed.Count == 1) return (prefixed[0].Id, null);
            if (prefixed.Count > 1)
                return (target, $"（to=\"{to}\" 命中了多个同工作区会话：{string.Join("、", prefixed.Select(p => p.Id))}；请写全 id）");

            return (target, $"（{to} 不是本工作区的会话：定向留言只投同工作区，未发送）");
        }

        /// <summary>
        /// 正文里的 @：找出第一个命中同工作区会话的 @token（@A-xxxx / @I-xxxx / @前缀）。
        /// 没有就用 <c>to</c>；两者都没有返回 null（= 广播，要对方自己来读）。
        /// </summary>
        internal static string MentionOf(string text, string fallback = null)
        {
            string explicitTo = (fallback ?? "").Trim().TrimStart('@');
            if (explicitTo.Length == 0 && (string.IsNullOrWhiteSpace(text) || !text.Contains('@'))) return null;

            string workspace = AgentIdentity.Workspace;
            if (string.IsNullOrWhiteSpace(workspace)) return explicitTo.Length > 0 ? explicitTo : null;
            var peers = SameWorkspacePeers(workspace, AgentIdentity.Id);
            if (peers.Count == 0) return explicitTo.Length > 0 ? explicitTo : null;

            // 显式 to 也补成完整 id：留言板上按完整 id 记账，目标才能在自己的 chat 里看到这条私信
            if (explicitTo.Length > 0)
            {
                var exact = peers.FirstOrDefault(p => Matches(p.Id, explicitTo));
                if (exact != null) return exact.Id;
                var prefixed = peers.Where(p => Matches(p.Id, explicitTo)).ToList();
                return prefixed.Count == 1 ? prefixed[0].Id : explicitTo;
            }

            foreach (string token in Tokens(text))
            {
                string id = token.TrimStart('@');
                if (id.Length <= 2 || !(id.StartsWith("A-", StringComparison.OrdinalIgnoreCase)
                        || id.StartsWith("I-", StringComparison.OrdinalIgnoreCase)
                        || id.StartsWith("loop-", StringComparison.OrdinalIgnoreCase))) continue;
                var hit = peers.FirstOrDefault(p => Matches(p.Id, id));
                if (hit != null) return hit.Id;   // 补成完整 id（@ 只写了前缀也认）
            }
            return null;
        }

        /// <summary>正文里以 @ 开头的词：到空白或标点为止（中文标点也算分隔）。</summary>
        private static IEnumerable<string> Tokens(string text)
        {
            foreach (string raw in text.Split(' ', '\t', '\r', '\n'))
            {
                string word = raw.Trim();
                if (word.Length > 0 && word[0] == '@') yield return word.TrimEnd('，', '。', '、', '；', '：', '！', '？', ',', '.', ';', ':', '!', '?', '）', ')', '」', '"', '\'');
            }
        }

        private static bool Matches(string peerId, string wanted)
            => string.Equals(peerId, wanted, StringComparison.OrdinalIgnoreCase)
               || (peerId ?? "").StartsWith(wanted, StringComparison.OrdinalIgnoreCase)
               // 各种前缀写法归一成裸短 id 再比：to="loop-xxx" / "I-xxx" / "A-xxx" 都能命中同会话（F-4609a2f3）
               || string.Equals(AgentIdentity.Bare(peerId), AgentIdentity.Bare(wanted), StringComparison.OrdinalIgnoreCase)
               || (AgentIdentity.Bare(peerId) ?? "").StartsWith(AgentIdentity.Bare(wanted), StringComparison.OrdinalIgnoreCase);

        private static List<PeerInfo> SameWorkspacePeers(string workspace, string selfId)
        {
            try
            {
                // 合并两块板：Worker 在 @A、Loop 在 @I，同工作区的会话都能作为私信目标
                return SessionBoard.Peers(workspace, selfId, remote: true).ToList();
            }
            catch
            {
                return [];
            }
        }
    }
}
