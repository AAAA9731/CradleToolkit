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

namespace CradleToolkit.Cui.CuiVisualEditor
{
    public class CuiPreviewRenderer : FrameworkElement
    {
        /// <summary>窗口内容区：排版从哪开始、一行多宽（相对窗口左上角），见 <see cref="CuiCanvasGeometry.WindowContent"/>。</summary>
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

        // 正在编辑的 .cui 的路径（绑定 ViewModel.FilePath）：按它找项目里的 .clang 和图片资源，&&key 预览成文案。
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

        // FileSystemWatcher 的回调跑在线程池线程上，不能直接碰 WPF 对象。
        private void Catalog_Changed(object sender, EventArgs e)
            => Dispatcher.BeginInvoke(new Action(InvalidateVisual));

        /// <summary>
        /// 预览用取值：<c>&amp;&amp;key</c> 去项目里的 <c>.clang</c> 查，查到显示文案，查不到原样显示 <c>&amp;&amp;key</c>，键名写错一眼能看出来；
        /// 其余原样显示。判定和 <c>CSharpTextEmitter</c> 共用 <see cref="LocalizedString"/>；游戏里还会先查原版文本表，预览只查 .clang。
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
            // 点一下预览就拿到键盘焦点：画布里选中的元素用方向键微调。不接输入法，避免候选框吞方向键。
            Focusable = true;
            InputMethod.SetIsInputMethodEnabled(this, false);
            FocusVisualStyle = null;
            // 目录是按项目缓存的静态实例：只在显示着的时候订阅，关掉的编辑器不会被它一直引用着。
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
            // 透明底：窗口外面的留白也能按下（框选、拿焦点）。左边的行把手、右边的行样式点在它上面，照旧先收到鼠标。
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(-HitMargin, -HitMargin, Element.Width + HitMargin * 2, Element.Height + HitMargin * 2));
            RenderElement(dc, Element, 0, 0, Element.Width);
            RenderCanvasOverlay(dc);
            // 拖动中不报：外面跟着改留白会让预览整体挪动，鼠标底下的元素跟着跑。松手后重画时再报。
            if (_dragKind == DragKind.None)
                ReportExtent();
        }

        /// <summary>
        /// 预览画出来的东西占的范围变了（窗口，加上画到窗口外面的元素：按位置放到外面的、比窗口高的流式内容、列表区的示例项）。
        /// 外面据此加大四周的留白，滚动条能滚到它们，左边、上边超出去的也看得见。坐标相对窗口左上角。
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
            // 在绘制里直接改外面的布局不行，排到后面做。
            Dispatcher.BeginInvoke(new Action(() => ExtentChanged?.Invoke(this, extent)));
        }

        // knownSize：排版（CuiLineLayout）算好的尺寸，横线的宽度取决于排在哪一行，这里算不出来；没有时按 windowWidth 估算。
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
                // ButtonMulti 的格子画 Titles（按本地化显示）；Checks/Radio 画 Keys（不本地化），会本地化的 Descs 预览里不画。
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
                // 本地化在调用处做（Display），RenderLabeledBox 原样画：Image、Custom 传的不是键。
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
                    // 结尾标记在预览里不占地方，范围由开头那个框画出来。
                    break;
                case CuiElementType.SearchBar:
                    RenderSearchBar(dc, elem, rect, isSelected);
                    break;
                case CuiElementType.Custom:
                {
                    // 内容由模组的 ICuiCustomControl 画，编辑器不加载模组程序集：只画占位框，标出选的类型（没选时写名字）。
                    string label = string.IsNullOrEmpty(elem.BackendType)
                        ? "⚙ " + elem.Name
                        : "⚙ " + ShortReference(elem.BackendType);
                    RenderLabeledBox(dc, elem, rect, isSelected, Brushes.DarkSlateGray, Brushes.White, label);
                    break;
                }
            }
        }

        // 绘制和命中测试共用，点到的范围和画出来的一样：有排版算好的尺寸就用，没有时估算。
        private static (double Width, double Height) ResolveSize(CuiElement elem, double windowWidth, Size? knownSize)
            => knownSize.HasValue
                ? (knownSize.Value.Width, knownSize.Value.Height)
                : CuiLineLayout.GetEffectiveSize(elem, windowWidth);

        // WPF 的描边一半在轮廓外：rect 先往里收半个线宽，看到的方框和 Width、Height 一样大（选中时 2px 描边不收会宽出 2px）。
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
            // 原版窗口没有标题栏；内容区顶上的留白是原版的 margin_in_tb（见 CuiCanvasGeometry.WindowContent）。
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

        // normal（默认）皮肤照原版 XX.ButtonSkinNormal.Fine()：两层圆角矩形（右下偏移的阴影层、左上偏移的正面层），
        // 圆角半径是高的一半（胶囊形），正面层文字左边有个小菱形图标。原版颜色随悬停、按下、选中、锁定变化，这里只画未交互的样子；
        // 底色（base_color）用游戏截图里的米白色近似。
        private static readonly Color PillShadowColor = Color.FromArgb(0xDD, 0x89, 0x91, 0xB8);
        private static readonly Color PillFrontColor = Color.FromArgb(0xFF, 0xF5, 0xEF, 0xDD);
        private static readonly Color PillTextColor = Color.FromArgb(0xFF, 0x41, 0x44, 0x5C);

        private static readonly Color RowTextColor = Color.FromArgb(0xFF, 0x41, 0x44, 0x5C);
        private static readonly Color DarkFillColor = Color.FromArgb(0xE0, 0x24, 0x26, 0x33);
        private static readonly Color DarkTextColor = Color.FromArgb(0xFF, 0xEE, 0xEA, 0xDD);

        // 按皮肤分开画：原版各皮肤类（ButtonSkinNelUi、ButtonSkinNelTab、ButtonSkinCheckBoxNel……）的近似，
        // 让排版时一眼看出是行、页签还是勾选框；精确外观以游戏里为准。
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

        // ColorCell 照原版 XX.ButtonSkinColorCell.Fine()：白色边框方块，里面内缩 4px 是颜色块，没有花纹和圆角。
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

        // DefColor 是 "RRGGBBAA" 十六进制字符串（对应 DsnDataColorCell.def : Color32），不是 WPF 惯用的
        // AARRGGBB。解析和生成器共用 CuiColor.TryParse，预览色与生成的颜色一致。
        private static Color ParseRgbaHex(string hex, Color fallback)
            => CuiColor.TryParse(hex, out CuiColor c) ? Color.FromArgb(c.A, c.R, c.G, c.B) : fallback;

        // Color 是 RRGGBBAA（默认 FFFFFFFF，白色）。Size 对应原版 DsnDataP.size，0 是用皮肤的默认字号，预览拿不到那个值，按 12 画。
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

        // 搜索栏：同运行时 CuiSearchBar 的排法，左边标签 58、右边说明 132，中间是输入框。
        private void RenderSearchBar(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected)
        {
            dc.DrawRectangle(Brushes.Transparent, isSelected ? new Pen(Brushes.Cyan, 1) : null, rect);
            var textBrush = new SolidColorBrush(RowTextColor);
            DrawTextAligned(dc, "Search", new Rect(rect.X, rect.Y, 54, rect.Height), textBrush, 12, CuiTextAlign.Right);
            double fieldWidth = elem.Width > 0 ? elem.Width : Math.Max(120, rect.Width - 58 - 132 - 12);
            var field = new Rect(rect.X + 64, rect.Y + 1, Math.Max(0, Math.Min(fieldWidth, rect.Width - 64)), Math.Max(0, rect.Height - 2));
            dc.DrawRoundedRectangle(Brushes.White, new Pen(Brushes.DimGray, 1), field, 2, 2);
            string query = elem.GetBindingBody("Text");
            if (query.Length != 0)
                DrawTextAligned(dc, "{" + query + "}", new Rect(field.X + 4, field.Y, Math.Max(0, field.Width - 8), field.Height), Brushes.Gray, 10, CuiTextAlign.Left);
            string status = elem.GetBindingBody("Status");
            string hint = status.Length != 0 ? "{" + status + "}" : string.IsNullOrEmpty(elem.Label) ? "type to filter" : Display(elem.Label);
            DrawTextAligned(dc, hint, new Rect(field.Right + 6, rect.Y, Math.Max(0, rect.Right - field.Right - 6), rect.Height),
                new SolidColorBrush(Color.FromArgb(0xFF, 0x8A, 0x8A, 0x8A)), 10, CuiTextAlign.Left);
        }

        // 列表区的开头和结尾：一条虚线加说明，开头标出绑的是哪个集合；中间的元素运行时按集合逐项各建一遍。
        // 画布、流式面板：虚线框 + 左上角的名字。里面的元素由布局按坐标（画布）或按行（面板）放进来、画在框上面。
        private static void RenderRegion(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected)
        {
            bool canvas = elem.ElementType == CuiElementType.CanvasBegin;
            Brush border = isSelected ? Brushes.Cyan : canvas ? Brushes.SteelBlue : Brushes.SeaGreen;
            var fill = new SolidColorBrush(canvas ? Color.FromArgb(24, 70, 130, 180) : Color.FromArgb(24, 46, 139, 87));
            dc.DrawRectangle(fill, new Pen(border, isSelected ? 2 : 1) { DashStyle = DashStyles.Dash }, rect);
            string label = (canvas ? "\u25A6 Canvas " : "\u2630 Panel ") + elem.Name + (elem.Scroll ? " (scroll)" : "");
            var ft = new FormattedText(label, System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 9, border, 1.0);
            dc.DrawText(ft, new Point(rect.X + 3, rect.Y + 2));
        }

        // 列表区的开头、结尾：运行时列表区不换行、不占位置，这里画成一个窄括号（开头"["、结尾"]"），开头上方标出绑的集合。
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
                string label = "\u00D7 " + (items.Length == 0 ? "(Items not bound)" : "{" + items + "}");
                var ft = new FormattedText(label, System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, new Typeface("Segoe UI"), 8, brush, 1.0);
                dc.DrawText(ft, new Point(rect.Left, rect.Top - ft.Height - 1));
            }
        }

        // rect 是 CuiLineLayout 算出来的尺寸（宽 = 横线独占那一行的可用宽度，高 = LineHeight + MarginBefore + MarginAfter），
        // 不用 elem.Width/Height（横线不用这两个值）。
        private static void RenderSeparator(DrawingContext dc, Rect rect, bool isSelected)
        {
            dc.DrawRectangle(Brushes.Transparent, isSelected ? new Pen(Brushes.Cyan, 1) { DashStyle = DashStyles.Dash } : null, rect);
            var lineY = rect.Y + rect.Height / 2;
            dc.DrawLine(new Pen(Brushes.Gray, 1), new Point(rect.X + 4, lineY), new Point(rect.X + rect.Width - 4, lineY));
        }

        // Input、Custom 和找不到图片的 Image 用的示意方块：填充加边框，中间一行字（没给时写名字），按类型换填充色。
        private static void RenderLabeledBox(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected, Brush fill, Brush textBrush, string label)
        {
            DrawBorderedRect(dc, fill, new Pen(isSelected ? Brushes.Cyan : Brushes.DimGray, isSelected ? 2 : 1), rect);
            var text = string.IsNullOrEmpty(label) ? elem.Name : label;
            DrawTextCentered(dc, text, rect, textBrush, 11);
        }

        /// <summary>
        /// Image：选了资源、磁盘上找得到图片时画出图片；否则画示意方块，标出选的资源（没选时写名字）。
        /// <para>
        /// 规则和运行时 <c>CradleLoader.UI.CuiImage.Assign</c> 一样，改的时候两边一起改：Uv 是 0..1（原点左下，Unity 纹理坐标），
        /// 先裁出源图的那一块，再等比缩放到 Width×Height 之内居中（原版 <c>FillImageBlock</c> 只有一个 <c>scale</c>，不能非等比拉伸），最后乘 <c>Scale</c>。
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

            // Scale > 1 时游戏里会超出占位框（只被窗口遮罩裁掉），这里同样不裁。
            dc.DrawImage(source, destRect);

            if (isSelected)
                DrawBorderedRect(dc, null, new Pen(Brushes.Cyan, 2), rect);
        }

        /// <summary>
        /// 按归一化 Uv 裁出源图的一块。Unity 纹理坐标原点在左下、WPF 位图原点在左上，所以纵向
        /// 要翻一次。整张图（默认的 0,0,1,1）不构造 <see cref="CroppedBitmap"/>，省一次拷贝。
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

        // 画布上的占位标签只放"类名.字段名"，命名空间前缀在这么小的方块里放不下也没信息量。
        private static string ShortReference(string reference)
        {
            string[] parts = reference.Split('.');
            return parts.Length <= 2 ? reference : parts[parts.Length - 2] + "." + parts[parts.Length - 1];
        }

        // ButtonMulti/Checks/Radio：外框是 CuiLineLayout.GetGridContainerSize 按原版 XX.Designer.reboundCarrForBtnMulti 算的 clms×rows 网格，
        // 这里按同一公式画出每一项。useScale：Checks/Radio 有整体 Scale，ButtonMulti 没有（原版 addButtonMultiT 不支持）。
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

        // NumCounter：外框是 CuiLineLayout.GetNumCounterEffectiveSize 按原版 BtnContainerNumCounter.initNumCounter 算的"每位宽 × 位数"，
        // 这里切成紧挨着的格子；位数和排版用同一个 GetNumCounterDigitCount，宽度才对得上。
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

        // Slider：外框是 CuiLineLayout.GetSliderEffectiveSize 算的"滑条 + 间距 + 数值框"总宽，分两段画（原版 addSliderCT 右边多一块数值框）。
        // skin 为 invisible 时原版把滑条收窄到 1px。
        private void RenderSlider(DrawingContext dc, CuiElement elem, Rect rect, bool isSelected)
        {
            bool invisible = string.Equals(elem.Skin, "invisible", StringComparison.Ordinal);
            double meterWidth = invisible ? 1 : elem.Width;
            var pen = new Pen(isSelected ? Brushes.Cyan : Brushes.DimGray, isSelected ? 2 : 1);

            var meterRect = new Rect(rect.X, rect.Y, meterWidth, rect.Height);
            dc.DrawRectangle(Brushes.SeaGreen, pen, meterRect);
            if (!invisible)
                DrawTextCentered(dc, Display(elem.PreviewText), meterRect, Brushes.PaleGreen, 11);

            // 数值框在游戏里是一行文字的高度（14 号字约 11.67 像素，实测），和滑条上边对齐。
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

                // 列表区的示例项：淡色、不画选中框，点不到（只看样子和后面元素的位置）。
                if (line.Ghosts.Count != 0)
                {
                    dc.PushOpacity(0.45);
                    foreach ((CuiElement ghost, Point at, Size size) in line.Ghosts)
                        RenderElement(dc, ghost, at.X, at.Y, windowWidth, size, ghost: true);
                    dc.Pop();
                }
            }
        }

        // 位置和尺寸一起返回：命中测试用排版当时算好的尺寸（同 RenderElement）。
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

        // Text 的 Align（原版 XX.ALIGN）：文字在 Text 自己的框里怎么排，和这一行在窗口里怎么摆（CuiLineAlign）无关。Auto 的规则没核实，按 Left 画。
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

        // 画布里的拖动、改尺寸、方向键微调。

        /// <summary>拖动或改尺寸开始（越过 3 像素）时触发：先存一步撤销。</summary>
        public event EventHandler? EditStarting;

        /// <summary>拖动或改尺寸结束时触发（只在真的动过时）。</summary>
        public event EventHandler? EditCompleted;

        /// <summary>画布里的方向键：选中的元素挪多少（像素，Shift 一次一格网格）。</summary>
        public event EventHandler<Vector>? NudgeRequested;

        /// <summary>框选松手：框到的元素（按文档顺序）和是否加进现有选择（Ctrl）。</summary>
        public event EventHandler<CuiSelectionRequestEventArgs>? SelectionRequested;

        /// <summary>Ctrl+点元素：加选，已选中的则取消选。</summary>
        public event EventHandler<CuiElement>? SelectionToggleRequested;

        /// <summary>流式里的方向键：挪选中的元素，见 <see cref="CuiFlowMove"/>。</summary>
        public event EventHandler<CuiFlowMove>? FlowMoveRequested;

        /// <summary>Tab 选下一个（+1），Shift+Tab 选上一个（-1）。</summary>
        public event EventHandler<int>? SelectNextRequested;

        // Marquee：框选。Click：按在多选里的一个上，没拖动就松手才只选它（拖动时保持多选、一起拖）。
        private enum DragKind { None, Move, Resize, Marquee, Click }

        // 窗口外面的留白也要能按到：透明底往四周多画这么远（像素）。
        private const double HitMargin = 4000;

        // 改尺寸拖的是哪个把手：位 1 左边、2 上边、4 右边、8 下边。
        private const int HandleLeft = 1, HandleTop = 2, HandleRight = 4, HandleBottom = 8;
        private const double HandleSize = 6;

        private DragKind _dragKind;
        private bool _dragStarted;
        private int _dragHandle;
        private Point _dragStartMouse;
        private CuiElement? _dragTarget;

        // 框选：鼠标现在的位置、是否加进现有选择（Ctrl）、在流式画布或面板里按下时的那一块（框选不选它自己）。
        private Point _marqueeEnd;
        private bool _marqueeAdditive;
        private CuiElement? _marqueeContainer;

        // 按下时记下的待定动作，没拖动就松手才生效：画布里 Ctrl+按下是加选或取消选，按在多选里的一个上是只选它。
        private CuiElement? _pendingToggle;
        private CuiElement? _pendingCollapse;

        private static readonly SolidColorBrush MarqueeFill = Frozen(new SolidColorBrush(Color.FromArgb(40, 30, 144, 255)));
        private static readonly Pen MarqueePen = Frozen(new Pen(Brushes.DodgerBlue, 1));

        private static T Frozen<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }

        // 目标直接放在画布里时是那块画布；流式里的画布、面板（只改尺寸）时为 null。
        private CuiElement? _dragCanvas;

        // 坐标系的原点（画布内容区左上角，在预览里的位置）和能放东西的大小；流式里的画布、面板以它自己的左上角为原点。
        private Point _frameOrigin;
        private Size _frameSize;

        // 拖动开始时的区域：挪动时是一起拖的所有元素的外框，改尺寸时是目标自己。
        private Rect _dragStartRect;

        // 一起挪的元素（成组时是整组，不成组或按住 Ctrl 时只有目标自己）和它们开始拖时在画布里占的区域。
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
            // 拖动、框选中只认按着左键的移动：抓住鼠标时 WPF 会按光标当时的位置补发一次移动，左键没按着的不算拖。
            if (_dragKind != DragKind.None && e.LeftButton != MouseButtonState.Pressed)
                return;
            PointerMove(e.GetPosition(this), Keyboard.Modifiers);
        }

        /// <summary>拖动中鼠标到了 <paramref name="pos"/>（预览坐标）：挪动或改尺寸。越过 3 像素才算开始拖。</summary>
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
                // Ctrl 点下去拖动：拖起来就只选被拖的这个；按在多选里拖动则保持多选。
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
                // 拖的是整组的外框：每个成员挪一样多。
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
            EndDrag(null);   // 鼠标被抢走：框选作废
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (KeyPress(CradleKeys.Of(e), Keyboard.Modifiers))
                e.Handled = true;
        }

        /// <summary>
        /// 左键按下（预览坐标）。返回 true = 处理了。测试程序直接调这个，不经过鼠标事件。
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
                // 空白处：不按 Ctrl 时先选窗口（清空选择），拖动就是框选。
                if (!ctrl)
                    OnElementSelected?.Invoke(this, root);
                BeginMarquee(pos, additive: ctrl, container: null);
                return true;
            }

            bool inCanvas = CuiCanvasGeometry.CanvasOf(root, hit) != null;
            if (ctrl)
            {
                // Ctrl+点：加选或取消选。画布里 Ctrl+拖动照旧只拖这一个，没拖动才算点。流式里的画布、面板按住 Ctrl 拖是加选框选。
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

            // 点一个已选中的（选中的不止它一个）：先不改选择，拖动时一起拖，没拖就松手再只选它。
            bool othersSelected = hit.IsSelected && root.Children.Any(c => c != hit && c.IsSelected);
            if (othersSelected)
                _pendingCollapse = hit;
            else
                OnElementSelected?.Invoke(this, hit);

            if (inCanvas)
                BeginDrag(hit, DragKind.Move, 0, pos, layout);
            else if (CuiElement.IsRegionBegin(hit.ElementType))
                BeginMarquee(pos, additive: false, container: hit);   // 流式里的画布、面板：里面拖动是框选，框到的不含它自己
            else if (_pendingCollapse != null)
                BeginClick(pos);
            return true;
        }

        /// <summary>鼠标移动（预览坐标）。没按着时只更新光标；拖动、框选中接着动。</summary>
        internal void PointerMove(Point pos, ModifierKeys modifiers)
        {
            if (_dragKind == DragKind.None)
            {
                UpdateCursor(pos);
                return;
            }

            if (_dragKind == DragKind.Marquee || _dragKind == DragKind.Click)
            {
                // 越过 3 像素才算开始；没越过的松手就是点。
                if (!_dragStarted && Math.Abs(pos.X - _dragStartMouse.X) < 3 && Math.Abs(pos.Y - _dragStartMouse.Y) < 3)
                    return;
                _dragStarted = true;
                _marqueeEnd = pos;
                if (_dragKind == DragKind.Marquee)
                    InvalidateVisual();
                return;
            }

            // 按住 Alt 时不吸附（网格和参考线都不吸）。
            DragTo(pos, snap: (modifiers & ModifierKeys.Alt) == 0);
        }

        /// <summary>鼠标左键松开（预览坐标）。没拖动就算点：Ctrl+点加选或取消选，按在多选里的一个上只选它。</summary>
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

        /// <summary>键盘（预览有焦点时）。返回 true = 处理了。测试程序直接调这个。</summary>
        internal bool KeyPress(Key key, ModifierKeys modifiers)
        {
            if (Element == null)
                return false;

            if (key == Key.Escape)
            {
                if (_dragKind == DragKind.Marquee)
                {
                    EndDrag(null);   // 取消框选
                    return true;
                }
                if (_dragKind != DragKind.None)
                    return false;
                OnElementSelected?.Invoke(this, Element);   // 选窗口 = 清空选择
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

        /// <summary>元素画在预览里的哪（预览坐标，窗口左上角是原点）；没排到位置时为 null。测试程序用。</summary>
        internal Rect? LayoutRectOf(CuiElement element)
            => Element != null && CurrentLayout().TryGetValue(element, out var place) ? new Rect(place.Position, place.Size) : (Rect?)null;

        // 开始框选：还没越过 3 像素时不画，松手也不选。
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

        // 流式里按在多选的一个上：不能拖，只等松手（越过 3 像素也什么都不做）。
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

        // 框选区域（预览坐标）里的元素，按文档顺序。跳过结尾标记、行样式、框选起点所在的流式画布或面板，以及宽或高为 0 的（点不到，框也不选）。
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
                // 按位置布局的窗口：画布就是窗口内容区；预览里窗口画在 (0, 0)。
                if (_dragCanvas.ElementType == CuiElementType.Window)
                    _frameOrigin = CuiCanvasGeometry.WindowContent(_dragCanvas).TopLeft;
                else if (layout.TryGetValue(_dragCanvas, out var canvasPlace))
                    _frameOrigin = canvasPlace.Position;
                else
                    return;
                _frameSize = CuiCanvasGeometry.InnerSize(_dragCanvas);
                // 拖的是选中的元素（没按 Ctrl）：同一块画布里选中的都一起动，各自的组也一起。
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
                // 流式里的画布、面板：位置由流式决定，只能改尺寸。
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

        // marqueeEnd：框选松手时鼠标的位置；鼠标被抢走（null）时框选作废。待定的 Ctrl 点、多选点击也在这里清掉，松手后不再生效。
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

        // 参考线候选：同一块画布里其它元素的左、中、右和上、中、下，再加画布本身的边和中线。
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

        // 移动的那几条线里离某条参考线最近、又在吸附距离内的，返回要挪多少；没有时为 null。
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

            // 没被参考线吸住的方向按网格吸：吸的是锚点偏移（X、Y），贴右边、下边的元素离边的距离也是整格。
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

        // 选中元素能拖的把手：画布里能改尺寸的元素，以及流式里的画布、面板（只有右边、下边能拉，左上由流式决定）。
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

            // 画布里"占满到右边"的元素宽度是算出来的，左右不能拉。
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

        // 拖动时：画布里的网格（每 8 像素）、吸附到的参考线；选中元素的改尺寸把手。
        private void RenderCanvasOverlay(DrawingContext dc)
        {
            // 框选中：蓝色半透明的框，不吸附，也不画网格。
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

            // 选中的元素和旁边的连成一组时，虚线框出整组：拖它时整组一起动（按住 Ctrl 只拖它）。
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

            // 窗口里的元素可能画在窗口外面（按位置放到了外面、流式内容比窗口高）：先找元素，点没点在窗口里都要找。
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
