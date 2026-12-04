using CradleToolkit.Cui.Wire;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// 编辑器导航视图看到的导航：每块画布里能导航的元素，四个方向按键以后到哪。和生成器用同一套算法、同样的先后
/// （CuiNavigationPlanner.Plan：先自动，再手动双向连线和"不导航"），看到的就是游戏里的结果。
/// 位置是预览里的坐标（窗口左上角为原点）。只读；改导航走 <see cref="CuiVisualEditorViewModel.SetNavigation"/>。
/// </summary>
internal sealed class CuiNavigationGraph
{
    /// <summary>画布里一个能导航的元素。</summary>
    internal sealed class Node
    {
        public Node(CuiElement element, CuiElement canvas, Rect rect)
        {
            Element = element;
            Canvas = canvas;
            Rect = rect;
        }

        public CuiElement Element { get; }

        /// <summary>直接放着它的画布：画布开头，或按位置布局的窗口。</summary>
        public CuiElement Canvas { get; }

        /// <summary>在预览里占的区域。</summary>
        public Rect Rect { get; }

        public string Name => Element.Name?.Trim() ?? "";

        /// <summary>界面上显示的名字：没名字时用类型。</summary>
        public string Label => Name.Length > 0 ? Name : Element.ElementType.ToString();
    }

    /// <summary>按某个方向键的结果从哪来。</summary>
    internal enum TargetKind
    {
        /// <summary>这块画布里这个方向上没有别的元素：交给原版去连画布外面的控件。</summary>
        Empty,

        /// <summary>按位置自动找的。</summary>
        Auto,

        /// <summary>手动连线（双向）。</summary>
        Manual,

        /// <summary>手动设了"不导航"。</summary>
        Blocked,
    }

    /// <summary>某个元素按某个方向键的结果。</summary>
    internal readonly struct Target
    {
        public Target(TargetKind kind, Node? to)
        {
            Kind = kind;
            To = to;
        }

        public TargetKind Kind { get; }

        /// <summary>到哪个元素；Empty、Blocked 时为 null。</summary>
        public Node? To { get; }
    }

    /// <summary>
    /// 一条线：<see cref="From"/> 按 <see cref="Direction"/> 到 <see cref="To"/>，从 From 那一边画到 To 相反的那一边。
    /// 反过来也成立（To 按反方向回到 From，而且来源一样）时只记一条，<see cref="TwoWay"/> 为 true。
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

    /// <summary>写错的手动导航（指向不存在的元素、别的画布里的、自己），生成代码时会报错；导航视图里列出来。</summary>
    public List<string> Problems { get; } = new List<string>();

    /// <summary>窗口里有没有能编辑导航的地方（按位置布局，或者放了画布）。</summary>
    public bool HasCanvas { get; private set; }

    public Target TargetOf(Node node, string direction)
        => targets.TryGetValue((node, direction), out Target t) ? t : new Target(TargetKind.Empty, null);

    public static CuiNavigationGraph Build(CuiElement? root)
    {
        var graph = new CuiNavigationGraph();
        if (root == null || root.ElementType != CuiElementType.Window)
            return graph;

        // 预览里每个元素在哪（画布在流式里时位置跟着流式走）。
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
            // 节点按文档顺序，和生成器一样：手动连线冲突时谁后写谁生效，顺序要对得上。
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
