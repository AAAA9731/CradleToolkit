using CradleToolkit.Cui.Wire;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// Navigation as seen by the editor's navigation view: the navigable elements in each canvas and where each of the four arrow keys leads. Uses the same algorithm and order as the generator
/// (CuiNavigationPlanner.Plan: automatic first, then manual two-way links and "Stop here"), so what you see is what happens in game.
/// Positions are preview coordinates (origin at the window's top-left). Read-only; navigation changes go through <see cref="CuiVisualEditorViewModel.SetNavigation"/>.
/// </summary>
internal sealed class CuiNavigationGraph
{
    /// <summary>A navigable element in a canvas.</summary>
    internal sealed class Node
    {
        public Node(CuiElement element, CuiElement canvas, Rect rect)
        {
            Element = element;
            Canvas = canvas;
            Rect = rect;
        }

        public CuiElement Element { get; }

        /// <summary>The canvas that directly holds it: a canvas start, or a window with positioned layout.</summary>
        public CuiElement Canvas { get; }

        /// <summary>Area it takes in the preview.</summary>
        public Rect Rect { get; }

        public string Name => Element.Name?.Trim() ?? "";

        /// <summary>Name shown in the UI: the type when unnamed.</summary>
        public string Label => Name.Length > 0 ? Name : Element.ElementType.ToString();
    }

    /// <summary>Where the result of an arrow key comes from.</summary>
    internal enum TargetKind
    {
        /// <summary>No other element in this direction in this canvas: left to the game to connect to controls outside the canvas.</summary>
        Empty,

        /// <summary>Found automatically by position.</summary>
        Auto,

        /// <summary>Manual link (two-way).</summary>
        Manual,

        /// <summary>Manually set to "Stop here".</summary>
        Blocked,
    }

    /// <summary>Result of an arrow key on an element.</summary>
    internal readonly struct Target
    {
        public Target(TargetKind kind, Node? to)
        {
            Kind = kind;
            To = to;
        }

        public TargetKind Kind { get; }

        /// <summary>Target element; null for Empty and Blocked.</summary>
        public Node? To { get; }
    }

    /// <summary>
    /// A line: <see cref="From"/> leads to <see cref="To"/> by <see cref="Direction"/>, drawn from From's side to the opposite side of To.
    /// When the reverse also holds (To leads back to From by the opposite direction, with the same source), only one line is kept and <see cref="TwoWay"/> is true.
    /// </summary>
    internal sealed class Link
    {
        public Link(Node from, string direction, Node to, bool manual, bool twoWay)
        {
            From = from;
            Direction = direction;
            To = to;
            Manual = manual;
            TwoWay = twoWay;
        }

        public Node From { get; }
        public string Direction { get; }
        public Node To { get; }
        public bool Manual { get; }
        public bool TwoWay { get; }
    }

    private readonly Dictionary<(Node, string), Target> targets = new Dictionary<(Node, string), Target>();

    public List<Node> Nodes { get; } = new List<Node>();
    public List<Link> Links { get; } = new List<Link>();

    /// <summary>Invalid manual navigation (pointing to a missing element, one in another canvas, or itself); a generation error, listed in the navigation view.</summary>
    public List<string> Problems { get; } = new List<string>();

    /// <summary>Whether the window has anything with editable navigation (positioned layout, or a canvas).</summary>
    public bool HasCanvas { get; private set; }

    public Target TargetOf(Node node, string direction)
        => targets.TryGetValue((node, direction), out Target t) ? t : new Target(TargetKind.Empty, null);

    public static CuiNavigationGraph Build(CuiElement? root)
    {
        var graph = new CuiNavigationGraph();
        if (root == null || root.ElementType != CuiElementType.Window)
            return graph;

        // Where each element is in the preview (a canvas in flow layout follows the flow).
        var places = new Dictionary<CuiElement, Rect>();
        foreach (CuiLineInfo line in CuiPreviewRenderer.ComputeWindowLines(root))
        {
            foreach (CuiElement e in line.Elements)
                places[e] = new Rect(line.Positions[e], line.Sizes.TryGetValue(e, out Size s) ? s : default);
        }

        var canvases = new List<CuiElement>();
        if (root.Layout == CuiWindowLayout.Canvas)
            canvases.Add(root);
        canvases.AddRange(root.Children.Where(c => c.ElementType == CuiElementType.CanvasBegin));
        graph.HasCanvas = canvases.Count > 0;

        foreach (CuiElement canvas in canvases)
        {
            // Nodes in document order, same as the generator: when manual links conflict, the later one wins, so the order must match.
            var nodes = new List<Node>();
            var planNodes = new List<CuiNavigationPlanner.Node>();
            foreach (CuiElement child in CuiCanvasGeometry.DirectChildren(root, canvas))
            {
                if (!CuiNavigationPlanner.IsNode(child, root.Children) || !places.TryGetValue(child, out Rect rect))
                    continue;
                nodes.Add(new Node(child, canvas, rect));
                planNodes.Add(CuiNavigationPlanner.NodeFor(child, (nodes.Count - 1).ToString(System.Globalization.CultureInfo.InvariantCulture), rect));
            }

            foreach (CuiNavStatement statement in CuiNavigationPlanner.Plan(planNodes, graph.Problems))
            {
                Node from = nodes[int.Parse(statement.From, System.Globalization.CultureInfo.InvariantCulture)];
                Node? to = statement.To == null ? null : nodes[int.Parse(statement.To, System.Globalization.CultureInfo.InvariantCulture)];
                switch (statement.Kind)
                {
                    case CuiNavKind.Set:
                        graph.targets[(from, statement.Direction)] = new Target(TargetKind.Auto, to);
                        break;
                    case CuiNavKind.Link:
                        graph.targets[(from, statement.Direction)] = new Target(TargetKind.Manual, to);
                        graph.targets[(to!, CuiNavigationPlanner.Opposite(statement.Direction))] = new Target(TargetKind.Manual, from);
                        break;
                    case CuiNavKind.Block:
                        graph.targets[(from, statement.Direction)] = new Target(TargetKind.Blocked, null);
                        break;
                }
            }

            graph.Nodes.AddRange(nodes);
        }

        graph.CollectLinks();
        return graph;
    }

    private void CollectLinks()
    {
        var drawn = new HashSet<(Node, string)>();
        foreach (Node node in Nodes)
        {
            foreach (string direction in CuiNavigationPlanner.Directions)
            {
                Target target = TargetOf(node, direction);
                if (target.To == null || drawn.Contains((node, direction)))
                    continue;

                string back = CuiNavigationPlanner.Opposite(direction);
                Target reverse = TargetOf(target.To, back);
                bool twoWay = reverse.To == node && reverse.Kind == target.Kind;
                drawn.Add((node, direction));
                if (twoWay)
                    drawn.Add((target.To, back));
                Links.Add(new Link(node, direction, target.To, target.Kind == TargetKind.Manual, twoWay));
            }
        }
    }
}
