using CradleToolkit.Cui.Wire;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// Canvas geometry in the editor: which canvas an element is in, the usable size of a canvas, conversion between an element's area in the canvas and its anchor offset, and the grid.
/// Positions are all pixel coordinates in the canvas (origin at the canvas's top-left, y down), same as the runtime CuiCanvas.
/// </summary>
internal static class CuiCanvasGeometry
{
    /// <summary>Grid snapped to when dragging or resizing, in pixels.</summary>
    internal const double Grid = 8;

    /// <summary>Within this distance of another element's or the canvas's edge or center line, snap to it and draw a guide line, in pixels.</summary>
    internal const double GuideSnap = 5;

    /// <summary>Minimum width and height when resizing.</summary>
    internal const double MinSize = 8;

    /// <summary>
    /// Window content area (relative to the window's top-left): the game's UiBoxDesigner leaves 20×30 around (margin_in_lr/_tb; the Designer base class uses 28×11, and the editor always uses the most common UiBoxDesigner values); a scrollable window's scroll area is a further 18×10 inside (Designer.scrolling_margin_in_lr / _tb),
    /// and 16 more is left on the right for the scroll bar (Designer.fineRow: row width = inw - 16). Measured in game, a scrollable window 480 wide has rows 388 wide.
    /// </summary>
    internal static Rect WindowContent(CuiElement window)
    {
        const double insetX = 20, insetY = 30, scrollX = 18, scrollY = 10;
        if (!window.Scroll)
            return new Rect(insetX, insetY, Math.Max(0, window.Width - insetX * 2), Math.Max(0, window.Height - insetY * 2));
        return new Rect(insetX + scrollX, insetY + scrollY,
            Math.Max(0, window.Width - insetX * 2 - scrollX * 2 - CuiLineLayout.ScrollBarWidth),
            Math.Max(0, window.Height - insetY * 2 - scrollY * 2));
    }

    /// <summary>
    /// The canvas that directly contains <paramref name="element"/>: a canvas start; for elements placed directly in a window with positioned layout (Layout=Canvas), the window itself.
    /// Null when it is not directly in a canvas (in a flow window, a panel or a list area).
    /// </summary>
    internal static CuiElement? CanvasOf(CuiElement? root, CuiElement? element)
    {
        if (root == null || element == null || element == root)
            return null;

        int index = root.Children.IndexOf(element);
        return index < 0 ? null : CanvasAt(root, index);
    }

    /// <summary>Which canvas an element inserted at position <paramref name="index"/> of <paramref name="root"/> would be directly in; null when not in a canvas. Same as <see cref="CanvasOf"/>.</summary>
    internal static CuiElement? CanvasAt(CuiElement root, int index)
    {
        var open = new Stack<CuiElement>();
        for (int i = 0; i < index && i < root.Children.Count; i++)
        {
            CuiElementType t = root.Children[i].ElementType;
            if (CuiElement.IsRegionBegin(t) || t == CuiElementType.ListBegin)
                open.Push(root.Children[i]);
            else if ((CuiElement.IsRegionEnd(t) || t == CuiElementType.ListEnd) && open.Count > 0)
                open.Pop();
        }

        if (open.Count == 0)
            return root.ElementType == CuiElementType.Window && root.Layout == CuiWindowLayout.Canvas ? root : null;
        return open.Peek().ElementType == CuiElementType.CanvasBegin ? open.Peek() : null;
    }

    /// <summary>Elements placed directly in <paramref name="canvas"/> (a canvas start, or a window with positioned layout), in document order; excludes the end marker.</summary>
    internal static List<CuiElement> DirectChildren(CuiElement root, CuiElement canvas)
    {
        var result = new List<CuiElement>();
        var open = new Stack<CuiElement>();
        foreach (CuiElement c in root.Children)
        {
            CuiElementType t = c.ElementType;
            if (CuiElement.IsRegionEnd(t) || t == CuiElementType.ListEnd)
            {
                if (open.Count > 0)
                    open.Pop();
                continue;
            }

            if ((open.Count > 0 ? open.Peek() : root) == canvas)
                result.Add(c);
            if (CuiElement.IsRegionBegin(t) || t == CuiElementType.ListBegin)
                open.Push(c);
        }

        return result;
    }

