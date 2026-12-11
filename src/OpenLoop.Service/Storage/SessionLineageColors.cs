using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenLoop.Service.Storage
{
    /// <summary>
    /// 关系图配色（纯逻辑，壳只按结果取色）：一条 lineage（无向连通分量）一个颜色，记在它的根（祖会话）上——
    /// 衍生会话继承源会话的颜色，所以子会话不单独记配色，只记自己属于哪条 lineage。
    /// 会话留在图上期间颜色不变（祖会话离开时，颜色沿 lineage 传给继任的根，子孙不变色）；
    /// 整条 lineage 从图上消失即释放，下次重新出现再分配。只存内存，不落盘。
    /// </summary>
    public sealed class SessionLineageColors
    {
        /// <summary>lineage 根会话 id → 调色板槽位：一条 lineage 只记一条，子会话不记色。</summary>
        private readonly Dictionary<string, int> _slots = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>图上的会话 → 它所属 lineage 当前记色的根：根换人时靠它把颜色传下去。</summary>
        private readonly Dictionary<string, string> _roots = new(StringComparer.OrdinalIgnoreCase);

        private int _cursor;

        public SessionLineageColors(int paletteSize)
        {
            PaletteSize = Math.Max(1, paletteSize);
        }

        /// <summary>调色板槽位数（配色按它取模）。</summary>
        public int PaletteSize { get; }

        /// <summary>
        /// 按当前排版的节点（含分量号）与边确定每个会话的槽位：
        /// 根还在就沿用原色；根走了由子孙继承（颜色不下传就随旧根释放）；全新 lineage 取空闲槽位。
        /// 不在图上的会话与 lineage 一并丢弃，下次重新进来重新分配。
        /// </summary>
        public IReadOnlyDictionary<string, int> Assign(IReadOnlyList<LineagePlacement> nodes,
            IReadOnlyList<LineageEdge> edges)
        {
            var groups = new SortedDictionary<int, List<string>>();
            var alive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var node in nodes ?? [])
            {
                if (node == null || string.IsNullOrWhiteSpace(node.Id)) continue;
                if (!groups.TryGetValue(node.Branch, out var bucket))
                    groups[node.Branch] = bucket = new List<string>();
                bucket.Add(node.Id);
                alive.Add(node.Id);
            }

            // 有上游会话的节点是衍生会话；分量里没被指到的是根
            var derived = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var edge in edges ?? [])
            {
                if (edge == null) continue;
                if (alive.Contains(edge.From ?? "") && alive.Contains(edge.To ?? "")) derived.Add(edge.To);
            }

            var roots = new Dictionary<int, string>();
            foreach (var (branch, bucket) in groups)
                roots[branch] = bucket.FirstOrDefault(id => !derived.Contains(id)) ?? bucket[0];

            var used = new HashSet<int>();
            var chosen = new Dictionary<int, int>();

            // 一、根还在：沿用原色
            foreach (var (branch, root) in roots)
                if (_slots.TryGetValue(root, out int slot) && used.Add(slot))
                    chosen[branch] = slot;

            // 二、根换人（祖会话离开、子孙留下）：颜色交给继任的根，子会话不变色
            foreach (var (branch, root) in roots)
            {
                if (chosen.ContainsKey(branch)) continue;
                foreach (var id in groups[branch])
                {
                    if (!_roots.TryGetValue(id, out string previous)) continue;
                    if (!_slots.TryGetValue(previous, out int slot) || !used.Add(slot)) continue;
                    chosen[branch] = slot;
                    break;
                }
            }

            // 三、全新的 lineage：取一个本批还没用过的槽位
            foreach (var branch in roots.Keys)
                if (!chosen.ContainsKey(branch))
                    chosen[branch] = NextFree(used);

            // 重建两张表：只留还在图上的（离开即释放）
            _slots.Clear();
            _roots.Clear();
            var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (branch, bucket) in groups)
            {
                _slots[roots[branch]] = chosen[branch];
                foreach (var id in bucket)
                {
                    _roots[id] = roots[branch];
                    result[id] = chosen[branch];
                }
            }
            return result;
        }

        /// <summary>从轮转位置起找第一个本批还没用过的槽位；全占满时按轮转复用（颜色必然开始重复）。</summary>
        private int NextFree(HashSet<int> used)
        {
            for (int step = 0; step < PaletteSize; step++)
            {
                int slot = (_cursor + step) % PaletteSize;
                if (used.Contains(slot)) continue;
                _cursor = (slot + 1) % PaletteSize;
                used.Add(slot);
                return slot;
            }
            int fallback = _cursor;
            _cursor = (_cursor + 1) % PaletteSize;
            return fallback;
        }
    }
}
