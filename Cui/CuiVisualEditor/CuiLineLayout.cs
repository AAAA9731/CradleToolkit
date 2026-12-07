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
        // Matches Positions: the width and height each element took in this layout. A horizontal line's width depends on which row it lands in, which GetEffectiveSize cannot compute, so drawing and hit testing use these.
        public Dictionary<CuiElement, Size> Sizes { get; } = new Dictionary<CuiElement, Size>();
        public Rect Bounds { get; set; }
        public double ContentWidth { get; set; }
        public int StartIndex { get; set; }
        public int EndIndex { get; set; }
        public CuiElement LeadingMarker { get; set; }

        /// <summary>
        /// Sample entries in a list area: at runtime a list area is built once per collection entry; the editor draws real elements for the first entry and faded samples for the rest per ListBegin.DesignCount,
        /// so the positions of later elements match the game with that many entries. Samples are drawn but not clickable: they are not in Elements/Positions.
        /// </summary>
        public List<(CuiElement Element, Point Position, Size Size)> Ghosts { get; } = new List<(CuiElement, Point, Size)>();

        /// <summary>This row holds only sample entries (the editor's row handles skip such rows).</summary>
        public bool IsGhostOnly => Elements.Count == 0 && Ghosts.Count != 0;
    }

    /// <summary>Repeat state of a list area during layout: start index, how many more passes, and whether samples are being laid out now.</summary>
    internal sealed class ListReplay
    {
        public int Begin;
        public int Remaining;
        public bool Replaying;
    }

    /// <summary>
    /// Total budget for laying out list samples, one counter shared by all nested ComputeRange calls. DesignCount has no entry in the property panel, but XML can set it up to 20,
    /// and nested lists multiply per level; without a cap, the preview would freeze the VS UI thread.
    /// </summary>
    internal sealed class ListReplayBudget
    {
        public const int Limit = 2000;
        public int Used;
        public bool Exhausted => Used >= Limit;
    }

    public static class CuiLineLayout
    {
        // Defaults of the game's XX.Designer.item_margin_x_px_ and item_margin_y_px_: 14 horizontally between controls in a row, 18 vertically between rows (overriding DesignerRow's 2, 2 at construction).
        // ItemSpacingX is internal: CuiPreviewRenderer.RenderSlider needs the same number for the gap between the slider and the value box.
        internal const double ItemSpacingX = 14;
        private const double ItemSpacingY = 18;

        // Height of a horizontal line: line_height + margin_t + margin_b (the game's DesignerHr.get_sheight_px()).
        private static double GetSeparatorHeight(CuiElement elem)
            => Math.Max(0, elem.LineHeight + elem.MarginBefore + elem.MarginAfter);

        // Width and Height of check groups, radio groups and button groups are per item. The outer box follows the game's XX.Designer.reboundCarrForBtnMulti:
        //   clms = Columns<=0 ? count : Min(Columns, count); rows = Ceil(count / clms)
        //   width = (Width*clms + MarginW*(clms-1)) * Scale, height = (Height*rows + MarginH*(rows-1)) * Scale
        // ButtonMulti has no overall scale; Scale is taken as 1.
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

        // A number counter has one square per digit, packed side by side with no gap. The digit count follows the game's BtnContainerNumCounter.initNumCounter:
        // Max(Digit, number of decimal digits in MaxVal); Digit is only the minimum. CuiPreviewRenderer.RenderNumCounter uses the same number to split cells.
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

        // The game's nel.UiBoxDesigner.addSliderCT adds a value box after the slider with addItem (default width 114, SetterWidth); the width is "slider + gap + value box".
        // When skin is invisible, the game sets the slider width to 1.
        private static (double Width, double Height) GetSliderEffectiveSize(CuiElement elem)
        {
            bool invisible = string.Equals(elem.Skin, "invisible", StringComparison.Ordinal);
            double meterWidth = invisible ? 1 : elem.Width;
            double w = meterWidth + ItemSpacingX + Math.Max(0, elem.SetterWidth);
            return (w, elem.Height);
        }

        /// <summary>
        /// List area marker: at runtime a list area does not break lines, and each entry continues after the previous one, so the marker takes no space; it is drawn as a narrow bracket this wide, as high as its row.
        /// When nothing else is before or after it (a row of its own), <see cref="ListMarkerHeight"/> is used as the height so it can still be clicked.
        /// </summary>
        public const double ListMarkerWidth = 6;

        /// <summary>Height of a list area marker on a row of its own.</summary>
        public const double ListMarkerHeight = 16;

        /// <summary>The game's horizontal and vertical padding of text blocks (defaults of DsnDataP.text_margin_x and text_margin_y).</summary>
        private const double TextMarginY = 3;

        /// <summary>The game's text size when no font size is given (Designer.default_input_size).</summary>
        public const double DefaultTextSize = 14;

        /// <summary>
        /// Estimates the width of text in game: in the game font, half-width characters average about 0.508 of the font size, and full-width ones (CJK, kana, full-width symbols) about 1 font size
        /// (measured in game: "auto size text" at size 14 is 99.6 pixels wide). For multiple lines, the widest line. Only an estimate; individual characters of a proportional font vary.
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

        /// <summary>Estimates text height: about 0.8336 of the font size per line (measured: one line at size 14 is 11.67 pixels), by line count and line spacing.</summary>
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
        /// Size of a text block: when Width or Height is 0 or below, the game computes it from the text (width = text width + horizontal padding, height = text height + vertical padding); estimated here.
        /// </summary>
        private static (double Width, double Height) GetTextSize(CuiElement elem)
        {
            double size = elem.Size > 0 ? elem.Size : DefaultTextSize;
            // Estimate from the text shown in the preview (&&key replaced with its text); the game also sizes by the displayed text.
            string text = elem.Localized(elem.PreviewText);
            double w = elem.Width > 0 ? elem.Width : EstimateTextWidth(text, size) + Math.Max(0, elem.MarginX) * 2;
            double h = elem.Height > 0 ? elem.Height : EstimateTextHeight(text, size, elem.LineSpacing) + TextMarginY * 2;
            return (w, h);
        }

        /// <summary>Size of a button: when Width or Height is 0 or below, the game skin's own default is used.</summary>
        private static (double Width, double Height) GetButtonSize(CuiElement elem)
        {
            if (elem.Width > 0 && elem.Height > 0)
                return (elem.Width, elem.Height);
            var (dw, dh) = CuiSkinCatalog.DefaultSize(string.IsNullOrEmpty(elem.Skin) ? "normal" : elem.Skin);
            return (elem.Width > 0 ? elem.Width : dw, elem.Height > 0 ? elem.Height : dh);
        }

        /// <summary>
        /// Size of an input box: the game's LabeledInputField is actually 10 pixels wider than given, plus the label text width and a 5-pixel gap when there is a label (measured in game).
        /// </summary>
        private static (double Width, double Height) GetInputSize(CuiElement elem)
        {
            double size = elem.FontSize > 0 ? elem.FontSize : DefaultTextSize;
            double label = string.IsNullOrEmpty(elem.Label) ? 0 : EstimateTextWidth(elem.Localized(elem.Label), size) + 5;
            return (Math.Max(0, elem.Width) + 10 + label, elem.Height);
        }

        /// <summary>Height of the search bar, same as the input box height of the runtime CuiSearchBar.</summary>
        public const double SearchBarHeight = 24;

        // Size regardless of which row it lands in. Horizontal lines and search bars are estimated with windowWidth; during layout ComputeRange uses the remaining width of the row, with results in CuiLineInfo.Sizes.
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
            // Window with positioned layout: the whole content area is one canvas, all elements are in one row info, and positions come from X, Y and Anchor.
            if (parent.ElementType == CuiElementType.Window && parent.Layout == CuiWindowLayout.Canvas)
            {
                double height = CuiCanvasGeometry.WindowContent(parent).Height;
                CuiLineInfo all = ComputeCanvasRange(parent.Children, 0, parent.Children.Count, new Point(startX, startY), Math.Max(0, maxWidth), height, budget);
                return all.Elements.Count == 0 && all.Ghosts.Count == 0 ? new List<CuiLineInfo>() : new List<CuiLineInfo> { all };
            }

            return ComputeRange(parent.Children, 0, parent.Children.Count, startX, startY, maxWidth, budget);
        }

        /// <summary>
        /// Elements in a canvas (children[from..to)) are placed by X, Y and Anchor, with origin <paramref name="origin"/> and usable size innerWidth × innerHeight.
        /// Nested canvases inside are also placed by coordinates, and flow panels lay out in rows; all results go in one row info (positions are absolute).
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

        /// <summary>Index of the end paired with the canvas, panel (or list area) start at <paramref name="beginIndex"/>; <paramref name="limit"/> - 1 when unpaired.</summary>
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

        /// <summary>Width the game reserves for the scroll bar in scrollable canvases and panels (Designer.fineRow: inw - 16).</summary>
        public const double ScrollBarWidth = 16;

        // children[from..to) are laid out in flow (in a window or flow panel); a canvas takes one block in the flow, and the elements inside are placed by X, Y and Anchor,
        // in the same row info as the canvas itself (all positions absolute), so they move together when the row is aligned, and hit testing still searches by index from the end.
        private static List<CuiLineInfo> ComputeRange(IList<CuiElement> children, int from, int to, double startX, double startY, double maxWidth, ListReplayBudget budget)
        {
            // Width and height in the property panel update per keystroke, so maxWidth may be negative mid-edit; Rect does not accept negative sizes and would crash the preview.
            maxWidth = Math.Max(0, maxWidth);

            var lines = new List<CuiLineInfo>();

            var currentAlign = CuiLineAlign.Left;
            CuiElement pendingMarker = null;

            CuiLineInfo current = null;
            double currentX = startX;
            double currentY = startY;
            double rowHeight = 0;

            // List area markers: placed in the current row (currentMarkers, with height set to the row height when the row is finished); with no row yet, they are held (pendingMarkers)
            // and placed left of the start of the next row when it appears.
            var currentMarkers = new List<CuiElement>();
            var pendingMarkers = new List<(CuiElement Element, int Index)>();

            // A list area repeats per DesignCount: on reaching ListEnd with passes left, jump back after ListBegin and lay out again; everything laid out in that pass is a sample (ghost).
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

            // Elements in a canvas or panel: their positions are precomputed absolute positions; they do not move the line cursor or count toward the row's content width.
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
                    // In flow layout a canvas or panel is a fixed-size block; the elements inside and the end marker all go into this row, with indexes up to the end.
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
                    // The game's Designer.Br() places nothing and does nothing when the current row is empty (row_w<=0). Here it finishes the current row and moves to the next;
                    // LineBreak does not count toward row width or height, and only leaves a clickable spot.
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
                    // The runtime CuiSearchBar.Add calls Br() before and after: the search bar takes a row of its own.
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
                    // swidth = designer.use_w: fills the rest of this row.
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
                    // A list area repeats per DesignCount: remember the position at the start; at the end, with passes left, jump back after the start and lay out again (this pass is samples).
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
                        // No more jumping back once over budget: the remaining samples are not laid out, and the list area ends with what is already laid out (only samples are affected, not real elements).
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

                    // At runtime a list area does not break lines: each entry's elements continue after the previous ones (put a line break in the template to split rows), and the marker itself is not a block.
                    // In the editor it is drawn as a narrow bracket: when the row already has content, it goes in the gap between the two elements without moving the cursor; at the start of a row it waits for the next row.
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
                        // A list area ending with a line break: the end marker stays with the list area's last row and is not attached to the following row (dragging that row's handle would take the end along and break up the list area).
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
                    // The game's addHr (horizontal line, swidth<=0) calls Br() first, then fills the row's usable width (use_w), so a horizontal line takes a row of its own.
                    // Finish the current row first and put the line on a new row with width maxWidth; later elements wrap naturally because currentX is already past maxWidth.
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

            // Markers still held at the end (no more elements after them) get a row of their own so they are visible and clickable.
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
