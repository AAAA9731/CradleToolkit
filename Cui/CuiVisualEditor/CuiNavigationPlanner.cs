using CradleToolkit.Cui.Wire;
using System;
using System.Collections.Generic;
using System.Windows;
using CradleToolkit.Localization;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// Arrow-key navigation in a canvas: directions not set manually are found automatically by position (the nearest one in each direction); manual ones (NaviUp/Down/Left/Right) link both ways and replace the automatic ones.
/// The generator and the editor's navigation mode use the same algorithm, so what the editor shows is what happens in game.
/// </summary>
internal static class CuiNavigationPlanner
{
    internal static readonly string[] Directions = { "Left", "Up", "Right", "Down" };

    /// <summary>How "Stop here" is written.</summary>
    internal const string None = "None";

    /// <summary>Opposite direction: when a manual link takes A to B by <paramref name="direction"/>, B returns to A by this direction.</summary>
    internal static string Opposite(string direction) => direction switch
    {
        "Left" => "Right",
        "Right" => "Left",
        "Up" => "Down",
        _ => "Up",
    };

    /// <summary>Whether a type can navigate when placed directly in a canvas: button-like controls, plus nested canvases and flow panels (which must also directly hold buttons; see <see cref="IsNode"/>).</summary>
    internal static bool IsNodeType(CuiElementType type) => type switch
    {
        CuiElementType.Button or CuiElementType.Slider or CuiElementType.Input or CuiElementType.Radio
            or CuiElementType.Checks or CuiElementType.ButtonMulti or CuiElementType.SearchBar
            or CuiElementType.CanvasBegin or CuiElementType.PanelBegin => true,
        _ => false,
    };

    /// <summary>
    /// Whether <paramref name="e"/>, placed directly in a canvas, is a navigation node. A nested canvas or flow panel counts only when it directly holds buttons, sliders, input boxes, color cells or search bars (including ones in list areas):
    /// at runtime the buttons placed directly in the panel are linked (the game's Designer.BCon); buttons in radio groups, button groups and deeper panels are not among them.
    /// </summary>
    /// <param name="siblings">Elements on the same level as <paramref name="e"/> (.cui elements are flat; areas are paired by start and end markers).</param>
    internal static bool IsNode(CuiElement e, IList<CuiElement> siblings)
    {
        if (!CuiElement.IsRegionBegin(e.ElementType))
            return IsNodeType(e.ElementType);

        int depth = 0;
        for (int i = siblings.IndexOf(e) + 1; i < siblings.Count; i++)
        {
            CuiElementType type = siblings[i].ElementType;
            if (CuiElement.IsRegionBegin(type))
                depth++;
            else if (CuiElement.IsRegionEnd(type) && depth-- == 0)
                return false;
            else if (depth == 0 && type is CuiElementType.Button or CuiElementType.Slider or CuiElementType.Input or CuiElementType.ColorCell or CuiElementType.SearchBar)
                return true;
        }

        return false;
    }

    /// <summary>Navigation node for element <paramref name="e"/> in a canvas: the area is where it sits in the canvas, and manual directions come from NaviUp/Down/Left/Right.</summary>
    internal static Node NodeFor(CuiElement e, string id, Rect rect)
    {
        var node = new Node { Id = id, Name = e.Name?.Trim() ?? "", Rect = rect };
        foreach (string direction in Directions)
        {
            string value = e.GetNavigation(direction);
            if (!string.IsNullOrWhiteSpace(value))
                node.Manual[direction] = value.Trim();
        }

        return node;
    }

    /// <summary>An element in a canvas that takes part in navigation. Rect is its area in the canvas (pixels, y down).</summary>
    internal sealed class Node
    {
        public string Id = "";
        public string Name = "";
        public Rect Rect;

        /// <summary>Manually set direction (Left/Up/Right/Down) → target element name or <see cref="None"/>.</summary>
        public Dictionary<string, string> Manual = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Writes automatic navigation first (one-way, each to its nearest), then manual links (two-way); manual ones are written later and so replace the automatic ones.
    /// When nothing is found in a direction, nothing is written, leaving the game to connect to controls outside the canvas.
    /// </summary>
    /// <param name="problems">
    /// When null (generating code), an invalid manual link throws; when not null (the editor's navigation view), the problem is recorded here and the invalid link is skipped.
    /// </param>
    /// <exception cref="InvalidOperationException">A manual link names something that is not a navigable element in the same canvas.</exception>
    internal static List<CuiNavStatement> Plan(IReadOnlyList<Node> nodes, List<string>? problems = null)
    {
        var statements = new List<CuiNavStatement>();
        foreach (Node node in nodes)
        {
            foreach (string direction in Directions)
            {
                if (node.Manual.ContainsKey(direction))
                    continue;

                Node? target = AutoTarget(node, direction, nodes);
                if (target != null)
                    statements.Add(new CuiNavStatement { Kind = CuiNavKind.Set, From = node.Id, Direction = direction, To = target.Id });
            }
        }

        foreach (Node node in nodes)
        {
            foreach (string direction in Directions)
            {
                if (!node.Manual.TryGetValue(direction, out string? targetName))
                    continue;

                if (string.Equals(targetName, None, StringComparison.Ordinal))
                {
                    statements.Add(new CuiNavStatement { Kind = CuiNavKind.Block, From = node.Id, Direction = direction });
                    continue;
                }

                Node? target = Find(nodes, targetName);
                string? problem = target == null
                    ? string.Format(Strings.Cui_NaviPointsAtWhichIsnT, Describe(node), direction, targetName)
                    : target == node ? string.Format(Strings.Cui_NaviPointsAtItselfUseTo, Describe(node), direction, None) : null;
                if (problem != null)
                {
                    if (problems == null)
                        throw new InvalidOperationException(problem);
                    problems.Add(problem);
                    continue;
                }

                statements.Add(new CuiNavStatement { Kind = CuiNavKind.Link, From = node.Id, Direction = direction, To = target!.Id });
            }
        }

        return statements;
    }

