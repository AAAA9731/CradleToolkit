#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using CradleLoader.AI.Authoring;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>
/// 自上而下的树形布局。节点尺寸固定；子树宽度自底向上求出，父节点居中于子节点块上方。
/// 主树从 (0, 0) 排起；游离的子树排在主树下方，彼此并排。
/// </summary>
public static class CaiTreeLayout
{
    public const double NodeWidth = 200;
    public const double NodeHeight = 64;
    public const double SiblingGap = 24;
    public const double RowPitch = NodeHeight + 56;
    public const double ForestGap = 48;

    /// <summary>布局结果。<see cref="Positions"/> 只含画出来的节点，折叠隐藏的不在内。</summary>
    public sealed class Result
    {
        public Dictionary<string, Point> Positions { get; } = new Dictionary<string, Point>(StringComparer.Ordinal);

        /// <summary>从根出发能到达的节点（不看折叠）。不在其中的节点是游离的。</summary>
        public HashSet<string> Reachable { get; } = new HashSet<string>(StringComparer.Ordinal);
    }

    /// <param name="nodes">树里的全部节点。游离子树按这里的顺序排列。</param>
    /// <param name="root">根 id；为 null 或不存在时整棵树都是游离的。</param>
    /// <param name="collapsed">折叠的节点：自身画出，子孙隐藏。</param>
    public static Result Compute(IReadOnlyList<CaiNode> nodes, string? root, Func<string, bool> collapsed)
    {
        var result = new Result();
        var byId = new Dictionary<string, CaiNode>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (CaiNode node in nodes)
        {
            if (string.IsNullOrEmpty(node.Id) || byId.ContainsKey(node.Id)) continue;
            byId.Add(node.Id, node);
            order.Add(node.Id);
        }

        var parentOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string id in order)
            foreach (string child in byId[id].Children)
                if (byId.ContainsKey(child) && !parentOf.ContainsKey(child)) parentOf.Add(child, id);

        var starts = new List<string>();
        if (root != null) starts.Add(root);
        result.Reachable.UnionWith(Reach(starts, byId));

        // 折叠节点的子孙不画。
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in order)
            if (collapsed(id)) hidden.UnionWith(Reach(byId[id].Children, byId));

        var width = new Dictionary<string, double>(StringComparer.Ordinal);
        var span = new Dictionary<string, double>(StringComparer.Ordinal);
        var kids = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        // 已被某个父节点认领的节点。防止环和重复父节点导致重复布局。
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        int deepest = 0;

        double Measure(string id)
        {
            var list = new List<string>();
            if (!collapsed(id))
                foreach (string child in byId[id].Children)
                    if (byId.ContainsKey(child) && claimed.Add(child)) list.Add(child);
            kids[id] = list;

            double sum = 0;
            foreach (string child in list) sum += Measure(child);
            double s = list.Count == 0 ? 0 : sum + SiblingGap * (list.Count - 1);
            span[id] = s;
            width[id] = Math.Max(NodeWidth, s);
            return width[id];
        }

        void Place(string id, double left, int depth, double top)
        {
            double w = width[id];
            result.Positions[id] = new Point(left + (w - NodeWidth) / 2, top + depth * RowPitch);
            if (depth > deepest) deepest = depth;
            double cursor = left + (w - span[id]) / 2;
            foreach (string child in kids[id])
            {
                Place(child, cursor, depth + 1, top);
                cursor += width[child] + SiblingGap;
            }
        }

        bool hasMain = root != null && byId.ContainsKey(root);
        if (hasMain)
        {
            claimed.Add(root!);
            Measure(root!);
            Place(root!, 0, 0, 0);
        }

        // 主树下空一行再排游离子树。
        double top = hasMain ? (deepest + 2) * RowPitch : 0;
        double cursorX = 0;

        bool Candidate(string id) => !claimed.Contains(id) && !hidden.Contains(id) && !result.Reachable.Contains(id);

        void Forest(string id)
        {
            claimed.Add(id);
            double w = Measure(id);
            Place(id, cursorX, 0, top);
            cursorX += w + ForestGap;
        }

        foreach (string id in order)
        {
            if (!Candidate(id)) continue;
            if (parentOf.TryGetValue(id, out string parent) && Candidate(parent)) continue;
            Forest(id);
        }

        // 只剩环里的游离节点时，从其中任一个起排。
        foreach (string id in order)
            if (Candidate(id)) Forest(id);

        return result;
    }

    static HashSet<string> Reach(IEnumerable<string> starts, Dictionary<string, CaiNode> byId)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        foreach (string start in starts) stack.Push(start);
        while (stack.Count > 0)
        {
            string id = stack.Pop();
            if (!byId.TryGetValue(id, out CaiNode? node) || !seen.Add(id)) continue;
            foreach (string child in node!.Children) stack.Push(child);
        }
        return seen;
    }
}
