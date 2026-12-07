#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using CradleLoader.AI.Authoring;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>
/// Source of node positions. Manual layout takes the positions stored in the document; nodes without an entry are derived from the nearest ancestor with a position,
/// keeping the auto-layout relative shape. Auto layout uses the result of <see cref="CaiTreeLayout"/>.
/// </summary>
sealed class CaiPositions
{
    readonly CaiTreeLayout.Result visible;
    readonly CaiTreeLayout.Result full;
    readonly Dictionary<string, string> parentOf = new Dictionary<string, string>(StringComparer.Ordinal);
    readonly IReadOnlyDictionary<string, CaiNodeLayout> stored;
    readonly bool manual;

    /// <param name="collapsed">Collapsed nodes: drawn themselves, descendants hidden.</param>
    /// <param name="manual">When true, positions follow <paramref name="stored"/>.</param>
    public CaiPositions(IReadOnlyList<CaiNode> nodes, string? root, Func<string, bool> collapsed, bool manual,
        IReadOnlyDictionary<string, CaiNodeLayout> stored)
    {
        visible = CaiTreeLayout.Compute(nodes, root, collapsed);
        full = CaiTreeLayout.Compute(nodes, root, _ => false);
        this.manual = manual;
        this.stored = stored;
        foreach (CaiNode node in nodes)
            foreach (string child in node.Children)
                if (!parentOf.ContainsKey(child)) parentOf.Add(child, node.Id);
    }

    /// <summary>Auto-layout positions of the nodes visible after collapsing.</summary>
    public CaiTreeLayout.Result Visible => visible;

    public Point Of(string id)
    {
        if (!manual) return Auto(id);
        if (stored.TryGetValue(id, out CaiNodeLayout? own) && own != null) return new Point(own.X, own.Y);

        var seen = new HashSet<string>(StringComparer.Ordinal) { id };
        string current = id;
        while (parentOf.TryGetValue(current, out string parent) && seen.Add(parent))
        {
            if (stored.TryGetValue(parent, out CaiNodeLayout? anchor) && anchor != null)
            {
                Point a = Auto(parent);
                Point n = Auto(id);
                return new Point(anchor.X + n.X - a.X, anchor.Y + n.Y - a.Y);
            }
            current = parent;
        }
        return Auto(id);
    }

    /// <summary>Auto-layout positions. Nodes hidden by collapsing take the nearest visible ancestor plus their relative position in the full layout.</summary>
    Point Auto(string id)
    {
        if (visible.Positions.TryGetValue(id, out Point shown)) return shown;
        if (!full.Positions.TryGetValue(id, out Point f)) return new Point();
        string? anchor = VisibleAncestor(id);
        if (anchor == null || !full.Positions.TryGetValue(anchor, out Point fa)) return f;
        Point va = visible.Positions[anchor];
        return new Point(va.X + f.X - fa.X, va.Y + f.Y - fa.Y);
    }

    string? VisibleAncestor(string id)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { id };
        string current = id;
        while (parentOf.TryGetValue(current, out string parent) && seen.Add(parent))
        {
            if (visible.Positions.ContainsKey(parent)) return parent;
            current = parent;
        }
        return null;
    }
}

/// <summary>
/// One position drag. Created by <see cref="CaiEditorViewModel.BeginMove"/>,
/// passed to <see cref="CaiEditorViewModel.UpdateMove"/>, <see cref="CaiEditorViewModel.EndMove"/> or <see cref="CaiEditorViewModel.CancelMove"/>.
/// </summary>
public sealed class CaiMoveSession
{
    internal CaiMoveSession(IReadOnlyList<string> roots, HashSet<string> moved, Dictionary<string, Point> start)
    {
        Roots = roots;
        Moved = moved;
        Start = start;
    }

    /// <summary>The dragged nodes. All selected nodes in a multi-selection.</summary>
    public IReadOnlyList<string> Roots { get; }

    /// <summary>Nodes that move: the subtrees of <see cref="Roots"/>, including hidden descendants.</summary>
    internal HashSet<string> Moved { get; }

    /// <summary>Each node's position when the drag started.</summary>
    internal Dictionary<string, Point> Start { get; }
}
