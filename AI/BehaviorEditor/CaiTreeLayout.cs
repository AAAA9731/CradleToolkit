#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using CradleLoader.AI.Authoring;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>
/// Top-down tree layout. Node size is fixed; subtree widths are computed bottom-up, and parents are centered above their block of children.
/// The main tree starts at (0, 0); detached subtrees go below the main tree, side by side.
/// </summary>
public static class CaiTreeLayout
{
    public const double NodeWidth = 200;
    public const double NodeHeight = 64;
    public const double SiblingGap = 24;
    public const double RowPitch = NodeHeight + 56;
    public const double ForestGap = 48;

    /// <summary>Layout result. <see cref="Positions"/> contains only drawn nodes, not those hidden by collapsing.</summary>
    public sealed class Result
    {
        public Dictionary<string, Point> Positions { get; } = new Dictionary<string, Point>(StringComparer.Ordinal);

        /// <summary>Nodes reachable from the root (ignoring collapse). Nodes not in it are detached.</summary>
        public HashSet<string> Reachable { get; } = new HashSet<string>(StringComparer.Ordinal);
    }

    /// <param name="nodes">All nodes in the tree. Detached subtrees are laid out in this order.</param>
    /// <param name="root">Root id; when null or missing, the whole tree is detached.</param>
    /// <param name="collapsed">Collapsed nodes: drawn themselves, descendants hidden.</param>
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

        // Descendants of collapsed nodes are not drawn.
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in order)
            if (collapsed(id)) hidden.UnionWith(Reach(byId[id].Children, byId));

        var width = new Dictionary<string, double>(StringComparer.Ordinal);
        var span = new Dictionary<string, double>(StringComparer.Ordinal);
        var kids = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        // Nodes already claimed by a parent. Prevents repeated layout from cycles and duplicate parents.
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

        // Leave an empty row below the main tree before the detached subtrees.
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

        // When only detached nodes in cycles remain, start from any one of them.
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