    /// <summary>
    /// Largest gap (pixels) between two neighbors in a group: in the game, elements in a row are 14 apart and rows are 18 apart, so a row of tabs or a column of check boxes converted from flow layout stays connected; two grid cells (16) also count.
    /// </summary>
    internal const double GroupGap = 20;

    /// <summary>
    /// Buttons that can join others of the same kind into a group: tabs, check boxes and radio dots (by skin). A row of tabs or a column of check boxes is clearly a group and moves together when dragged in a canvas.
    /// Returns null for other elements (radio groups, multi-check groups and button groups are already one element and move as a whole).
    /// </summary>
    private static string? GroupKind(CuiElement element)
    {
        if (element.ElementType != CuiElementType.Button)
            return null;
        return CuiSkinCatalog.Find(element.Skin).Kind switch
        {
            CuiSkinKind.Tab => "tab",
            CuiSkinKind.CheckBox or CuiSkinKind.CheckBoxDark => "check",
            CuiSkinKind.Radio => "radio",
            _ => null,
        };
    }

    /// <summary>
    /// Elements grouped with <paramref name="element"/>, in document order, including itself: buttons of the same kind (<see cref="GroupKind"/>) in the same canvas
    /// that are chained one after another by touching pairs (<see cref="Adjacent"/>). When not grouped (not in a canvas, not one of these kinds, nothing touching), only itself.
    /// </summary>
    internal static List<CuiElement> GroupOf(CuiElement? root, CuiElement? element)
    {
        if (element == null)
            return new List<CuiElement>();

        CuiElement? canvas = CanvasOf(root, element);
        string? kind = GroupKind(element);
        if (root == null || canvas == null || kind == null)
            return new List<CuiElement> { element };

        Size size = InnerSize(canvas);
        var candidates = new List<(CuiElement Element, Rect Rect)>();
        foreach (CuiElement c in DirectChildren(root, canvas))
        {
            if (GroupKind(c) == kind)
                candidates.Add((c, RectIn(c, size)));
        }

        // Search outward ring by ring from the element itself for touching ones.
        var inGroup = new HashSet<CuiElement> { element };
        var pending = new Queue<Rect>();
        pending.Enqueue(RectIn(element, size));
        while (pending.Count > 0)
        {
            Rect current = pending.Dequeue();
            foreach ((CuiElement c, Rect r) in candidates)
            {
                if (!inGroup.Contains(c) && Adjacent(current, r))
                {
                    inGroup.Add(c);
                    pending.Enqueue(r);
                }
            }
        }

        return candidates.Where(c => inGroup.Contains(c.Element)).Select(c => c.Element).ToList();
    }

    /// <summary>
    /// Touching horizontally (vertical overlap at least half of the shorter one, horizontal gap 0 to <see cref="GroupGap"/>) or vertically (horizontal overlap at least half of the narrower one, vertical gap 0 to GroupGap).
    /// Overlapping ones do not count: elements just added to a canvas are all at the top-left, and one sitting on another must be draggable on its own.
    /// </summary>
    private static bool Adjacent(Rect a, Rect b)
    {
        double overlapX = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        double overlapY = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        bool inRow = overlapY >= Math.Min(a.Height, b.Height) / 2 && overlapX <= 0.5 && -overlapX <= GroupGap;
        bool inColumn = overlapX >= Math.Min(a.Width, b.Width) / 2 && overlapY <= 0.5 && -overlapY <= GroupGap;
        return inRow || inColumn;
    }

    /// <summary>Usable width and height of a canvas: a scrollable canvas loses 16 pixels to the scroll bar (same as the runtime); for a window with positioned layout, its content area.</summary>
    internal static Size InnerSize(CuiElement canvas)
    {
        if (canvas.ElementType == CuiElementType.Window)
            return WindowContent(canvas).Size;
        return new Size(Math.Max(0, Math.Max(1, canvas.Width) - (canvas.Scroll ? CuiLineLayout.ScrollBarWidth : 0)), Math.Max(1, canvas.Height));
    }

