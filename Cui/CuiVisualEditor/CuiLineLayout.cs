using CradleToolkit.Cui.Wire;
using System;
using System.Collections.Generic;
using System.Windows;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    public class CuiLineInfo
    {
        public CuiLineAlign Align { get; set; }
        public List<CuiElement> Elements { get; } = new List<CuiElement>();
        public Dictionary<CuiElement, Point> Positions { get; } = new Dictionary<CuiElement, Point>();
        // 和 Positions 对应：每个元素这次排出来占的宽高。横线的宽度取决于排在哪一行，GetEffectiveSize 算不出来，绘制和命中测试都用这里的。
        public Dictionary<CuiElement, Size> Sizes { get; } = new Dictionary<CuiElement, Size>();
        public Rect Bounds { get; set; }
        public double ContentWidth { get; set; }
        public int StartIndex { get; set; }
        public int EndIndex { get; set; }
        public CuiElement LeadingMarker { get; set; }

        /// <summary>
        /// 列表区的示例项：运行时列表区按集合每项建一遍，编辑器第一项画真实元素，其余按 ListBegin.DesignCount 画成淡色的示例，
        /// 后面的元素位置因此和有这么多项时的游戏里一样。示例只画不点：不在 Elements/Positions 里。
        /// </summary>
        public List<(CuiElement Element, Point Position, Size Size)> Ghosts { get; } = new List<(CuiElement, Point, Size)>();

        /// <summary>这一行只有示例项（编辑器的行把手不显示这种行）。</summary>
        public bool IsGhostOnly => Elements.Count == 0 && Ghosts.Count != 0;
    }

    /// <summary>布局时列表区的重复状态：开头的下标、还要再排几遍、现在是不是在排示例。</summary>
    internal sealed class ListReplay
    {
        public int Begin;
        public int Remaining;
        public bool Replaying;
    }

    /// <summary>
    /// 列表区示例排版的总量预算，所有嵌套的 ComputeRange 共用一个计数。DesignCount 在属性面板里没有入口，但 XML 里能写到 20，
    /// 嵌套的列表会按每层相乘，不设上限的话预览会把 VS 界面线程卡死。
    /// </summary>
    internal sealed class ListReplayBudget
    {
        public const int Limit = 2000;
        public int Used;
        public bool Exhausted => Used >= Limit;
    }

    public static class CuiLineLayout
    {
        // 原版 XX.Designer.item_margin_x_px_、item_margin_y_px_ 的默认值：同一行控件之间横向 14，换行纵向 18（构造时覆盖 DesignerRow 的 2、2）。
        // ItemSpacingX 是 internal：CuiPreviewRenderer.RenderSlider 画滑条和数值框之间的间隔要用同一个数。
        internal const double ItemSpacingX = 14;
        private const double ItemSpacingY = 18;

        // 横线的高度：line_height + margin_t + margin_b（原版 DesignerHr.get_sheight_px()）。
        private static double GetSeparatorHeight(CuiElement elem)
            => Math.Max(0, elem.LineHeight + elem.MarginBefore + elem.MarginAfter);

        // 复选框组、单选组、按钮组的 Width、Height 是每一项的大小。整体外框照原版 XX.Designer.reboundCarrForBtnMulti 算：
        //   clms = Columns<=0 ? 项数 : Min(Columns, 项数)；rows = Ceil(项数 / clms)
        //   宽 = (Width*clms + MarginW*(clms-1)) * Scale，高 = (Height*rows + MarginH*(rows-1)) * Scale
        // ButtonMulti 没有整体缩放，Scale 按 1。
        private static (double Width, double Height) GetGridContainerSize(CuiElement elem)
        {
            string list = elem.ElementType == CuiElementType.ButtonMulti ? elem.Titles : elem.Keys;
            int itemCount = CountItems(list);

            int columns = elem.Columns <= 0 ? itemCount : Math.Min(elem.Columns, itemCount);
            if (columns < 1) columns = 1;
            int rows = (int)Math.Ceiling(itemCount / (double)columns);

            double scale = elem.ElementType == CuiElementType.ButtonMulti ? 1 : elem.Scale;
            double w = (elem.Width * columns + elem.MarginW * (columns - 1)) * scale;
            double h = (elem.Height * rows + elem.MarginH * (rows - 1)) * scale;
            return (Math.Max(0, w), Math.Max(0, h));
        }

        private static int CountItems(string semicolonSeparated)
        {
            if (string.IsNullOrWhiteSpace(semicolonSeparated)) return 1;
            return Math.Max(1, semicolonSeparated.Split(';').Length);
        }

        // 数字转轮每一位一个方块，横着紧挨着排，没有间隔。位数照原版 BtnContainerNumCounter.initNumCounter：
        // Max(Digit, MaxVal 的十进制位数)，Digit 只是下限。CuiPreviewRenderer.RenderNumCounter 用同一个数切格子。
        public static int GetNumCounterDigitCount(CuiElement elem)
        {
            int d = 1;
            for (long num = 10; num <= elem.MaxVal; num *= 10) d++;
            return Math.Max(elem.Digit, d);
        }

        private static (double Width, double Height) GetNumCounterEffectiveSize(CuiElement elem)
        {
            double digitWidth = elem.Width > 0 ? elem.Width : 24;
            double digitHeight = elem.Height > 0 ? elem.Height : 48;
            return (digitWidth * GetNumCounterDigitCount(elem), digitHeight);
        }

        // 原版 nel.UiBoxDesigner.addSliderCT 在滑条后面再 addItem 一个数值框（默认宽 114，SetterWidth），宽度是"滑条 + 间隔 + 数值框"。
        // skin 为 invisible 时原版把滑条宽度改成 1。
        private static (double Width, double Height) GetSliderEffectiveSize(CuiElement elem)
        {
            bool invisible = string.Equals(elem.Skin, "invisible", StringComparison.Ordinal);
            double meterWidth = invisible ? 1 : elem.Width;
            double w = meterWidth + ItemSpacingX + Math.Max(0, elem.SetterWidth);
            return (w, elem.Height);
        }

        /// <summary>
        /// 列表区标记：运行时列表区不换行，每一项接着前面排，所以标记不占位置，画成一个窄括号，宽这么多、高同所在那一行。
        /// 前后都没有别的元素时（单独一行）用 <see cref="ListMarkerHeight"/> 当高度，免得点不到。
        /// </summary>
        public const double ListMarkerWidth = 6;

        /// <summary>列表区标记单独一行时的高度。</summary>
        public const double ListMarkerHeight = 16;

        /// <summary>原版文字块左右、上下的留白（DsnDataP.text_margin_x、text_margin_y 的默认值）。</summary>
        private const double TextMarginY = 3;

        /// <summary>原版文字不写字号时的大小（Designer.default_input_size）。</summary>
        public const double DefaultTextSize = 14;

        /// <summary>
        /// 估算一段文字在游戏里的宽度：游戏字体半角字符平均约 0.508 个字号宽、全角（汉字、假名、全角符号）约 1 个字号宽
        /// （游戏里实测 14 号 "auto size text" 宽 99.6 像素）。多行取最宽的一行。只是估算，比例字体的个别字符会有出入。
        /// </summary>
        public static double EstimateTextWidth(string text, double size)
        {
            if (string.IsNullOrEmpty(text))
                return 0;

            double widest = 0, line = 0;
            foreach (char c in text)
            {
                if (c == '\n')
                {
                    widest = Math.Max(widest, line);
                    line = 0;
                    continue;
                }

                line += IsFullWidth(c) ? size : size * 0.508;
            }

            return Math.Max(widest, line);
        }

        /// <summary>估算文字的高度：一行约 0.8336 个字号（实测 14 号一行 11.67 像素），按行数和行距算。</summary>
        public static double EstimateTextHeight(string text, double size, double lineSpacing)
        {
            int lines = 1;
            if (!string.IsNullOrEmpty(text))
            {
                foreach (char c in text)
                {
                    if (c == '\n')
                        lines++;
                }
            }

            double spacing = lineSpacing > 0 ? lineSpacing : 1;
            return size * 0.8336 * (1 + (lines - 1) * spacing);
        }

        private static bool IsFullWidth(char c) =>
            (c >= '\u1100' && c <= '\u115F') || (c >= '\u2E80' && c <= '\uA4CF') || (c >= '\uAC00' && c <= '\uD7A3')
            || (c >= '\uF900' && c <= '\uFAFF') || (c >= '\uFE30' && c <= '\uFE4F') || (c >= '\uFF00' && c <= '\uFF60')
            || (c >= '\uFFE0' && c <= '\uFFE6');

        /// <summary>
        /// 文字块的大小：Width、Height 不大于 0 时原版按文字自己算（宽 = 文字宽 + 左右留白，高 = 文字高 + 上下留白），这里按估算。
        /// </summary>
        private static (double Width, double Height) GetTextSize(CuiElement elem)
        {
            double size = elem.Size > 0 ? elem.Size : DefaultTextSize;
            // 按预览里显示的文字估（&&key 换成文案），游戏里也是按显示出来的文字定大小。
            string text = elem.Localized(elem.PreviewText);
            double w = elem.Width > 0 ? elem.Width : EstimateTextWidth(text, size) + Math.Max(0, elem.MarginX) * 2;
            double h = elem.Height > 0 ? elem.Height : EstimateTextHeight(text, size, elem.LineSpacing) + TextMarginY * 2;
            return (w, h);
        }

        /// <summary>按钮的大小：Width、Height 不大于 0 时用原版皮肤自己的默认值。</summary>
        private static (double Width, double Height) GetButtonSize(CuiElement elem)
        {
            if (elem.Width > 0 && elem.Height > 0)
                return (elem.Width, elem.Height);
            var (dw, dh) = CuiSkinCatalog.DefaultSize(string.IsNullOrEmpty(elem.Skin) ? "normal" : elem.Skin);
            return (elem.Width > 0 ? elem.Width : dw, elem.Height > 0 ? elem.Height : dh);
        }

        /// <summary>
        /// 输入框的大小：原版 LabeledInputField 实际比给的宽度多 10 像素，有标签时再加上标签文字宽和 5 像素间隔（游戏里实测）。
        /// </summary>
        private static (double Width, double Height) GetInputSize(CuiElement elem)
        {
            double size = elem.FontSize > 0 ? elem.FontSize : DefaultTextSize;
            double label = string.IsNullOrEmpty(elem.Label) ? 0 : EstimateTextWidth(elem.Localized(elem.Label), size) + 5;
            return (Math.Max(0, elem.Width) + 10 + label, elem.Height);
        }

        /// <summary>搜索栏的高度，同运行时 CuiSearchBar 的输入框高度。</summary>
        public const double SearchBarHeight = 24;

        // 不看排在哪一行时的大小。横线和搜索栏按 windowWidth 估；排版时 ComputeRange 按这一行剩下的宽度算，结果在 CuiLineInfo.Sizes 里。
        public static (double Width, double Height) GetEffectiveSize(CuiElement elem, double windowWidth)
        {
            switch (elem.ElementType)
            {
                case CuiElementType.ListBegin:
                case CuiElementType.ListEnd:
                    return (ListMarkerWidth, ListMarkerHeight);
                case CuiElementType.SearchBar:
                    return (windowWidth, SearchBarHeight);
                case CuiElementType.Separator:
                {
                    double w = elem.Vertical ? elem.Height : windowWidth;
                    return (Math.Max(0, w), GetSeparatorHeight(elem));
                }
                case CuiElementType.ButtonMulti:
                case CuiElementType.Checks:
                case CuiElementType.Radio:
                    return GetGridContainerSize(elem);
                case CuiElementType.Slider:
                    return GetSliderEffectiveSize(elem);
                case CuiElementType.NumCounter:
                    return GetNumCounterEffectiveSize(elem);
                case CuiElementType.Text:
                    return GetTextSize(elem);
                case CuiElementType.Button:
                    return GetButtonSize(elem);
                case CuiElementType.Input:
                    return GetInputSize(elem);
                default:
                    return (elem.Width, elem.Height);
            }
        }

        public static List<CuiLineInfo> Compute(CuiElement parent, double startX, double startY, double maxWidth)
        {
            var budget = new ListReplayBudget();
            // 按位置布局的窗口：整个内容区是一块画布，所有元素在同一行信息里，位置按 X、Y、Anchor 算。
            if (parent.ElementType == CuiElementType.Window && parent.Layout == CuiWindowLayout.Canvas)
            {
                double height = CuiCanvasGeometry.WindowContent(parent).Height;
                CuiLineInfo all = ComputeCanvasRange(parent.Children, 0, parent.Children.Count, new Point(startX, startY), Math.Max(0, maxWidth), height, budget);
                return all.Elements.Count == 0 && all.Ghosts.Count == 0 ? new List<CuiLineInfo>() : new List<CuiLineInfo> { all };
            }

            return ComputeRange(parent.Children, 0, parent.Children.Count, startX, startY, maxWidth, budget);
        }

        /// <summary>
        /// 画布里的元素（children[from..to)）按 X、Y、Anchor 放，原点是 <paramref name="origin"/>，能放东西的大小是 innerWidth × innerHeight。
        /// 里面的子画布同样按坐标放，流式面板里按行排；结果都放在一条行信息里（位置是绝对的）。
        /// </summary>
        private static CuiLineInfo ComputeCanvasRange(IList<CuiElement> children, int from, int to, Point origin, double innerWidth, double innerHeight, ListReplayBudget budget)
        {
            var line = new CuiLineInfo { StartIndex = from, EndIndex = Math.Max(from, to - 1), Bounds = new Rect(origin.X, origin.Y, Math.Max(0, innerWidth), Math.Max(0, innerHeight)) };
            void Add(CuiElement element, Point position, Size size)
            {
                line.Elements.Add(element);
                line.Positions[element] = position;
                line.Sizes[element] = new Size(Math.Max(0, size.Width), Math.Max(0, size.Height));
            }

            void Merge(CuiLineInfo other)
            {
                foreach (CuiElement element in other.Elements)
                    Add(element, other.Positions[element], other.Sizes.TryGetValue(element, out Size s) ? s : default);
                line.Ghosts.AddRange(other.Ghosts);
            }

            for (int k = from; k < to; k++)
            {
                CuiElement c = children[k];
                if (CuiElement.IsRegionBegin(c.ElementType))
                {
                    int innerEnd = FindRegionEnd(children, k, to);
                    double cw = Math.Max(1, c.Width);
                    double ch = Math.Max(1, c.Height);
                    Point at = CuiNavigationPlanner.TopLeft(c.Anchor, c.X, c.Y, cw, ch, innerWidth, innerHeight);
                    var position = new Point(origin.X + at.X, origin.Y + at.Y);
                    Add(c, position, new Size(cw, ch));
                    double regionWidth = Math.Max(0, cw - (c.Scroll ? ScrollBarWidth : 0));
                    if (c.ElementType == CuiElementType.CanvasBegin)
                    {
                        Merge(ComputeCanvasRange(children, k + 1, innerEnd, position, regionWidth, ch, budget));
                    }
                    else
                    {
                        foreach (CuiLineInfo inner in ComputeRange(children, k + 1, innerEnd, position.X, position.Y, regionWidth, budget))
                            Merge(inner);
                    }

                    if (innerEnd < children.Count && CuiElement.IsRegionEnd(children[innerEnd].ElementType))
                        Add(children[innerEnd], new Point(position.X + cw, position.Y + ch), new Size(0, 0));
                    k = innerEnd;
                    continue;
                }

                if (CuiElement.IsRegionEnd(c.ElementType))
                    continue;

                Size size = CuiCanvasGeometry.SizeIn(c, new Size(innerWidth, innerHeight));
                double ew = size.Width, eh = size.Height;
                Point tl = CuiNavigationPlanner.TopLeft(c.Anchor, c.X, c.Y, ew, eh, innerWidth, innerHeight);
                Add(c, new Point(origin.X + tl.X, origin.Y + tl.Y), new Size(ew, eh));
            }

            return line;
        }

        /// <summary>和 <paramref name="beginIndex"/> 处的画布、面板（或列表区）开头配对的结尾的下标；没配对上时是 <paramref name="limit"/> - 1。</summary>
        public static int FindRegionEnd(IList<CuiElement> children, int beginIndex, int limit)
        {
            int depth = 0;
            for (int k = beginIndex; k < limit; k++)
            {
                CuiElementType t = children[k].ElementType;
                if (CuiElement.IsRegionBegin(t) || t == CuiElementType.ListBegin)
                    depth++;
                else if (CuiElement.IsRegionEnd(t) || t == CuiElementType.ListEnd)
                {
                    depth--;
                    if (depth == 0)
                        return k;
                }
            }

            return limit - 1;
        }

        /// <summary>可滚动的画布、面板里原版给滚动条留出的宽度（Designer.fineRow：inw - 16）。</summary>
        public const double ScrollBarWidth = 16;

        // children[from..to) 按流式排（窗口、流式面板里）；画布在流式里占一块，里面的元素按 X、Y、Anchor 放，
        // 和画布本身放在同一行信息里（位置都是绝对的），所以整行对齐时一起移动、命中测试照常按下标从后往前找。
        private static List<CuiLineInfo> ComputeRange(IList<CuiElement> children, int from, int to, double startX, double startY, double maxWidth, ListReplayBudget budget)
        {
            // 属性面板的宽高逐字更新，改到一半时 maxWidth 可能是负数；Rect 不接受负的宽高，会让预览崩掉。
            maxWidth = Math.Max(0, maxWidth);

            var lines = new List<CuiLineInfo>();

            var currentAlign = CuiLineAlign.Left;
            CuiElement pendingMarker = null;

            CuiLineInfo current = null;
            double currentX = startX;
            double currentY = startY;
            double rowHeight = 0;

            // 列表区标记：放在当前行里（currentMarkers，结算时高度改成行高），还没有行时先攒着（pendingMarkers），
            // 等下一行出现时放在行首左边。
            var currentMarkers = new List<CuiElement>();
            var pendingMarkers = new List<(CuiElement Element, int Index)>();

            // 列表区按 DesignCount 重复：走到 ListEnd 时还有剩余次数就跳回 ListBegin 后面再排一遍，这一遍排出来的都是示例（ghost）。
            var replays = new Stack<ListReplay>();
            bool Ghost()
            {
                foreach (ListReplay r in replays)
                {
                    if (r.Replaying)
                        return true;
                }

                return false;
            }

            void Flush()
            {
                if (current == null) return;
                foreach (CuiElement marker in currentMarkers)
                    current.Sizes[marker] = new Size(ListMarkerWidth, Math.Max(rowHeight, ListMarkerHeight));
                currentMarkers.Clear();
                double lineWidth = Math.Min(current.ContentWidth, maxWidth);
                double offsetX = current.Align switch
                {
                    CuiLineAlign.Center => Math.Max(0, (maxWidth - lineWidth) / 2),
                    CuiLineAlign.Right => Math.Max(0, maxWidth - lineWidth),
                    _ => 0
                };

                foreach (var el in current.Elements)
                {
                    var p = current.Positions[el];
                    current.Positions[el] = new Point(p.X + offsetX, p.Y);
                }

                for (int g = 0; g < current.Ghosts.Count; g++)
                {
                    var (ghost, at, size) = current.Ghosts[g];
                    current.Ghosts[g] = (ghost, new Point(at.X + offsetX, at.Y), size);
                }
                current.Bounds = new Rect(startX, currentY, maxWidth, rowHeight);
                lines.Add(current);
                current = null;
            }

            void EnsureLine(int index)
            {
                if (current != null) return;
                current = new CuiLineInfo { Align = currentAlign, StartIndex = index, LeadingMarker = pendingMarker };
                pendingMarker = null;
                if (pendingMarkers.Count != 0)
                {
                    current.StartIndex = Math.Min(index, pendingMarkers[0].Index);
                    foreach ((CuiElement marker, int markerIndex) in pendingMarkers)
                    {
                        current.Elements.Add(marker);
                        current.Positions[marker] = new Point(startX - ListMarkerWidth - 2, currentY);
                        current.Sizes[marker] = new Size(ListMarkerWidth, ListMarkerHeight);
                        current.EndIndex = Math.Max(current.EndIndex, markerIndex);
                        currentMarkers.Add(marker);
                    }

                    pendingMarkers.Clear();
                }
            }

            void PlaceSized(CuiElement child, int index, double width, double height)
            {
                EnsureLine(index);
                var size = new Size(Math.Max(0, width), Math.Max(0, height));
                if (Ghost())
                {
                    current.Ghosts.Add((child, new Point(currentX, currentY), size));
                    budget.Used++;
                }
                else
                {
                    current.Elements.Add(child);
                    current.Positions[child] = new Point(currentX, currentY);
                    current.Sizes[child] = size;
                    current.EndIndex = index;
                }

                current.ContentWidth = Math.Max(current.ContentWidth, (currentX - startX) + width);
            }

            // 画布、面板里的元素：位置是算好的绝对位置，不动换行光标，也不算进这一行的内容宽度。
            void AddPlaced(CuiElement element, Point position, Size size)
            {
                size = new Size(Math.Max(0, size.Width), Math.Max(0, size.Height));
                if (Ghost())
                {
                    current.Ghosts.Add((element, position, size));
                    budget.Used++;
                    return;
                }

                current.Elements.Add(element);
                current.Positions[element] = position;
                current.Sizes[element] = size;
            }

            void LayoutRegion(CuiElement begin, int beginIndex, int endIndex, Point origin)
            {
                double w = Math.Max(1, begin.Width);
                double h = Math.Max(1, begin.Height);
                double innerWidth = Math.Max(0, w - (begin.Scroll ? ScrollBarWidth : 0));
                if (begin.ElementType == CuiElementType.CanvasBegin)
                {
                    CuiLineInfo placed = ComputeCanvasRange(children, beginIndex + 1, endIndex, origin, innerWidth, h, budget);
                    foreach (CuiElement element in placed.Elements)
                        AddPlaced(element, placed.Positions[element], placed.Sizes.TryGetValue(element, out Size s) ? s : default);
                    foreach ((CuiElement ghost, Point at, Size size) in placed.Ghosts)
                        current.Ghosts.Add((ghost, at, size));
                }
                else
                {
                    foreach (CuiLineInfo inner in ComputeRange(children, beginIndex + 1, endIndex, origin.X, origin.Y, innerWidth, budget))
                    {
                        foreach (CuiElement element in inner.Elements)
                            AddPlaced(element, inner.Positions[element], inner.Sizes.TryGetValue(element, out Size s) ? s : default);
                        foreach ((CuiElement ghost, Point at, Size size) in inner.Ghosts)
                            current.Ghosts.Add((ghost, at, size));
                    }
                }

                if (endIndex < children.Count && CuiElement.IsRegionEnd(children[endIndex].ElementType))
                    AddPlaced(children[endIndex], new Point(origin.X + w, origin.Y + h), new Size(0, 0));
            }

            for (int i = from; i < to; i++)
            {
                var child = children[i];

                if (CuiElement.IsRegionBegin(child.ElementType))
                {
                    // 画布、面板在流式里就是一个固定大小的块；里面的元素和结尾标记都放进这一行，下标一直到结尾为止。
                    int end = FindRegionEnd(children, i, to);
                    double w = Math.Max(1, child.Width);
                    double h = Math.Max(1, child.Height);
                    if (current != null && currentX > startX && currentX + w > startX + maxWidth)
                    {
                        Flush();
                        currentY += rowHeight + ItemSpacingY;
                        currentX = startX;
                        rowHeight = 0;
                    }

                    PlaceSized(child, i, w, h);
                    LayoutRegion(child, i, end, new Point(currentX, currentY));
                    current.EndIndex = end;
                    currentX += w + ItemSpacingX;
                    rowHeight = Math.Max(rowHeight, h);
                    i = end;
                    continue;
                }

                if (CuiElement.IsRegionEnd(child.ElementType))
                    continue;

                if (CuiElement.IsMarker(child.ElementType))
                {
                    currentAlign = child.ElementType == CuiElementType.DefaultLineStyle
                        ? CuiLineAlign.Left
                        : child.LineAlign;
                    if (current == null) pendingMarker = child;
                    continue;
                }

                if (child.ElementType == CuiElementType.LineBreak)
                {
                    // 原版 Designer.Br() 不放东西，当前行空着（row_w<=0）时什么都不做。这里结算当前行、换到下一行；
                    // LineBreak 不算进行宽行高，只留一个能点选的位置。
                    if (current != null)
                    {
                        if (!Ghost())
                        {
                            current.Elements.Add(child);
                            current.Positions[child] = new Point(currentX, currentY);
                            current.Sizes[child] = new Size(child.Width, child.Height);
                            current.EndIndex = i;
                        }

                        Flush();
                        currentY += rowHeight + ItemSpacingY;
                        currentX = startX;
                        rowHeight = 0;
                    }
                    continue;
                }

                if (child.ElementType == CuiElementType.SearchBar)
                {
                    // 运行时 CuiSearchBar.Add 前后各 Br() 一次：搜索栏独占一行。
                    if (current != null)
                    {
                        Flush();
                        currentY += rowHeight + ItemSpacingY;
                        currentX = startX;
                        rowHeight = 0;
                    }

                    PlaceSized(child, i, maxWidth, SearchBarHeight);
                    currentX += maxWidth + ItemSpacingX;
                    rowHeight = Math.Max(rowHeight, SearchBarHeight);
                    continue;
                }

                if ((child.ElementType == CuiElementType.Text || child.ElementType == CuiElementType.Button) && child.FullWidth)
                {
                    // swidth = designer.use_w：占满这一行剩下的宽度。
                    double remaining = Math.Max(0, startX + maxWidth - currentX);
                    if (current != null && currentX > startX && remaining < 1)
                    {
                        Flush();
                        currentY += rowHeight + ItemSpacingY;
                        currentX = startX;
                        rowHeight = 0;
                        remaining = maxWidth;
                    }

                    double fullWidth = current == null ? maxWidth : remaining;
                    PlaceSized(child, i, fullWidth, child.Height);
                    currentX += fullWidth + ItemSpacingX;
                    rowHeight = Math.Max(rowHeight, child.Height);
                    continue;
                }

                if (CuiElement.IsListMarker(child.ElementType))
                {
                    // 列表区按 DesignCount 重复排：开头记下位置；结尾还有剩余次数时跳回开头后面，再排一遍（这一遍是示例）。
                    if (child.ElementType == CuiElementType.ListBegin)
                    {
                        bool ghostBegin = Ghost();
                        replays.Push(new ListReplay { Begin = i, Remaining = Math.Max(1, child.DesignCount) - 1 });
                        if (ghostBegin)
                            continue;
                    }
                    else if (replays.Count != 0)
                    {
                        ListReplay top = replays.Peek();
                        // 超过预算后不再回跳：剩下的示例不排了，列表区按已经排出来的结束（只影响示例，实际元素不受影响）。
                        if (top.Remaining > 0 && !budget.Exhausted)
                        {
                            top.Remaining--;
                            budget.Used++;
                            top.Replaying = true;
                            i = top.Begin;
                            continue;
                        }

                        replays.Pop();
                        if (Ghost())
                            continue;
                    }

                    // 运行时列表区不换行：每一项的元素接着前面排（要分行就在模板里放换行），标记本身不是块。
                    // 编辑器里画成一个窄括号：行里已经有东西时放在前后两个元素的间隔中间，不动光标；行首的等下一行出现再放。
                    if (current != null)
                    {
                        current.Elements.Add(child);
                        current.Positions[child] = new Point(Math.Max(startX, currentX - ItemSpacingX / 2 - ListMarkerWidth / 2), currentY);
                        current.Sizes[child] = new Size(ListMarkerWidth, ListMarkerHeight);
                        current.EndIndex = i;
                        currentMarkers.Add(child);
                    }
                    else if (child.ElementType == CuiElementType.ListEnd && pendingMarkers.Count == 0 && lines.Count != 0)
                    {
                        // 列表区以换行结尾：结尾标记跟着列表区的最后一行，不挂到后面那一行（拖那一行的把手会把结尾带走，拆散列表区）。
                        CuiLineInfo last = lines[lines.Count - 1];
                        double right = last.Bounds.X;
                        foreach (CuiElement e in last.Elements)
                            right = Math.Max(right, last.Positions[e].X + (last.Sizes.TryGetValue(e, out Size s) ? s.Width : 0));
                        foreach ((CuiElement _, Point at, Size size) in last.Ghosts)
                            right = Math.Max(right, at.X + size.Width);
                        last.Elements.Add(child);
                        last.Positions[child] = new Point(right + ItemSpacingX / 2 - ListMarkerWidth / 2, last.Bounds.Y);
                        last.Sizes[child] = new Size(ListMarkerWidth, Math.Max(last.Bounds.Height, ListMarkerHeight));
                        last.EndIndex = i;
                    }
                    else
                    {
                        pendingMarkers.Add((child, i));
                    }

                    continue;
                }

                if (child.ElementType == CuiElementType.Separator && !child.Vertical)
                {
                    // 原版 addHr（横线，swidth<=0）先 Br() 换行，再占满这一行的可用宽度（use_w），所以横线独占一行。
                    // 先结算当前行，横线放在新的一行上，宽度 maxWidth；后面的元素因为 currentX 已经越过 maxWidth 自然换行。
                    if (current != null)
                    {
                        Flush();
                        currentY += rowHeight + ItemSpacingY;
                        currentX = startX;
                        rowHeight = 0;
                    }

                    double sepHeight = GetSeparatorHeight(child);
                    PlaceSized(child, i, maxWidth, sepHeight);
                    currentX += maxWidth + ItemSpacingX;
                    rowHeight = Math.Max(rowHeight, sepHeight);
                    continue;
                }

                var (effWidth, effHeight) = GetEffectiveSize(child, maxWidth);

                if (current != null && currentX > startX && currentX + effWidth > startX + maxWidth)
                {
                    Flush();
                    currentY += rowHeight + ItemSpacingY;
                    currentX = startX;
                    rowHeight = 0;
                }

                PlaceSized(child, i, effWidth, effHeight);
                currentX += effWidth + ItemSpacingX;
                rowHeight = Math.Max(rowHeight, effHeight);
            }

            // 结尾还攒着的标记（后面没有别的元素了）单独成一行，免得看不见、点不到。
            if (pendingMarkers.Count != 0)
            {
                EnsureLine(pendingMarkers[0].Index);
                rowHeight = Math.Max(rowHeight, ListMarkerHeight);
            }

            Flush();
            return lines;
        }
    }
}
