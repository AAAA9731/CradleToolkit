using CradleLoader.Localization;
using CradleToolkit.Cui.Wire;
using CradleToolkit.Editors;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CradleToolkit.Localization;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    public class CuiPreviewRenderer : FrameworkElement
    {
        /// <summary>Window content area: where layout starts and how wide a row is (relative to the window's top-left); see <see cref="CuiCanvasGeometry.WindowContent"/>.</summary>
        public static (double X, double Y, double Width) ContentFrame(CuiElement window)
        {
            Rect content = CuiCanvasGeometry.WindowContent(window);
            return (content.X, content.Y, content.Width);
        }

        public static readonly DependencyProperty ElementProperty =
            DependencyProperty.Register("Element", typeof(CuiElement), typeof(CuiPreviewRenderer),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnElementChanged));

        public static readonly DependencyProperty SelectedElementProperty =
            DependencyProperty.Register("SelectedElement", typeof(CuiElement), typeof(CuiPreviewRenderer),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        // Path of the .cui being edited (bound to ViewModel.FilePath): used to find the project's .clang files and image resources, so &&key previews as its text.
        public static readonly DependencyProperty SourceFilePathProperty =
            DependencyProperty.Register("SourceFilePath", typeof(string), typeof(CuiPreviewRenderer),
                new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSourceFilePathChanged));

        public CuiElement Element
        {
            get => (CuiElement)GetValue(ElementProperty);
            set => SetValue(ElementProperty, value);
        }

        public CuiElement SelectedElement
        {
            get => (CuiElement)GetValue(SelectedElementProperty);
            set => SetValue(SelectedElementProperty, value);
        }

        public string SourceFilePath
        {
            get => (string)GetValue(SourceFilePathProperty);
            set => SetValue(SourceFilePathProperty, value);
        }

        private ClangKeyCatalog _clangCatalog;
        private CradleResourceCatalog _resourceCatalog;

        private static void OnSourceFilePathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
            => ((CuiPreviewRenderer)d).RebindCatalogs(e.NewValue as string);

        private void RebindCatalogs(string cuiFilePath)
        {
            Subscribe(false);
            bool hasPath = !string.IsNullOrEmpty(cuiFilePath);
            _clangCatalog = hasPath ? ClangKeyCatalog.ForCuiFile(cuiFilePath) : null;
            _resourceCatalog = hasPath ? CradleResourceCatalog.ForCuiFile(cuiFilePath) : null;
            Subscribe(IsLoaded);
        }

        // FileSystemWatcher callbacks run on thread-pool threads and must not touch WPF objects directly.
        private void Catalog_Changed(object sender, EventArgs e)
            => Dispatcher.BeginInvoke(new Action(InvalidateVisual));

        /// <summary>
        /// Value for preview: <c>&amp;&amp;key</c> is looked up in the project's <c>.clang</c> files; if found the text is shown, otherwise <c>&amp;&amp;key</c> is shown as is, so a misspelled key is obvious;
        /// everything else is shown as is. The check is shared with <c>CSharpTextEmitter</c> via <see cref="LocalizedString"/>; in game the game's text table is checked first, but the preview only checks .clang.
        /// </summary>
        private string Display(string raw)
        {
            if (!LocalizedString.TryGetKey(raw, out string key))
                return raw;

            return _clangCatalog != null && _clangCatalog.TryGet(key, out string text) ? text : raw;
        }

        public event EventHandler<CuiElement> OnElementSelected;

        private static void OnElementChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var renderer = (CuiPreviewRenderer)d;
            if (e.OldValue is CuiElement oldElem)
                renderer.UnsubscribeElement(oldElem);
            if (e.NewValue is CuiElement newElem)
                renderer.SubscribeElement(newElem);
        }

        private void SubscribeElement(CuiElement elem)
        {
            elem.PropertyChanged += Element_PropertyChanged;
            elem.Children.CollectionChanged += Children_CollectionChanged;
            foreach (var child in elem.Children)
                SubscribeElement(child);
        }

        private void UnsubscribeElement(CuiElement elem)
        {
            elem.PropertyChanged -= Element_PropertyChanged;
            elem.Children.CollectionChanged -= Children_CollectionChanged;
            foreach (var child in elem.Children)
                UnsubscribeElement(child);
        }

        private void Element_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
            => InvalidateVisual();

        private void Children_CollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
                foreach (CuiElement item in e.OldItems)
                    UnsubscribeElement(item);
            if (e.NewItems != null)
                foreach (CuiElement item in e.NewItems)
                    SubscribeElement(item);
            InvalidateVisual();
        }

        public CuiPreviewRenderer()
        {
            // One click on the preview takes keyboard focus: arrow keys nudge the selected elements in a canvas. IME is not accepted, so the candidate window does not swallow arrow keys.
            Focusable = true;
            InputMethod.SetIsInputMethodEnabled(this, false);
            FocusVisualStyle = null;
            // The catalog is a static per-project cache: subscribe only while shown, so closed editors are not kept referenced by it.
            Loaded += (s, e) => Subscribe(true);
            Unloaded += (s, e) => Subscribe(false);
        }

        private void Subscribe(bool on)
        {
            if (_clangCatalog != null)
            {
                _clangCatalog.Changed -= Catalog_Changed;
                if (on)
                    _clangCatalog.Changed += Catalog_Changed;
            }

            if (_resourceCatalog != null)
            {
                _resourceCatalog.Changed -= Catalog_Changed;
                if (on)
                    _resourceCatalog.Changed += Catalog_Changed;
            }
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if (Element == null) return;
            // Transparent background: the padding outside the window can also be pressed (marquee, focus). Row handles on the left and row styles on the right sit above it and still get the mouse first.
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(-HitMargin, -HitMargin, Element.Width + HitMargin * 2, Element.Height + HitMargin * 2));
            RenderElement(dc, Element, 0, 0, Element.Width);
            RenderCanvasOverlay(dc);
            // Do not report while dragging: if the outside adjusted the padding along the way, the whole preview would shift and the element under the mouse would move. Report on the redraw after release.
            if (_dragKind == DragKind.None)
                ReportExtent();
        }

        /// <summary>
        /// The extent of what the preview draws changed (the window, plus elements drawn outside it: positioned outside, flow content taller than the window, list area samples).
        /// The outside uses this to enlarge the padding so the scroll bars can reach them and anything beyond the left or top edge is visible. Coordinates are relative to the window's top-left.
        /// </summary>
        public event EventHandler<Rect>? ExtentChanged;

        private Rect _extent = Rect.Empty;

        private void ReportExtent()
        {
            var extent = new Rect(0, 0, Math.Max(0, Element.Width), Math.Max(0, Element.Height));
            foreach (CuiLineInfo line in ComputeWindowLines(Element))
            {
                foreach (CuiElement child in line.Elements)
                {
                    Size size = line.Sizes.TryGetValue(child, out Size s) ? s : default;
                    extent.Union(new Rect(line.Positions[child], size));
                }

                foreach ((CuiElement _, Point at, Size size) in line.Ghosts)
                    extent.Union(new Rect(at, size));
            }

            if (extent == _extent)
                return;
            _extent = extent;
            // The outer layout cannot be changed during rendering, so queue it for later.
            Dispatcher.BeginInvoke(new Action(() => ExtentChanged?.Invoke(this, extent)));
        }

        // knownSize: the size computed by layout (CuiLineLayout); a horizontal line's width depends on its row and cannot be computed here. Without it, estimate with windowWidth.
        private void RenderElement(DrawingContext dc, CuiElement elem, double x, double y, double windowWidth, Size? knownSize = null, bool ghost = false)
        {
            var (effWidth, effHeight) = ResolveSize(elem, windowWidth, knownSize);
            var rect = new Rect(x, y, effWidth, effHeight);
            var isSelected = !ghost && (elem == SelectedElement || elem.IsSelected);

            if (elem.IsLineSelected && !ghost)
            {
                var highlightRect = new Rect(x - 2, y - 2, effWidth + 4, effHeight + 4);
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(40, 255, 200, 0)), null, highlightRect);
            }

            switch (elem.ElementType)
            {
                case CuiElementType.Window:
                    RenderWindow(dc, elem, rect, isSelected, x, y);
                    break;
                case CuiElementType.LineBreak:
                    RenderLineBreak(dc, rect, isSelected);
                    break;
                case CuiElementType.Button:
                    RenderButton(dc, elem, rect, isSelected);
                    break;
                case CuiElementType.Text:
                    RenderText(dc, elem, rect, isSelected);
                    break;
                case CuiElementType.Separator:
                    RenderSeparator(dc, rect, isSelected);
                    break;
                // ButtonMulti cells draw Titles (localized for display); Checks/Radio draw Keys (not localized), and the localizable Descs are not drawn in the preview.
                case CuiElementType.ButtonMulti:
                    RenderGridBox(dc, elem, rect, isSelected, Brushes.CadetBlue, Brushes.LightCyan, elem.Titles, useScale: false, localizeItems: true);
                    break;
                case CuiElementType.Checks:
                    RenderGridBox(dc, elem, rect, isSelected, Brushes.DarkOliveGreen, Brushes.PaleGreen, elem.Keys, useScale: true, localizeItems: false);
                    break;
                case CuiElementType.Radio:
                    RenderGridBox(dc, elem, rect, isSelected, Brushes.MediumPurple, Brushes.Thistle, elem.Keys, useScale: true, localizeItems: false);
                    break;
                case CuiElementType.Slider:
                    RenderSlider(dc, elem, rect, isSelected);
                    break;
                // Localization is done by the caller (Display); RenderLabeledBox draws as is: Image and Custom do not pass keys.
                case CuiElementType.Input:
                    RenderLabeledBox(dc, elem, rect, isSelected, Brushes.DimGray, Brushes.White, Display(elem.Label));
                    break;
                case CuiElementType.NumCounter:
                    RenderNumCounter(dc, elem, rect, isSelected);
                    break;
                case CuiElementType.ColorCell:
                    RenderColorCell(dc, elem, rect, isSelected);
                    break;
                case CuiElementType.Image:
                    RenderImage(dc, elem, rect, isSelected);
                    break;
                case CuiElementType.ListBegin:
                case CuiElementType.ListEnd:
                    RenderListMarker(dc, elem, rect, isSelected);
                    break;
                case CuiElementType.CanvasBegin:
                case CuiElementType.PanelBegin:
                    RenderRegion(dc, elem, rect, isSelected);
                    break;
                case CuiElementType.CanvasEnd:
                case CuiElementType.PanelEnd:
                    // End markers take no space in the preview; the area is drawn by the start's frame.
                    break;
                case CuiElementType.SearchBar:
                    RenderSearchBar(dc, elem, rect, isSelected);
                    break;
                case CuiElementType.Custom:
                {
                    // The content is drawn by the mod's ICuiCustomControl, and the editor does not load mod assemblies: only a placeholder frame is drawn, labeled with the chosen type (the name when none is chosen).
                    string label = string.IsNullOrEmpty(elem.BackendType)
                        ? "⚙ " + elem.Name
                        : "⚙ " + ShortReference(elem.BackendType);
                    RenderLabeledBox(dc, elem, rect, isSelected, Brushes.DarkSlateGray, Brushes.White, label);
                    break;
                }
            }
        }

        // Shared by drawing and hit testing so the clickable area matches what is drawn: use the size computed by layout when available, otherwise estimate.
        private static (double Width, double Height) ResolveSize(CuiElement elem, double windowWidth, Size? knownSize)
            => knownSize.HasValue
                ? (knownSize.Value.Width, knownSize.Value.Height)
                : CuiLineLayout.GetEffectiveSize(elem, windowWidth);

        // WPF strokes are half outside the outline: rect is shrunk by half the line width first so the visible frame matches Width and Height (a 2px selection stroke would otherwise be 2px wider).
        private static void DrawBorderedRect(DrawingContext dc, Brush fill, Pen pen, Rect rect)
        {
            if (pen != null)
            {
                double half = pen.Thickness / 2;
                rect = new Rect(rect.X + half, rect.Y + half,
                    Math.Max(0, rect.Width - pen.Thickness), Math.Max(0, rect.Height - pen.Thickness));
            }
            dc.DrawRectangle(fill, pen, rect);
        }

        private static readonly Brush WindowFillBrush = new SolidColorBrush(Color.FromRgb(0xDB, 0xD5, 0xCF));

        private void RenderWindow(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected, double x, double y)
        {
            // The game's windows have no title bar; the padding at the top of the content area is the game's margin_in_tb (see CuiCanvasGeometry.WindowContent).
            DrawBorderedRect(dc, WindowFillBrush, new Pen(isSelected ? Brushes.Cyan : Brushes.Gray, isSelected ? 2 : 1), rect);
            var frame = ContentFrame(elem);
            RenderChildrenFlowLayout(dc, elem, x + frame.X, y + frame.Y, frame.Width, elem.Width);
        }

        private static void RenderLineBreak(DrawingContext dc, Rect rect, bool isSelected)
        {
            var pen = new Pen(isSelected ? Brushes.Cyan : Brushes.Gray, isSelected ? 2 : 1) { DashStyle = DashStyles.Dash };
            dc.DrawRectangle(Brushes.Transparent, pen, rect);
            DrawTextCentered(dc, "↵", rect, Brushes.Gray, 14);
        }

        // The normal (default) skin follows the game's XX.ButtonSkinNormal.Fine(): two rounded rectangles (a shadow layer offset down-right, a face layer offset up-left),
        // corner radius half the height (capsule), with a small diamond icon left of the text on the face. The game's colors change on hover, press, select and lock; only the idle look is drawn here;
        // the base color (base_color) approximates the off-white from game screenshots.
        private static readonly Color PillShadowColor = Color.FromArgb(0xDD, 0x89, 0x91, 0xB8);
        private static readonly Color PillFrontColor = Color.FromArgb(0xFF, 0xF5, 0xEF, 0xDD);
        private static readonly Color PillTextColor = Color.FromArgb(0xFF, 0x41, 0x44, 0x5C);

        private static readonly Color RowTextColor = Color.FromArgb(0xFF, 0x41, 0x44, 0x5C);
        private static readonly Color DarkFillColor = Color.FromArgb(0xE0, 0x24, 0x26, 0x33);
        private static readonly Color DarkTextColor = Color.FromArgb(0xFF, 0xEE, 0xEA, 0xDD);

        // Drawn per skin: approximations of the game's skin classes (ButtonSkinNelUi, ButtonSkinNelTab, ButtonSkinCheckBoxNel...),
        // so during layout it is clear at a glance whether it is a row, tab or check box; the exact look is whatever the game shows.
        private void RenderButton(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected)
        {
            CuiSkin skin = CuiSkinCatalog.Find(elem.Skin);
            if (skin.Kind is CuiSkinKind.Normal or CuiSkinKind.NormalDark or CuiSkinKind.Mini or CuiSkinKind.MiniDark)
            {
                RenderPillButton(dc, elem, rect, isSelected, dark: skin.Kind is CuiSkinKind.NormalDark or CuiSkinKind.MiniDark,
                    glyph: skin.Kind is CuiSkinKind.Normal or CuiSkinKind.NormalDark);
                return;
            }

            var selectionPen = new Pen(isSelected ? Brushes.Cyan : Brushes.Transparent, isSelected ? 2 : 1);
            string text = Display(elem.PreviewText);
            double fontSize = Math.Min(12, Math.Max(8, rect.Height * 0.45));
            var textBrush = new SolidColorBrush(RowTextColor);
            var darkText = new SolidColorBrush(DarkTextColor);

            switch (skin.Kind)
            {
                case CuiSkinKind.Row:
                case CuiSkinKind.RowDark:
                {
                    bool dark = skin.Kind == CuiSkinKind.RowDark;
                    dc.DrawRectangle(new SolidColorBrush(dark ? DarkFillColor : Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), selectionPen, rect);
                    dc.DrawLine(new Pen(new SolidColorBrush(Color.FromArgb(0x60, 0x89, 0x91, 0xB8)), 1),
                        new Point(rect.X + 2, rect.Bottom - 0.5), new Point(rect.Right - 2, rect.Bottom - 0.5));
                    var textRect = new Rect(rect.X + 10, rect.Y, Math.Max(0, rect.Width - 14), rect.Height);
                    DrawTextAligned(dc, text, textRect, dark ? darkText : textBrush, fontSize, skin.Centered ? CuiTextAlign.Center : CuiTextAlign.Left);
                    break;
                }

                case CuiSkinKind.Tab:
                {
                    double r = Math.Min(8, rect.Height / 3);
                    var geometry = new StreamGeometry();
                    using (var ctx = geometry.Open())
                    {
                        ctx.BeginFigure(new Point(rect.X, rect.Bottom), true, true);
                        ctx.LineTo(new Point(rect.X, rect.Y + r), true, false);
                        ctx.ArcTo(new Point(rect.X + r, rect.Y), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                        ctx.LineTo(new Point(rect.Right - r, rect.Y), true, false);
                        ctx.ArcTo(new Point(rect.Right, rect.Y + r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                        ctx.LineTo(new Point(rect.Right, rect.Bottom), true, false);
                    }
                    geometry.Freeze();
                    dc.DrawGeometry(new SolidColorBrush(PillFrontColor), new Pen(isSelected ? Brushes.Cyan : new SolidColorBrush(PillShadowColor), isSelected ? 2 : 1), geometry);
                    DrawTextCentered(dc, text, rect, textBrush, fontSize);
                    break;
                }

                case CuiSkinKind.CheckBox:
                case CuiSkinKind.CheckBoxDark:
                case CuiSkinKind.Radio:
                {
                    bool dark = skin.Kind == CuiSkinKind.CheckBoxDark;
                    dc.DrawRectangle(Brushes.Transparent, selectionPen, rect);
                    double box = Math.Min(rect.Height * 0.62, 18);
                    var boxRect = new Rect(rect.X + 4, rect.Y + (rect.Height - box) / 2, box, box);
                    var boxPen = new Pen(dark ? darkText : textBrush, 1.4);
                    if (skin.Kind == CuiSkinKind.Radio)
                        dc.DrawEllipse(new SolidColorBrush(PillFrontColor), boxPen, new Point(boxRect.X + box / 2, boxRect.Y + box / 2), box / 2, box / 2);
                    else
                        dc.DrawRoundedRectangle(new SolidColorBrush(dark ? DarkFillColor : PillFrontColor), boxPen, boxRect, 2, 2);
                    var textRect = new Rect(boxRect.Right + 6, rect.Y, Math.Max(0, rect.Right - boxRect.Right - 6), rect.Height);
                    DrawTextAligned(dc, text, textRect, dark ? darkText : textBrush, fontSize, CuiTextAlign.Left);
                    break;
                }

                case CuiSkinKind.Toggle:
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), selectionPen, rect);
                    double trackH = Math.Min(rect.Height * 0.5, 14);
                    double trackW = trackH * 2;
                    var track = new Rect(rect.Right - trackW - 8, rect.Y + (rect.Height - trackH) / 2, trackW, trackH);
                    dc.DrawRoundedRectangle(new SolidColorBrush(PillShadowColor), null, track, trackH / 2, trackH / 2);
                    dc.DrawEllipse(new SolidColorBrush(PillFrontColor), null, new Point(track.X + trackH / 2, track.Y + trackH / 2), trackH / 2 - 1.5, trackH / 2 - 1.5);
                    var textRect = new Rect(rect.X + 10, rect.Y, Math.Max(0, track.X - rect.X - 14), rect.Height);
                    DrawTextAligned(dc, text, textRect, textBrush, fontSize, CuiTextAlign.Left);
                    break;
                }

                case CuiSkinKind.Link:
                {
                    dc.DrawRectangle(Brushes.Transparent, selectionPen, rect);
                    var ft = new FormattedText(text ?? "", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"), fontSize, Brushes.SteelBlue, 1.0);
                    ft.SetTextDecorations(TextDecorations.Underline);
                    dc.DrawText(ft, new Point(rect.X + 2, rect.Y + (rect.Height - ft.Height) / 2));
                    break;
                }

                case CuiSkinKind.Popper:
                {
                    dc.DrawRoundedRectangle(new SolidColorBrush(PillFrontColor), new Pen(isSelected ? Brushes.Cyan : new SolidColorBrush(PillShadowColor), isSelected ? 2 : 1), rect, 3, 3);
                    var textRect = new Rect(rect.X + 8, rect.Y, Math.Max(0, rect.Width - 28), rect.Height);
                    DrawTextAligned(dc, text, textRect, textBrush, fontSize, CuiTextAlign.Left);
                    DrawTextCentered(dc, "\u25BE", new Rect(rect.Right - 20, rect.Y, 16, rect.Height), textBrush, fontSize);
                    break;
                }

                case CuiSkinKind.Icon:
                case CuiSkinKind.KeyCap:
                    dc.DrawRoundedRectangle(new SolidColorBrush(skin.Kind == CuiSkinKind.KeyCap ? DarkFillColor : PillFrontColor),
                        new Pen(isSelected ? Brushes.Cyan : new SolidColorBrush(PillShadowColor), isSelected ? 2 : 1), rect, 6, 6);
                    DrawTextCentered(dc, text, rect, skin.Kind == CuiSkinKind.KeyCap ? darkText : textBrush, fontSize);
                    break;

                default:
                    dc.DrawRectangle(Brushes.Transparent, selectionPen, rect);
                    DrawTextAligned(dc, text, rect, textBrush, fontSize, skin.Centered ? CuiTextAlign.Center : CuiTextAlign.Left);
                    break;
            }
        }

        private void RenderPillButton(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected, bool dark, bool glyph)
        {
            double shadowShift = Math.Max(1.0, rect.Height * 0.06);
            double radius = rect.Height / 2;

            var shadowRect = new Rect(rect.X + shadowShift, rect.Y + shadowShift, rect.Width, rect.Height);
            dc.DrawRoundedRectangle(new SolidColorBrush(PillShadowColor), null, shadowRect, radius, radius);

            var frontPen = new Pen(isSelected ? Brushes.Cyan : Brushes.DimGray, isSelected ? 2 : 1);
            dc.DrawRoundedRectangle(new SolidColorBrush(dark ? DarkFillColor : PillFrontColor), frontPen, rect, radius, radius);

            Color textColor = dark ? DarkTextColor : PillTextColor;
            if (glyph)
            {
                double glyphHalf = Math.Max(2.5, rect.Height * 0.16);
                DrawDiamondGlyph(dc, rect.X + radius * 0.65, rect.Y + rect.Height / 2, glyphHalf, textColor);
            }

            DrawTextCentered(dc, Display(elem.PreviewText), new Rect(rect.X + radius * 0.5, rect.Y, Math.Max(0, rect.Width - radius * 0.5), rect.Height),
                new SolidColorBrush(textColor), Math.Min(12, rect.Height * 0.45));
        }

        private static void DrawDiamondGlyph(DrawingContext dc, double centerX, double centerY, double half, Color color)
        {
            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(new Point(centerX, centerY - half), true, true);
                ctx.LineTo(new Point(centerX + half, centerY), true, false);
                ctx.LineTo(new Point(centerX, centerY + half), true, false);
                ctx.LineTo(new Point(centerX - half, centerY), true, false);
            }
            geometry.Freeze();
            dc.DrawGeometry(new SolidColorBrush(color), null, geometry);
        }

        // ColorCell follows the game's XX.ButtonSkinColorCell.Fine(): a white-bordered square with the color block inset 4px, no pattern or rounded corners.
        private void RenderColorCell(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected)
        {
            DrawBorderedRect(dc, Brushes.White, new Pen(isSelected ? Brushes.Cyan : Brushes.DimGray, isSelected ? 2 : 1), rect);
            var swatchColor = ParseRgbaHex(elem.DefColor, Colors.White);
            var inner = new Rect(rect.X + 2, rect.Y + 2, Math.Max(0, rect.Width - 4), Math.Max(0, rect.Height - 4));
            dc.DrawRectangle(new SolidColorBrush(swatchColor), null, inner);

            if (elem.UseText && !string.IsNullOrEmpty(elem.Text))
            {
                var luminance = (swatchColor.R * 0.299 + swatchColor.G * 0.587 + swatchColor.B * 0.114);
                var textBrush = luminance > 140 ? Brushes.Black : Brushes.White;
                DrawTextCentered(dc, Display(elem.Text), inner, textBrush, 10);
            }
        }

        // DefColor is a "RRGGBBAA" hex string (matching DsnDataColorCell.def : Color32), not WPF's usual
        // AARRGGBB. Parsing is shared with the generator via CuiColor.TryParse, so the preview color matches the generated one.
        private static Color ParseRgbaHex(string hex, Color fallback)
            => CuiColor.TryParse(hex, out CuiColor c) ? Color.FromArgb(c.A, c.R, c.G, c.B) : fallback;

        // Color is RRGGBBAA (default FFFFFFFF, white). Size matches the game's DsnDataP.size; 0 uses the skin's default font size, which the preview cannot get, so 12 is used.
        private void RenderText(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected)
        {
            var background = ParseRgbaHex(elem.BackgroundColor, Colors.Transparent);
            dc.DrawRoundedRectangle(new SolidColorBrush(background), isSelected ? new Pen(Brushes.Cyan, 1) : null, rect, elem.Radius, elem.Radius);
            var textColor = ParseRgbaHex(elem.Color, Colors.White);
            double fontSize = elem.Size > 0 ? elem.Size : 12;
            double margin = Math.Max(0, elem.MarginX);
            var textRect = new Rect(rect.X + margin, rect.Y, Math.Max(0, rect.Width - margin * 2), rect.Height);
            DrawTextAligned(dc, Display(elem.PreviewText), textRect, new SolidColorBrush(textColor), fontSize, elem.Align);
        }

        // Search bar: laid out like the runtime CuiSearchBar, label 58 on the left, description 132 on the right, input box in between.
        private void RenderSearchBar(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected)
        {
            dc.DrawRectangle(Brushes.Transparent, isSelected ? new Pen(Brushes.Cyan, 1) : null, rect);
            var textBrush = new SolidColorBrush(RowTextColor);
            DrawTextAligned(dc, Strings.Cui_Search, new Rect(rect.X, rect.Y, 54, rect.Height), textBrush, 12, CuiTextAlign.Right);
            double fieldWidth = elem.Width > 0 ? elem.Width : Math.Max(120, rect.Width - 58 - 132 - 12);
            var field = new Rect(rect.X + 64, rect.Y + 1, Math.Max(0, Math.Min(fieldWidth, rect.Width - 64)), Math.Max(0, rect.Height - 2));
            dc.DrawRoundedRectangle(Brushes.White, new Pen(Brushes.DimGray, 1), field, 2, 2);
            string query = elem.GetBindingBody("Text");
            if (query.Length != 0)
                DrawTextAligned(dc, "{" + query + "}", new Rect(field.X + 4, field.Y, Math.Max(0, field.Width - 8), field.Height), Brushes.Gray, 10, CuiTextAlign.Left);
            string status = elem.GetBindingBody("Status");
            string hint = status.Length != 0 ? "{" + status + "}" : string.IsNullOrEmpty(elem.Label) ? Strings.Cui_TypeToFilter : Display(elem.Label);
            DrawTextAligned(dc, hint, new Rect(field.Right + 6, rect.Y, Math.Max(0, rect.Right - field.Right - 6), rect.Height),
                new SolidColorBrush(Color.FromArgb(0xFF, 0x8A, 0x8A, 0x8A)), 10, CuiTextAlign.Left);
        }

        // Start and end of a list area: a dashed line with a label; the start shows which collection is bound. The elements between are built once per collection entry at runtime.
        // Canvas and flow panel: a dashed frame with the name at the top-left. Elements inside are placed by layout by coordinates (canvas) or in rows (panel) and drawn on top of the frame.
        private static void RenderRegion(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected)
        {
            bool canvas = elem.ElementType == CuiElementType.CanvasBegin;
            Brush border = isSelected ? Brushes.Cyan : canvas ? Brushes.SteelBlue : Brushes.SeaGreen;
            var fill = new SolidColorBrush(canvas ? Color.FromArgb(24, 70, 130, 180) : Color.FromArgb(24, 46, 139, 87));
            dc.DrawRectangle(fill, new Pen(border, isSelected ? 2 : 1) { DashStyle = DashStyles.Dash }, rect);
            string label = (canvas ? Strings.Cui_Canvas : Strings.Cui_Panel) + elem.Name + (elem.Scroll ? Strings.Cui_Scroll : "");
            var ft = new FormattedText(label, System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 9, border, 1.0);
            dc.DrawText(ft, new Point(rect.X + 3, rect.Y + 2));
        }

        // Start and end of a list area: at runtime a list area does not break lines or take space, so it is drawn as a narrow bracket ("[" at the start, "]" at the end), with the bound collection above the start.
        private static void RenderListMarker(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected)
        {
            bool begin = elem.ElementType == CuiElementType.ListBegin;
            string items = elem.GetBindingBody("Items");
            Brush brush = isSelected ? Brushes.Cyan : begin && items.Length == 0 ? Brushes.OrangeRed : Brushes.Goldenrod;
            var pen = new Pen(brush, isSelected ? 2 : 1.5);
            double stem = begin ? rect.Left + 1 : rect.Right - 1;
            double tick = begin ? rect.Right : rect.Left;
            dc.DrawLine(pen, new Point(stem, rect.Top), new Point(stem, rect.Bottom));
            dc.DrawLine(pen, new Point(stem, rect.Top), new Point(tick, rect.Top));
            dc.DrawLine(pen, new Point(stem, rect.Bottom), new Point(tick, rect.Bottom));
            if (begin)
            {
                string label = "\u00D7 " + (items.Length == 0 ? Strings.Cui_ItemsNotBound : "{" + items + "}");
                var ft = new FormattedText(label, System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, new Typeface("Segoe UI"), 8, brush, 1.0);
                dc.DrawText(ft, new Point(rect.Left, rect.Top - ft.Height - 1));
            }
        }

        // rect is the size computed by CuiLineLayout (width = usable width of the row the line takes alone, height = LineHeight + MarginBefore + MarginAfter),
        // not elem.Width/Height (horizontal lines do not use those).
        private static void RenderSeparator(DrawingContext dc, Rect rect, bool isSelected)
        {
            dc.DrawRectangle(Brushes.Transparent, isSelected ? new Pen(Brushes.Cyan, 1) { DashStyle = DashStyles.Dash } : null, rect);
            var lineY = rect.Y + rect.Height / 2;
            dc.DrawLine(new Pen(Brushes.Gray, 1), new Point(rect.X + 4, lineY), new Point(rect.X + rect.Width - 4, lineY));
        }

        // Placeholder block for Input, Custom and Image without a found image: fill plus border, one line of text in the middle (the name when none is given), fill color by type.
        private static void RenderLabeledBox(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected, Brush fill, Brush textBrush, string label)
        {
            DrawBorderedRect(dc, fill, new Pen(isSelected ? Brushes.Cyan : Brushes.DimGray, isSelected ? 2 : 1), rect);
            var text = string.IsNullOrEmpty(label) ? elem.Name : label;
            DrawTextCentered(dc, text, rect, textBrush, 11);
        }

        /// <summary>
        /// Image: when a resource is chosen and the image is found on disk, draws the image; otherwise draws a placeholder block labeled with the chosen resource (the name when none is chosen).
        /// <para>
        /// Same rules as the runtime <c>CradleLoader.UI.CuiImage.Assign</c>; change both together: Uv is 0..1 (origin bottom-left, Unity texture coordinates),
        /// first crop that part of the source image, then scale uniformly to fit within Width×Height, centered (the game's <c>FillImageBlock</c> has a single <c>scale</c> and cannot stretch non-uniformly), then multiply by <c>Scale</c>.
        /// </para>
        /// </summary>
        private void RenderImage(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected)
        {
            BitmapSource bitmap = ResolveImageBitmap(elem.ImageResource);
            if (bitmap == null)
            {
                string label = string.IsNullOrEmpty(elem.ImageResource)
                    ? "🖼 " + elem.Name
                    : "🖼 " + ShortReference(elem.ImageResource);
                RenderLabeledBox(dc, elem, rect, isSelected, Brushes.Gray, Brushes.White, label);
                return;
            }

            BitmapSource source = CropToUv(bitmap, elem);
            double scale = elem.Scale > 0 ? elem.Scale : 1;
            double fit = Math.Min(rect.Width / source.PixelWidth, rect.Height / source.PixelHeight) * scale;
            double destW = source.PixelWidth * fit;
            double destH = source.PixelHeight * fit;
            var destRect = new Rect(
                rect.X + (rect.Width - destW) / 2,
                rect.Y + (rect.Height - destH) / 2,
                Math.Max(0, destW),
                Math.Max(0, destH));

            // With Scale > 1 the game draws past the placeholder frame (clipped only by the window mask), so no clipping here either.
            dc.DrawImage(source, destRect);

            if (isSelected)
                DrawBorderedRect(dc, null, new Pen(Brushes.Cyan, 2), rect);
        }

        /// <summary>
        /// Crops part of the source image by normalized Uv. Unity texture coordinates have the origin at the bottom-left and WPF bitmaps at the top-left, so the vertical axis
        /// is flipped once. The whole image (default 0,0,1,1) does not construct a <see cref="CroppedBitmap"/>, saving a copy.
        /// </summary>
        private static BitmapSource CropToUv(BitmapSource bitmap, CuiElement elem)
        {
            int texW = bitmap.PixelWidth;
            int texH = bitmap.PixelHeight;
            double uvW = elem.UvW > 0 ? elem.UvW : 1;
            double uvH = elem.UvH > 0 ? elem.UvH : 1;

            int w = Clamp((int)Math.Round(uvW * texW), 1, texW);
            int h = Clamp((int)Math.Round(uvH * texH), 1, texH);
            int x = Clamp((int)Math.Round(elem.UvX * texW), 0, texW - w);
            int yFromBottom = Clamp((int)Math.Round(elem.UvY * texH), 0, texH - h);
            int y = texH - yFromBottom - h;

            if (x == 0 && y == 0 && w == texW && h == texH)
                return bitmap;

            var cropped = new CroppedBitmap(bitmap, new Int32Rect(x, y, w, h));
            cropped.Freeze();
            return cropped;
        }

        private static int Clamp(int value, int min, int max)
            => value < min ? min : (value > max ? max : value);

        private BitmapSource ResolveImageBitmap(string reference)
            => _resourceCatalog != null && _resourceCatalog.TryGet(reference, out CradleImageResource resource)
                ? resource.FullImage
                : null;

        // The placeholder label on the canvas shows only "Class.field"; the namespace prefix does not fit in such a small block and adds nothing.
        private static string ShortReference(string reference)
        {
            string[] parts = reference.Split('.');
            return parts.Length <= 2 ? reference : parts[parts.Length - 2] + "." + parts[parts.Length - 1];
        }

        // ButtonMulti/Checks/Radio: the outer box is the clms×rows grid computed by CuiLineLayout.GetGridContainerSize per the game's XX.Designer.reboundCarrForBtnMulti;
        // each item is drawn here with the same formula. useScale: Checks/Radio have an overall Scale, ButtonMulti does not (the game's addButtonMultiT does not support it).
        private void RenderGridBox(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected, Brush fill, Brush textBrush, string itemsList, bool useScale, bool localizeItems)
        {
            var items = string.IsNullOrWhiteSpace(itemsList) ? new[] { elem.Name } : itemsList.Split(';');
            if (localizeItems)
            {
                for (int i = 0; i < items.Length; i++)
                    items[i] = Display(items[i]);
            }
            int itemCount = Math.Max(1, items.Length);
            int columns = elem.Columns <= 0 ? itemCount : Math.Min(elem.Columns, itemCount);
            if (columns < 1) columns = 1;

            double scale = useScale ? elem.Scale : 1;
            double itemW = elem.Width * scale;
            double itemH = elem.Height * scale;
            double marginW = elem.MarginW * scale;
            double marginH = elem.MarginH * scale;
            var pen = new Pen(isSelected ? Brushes.Cyan : Brushes.DimGray, isSelected ? 2 : 1);

            for (int i = 0; i < itemCount; i++)
            {
                int col = i % columns;
                int row = i / columns;
                var cellRect = new Rect(rect.X + col * (itemW + marginW), rect.Y + row * (itemH + marginH), itemW, itemH);
                DrawBorderedRect(dc, fill, pen, cellRect);
                DrawTextCentered(dc, items[i], cellRect, textBrush, 10);
            }
        }

        // NumCounter: the outer box is "digit width × digit count" computed by CuiLineLayout.GetNumCounterEffectiveSize per the game's BtnContainerNumCounter.initNumCounter;
        // split here into adjacent cells; the digit count uses the same GetNumCounterDigitCount as layout so the widths match.
        private static void RenderNumCounter(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected)
        {
            int digitCount = Math.Max(1, CuiLineLayout.GetNumCounterDigitCount(elem));
            double digitWidth = rect.Width / digitCount;
            var pen = new Pen(isSelected ? Brushes.Cyan : Brushes.DimGray, isSelected ? 2 : 1);

            for (int i = 0; i < digitCount; i++)
            {
                var cellRect = new Rect(rect.X + i * digitWidth, rect.Y, digitWidth, rect.Height);
                DrawBorderedRect(dc, Brushes.LightYellow, pen, cellRect);
                DrawTextCentered(dc, "0", cellRect, Brushes.DarkGoldenrod, Math.Min(12, rect.Height * 0.4));
            }
        }

        // Slider: the outer box is the total width "slider + gap + value box" computed by CuiLineLayout.GetSliderEffectiveSize, drawn in two parts (the game's addSliderCT adds a value box on the right).
        // When skin is invisible, the game narrows the slider to 1px.
        private void RenderSlider(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected)
        {
            bool invisible = string.Equals(elem.Skin, "invisible", StringComparison.Ordinal);
            double meterWidth = invisible ? 1 : elem.Width;
            var pen = new Pen(isSelected ? Brushes.Cyan : Brushes.DimGray, isSelected ? 2 : 1);

            var meterRect = new Rect(rect.X, rect.Y, meterWidth, rect.Height);
            dc.DrawRectangle(Brushes.SeaGreen, pen, meterRect);
            if (!invisible)
                DrawTextCentered(dc, Display(elem.PreviewText), meterRect, Brushes.PaleGreen, 11);

            // In game the value box is one line of text high (about 11.67 pixels at size 14, measured), aligned with the top of the slider.
            var setterRect = new Rect(rect.X + meterWidth + CuiLineLayout.ItemSpacingX, rect.Y,
                Math.Max(0, elem.SetterWidth), Math.Min(rect.Height, CuiLineLayout.EstimateTextHeight("0", CuiLineLayout.DefaultTextSize, -1)));
            dc.DrawRectangle(Brushes.DarkSeaGreen, pen, setterRect);
            DrawTextCentered(dc, elem.Def.ToString(System.Globalization.CultureInfo.InvariantCulture), setterRect, Brushes.White, 10);
        }

        private void RenderChildrenFlowLayout(DrawingContext dc, CuiElement parent, double startX, double startY, double maxWidth, double windowWidth)
        {
            foreach (var line in CuiLineLayout.Compute(parent, startX, startY, maxWidth))
            {
                foreach (var child in line.Elements)
                {
                    var pos = line.Positions[child];
                    Size? size = line.Sizes.TryGetValue(child, out var s) ? s : (Size?)null;
                    RenderElement(dc, child, pos.X, pos.Y, windowWidth, size);
                }

                // Sample entries of a list area: faded, no selection frame, not clickable (only to show the look and the position of later elements).
                if (line.Ghosts.Count != 0)
                {
                    dc.PushOpacity(0.45);
                    foreach ((CuiElement ghost, Point at, Size size) in line.Ghosts)
                        RenderElement(dc, ghost, at.X, at.Y, windowWidth, size, ghost: true);
                    dc.Pop();
                }
            }
        }

        // Returns position and size together: hit testing uses the size computed at layout time (same as RenderElement).
        private static Dictionary<CuiElement, (Point Position, Size Size)> CalculateChildPositions(CuiElement parent, double startX, double startY, double maxWidth)
        {
            var result = new Dictionary<CuiElement, (Point, Size)>();
            foreach (var line in CuiLineLayout.Compute(parent, startX, startY, maxWidth))
                foreach (var child in line.Elements)
                {
                    var size = line.Sizes.TryGetValue(child, out var s) ? s : default;
                    result[child] = (line.Positions[child], size);
                }
            return result;
        }

        public static List<CuiLineInfo> ComputeWindowLines(CuiElement window)
        {
            if (window == null || window.ElementType != CuiElementType.Window)
                return new List<CuiLineInfo>();
            var frame = ContentFrame(window);
            return CuiLineLayout.Compute(window, frame.X, frame.Y, frame.Width);
        }

        private static void DrawTextCentered(DrawingContext dc, string text, Rect rect, Brush brush, double size)
        {
            var ft = new FormattedText(text ?? "", System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush, 1.0);
            dc.DrawText(ft, new Point(rect.X + (rect.Width - ft.Width) / 2, rect.Y + (rect.Height - ft.Height) / 2));
        }

        // Text's Align (the game's XX.ALIGN): how text is arranged in Text's own box, unrelated to how the row sits in the window (CuiLineAlign). The rule for Auto is unverified; drawn as Left.
        private static void DrawTextAligned(DrawingContext dc, string text, Rect rect, Brush brush, double size, CuiTextAlign align)
        {
            var ft = new FormattedText(text ?? "", System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush, 1.0);
            double tx = align switch
            {
                CuiTextAlign.Center => rect.X + (rect.Width - ft.Width) / 2,
                CuiTextAlign.Right => rect.X + rect.Width - ft.Width,
                _ => rect.X,
            };
            dc.DrawText(ft, new Point(tx, rect.Y + (rect.Height - ft.Height) / 2));
        }

        // Dragging, resizing and arrow-key nudging in a canvas.

        /// <summary>Raised when a drag or resize starts (past 3 pixels): save an undo step first.</summary>
        public event EventHandler? EditStarting;

        /// <summary>Raised when a drag or resize ends (only if something actually moved).</summary>
        public event EventHandler? EditCompleted;

        /// <summary>Arrow keys in a canvas: how far to move the selected elements (pixels; Shift moves one grid cell).</summary>
        public event EventHandler<Vector>? NudgeRequested;

        /// <summary>Marquee released: the elements inside (in document order) and whether to add to the current selection (Ctrl).</summary>
        public event EventHandler<CuiSelectionRequestEventArgs>? SelectionRequested;

        /// <summary>Ctrl+click an element: add it to the selection, or deselect it if already selected.</summary>
        public event EventHandler<CuiElement>? SelectionToggleRequested;

        /// <summary>Arrow keys in flow layout: move the selected elements; see <see cref="CuiFlowMove"/>.</summary>
        public event EventHandler<CuiFlowMove>? FlowMoveRequested;

        /// <summary>Tab selects the next (+1), Shift+Tab the previous (-1).</summary>
        public event EventHandler<int>? SelectNextRequested;

        // Marquee: box selection. Click: pressed on one of a multi-selection; only selects it if released without dragging (dragging keeps the multi-selection and drags them together).
        private enum DragKind { None, Move, Resize, Marquee, Click }

        // The padding outside the window must also be pressable: the transparent background extends this far on every side (pixels).
        private const double HitMargin = 4000;

        // Which handle a resize drags: bit 1 left, 2 top, 4 right, 8 bottom.
        private const int HandleLeft = 1, HandleTop = 2, HandleRight = 4, HandleBottom = 8;
        private const double HandleSize = 6;

        private DragKind _dragKind;
        private bool _dragStarted;
        private int _dragHandle;
        private Point _dragStartMouse;
        private CuiElement? _dragTarget;

        // Marquee: current mouse position, whether to add to the current selection (Ctrl), and the block pressed in when in a flow canvas or panel (the marquee does not select that block itself).
        private Point _marqueeEnd;
        private bool _marqueeAdditive;
        private CuiElement? _marqueeContainer;

        // Pending action recorded on press, applied only if released without dragging: in a canvas Ctrl+press adds or deselects; pressing on one of a multi-selection selects only it.
        private CuiElement? _pendingToggle;
        private CuiElement? _pendingCollapse;

        private static readonly SolidColorBrush MarqueeFill = Frozen(new SolidColorBrush(Color.FromArgb(40, 30, 144, 255)));
        private static readonly Pen MarqueePen = Frozen(new Pen(Brushes.DodgerBlue, 1));

        private static T Frozen<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }

        // The canvas when the target is placed directly in a canvas; null for a canvas or panel in flow layout (resize only).
        private CuiElement? _dragCanvas;

        // Origin of the coordinate system (top-left of the canvas content area, as a preview position) and the usable size; a canvas or panel in flow layout uses its own top-left as origin.
        private Point _frameOrigin;
        private Size _frameSize;

        // Area at drag start: when moving, the bounding box of all elements dragged together; when resizing, the target itself.
        private Rect _dragStartRect;

        // Elements moved together (the whole group when grouped; only the target when not grouped or with Ctrl held) and their areas in the canvas at drag start.
        private readonly List<(CuiElement Element, Rect Start)> _dragGroup = new List<(CuiElement Element, Rect Start)>();
        private readonly List<double> _guideXs = new List<double>();
        private readonly List<double> _guideYs = new List<double>();
        private double? _guideX, _guideY;

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            if (PointerDown(e.GetPosition(this), Keyboard.Modifiers))
                e.Handled = true;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            // While dragging or box-selecting, only moves with the left button held count: when the mouse is captured, WPF sends one extra move at the cursor's position, and it is not a drag without the left button.
            if (_dragKind != DragKind.None && e.LeftButton != MouseButtonState.Pressed)
                return;
            PointerMove(e.GetPosition(this), Keyboard.Modifiers);
        }

        /// <summary>The mouse reached <paramref name="pos"/> (preview coordinates) during a drag: move or resize. The drag starts only past 3 pixels.</summary>
        private void DragTo(Point pos, bool snap)
        {
            CuiElement? target = _dragTarget;
            if (target == null)
                return;

            Vector delta = pos - _dragStartMouse;
            if (!_dragStarted)
            {
                if (Math.Abs(delta.X) < 3 && Math.Abs(delta.Y) < 3)
                    return;
                _dragStarted = true;
                EditStarting?.Invoke(this, EventArgs.Empty);
                // Ctrl+press then drag: once dragging, select only the dragged element; dragging from within a multi-selection keeps the multi-selection.
                if (_pendingToggle is CuiElement toggled)
                {
                    OnElementSelected?.Invoke(this, toggled);
                    _pendingToggle = null;
                }
                _pendingCollapse = null;
            }

            Rect rect = _dragKind == DragKind.Move ? MovedRect(target, delta, snap) : ResizedRect(delta, snap);
            if (_dragCanvas != null && _dragKind == DragKind.Move)
            {
                // Dragging the bounding box of a whole group: every member moves by the same amount.
                Vector moved = rect.TopLeft - _dragStartRect.TopLeft;
                foreach ((CuiElement member, Rect start) in _dragGroup)
                    CuiCanvasGeometry.Apply(member, Rect.Offset(start, moved), _frameSize, resize: false);
            }
            else if (_dragCanvas != null)
            {
                CuiCanvasGeometry.Apply(target, rect, _frameSize, resize: true);
            }
            else
            {
                target.Width = Math.Round(Math.Max(CuiCanvasGeometry.MinSize, rect.Width));
                target.Height = Math.Round(Math.Max(CuiCanvasGeometry.MinSize, rect.Height));
            }

            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            PointerUp(e.GetPosition(this), Keyboard.Modifiers);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            EndDrag(null);   // mouse captured elsewhere: marquee canceled
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (KeyPress(CradleKeys.Of(e), Keyboard.Modifiers))
                e.Handled = true;
        }

        /// <summary>
        /// Left button down (preview coordinates). Returns true when handled. Tests call this directly, bypassing mouse events.
        /// </summary>
        internal bool PointerDown(Point pos, ModifierKeys modifiers)
        {
            if (Element == null)
                return false;

            bool ctrl = (modifiers & ModifierKeys.Control) != 0;
            var layout = CurrentLayout();
            _pendingToggle = _pendingCollapse = null;

            if (SelectedElement != null && HandleAt(SelectedElement, layout, pos) is int handle && handle != 0)
            {
                BeginDrag(SelectedElement, DragKind.Resize, handle, pos, layout);
                return true;
            }

            CuiElement root = Element;
            CuiElement? hit = HitTestElement(root, pos, 0, 0, root.Width);
            if (hit == root)
                hit = null;
            if (hit == null)
            {
                // Empty area: without Ctrl, select the window first (clearing the selection); dragging is a marquee.
                if (!ctrl)
                    OnElementSelected?.Invoke(this, root);
                BeginMarquee(pos, additive: ctrl, container: null);
                return true;
            }

            bool inCanvas = CuiCanvasGeometry.CanvasOf(root, hit) != null;
            if (ctrl)
            {
                // Ctrl+click: add or deselect. In a canvas, Ctrl+drag still drags only this one; it counts as a click only without dragging. In a flow canvas or panel, Ctrl+drag is an additive marquee.
                if (inCanvas)
                {
                    _pendingToggle = hit;
                    BeginDrag(hit, DragKind.Move, 0, pos, layout, single: true);
                }
                else if (CuiElement.IsRegionBegin(hit.ElementType))
                {
                    _pendingToggle = hit;
                    BeginMarquee(pos, additive: true, container: hit);
                }
                else
                {
                    SelectionToggleRequested?.Invoke(this, hit);
                }
                return true;
            }

            // Clicking one that is already selected (with others also selected): keep the selection for now, drag them together; if released without dragging, select only it.
            bool othersSelected = hit.IsSelected && root.Children.Any(c => c != hit && c.IsSelected);
            if (othersSelected)
                _pendingCollapse = hit;
            else
                OnElementSelected?.Invoke(this, hit);

            if (inCanvas)
                BeginDrag(hit, DragKind.Move, 0, pos, layout);
            else if (CuiElement.IsRegionBegin(hit.ElementType))
                BeginMarquee(pos, additive: false, container: hit);   // canvas or panel in flow layout: dragging inside is a marquee, which excludes the block itself
            else if (_pendingCollapse != null)
                BeginClick(pos);
            return true;
        }

        /// <summary>Mouse move (preview coordinates). Without a button held, only updates the cursor; continues a drag or marquee.</summary>
        internal void PointerMove(Point pos, ModifierKeys modifiers)
        {
            if (_dragKind == DragKind.None)
            {
                UpdateCursor(pos);
                return;
            }

            if (_dragKind == DragKind.Marquee || _dragKind == DragKind.Click)
            {
                // It starts only past 3 pixels; a release before that is a click.
                if (!_dragStarted && Math.Abs(pos.X - _dragStartMouse.X) < 3 && Math.Abs(pos.Y - _dragStartMouse.Y) < 3)
                    return;
                _dragStarted = true;
                _marqueeEnd = pos;
                if (_dragKind == DragKind.Marquee)
                    InvalidateVisual();
                return;
            }

            // Holding Alt disables snapping (neither grid nor guide lines).
            DragTo(pos, snap: (modifiers & ModifierKeys.Alt) == 0);
        }

        /// <summary>Left button up (preview coordinates). Without dragging it is a click: Ctrl+click adds or deselects; clicking one of a multi-selection selects only it.</summary>
        internal void PointerUp(Point pos, ModifierKeys modifiers)
        {
            bool started = _dragStarted;
            CuiElement? toggle = _pendingToggle, collapse = _pendingCollapse;
            _pendingToggle = _pendingCollapse = null;
            EndDrag(pos);
            if (started)
                return;
            if (toggle != null)
                SelectionToggleRequested?.Invoke(this, toggle);
            else if (collapse != null)
                OnElementSelected?.Invoke(this, collapse);
        }

        /// <summary>Keyboard (while the preview has focus). Returns true when handled. Tests call this directly.</summary>
        internal bool KeyPress(Key key, ModifierKeys modifiers)
        {
            if (Element == null)
                return false;

            if (key == Key.Escape)
            {
                if (_dragKind == DragKind.Marquee)
                {
                    EndDrag(null);   // cancel marquee
                    return true;
                }
                if (_dragKind != DragKind.None)
                    return false;
                OnElementSelected?.Invoke(this, Element);   // selecting the window = clearing the selection
                return true;
            }

            if (key == Key.Tab && (modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) == 0)
            {
                SelectNextRequested?.Invoke(this, (modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
                return true;
            }

            if (key != Key.Left && key != Key.Right && key != Key.Up && key != Key.Down)
                return false;
            CuiElement? selected = SelectedElement;
            if (selected == null || selected == Element)
                return false;

            if (CuiCanvasGeometry.CanvasOf(Element, selected) != null)
            {
                double step = (modifiers & ModifierKeys.Shift) != 0 ? CuiCanvasGeometry.Grid : 1;
                NudgeRequested?.Invoke(this, key switch
                {
                    Key.Left => new Vector(-step, 0),
                    Key.Right => new Vector(step, 0),
                    Key.Up => new Vector(0, -step),
                    _ => new Vector(0, step),
                });
                return true;
            }

            FlowMoveRequested?.Invoke(this, key switch
            {
                Key.Left => CuiFlowMove.Earlier,
                Key.Right => CuiFlowMove.Later,
                Key.Up => CuiFlowMove.LineUp,
                _ => CuiFlowMove.LineDown,
            });
            return true;
        }

        /// <summary>Where an element is drawn in the preview (preview coordinates, origin at the window's top-left); null when it has no position. Used by tests.</summary>
        internal Rect? LayoutRectOf(CuiElement element)
            => Element != null && CurrentLayout().TryGetValue(element, out var place) ? new Rect(place.Position, place.Size) : (Rect?)null;

        // Start a marquee: not drawn and selects nothing on release until past 3 pixels.
        private void BeginMarquee(Point pos, bool additive, CuiElement? container)
        {
            _dragKind = DragKind.Marquee;
            _dragStarted = false;
            _dragStartMouse = pos;
            _marqueeEnd = pos;
            _marqueeAdditive = additive;
            _marqueeContainer = container;
            _dragTarget = null;
            _dragCanvas = null;
            _dragGroup.Clear();
            CaptureMouse();
        }

        // Pressed on one of a multi-selection in flow layout: cannot drag, just wait for release (nothing happens even past 3 pixels).
        private void BeginClick(Point pos)
        {
            _dragKind = DragKind.Click;
            _dragStarted = false;
            _dragStartMouse = pos;
            _dragTarget = null;
            _dragCanvas = null;
            _dragGroup.Clear();
            CaptureMouse();
        }

        // Elements inside the marquee area (preview coordinates), in document order. Skips end markers, row styles, the flow canvas or panel where the marquee started, and those with zero width or height (not clickable, not boxed either).
        private List<CuiElement> ElementsIn(Rect area)
        {
            var layout = CurrentLayout();
            var result = new List<CuiElement>();
            foreach (CuiElement element in Element.Children)
            {
                if (element == _marqueeContainer || !layout.TryGetValue(element, out var place))
                    continue;
                if (CuiElement.IsRegionEnd(element.ElementType) || element.ElementType == CuiElementType.ListEnd || CuiElement.IsMarker(element.ElementType))
                    continue;
                var rect = new Rect(place.Position, place.Size);
                if (rect.Width > 0 && rect.Height > 0 && rect.IntersectsWith(area))
                    result.Add(element);
            }
            return result;
        }

        private Dictionary<CuiElement, (Point Position, Size Size)> CurrentLayout()
            => CalculateChildPositions(Element, ContentFrame(Element).X, ContentFrame(Element).Y, ContentFrame(Element).Width);

        private void BeginDrag(CuiElement target, DragKind kind, int handle, Point mouse, Dictionary<CuiElement, (Point Position, Size Size)> layout, bool single = false)
        {
            _dragGroup.Clear();
            _dragCanvas = CuiCanvasGeometry.CanvasOf(Element, target);
            if (_dragCanvas != null)
            {
                // Window with positioned layout: the canvas is the window content area; the window is drawn at (0, 0) in the preview.
                if (_dragCanvas.ElementType == CuiElementType.Window)
                    _frameOrigin = CuiCanvasGeometry.WindowContent(_dragCanvas).TopLeft;
                else if (layout.TryGetValue(_dragCanvas, out var canvasPlace))
                    _frameOrigin = canvasPlace.Position;
                else
                    return;
                _frameSize = CuiCanvasGeometry.InnerSize(_dragCanvas);
                // Dragging selected elements (without Ctrl): all selected elements in the same canvas move together, along with their groups.
                List<CuiElement> members = new List<CuiElement> { target };
                if (kind == DragKind.Move && !single)
                {
                    List<CuiElement> selectedHere = CuiCanvasGeometry.DirectChildren(Element, _dragCanvas).Where(c => c.IsSelected).ToList();
                    if (target.IsSelected && selectedHere.Count > 1)
                    {
                        members = new List<CuiElement>();
                        foreach (CuiElement picked in selectedHere)
                        {
                            foreach (CuiElement m in CuiCanvasGeometry.GroupOf(Element, picked))
                            {
                                if (!members.Contains(m))
                                    members.Add(m);
                            }
                        }
                    }
                    else
                    {
                        members = CuiCanvasGeometry.GroupOf(Element, target);
                    }
                }
                _dragStartRect = Rect.Empty;
                foreach (CuiElement member in members)
                {
                    Rect start = CuiCanvasGeometry.RectIn(member, _frameSize);
                    _dragGroup.Add((member, start));
                    _dragStartRect.Union(start);
                }
            }
            else
            {
                // Canvas or panel in flow layout: its position comes from the flow, so it can only be resized.
                if (kind != DragKind.Resize || !layout.TryGetValue(target, out var place))
                    return;
                _frameOrigin = place.Position;
                _frameSize = new Size(double.PositiveInfinity, double.PositiveInfinity);
                _dragStartRect = new Rect(0, 0, Math.Max(1, target.Width), Math.Max(1, target.Height));
            }

            _dragKind = kind;
            _dragHandle = handle;
            _dragTarget = target;
            _dragStartMouse = mouse;
            _dragStarted = false;
            CollectGuides();
            CaptureMouse();
        }

        // marqueeEnd: mouse position when the marquee is released; when the mouse is captured elsewhere (null), the marquee is canceled. Pending Ctrl clicks and multi-selection clicks are also cleared here and no longer apply after release.
        private void EndDrag(Point? marqueeEnd)
        {
            _pendingToggle = _pendingCollapse = null;
            if (_dragKind == DragKind.None)
                return;

            DragKind kind = _dragKind;
            bool started = _dragStarted;
            _dragKind = DragKind.None;
            _dragStarted = false;
            _guideX = _guideY = null;
            if (IsMouseCaptured)
                ReleaseMouseCapture();
            if (kind == DragKind.Marquee)
            {
                if (started && marqueeEnd is Point end)
                    SelectionRequested?.Invoke(this, new CuiSelectionRequestEventArgs(ElementsIn(new Rect(_dragStartMouse, end)), _marqueeAdditive));
                _marqueeContainer = null;
            }
            else if (started && kind != DragKind.Click)
            {
                EditCompleted?.Invoke(this, EventArgs.Empty);
            }
            InvalidateVisual();
        }

        // Guide line candidates: left, center and right, and top, middle and bottom of other elements in the same canvas, plus the canvas's own edges and center lines.
        private void CollectGuides()
        {
            _guideXs.Clear();
            _guideYs.Clear();
            if (_dragCanvas == null)
                return;

            _guideXs.AddRange(new[] { 0, _frameSize.Width / 2, _frameSize.Width });
            _guideYs.AddRange(new[] { 0, _frameSize.Height / 2, _frameSize.Height });
            foreach (var child in CuiCanvasGeometry.DirectChildren(Element, _dragCanvas))
            {
                if (child == _dragTarget || _dragGroup.Exists(m => m.Element == child))
                    continue;

                Rect r = CuiCanvasGeometry.RectIn(child, _frameSize);
                _guideXs.AddRange(new[] { r.Left, r.Left + r.Width / 2, r.Right });
                _guideYs.AddRange(new[] { r.Top, r.Top + r.Height / 2, r.Bottom });
            }
        }

        // Among the moving lines, the one nearest a guide line and within snapping distance; returns how far to move, or null when none.
        private static double? SnapToGuides(IEnumerable<double> moving, List<double> guides, out double? guide)
        {
            guide = null;
            double best = double.MaxValue;
            foreach (double m in moving)
            {
                foreach (double g in guides)
                {
                    double d = g - m;
                    if (Math.Abs(d) <= CuiCanvasGeometry.GuideSnap && Math.Abs(d) < Math.Abs(best))
                    {
                        best = d;
                        guide = g;
                    }
                }
            }

            return guide.HasValue ? best : (double?)null;
        }

        private Rect MovedRect(CuiElement target, Vector delta, bool snap)
        {
            var rect = new Rect(_dragStartRect.X + delta.X, _dragStartRect.Y + delta.Y, _dragStartRect.Width, _dragStartRect.Height);
            _guideX = _guideY = null;
            if (!snap)
                return rect;

            double? dx = SnapToGuides(new[] { rect.Left, rect.Left + rect.Width / 2, rect.Right }, _guideXs, out _guideX);
            double? dy = SnapToGuides(new[] { rect.Top, rect.Top + rect.Height / 2, rect.Bottom }, _guideYs, out _guideY);
            if (dx.HasValue)
                rect.X += dx.Value;
            if (dy.HasValue)
                rect.Y += dy.Value;

            // Directions not caught by a guide line snap to the grid: what snaps is the anchor offset (X, Y), so elements stuck to the right or bottom edge are also a whole number of cells away.
            if (!dx.HasValue || !dy.HasValue)
            {
                Point offset = CuiCanvasGeometry.OffsetFor(target.Anchor, rect, _frameSize);
                double ox = dx.HasValue ? offset.X : CuiCanvasGeometry.SnapToGrid(offset.X);
                double oy = dy.HasValue ? offset.Y : CuiCanvasGeometry.SnapToGrid(offset.Y);
                Point at = CuiNavigationPlanner.TopLeft(target.Anchor, ox, oy, rect.Width, rect.Height, _frameSize.Width, _frameSize.Height);
                rect = new Rect(at, rect.Size);
            }

            return rect;
        }

        private Rect ResizedRect(Vector delta, bool snap)
        {
            double left = _dragStartRect.Left, top = _dragStartRect.Top, right = _dragStartRect.Right, bottom = _dragStartRect.Bottom;
            _guideX = _guideY = null;
            double SnapEdge(double edge, List<double> guides, ref double? guideHit)
            {
                if (!snap)
                    return edge;
                double? d = SnapToGuides(new[] { edge }, guides, out double? g);
                if (d.HasValue)
                {
                    guideHit = g;
                    return edge + d.Value;
                }

                return CuiCanvasGeometry.SnapToGrid(edge);
            }

            if ((_dragHandle & HandleLeft) != 0)
                left = SnapEdge(left + delta.X, _guideXs, ref _guideX);
            if ((_dragHandle & HandleRight) != 0)
                right = SnapEdge(right + delta.X, _guideXs, ref _guideX);
            if ((_dragHandle & HandleTop) != 0)
                top = SnapEdge(top + delta.Y, _guideYs, ref _guideY);
            if ((_dragHandle & HandleBottom) != 0)
                bottom = SnapEdge(bottom + delta.Y, _guideYs, ref _guideY);

            double min = CuiCanvasGeometry.MinSize;
            if (right - left < min)
            {
                if ((_dragHandle & HandleLeft) != 0) left = right - min;
                else right = left + min;
            }

            if (bottom - top < min)
            {
                if ((_dragHandle & HandleTop) != 0) top = bottom - min;
                else bottom = top + min;
            }

            return new Rect(left, top, right - left, bottom - top);
        }

        // Handles a selected element can drag: resizable elements in a canvas, and canvases and panels in flow layout (only right and bottom; the top-left comes from the flow).
        private int HandleAt(CuiElement element, Dictionary<CuiElement, (Point Position, Size Size)> layout, Point pos)
        {
            foreach ((int handle, Point center) in Handles(element, layout))
            {
                if (Math.Abs(pos.X - center.X) <= HandleSize && Math.Abs(pos.Y - center.Y) <= HandleSize)
                    return handle;
            }

            return 0;
        }

        private IEnumerable<(int Handle, Point Center)> Handles(CuiElement element, Dictionary<CuiElement, (Point Position, Size Size)> layout)
        {
            if (element == null || Element == null || !CuiCanvasGeometry.CanResize(element) || !layout.TryGetValue(element, out var place))
                yield break;

            bool inCanvas = CuiCanvasGeometry.CanvasOf(Element, element) != null;
            if (!inCanvas && !CuiElement.IsRegionBegin(element.ElementType))
                yield break;

            // The width of a "fill to the right" element in a canvas is computed, so its left and right cannot be dragged.
            bool horizontal = !(element.FullWidth && (element.ElementType == CuiElementType.Text || element.ElementType == CuiElementType.Button));
            var r = new Rect(place.Position, place.Size);
            double cx = r.Left + r.Width / 2, cy = r.Top + r.Height / 2;
            if (inCanvas)
            {
                if (horizontal)
                {
                    yield return (HandleLeft | HandleTop, r.TopLeft);
                    yield return (HandleRight | HandleTop, r.TopRight);
                    yield return (HandleLeft | HandleBottom, r.BottomLeft);
                    yield return (HandleLeft, new Point(r.Left, cy));
                    yield return (HandleRight, new Point(r.Right, cy));
                }

                yield return (HandleTop, new Point(cx, r.Top));
            }

            if (horizontal)
            {
                yield return (HandleRight | HandleBottom, r.BottomRight);
                yield return (HandleRight, new Point(r.Right, cy));
            }

            yield return (HandleBottom, new Point(cx, r.Bottom));
        }

        private void UpdateCursor(Point pos)
        {
            if (Element == null)
                return;

            var layout = CurrentLayout();
            int handle = SelectedElement != null ? HandleAt(SelectedElement, layout, pos) : 0;
            Cursor = handle switch
            {
                HandleLeft | HandleTop or HandleRight | HandleBottom => Cursors.SizeNWSE,
                HandleRight | HandleTop or HandleLeft | HandleBottom => Cursors.SizeNESW,
                HandleLeft or HandleRight => Cursors.SizeWE,
                HandleTop or HandleBottom => Cursors.SizeNS,
                _ => null,
            };
        }

        // While dragging: the canvas grid (every 8 pixels) and the guide lines snapped to; resize handles of the selected element.
        private void RenderCanvasOverlay(DrawingContext dc)
        {
            // While box-selecting: a translucent blue box, no snapping and no grid.
            if (_dragKind == DragKind.Marquee && _dragStarted)
                dc.DrawRectangle(MarqueeFill, MarqueePen, new Rect(_dragStartMouse, _marqueeEnd));

            if (_dragKind != DragKind.None && _dragStarted && _dragCanvas != null)
            {
                var frame = new Rect(_frameOrigin, _frameSize);
                var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(28, 255, 255, 255)), 1);
                gridPen.Freeze();
                for (double x = CuiCanvasGeometry.Grid; x < frame.Width; x += CuiCanvasGeometry.Grid)
                    dc.DrawLine(gridPen, new Point(frame.Left + x, frame.Top), new Point(frame.Left + x, frame.Bottom));
                for (double y = CuiCanvasGeometry.Grid; y < frame.Height; y += CuiCanvasGeometry.Grid)
                    dc.DrawLine(gridPen, new Point(frame.Left, frame.Top + y), new Point(frame.Right, frame.Top + y));

                var guidePen = new Pen(Brushes.Magenta, 1);
                if (_guideX is double gx)
                    dc.DrawLine(guidePen, new Point(frame.Left + gx, frame.Top), new Point(frame.Left + gx, frame.Bottom));
                if (_guideY is double gy)
                    dc.DrawLine(guidePen, new Point(frame.Left, frame.Top + gy), new Point(frame.Right, frame.Top + gy));
            }

            if (SelectedElement == null || Element == null)
                return;

            var layout = CurrentLayout();

            // When the selected element forms a group with its neighbors, a dashed frame surrounds the group: dragging it moves the whole group (Ctrl drags only it).
            List<CuiElement> group = CuiCanvasGeometry.GroupOf(Element, SelectedElement);
            if (group.Count > 1)
            {
                Rect bounds = Rect.Empty;
                foreach (CuiElement member in group)
                {
                    if (layout.TryGetValue(member, out var place))
                        bounds.Union(new Rect(place.Position, place.Size));
                }

                if (!bounds.IsEmpty)
                {
                    bounds.Inflate(3, 3);
                    var groupPen = new Pen(Brushes.DodgerBlue, 1) { DashStyle = DashStyles.Dash };
                    groupPen.Freeze();
                    dc.DrawRectangle(null, groupPen, bounds);
                }
            }

            foreach ((_, Point center) in Handles(SelectedElement, layout))
            {
                var box = new Rect(center.X - HandleSize / 2, center.Y - HandleSize / 2, HandleSize, HandleSize);
                dc.DrawRectangle(Brushes.White, new Pen(Brushes.DodgerBlue, 1), box);
            }
        }

        private CuiElement HitTestElement(CuiElement elem, Point pos, double x, double y, double windowWidth, Size? knownSize = null)
        {
            if (elem == null) return null;
            var (effWidth, effHeight) = ResolveSize(elem, windowWidth, knownSize);
            var rect = new Rect(x, y, effWidth, effHeight);

            // Elements in the window may be drawn outside it (positioned outside, flow content taller than the window): look for an element first, whether or not the click is inside the window.
            if (elem.ElementType == CuiElementType.Window)
            {
                var frame = ContentFrame(elem);
                var childInfo = CalculateChildPositions(elem, x + frame.X, y + frame.Y, frame.Width);
                for (int i = elem.Children.Count - 1; i >= 0; i--)
                {
                    var child = elem.Children[i];
                    if (!childInfo.TryGetValue(child, out var info)) continue;
                    var hit = HitTestElement(child, pos, info.Position.X, info.Position.Y, elem.Width, info.Size);
                    if (hit != null) return hit;
                }
            }
            return rect.Contains(pos) ? elem : null;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            if (Element == null) return new Size(0, 0);
            return new Size(Element.Width, Element.Height);
        }
    }
}