    /// <summary>Size an element takes in a canvas (same as CuiLineLayout: in a canvas, FullWidth runs from X to the canvas's right edge).</summary>
    internal static Size SizeIn(CuiElement element, Size canvas)
    {
        if (CuiElement.IsRegionBegin(element.ElementType))
            return new Size(Math.Max(1, element.Width), Math.Max(1, element.Height));

        var (w, h) = CuiLineLayout.GetEffectiveSize(element, canvas.Width);
        if ((element.ElementType == CuiElementType.Text || element.ElementType == CuiElementType.Button) && element.FullWidth)
            w = Math.Max(0, canvas.Width - element.X);
        return new Size(Math.Max(0, w), Math.Max(0, h));
    }

    /// <summary>Area an element takes in the canvas at its current X, Y and Anchor.</summary>
    internal static Rect RectIn(CuiElement element, Size canvas)
    {
        Size size = SizeIn(element, canvas);
        Point at = CuiNavigationPlanner.TopLeft(element.Anchor, element.X, element.Y, size.Width, size.Height, canvas.Width, canvas.Height);
        return new Rect(at, size);
    }

    /// <summary>The reverse: the X and Y under the <paramref name="anchor"/> anchor when the element takes <paramref name="rect"/> in the canvas.</summary>
    internal static Point OffsetFor(CuiAnchor anchor, Rect rect, Size canvas)
    {
        double x = anchor switch
        {
            CuiAnchor.Top or CuiAnchor.Center or CuiAnchor.Bottom => rect.X - (canvas.Width - rect.Width) / 2,
            CuiAnchor.TopRight or CuiAnchor.Right or CuiAnchor.BottomRight => canvas.Width - rect.Width - rect.X,
            _ => rect.X,
        };
        double y = anchor switch
        {
            CuiAnchor.Left or CuiAnchor.Center or CuiAnchor.Right => rect.Y - (canvas.Height - rect.Height) / 2,
            CuiAnchor.BottomLeft or CuiAnchor.Bottom or CuiAnchor.BottomRight => canvas.Height - rect.Height - rect.Y,
            _ => rect.Y,
        };
        return new Point(x, y);
    }

    /// <summary>Places the element at <paramref name="rect"/> in the canvas: converts X and Y by its anchor (rounded to pixels); with <paramref name="resize"/>, also changes width and height.</summary>
    internal static void Apply(CuiElement element, Rect rect, Size canvas, bool resize)
    {
        if (resize)
        {
            // rect is the size taken (an input box with its label, or auto-sized text by content), but what is written back is the declared Width/Height:
            // an axis not dragged stays as is; an auto-sized (0) axis becomes fixed when dragged; otherwise convert by the difference "taken - declared".
            Size effective = SizeIn(element, canvas);
            element.Width = Resized(element.Width, effective.Width, rect.Width);
            element.Height = Resized(element.Height, effective.Height, rect.Height);
            rect = new Rect(rect.Location, SizeIn(element, canvas));
        }

        Point offset = OffsetFor(element.Anchor, rect, canvas);
        element.X = Math.Round(offset.X);
        element.Y = Math.Round(offset.Y);
    }

    private static double Resized(double declared, double effective, double wanted)
    {
        if (Math.Abs(wanted - effective) < 0.5)
            return declared;
        if (declared <= 0)
            return Math.Round(Math.Max(MinSize, wanted));
        return Math.Round(Math.Max(MinSize, wanted - (effective - declared)));
    }

    /// <summary>
    /// Resizable by dragging edges: elements whose size is Width×Height. Radio, multi-check, button groups, sliders and number counters get their size from per-item size and column count, and the search bar fills its row, so they can only be moved, not resized.
    /// </summary>
    internal static bool CanResize(CuiElement element) => element.ElementType switch
    {
        CuiElementType.Button or CuiElementType.Text or CuiElementType.Image or CuiElementType.Input
            or CuiElementType.Custom or CuiElementType.CanvasBegin or CuiElementType.PanelBegin
            or CuiElementType.ColorCell => true,
        _ => false,
    };

    /// <summary>Rounds to the grid: snaps <paramref name="value"/> to the nearest grid line.</summary>
    internal static double SnapToGrid(double value) => Math.Round(value / Grid) * Grid;
}