    /// <summary>
    /// Automatic navigation, following Android's focus search rules: only elements in this direction count (lying more toward that side overall);
    /// those overlapping sideways (same row or column, "in the beam") win; otherwise the smallest 13 × head-on distance² + sideways center offset² wins.
    /// </summary>
    internal static Node? AutoTarget(Node node, string direction, IReadOnlyList<Node> nodes)
    {
        Rect a = node.Rect;
        Node? best = null;
        foreach (Node other in nodes)
        {
            if (other == node || !IsCandidate(a, other.Rect, direction))
                continue;

            if (best == null || Beats(a, other.Rect, best.Rect, direction))
                best = other;
        }

        return best;
    }

    /// <summary><paramref name="b"/> is in this direction from <paramref name="a"/>: lies more toward that side, not just touching along the inner edge.</summary>
    private static bool IsCandidate(Rect a, Rect b, string direction) => direction switch
    {
        "Right" => (a.Left < b.Left || a.Right <= b.Left) && a.Right < b.Right,
        "Left" => (a.Right > b.Right || a.Left >= b.Right) && a.Left > b.Left,
        "Down" => (a.Top < b.Top || a.Bottom <= b.Top) && a.Bottom < b.Bottom,
        _ => (a.Bottom > b.Bottom || a.Top >= b.Bottom) && a.Top > b.Top,
    };

    private static bool Horizontal(string direction) => direction == "Left" || direction == "Right";

    /// <summary>Overlaps <paramref name="a"/> sideways (for left/right, overlap vertically; for up/down, horizontally).</summary>
    private static bool InBeam(Rect a, Rect b, string direction) => Horizontal(direction)
        ? b.Bottom > a.Top && b.Top < a.Bottom
        : b.Right > a.Left && b.Left < a.Right;

    /// <summary>Head-on distance: from the edge of <paramref name="a"/> facing this direction to the near edge of <paramref name="b"/>.</summary>
    private static double Major(Rect a, Rect b, string direction) => Math.Max(0, direction switch
    {
        "Right" => b.Left - a.Right,
        "Left" => a.Left - b.Right,
        "Down" => b.Top - a.Bottom,
        _ => a.Top - b.Bottom,
    });

    /// <summary>Distance to the far edge of <paramref name="b"/>.</summary>
    private static double MajorToFarEdge(Rect a, Rect b, string direction) => Math.Max(1, direction switch
    {
        "Right" => b.Right - a.Right,
        "Left" => a.Left - b.Left,
        "Down" => b.Bottom - a.Bottom,
        _ => a.Top - b.Top,
    });

    /// <summary>Sideways center offset.</summary>
    private static double Minor(Rect a, Rect b, string direction) => Horizontal(direction)
        ? Math.Abs((a.Top + a.Height / 2) - (b.Top + b.Height / 2))
        : Math.Abs((a.Left + a.Width / 2) - (b.Left + b.Width / 2));

    private static double Score(Rect a, Rect b, string direction)
    {
        double major = Major(a, b, direction);
        double minor = Minor(a, b, direction);
        return 13 * major * major + minor * minor;
    }

    /// <summary><paramref name="candidate"/> is a better fit than <paramref name="best"/>.</summary>
    private static bool Beats(Rect a, Rect candidate, Rect best, string direction)
    {
        if (BeamBeats(a, candidate, best, direction))
            return true;
        if (BeamBeats(a, best, candidate, direction))
            return false;
        return Score(a, candidate, direction) < Score(a, best, direction);
    }

    /// <summary>
    /// In the beam beats outside the beam: for left/right it wins outright; for up/down it must be closer than the other (head-on distance less than the distance to the other's far edge),
    /// so the adjacent next row is not taken over by a distant one in the same column.
    /// </summary>
    private static bool BeamBeats(Rect a, Rect inBeam, Rect other, string direction)
    {
        if (!InBeam(a, inBeam, direction) || InBeam(a, other, direction))
            return false;
        if (Horizontal(direction))
            return true;
        return Major(a, inBeam, direction) < MajorToFarEdge(a, other, direction);
    }

    private static Node? Find(IReadOnlyList<Node> nodes, string name)
    {
        foreach (Node node in nodes)
        {
            if (string.Equals(node.Name, name, StringComparison.Ordinal))
                return node;
        }

        return null;
    }

    private static string Describe(Node node) => string.IsNullOrEmpty(node.Name) ? Strings.Cui_AnElementInACanvas : node.Name;


    /// <summary>
    /// Top-left position of an element in a canvas (pixels, y down), converted by anchor like the runtime CuiCanvas.
    /// <paramref name="canvasWidth"/> is the usable width (a scrollable canvas loses 16 pixels to the scroll bar).
    /// </summary>
    internal static Point TopLeft(CuiAnchor anchor, double x, double y, double width, double height, double canvasWidth, double canvasHeight)
    {
        double left = anchor switch
        {
            CuiAnchor.Top or CuiAnchor.Center or CuiAnchor.Bottom => (canvasWidth - width) / 2 + x,
            CuiAnchor.TopRight or CuiAnchor.Right or CuiAnchor.BottomRight => canvasWidth - width - x,
            _ => x,
        };
        double top = anchor switch
        {
            CuiAnchor.Left or CuiAnchor.Center or CuiAnchor.Right => (canvasHeight - height) / 2 + y,
            CuiAnchor.BottomLeft or CuiAnchor.Bottom or CuiAnchor.BottomRight => canvasHeight - height - y,
            _ => y,
        };
        return new Point(left, top);
    }
}
