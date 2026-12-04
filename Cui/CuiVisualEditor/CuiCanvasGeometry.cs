using CradleToolkit.Cui.Wire;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// 编辑器里画布的几何：元素在哪块画布里、画布能放东西的大小、元素在画布里占的区域和锚点偏移之间的换算、网格。
/// 位置都是画布里的像素坐标（原点在画布左上角，y 向下），和运行时 CuiCanvas 一致。
/// </summary>
internal static class CuiCanvasGeometry
{
    /// <summary>拖动、改尺寸时吸附的网格，像素。</summary>
    internal const double Grid = 8;

    /// <summary>离别的元素或画布的边、中线这么近时吸附过去并画参考线，像素。</summary>
    internal const double GuideSnap = 5;

    /// <summary>改尺寸时最小的宽高。</summary>
    internal const double MinSize = 8;

    /// <summary>
    /// 窗口内容区（相对窗口左上角）：原版 UiBoxDesigner 四周留 20×30（margin_in_lr/_tb；Designer 基类是 28×11，编辑器统一按最常见的 UiBoxDesigner 算）；可滚动的窗口滚动区再往里 18×10（Designer.scrolling_margin_in_lr / _tb），
    /// 右边还要给滚动条留 16（Designer.fineRow：行宽 = inw - 16）。游戏里实测 480 宽的可滚动窗口行宽 388。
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
    /// 直接包含 <paramref name="element"/> 的画布：画布开头；窗口按位置布局（Layout=Canvas）时直接放在窗口里的元素返回窗口本身。
    /// 它不是直接放在画布里（流式的窗口里、面板里、列表区里）时为 null。
    /// </summary>
    internal static CuiElement? CanvasOf(CuiElement? root, CuiElement? element)
    {
        if (root == null || element == null || element == root)
            return null;

        int index = root.Children.IndexOf(element);
        return index < 0 ? null : CanvasAt(root, index);
    }

    /// <summary>插在 <paramref name="root"/> 的第 <paramref name="index"/> 个位置的元素会直接放在哪块画布里；不在画布里时为 null。同 <see cref="CanvasOf"/>。</summary>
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

    /// <summary>直接放在 <paramref name="canvas"/>（画布开头，或按位置布局的窗口）里的元素，按文档顺序；不含结尾标记。</summary>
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
    /// 一组里相邻两个之间最大的间隔（像素）：原版一行里元素间隔 14、行间隔 18，所以流式转过来的一排页签、一列勾选框都连得上；网格上隔两格（16）也算。
    /// </summary>
    internal const double GroupGap = 20;

    /// <summary>
    /// 能和同类连成一组的按钮：页签、勾选框、单选点（看皮肤）。一排页签、一列勾选框一看就是一组，在画布里拖的时候一起动。
    /// 别的元素返回 null（单选组、多选组、按钮组本来就是一个元素，整个一起动）。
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
    /// 和 <paramref name="element"/> 连成一组的元素，按文档顺序，包括它自己：同一块画布里同一类（<see cref="GroupKind"/>）的按钮，
    /// 两两挨着（<see cref="Adjacent"/>）一个接一个连起来的都算。不成组（不在画布里、不是这几类、旁边没有挨着的）时只有它自己。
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

        // 从它自己开始一圈一圈往外找挨着的。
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
    /// 横着挨着（上下重叠至少矮的那个的一半，左右间隔 0 到 <see cref="GroupGap"/>）或竖着挨着（左右重叠至少窄的那个的一半，上下间隔 0 到 GroupGap）。
    /// 叠在一起的不算：刚加进画布的元素都在左上角，叠在别的上面时要能单独拖开。
    /// </summary>
    private static bool Adjacent(Rect a, Rect b)
    {
        double overlapX = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        double overlapY = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
        bool inRow = overlapY >= Math.Min(a.Height, b.Height) / 2 && overlapX <= 0.5 && -overlapX <= GroupGap;
        bool inColumn = overlapX >= Math.Min(a.Width, b.Width) / 2 && overlapY <= 0.5 && -overlapY <= GroupGap;
        return inRow || inColumn;
    }

    /// <summary>画布里能放东西的宽高：可滚动的画布扣掉 16 像素的滚动条（同运行时）；按位置布局的窗口是它的内容区。</summary>
    internal static Size InnerSize(CuiElement canvas)
    {
        if (canvas.ElementType == CuiElementType.Window)
            return WindowContent(canvas).Size;
        return new Size(Math.Max(0, Math.Max(1, canvas.Width) - (canvas.Scroll ? CuiLineLayout.ScrollBarWidth : 0)), Math.Max(1, canvas.Height));
    }

    /// <summary>元素在画布里占的大小（同 CuiLineLayout：画布里 FullWidth 是从 X 到画布右边）。</summary>
    internal static Size SizeIn(CuiElement element, Size canvas)
    {
        if (CuiElement.IsRegionBegin(element.ElementType))
            return new Size(Math.Max(1, element.Width), Math.Max(1, element.Height));

        var (w, h) = CuiLineLayout.GetEffectiveSize(element, canvas.Width);
        if ((element.ElementType == CuiElementType.Text || element.ElementType == CuiElementType.Button) && element.FullWidth)
            w = Math.Max(0, canvas.Width - element.X);
        return new Size(Math.Max(0, w), Math.Max(0, h));
    }

    /// <summary>元素按它现在的 X、Y、Anchor 在画布里占的区域。</summary>
    internal static Rect RectIn(CuiElement element, Size canvas)
    {
        Size size = SizeIn(element, canvas);
        Point at = CuiNavigationPlanner.TopLeft(element.Anchor, element.X, element.Y, size.Width, size.Height, canvas.Width, canvas.Height);
        return new Rect(at, size);
    }

    /// <summary>反过来：元素在画布里占 <paramref name="rect"/> 时，在 <paramref name="anchor"/> 锚点下的 X、Y。</summary>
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

    /// <summary>把元素放到画布里的 <paramref name="rect"/>：按它的锚点换算 X、Y（取整到像素）；<paramref name="resize"/> 时连宽高一起改。</summary>
    internal static void Apply(CuiElement element, Rect rect, Size canvas, bool resize)
    {
        if (resize)
        {
            // rect 是占的大小（输入框带标签、自动尺寸的文字按内容算），写回去的是声明的 Width/Height：
            // 没拖的那根轴不动；自动尺寸（0）的轴被拖时改成固定值；其余按"占的 - 声明的"差值换算。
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
    /// 能拖边改尺寸的：尺寸就是 Width×Height 的元素。单选、多选、按钮组、滑条、数字转轮的大小由每项的宽高和列数等算出来，搜索栏占满一行，只能挪不能拉。
    /// </summary>
    internal static bool CanResize(CuiElement element) => element.ElementType switch
    {
        CuiElementType.Button or CuiElementType.Text or CuiElementType.Image or CuiElementType.Input
            or CuiElementType.Custom or CuiElementType.CanvasBegin or CuiElementType.PanelBegin
            or CuiElementType.ColorCell => true,
        _ => false,
    };

    /// <summary>按网格取整：<paramref name="value"/> 吸到最近的网格线。</summary>
    internal static double SnapToGrid(double value) => Math.Round(value / Grid) * Grid;
}
