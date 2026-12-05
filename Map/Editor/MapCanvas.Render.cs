using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Assets;
using CradleToolkit.Map.Rendering;

namespace CradleToolkit.Map.Editor;

/// <summary>画布绘制：地图、网格、标记点、选择和悬停框、笔刷预览、拖动形状。</summary>
public sealed partial class MapCanvas
{
    private static readonly Brush CanvasBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x2B, 0x2B, 0x2E)));
    private static readonly Brush GridBrush = Frozen(new SolidColorBrush(Color.FromArgb(0x59, 0x40, 0x40, 0x40)));
    private static readonly Brush FrameBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A)));
    private static readonly Brush SelectBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xC4, 0x00)));
    private static readonly Brush SelectFill = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xC4, 0x00)));
    private static readonly Brush HoverBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)));
    private static readonly Brush PreviewBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8)));
    private static readonly Brush LockedBrush = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x30, 0x30)));
    private static readonly Brush LockedFill = Frozen(new SolidColorBrush(Color.FromArgb(0x50, 0xFF, 0x30, 0x30)));
    private static readonly Brush RubberBrush = Frozen(new SolidColorBrush(Color.FromRgb(0x4D, 0xA3, 0xFF)));
    private static readonly Brush RubberFill = Frozen(new SolidColorBrush(Color.FromArgb(0x30, 0x4D, 0xA3, 0xFF)));

    protected override void OnRender(DrawingContext dc)
    {
        EnsureItems();
        dc.DrawRectangle(CanvasBrush, null, new Rect(0, 0, ActualWidth, ActualHeight));

        MapEditSession? session = _session;
        if (session == null) return;

        CmapDocument doc = session.Document;
        MapChipCatalog? catalog = session.Catalog;
        Rect mapRect = new Rect(0, 0, doc.Width * CellPixels, doc.Height * CellPixels);
        Rect view = VisibleMapRect();

        byte[,]? collision = CollisionGrid(session);

        dc.PushTransform(new MatrixTransform(_zoom, 0, 0, _zoom, _origin.X, _origin.Y));
        try
        {
            dc.DrawRectangle(Frozen(new SolidColorBrush(MapColors.Parse(doc.Background))), null, mapRect);
            if (catalog != null && _items.Count > 0) MapRenderer.Render(dc, _items, ImagesFor(catalog), view, _zoom);
            if (collision != null) MapCollision.Draw(dc, collision, view);
            if (session.ShowGrid) DrawGrid(dc, mapRect, view);
            if (session.ShowLabels && _labels.Count > 0) MapRenderer.RenderLabelPoints(dc, _labels, view, _zoom);
            dc.DrawRectangle(null, MakePen(FrameBrush, 1 / _zoom), mapRect);
            DrawSelection(dc, session);
            DrawBrushPreview(dc, session, view, catalog);
            DrawDragShape(dc);
        }
        finally
        {
            dc.Pop();
        }

        if (collision != null) DrawCollisionReadout(dc, collision);
    }

    /// <summary>每格一条线；缩放小于 0.5 时每 4 格一条。只画地图内、视野内的部分。</summary>
    private void DrawGrid(DrawingContext dc, Rect mapRect, Rect view)
    {
        double step = CellPixels * (_zoom >= 0.5 ? 1 : 4);
        Pen pen = MakePen(GridBrush, 1 / _zoom);
        double left = Math.Max(mapRect.Left, view.Left);
        double right = Math.Min(mapRect.Right, view.Right);
        double top = Math.Max(mapRect.Top, view.Top);
        double bottom = Math.Min(mapRect.Bottom, view.Bottom);
        if (left > right || top > bottom) return;

        for (double x = Math.Ceiling(left / step) * step; x <= right; x += step)
            dc.DrawLine(pen, new Point(x, top), new Point(x, bottom));
        for (double y = Math.Ceiling(top / step) * step; y <= bottom; y += step)
            dc.DrawLine(pen, new Point(left, y), new Point(right, y));
    }

    private void DrawSelection(DrawingContext dc, MapEditSession session)
    {
        Pen selectPen = MakePen(SelectBrush, 2 / _zoom);
        foreach (MapElementRef r in session.Selection)
            dc.DrawRectangle(SelectFill, selectPen, DisplayBounds(r));

        if (_hover.HasValue && !session.Selection.Contains(_hover.Value))
        {
            var hoverPen = new Pen(HoverBrush, 1 / _zoom) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
            hoverPen.Freeze();
            dc.DrawRectangle(null, hoverPen, DisplayBounds(_hover.Value));
        }
    }

    /// <summary>
    /// 笔刷预览：用绘制列表同一套位置公式画半透明的芯片，外框是占用格网。
    /// 当前层锁定时整体画成红色，放置会被拒绝。
    /// </summary>
    private void DrawBrushPreview(DrawingContext dc, MapEditSession session, Rect view, MapChipCatalog? catalog)
    {
        MapChipInfo? chip = session.BrushChip;
        if (session.Tool != MapTool.Brush || chip == null || !_cursorMap.HasValue) return;

        (int cx, int cy) = CellOf(_cursorMap.Value);
        BrushFootprint(chip, session.BrushRotation, out int cols, out int rows);
        int x = cx - (cols - 1) / 2;
        int y = cy - (rows - 1) / 2;
        bool locked = session.IsLayerLocked(session.CurrentLayer);

        if (catalog != null)
        {
            IReadOnlyList<MapDrawItem> items = PreviewItems(catalog, chip, x, y, session.BrushRotation, session.BrushFlip);
            if (items.Count > 0)
            {
                dc.PushOpacity(0.5);
                MapRenderer.Render(dc, items, ImagesFor(catalog), view, _zoom);
                dc.Pop();
            }
        }

        Rect footprint = new Rect(x * CellPixels, y * CellPixels, cols * CellPixels, rows * CellPixels);
        dc.DrawRectangle(locked ? LockedFill : null, MakePen(locked ? LockedBrush : PreviewBrush, 1 / _zoom), footprint);
    }

    /// <summary>用一个只含该芯片的临时文档生成绘制项，位置和放置后的结果完全一致。</summary>
    private static IReadOnlyList<MapDrawItem> PreviewItems(MapChipCatalog catalog, MapChipInfo chip, int x, int y, int rotation, bool flip)
    {
        CmapDocument doc = CmapDocument.CreateDefault();
        if (chip.IsModImage)
        {
            // 模组图片是 picture 元素：X/Y 是中心，Rotation 是度数，和 MapEditSession.PlacePicture 一致。
            int rot = ((rotation % 4) + 4) % 4;
            (float centerX, float centerY) = MapEditSession.PictureCenter(chip, x, y, rot);
            doc.Layers[0].Elements.Add(new CmapElement
            {
                Kind = CmapElementKind.Picture,
                Image = chip.Path,
                X = centerX,
                Y = centerY,
                Rotation = rot * 90,
                Flip = flip,
                Opacity = 100,
                PatternId = 0,
                VisualWidth = (float)(Math.Max(chip.Width, 1) / CellPixels),
                VisualHeight = (float)(Math.Max(chip.Height, 1) / CellPixels),
            });
        }
        else
        {
            doc.Layers[0].Elements.Add(new CmapElement
            {
                Kind = CmapElementKind.Chip,
                Image = chip.Path + "#" + chip.Id,
                X = x,
                Y = y,
                Rotation = ((rotation % 4) + 4) % 4,
                Flip = flip,
            });
        }
        return MapDrawList.Build(doc, catalog, null).Where(i => i.Kind != MapDrawKind.Background).ToList();
    }

    /// <summary>拖动中的矩形：框选、填充范围、标记点范围。</summary>
    private void DrawDragShape(DrawingContext dc)
    {
        Rect area;
        switch (_drag)
        {
            case DragMode.Marquee:
                area = new Rect(_dragStart, _dragCurrent);
                break;
            case DragMode.Fill:
                Int32Rect fill = CellRectOf(_dragStart, _dragCurrent);
                area = new Rect(fill.X * CellPixels, fill.Y * CellPixels, fill.Width * CellPixels, fill.Height * CellPixels);
                break;
            case DragMode.Label:
                Rect cells = LabelCells();
                area = new Rect(cells.X * CellPixels, cells.Y * CellPixels, cells.Width * CellPixels, cells.Height * CellPixels);
                break;
            default:
                return;
        }
        dc.DrawRectangle(RubberFill, MakePen(RubberBrush, 1 / _zoom), area);
    }

    /// <summary>元素的显示范围；宽或高为 0 的标记点用 6 像素方块。</summary>
    private Rect DisplayBounds(MapElementRef r) => HitBox(BoundsOf(r), 3 / _zoom);

    private static Pen MakePen(Brush brush, double thickness) => Frozen(new Pen(brush, thickness));

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
