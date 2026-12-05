#nullable enable
using System;
using System.Collections.Generic;
using System.Windows;
using CradleLoader.AI.Authoring;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>
/// 节点位置的来源。手动排版时取文档里存的位置；没有条目的节点按最近的有位置的祖先推算，
/// 保持自动排版的相对形状。自动排版时用 <see cref="CaiTreeLayout"/> 的结果。
/// </summary>
sealed class CaiPositions
{
    readonly CaiTreeLayout.Result visible;
    readonly CaiTreeLayout.Result full;
    readonly Dictionary<string, string> parentOf = new Dictionary<string, string>(StringComparer.Ordinal);
    readonly IReadOnlyDictionary<string, CaiNodeLayout> stored;
    readonly bool manual;

    /// <param name="collapsed">折叠的节点：自身画出，子孙隐藏。</param>
    /// <param name="manual">为 true 时位置以 <paramref name="stored"/> 为准。</param>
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

    /// <summary>折叠后可见节点的自动排版位置。</summary>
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

    /// <summary>自动排版位置。折叠隐藏的节点取最近的可见祖先，加上完整布局里的相对位置。</summary>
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
/// 一次位置拖动。由 <see cref="CaiEditorViewModel.BeginMove"/> 创建，
/// 交给 <see cref="CaiEditorViewModel.UpdateMove"/>、<see cref="CaiEditorViewModel.EndMove"/> 或 <see cref="CaiEditorViewModel.CancelMove"/>。
/// </summary>
public sealed class CaiMoveSession
{
    internal CaiMoveSession(IReadOnlyList<string> roots, HashSet<string> moved, Dictionary<string, Point> start)
    {
        Roots = roots;
        Moved = moved;
        Start = start;
    }

    /// <summary>被拖的节点。多选时是全部选中的节点。</summary>
    public IReadOnlyList<string> Roots { get; }

    /// <summary>平移的节点：<see cref="Roots"/> 的子树，含隐藏的子孙。</summary>
    internal HashSet<string> Moved { get; }

    /// <summary>开始拖动时每个节点的位置。</summary>
    internal Dictionary<string, Point> Start { get; }
}
