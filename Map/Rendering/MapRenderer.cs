using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CradleToolkit.Map.Assets;

namespace CradleToolkit.Map.Rendering;

/// <summary>
/// 用 WPF 画绘制项和标签点。dc 的坐标是地图像素（调用方在外层设置缩放变换）。
/// scale 是屏幕像素数每地图像素，只用于补偿线宽和文字大小。
/// 图像缩放用最近邻，设置在内部的 DrawingGroup 上。
/// </summary>
public static class MapRenderer
{
    private static readonly Color OutlineColor = Color.FromRgb(0x50, 0xA0, 0xFF);
    private static readonly Color MissingColor = Color.FromRgb(0xE0, 0x30, 0x30);
    private static readonly Color UnloadedColor = Color.FromRgb(0x99, 0x99, 0x99);

    /// <summary>画出与 viewport（地图像素）相交的绘制项。</summary>
    public static void Render(DrawingContext dc, IReadOnlyList<MapDrawItem> items, MapChipImages images, Rect viewport, double scale)
    {
        if (dc == null) throw new ArgumentNullException(nameof(dc));
        if (items == null) throw new ArgumentNullException(nameof(items));
        if (images == null) throw new ArgumentNullException(nameof(images));

        double unit = scale > 0 ? 1.0 / scale : 1.0;
        var group = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.NearestNeighbor);
        using (DrawingContext g = group.Open())
        {
            foreach (MapDrawItem item in items)
            {
                if (!Intersects(item.Bounds, viewport)) continue;
                DrawItem(g, item, images, unit);
            }
        }
        dc.DrawDrawing(group);
    }

    /// <summary>画标签点：半透明矩形加 key 文字，颜色按 key 前缀区分。宽高为 0 的点画成 6 屏幕像素的方块。</summary>
    public static void RenderLabelPoints(DrawingContext dc, IReadOnlyList<MapLabelPoint> points, Rect viewport, double scale)
    {
        if (dc == null) throw new ArgumentNullException(nameof(dc));
        if (points == null) throw new ArgumentNullException(nameof(points));

        double unit = scale > 0 ? 1.0 / scale : 1.0;
        foreach (MapLabelPoint point in points)
        {
            Rect rect = point.Bounds;
            if (rect.Width <= 0 || rect.Height <= 0)
                rect = new Rect(rect.X - 3 * unit, rect.Y - 3 * unit, 6 * unit, 6 * unit);
            if (!Intersects(rect, viewport)) continue;

            Color color = LabelColor(point.Key);
            Brush fill = Frozen(new SolidColorBrush(Color.FromArgb(0x40, color.R, color.G, color.B)));
            Pen pen = Frozen(new Pen(Frozen(new SolidColorBrush(Color.FromArgb(0xE6, color.R, color.G, color.B))), unit));
            dc.DrawRectangle(fill, pen, rect);
            dc.DrawText(Text(point.Key, 10 * unit, Frozen(new SolidColorBrush(color))),
                new Point(rect.X + 2 * unit, rect.Y + 2 * unit));
        }
    }

    /// <summary>标签点颜色：start 绿，ExitD_ 橙，ExitL/R/T/B_ 黄，Ev_ 蓝，WalkDecline_ 红，其余灰。</summary>
    internal static Color LabelColor(string key)
    {
        if (Head(key, "start")) return Color.FromRgb(0x2E, 0xCC, 0x40);
        if (key.StartsWith("ExitD_", StringComparison.Ordinal)) return Color.FromRgb(0xFF, 0x8C, 0x00);
        if (key.StartsWith("ExitL_", StringComparison.Ordinal)
            || key.StartsWith("ExitR_", StringComparison.Ordinal)
            || key.StartsWith("ExitT_", StringComparison.Ordinal)
            || key.StartsWith("ExitB_", StringComparison.Ordinal))
            return Color.FromRgb(0xFF, 0xD7, 0x00);
        if (key.StartsWith("Ev_", StringComparison.Ordinal)) return Color.FromRgb(0x3A, 0x7B, 0xFF);
        if (key.StartsWith("WalkDecline_", StringComparison.Ordinal)) return Color.FromRgb(0xE0, 0x30, 0x30);
        return Color.FromRgb(0x99, 0x99, 0x99);
    }

    private static void DrawItem(DrawingContext g, MapDrawItem item, MapChipImages images, double unit)
    {
        switch (item.Kind)
        {
            case MapDrawKind.Background:
                g.DrawRectangle(Frozen(new SolidColorBrush(item.Color)), null, item.Bounds);
                break;

            case MapDrawKind.Chip:
            case MapDrawKind.Picture:
            case MapDrawKind.ChipExtra:
                if (item.IsOutline)
                {
                    DrawOutline(g, item.Bounds, OutlineColor, unit, dashed: true);
                    break;
                }
                ImageSource? image = item.Kind == MapDrawKind.ChipExtra
                    ? (item.Extra != null ? images.GetExtra(item.Extra) : null)
                    : (item.Chip != null ? images.Get(item.Chip) : null);
                if (image == null)
                {
                    DrawPlaceholder(g, item.Bounds, UnloadedColor, unit);
                    break;
                }
                DrawImage(g, item, image);
                break;

            case MapDrawKind.Gradation:
                if (item.Element == null) break;
                g.DrawRectangle(GradationBrush(item.Element.Direction,
                    MapColors.Parse(item.Element.StartColor), MapColors.Parse(item.Element.EndColor)), null, item.Bounds);
                break;

            case MapDrawKind.SubMapMarker:
                Color marker = item.Element != null ? MapColors.Parse(item.Element.Color) : UnloadedColor;
                DrawPlaceholder(g, item.Bounds, marker, unit);
                if (item.Element != null)
                {
                    g.DrawText(Text(item.Element.TargetMap, 12 * unit, Frozen(new SolidColorBrush(marker))),
                        new Point(item.Bounds.X + 2 * unit, item.Bounds.Y + 2 * unit));
                }
                break;

            case MapDrawKind.MissingImage:
                DrawPlaceholder(g, item.Bounds, MissingColor, unit);
                break;
        }
    }

    /// <summary>
    /// 先水平翻转，再绕中心旋转，然后按未变换的宽高画图。
    /// TransformGroup 按子变换的先后顺序应用。
    /// </summary>
    private static void DrawImage(DrawingContext g, MapDrawItem item, ImageSource image)
    {
        var transforms = new TransformGroup();
        transforms.Children.Add(new TranslateTransform(-item.CenterX, -item.CenterY));
        if (item.FlipX) transforms.Children.Add(new ScaleTransform(-1, 1));
        if (item.Rotation != 0) transforms.Children.Add(new RotateTransform(item.Rotation));
        transforms.Children.Add(new TranslateTransform(item.CenterX, item.CenterY));

        g.PushTransform(transforms);
        bool faded = item.Opacity < 1;
        if (faded) g.PushOpacity(item.Opacity);
        g.DrawImage(image, new Rect(item.CenterX - item.Width / 2, item.CenterY - item.Height / 2, item.Width, item.Height));
        if (faded) g.Pop();
        g.Pop();
    }

    private static void DrawOutline(DrawingContext g, Rect rect, Color color, double unit, bool dashed)
    {
        var pen = new Pen(Frozen(new SolidColorBrush(color)), unit);
        if (dashed) pen.DashStyle = new DashStyle(new double[] { 4, 3 }, 0);
        pen.Freeze();
        g.DrawRectangle(null, pen, rect);
    }

    private static void DrawPlaceholder(DrawingContext g, Rect rect, Color color, double unit)
    {
        Brush fill = Frozen(new SolidColorBrush(Color.FromArgb(0x59, color.R, color.G, color.B)));
        Pen pen = Frozen(new Pen(Frozen(new SolidColorBrush(color)), unit));
        g.DrawRectangle(fill, pen, rect);
    }

    /// <summary>
    /// 渐变方向：0–3 为 L T R B（箭头所指边为 end），4–7 为 LT TR BL RB（箭头所指角为 end），
    /// 8 为径向（中心 start、边缘 end），9–13 为平面的 start 到 end 混合（不还原 SLT 等角色的分布）。
    /// </summary>
    internal static Brush GradationBrush(int direction, Color start, Color end)
    {
        Brush brush;
        switch (direction)
        {
            case 0: brush = Linear(start, end, new Point(1, 0.5), new Point(0, 0.5)); break;
            case 1: brush = Linear(start, end, new Point(0.5, 1), new Point(0.5, 0)); break;
            case 2: brush = Linear(start, end, new Point(0, 0.5), new Point(1, 0.5)); break;
            case 3: brush = Linear(start, end, new Point(0.5, 0), new Point(0.5, 1)); break;
            case 4: brush = Linear(start, end, new Point(1, 1), new Point(0, 0)); break;
            case 5: brush = Linear(start, end, new Point(0, 1), new Point(1, 0)); break;
            case 6: brush = Linear(start, end, new Point(1, 0), new Point(0, 1)); break;
            case 7: brush = Linear(start, end, new Point(0, 0), new Point(1, 1)); break;
            case 8:
                brush = new RadialGradientBrush(new GradientStopCollection
                {
                    new GradientStop(start, 0),
                    new GradientStop(end, 1),
                });
                break;
            default: brush = Linear(start, end, new Point(0, 0), new Point(1, 1)); break;
        }
        brush.Freeze();
        return brush;
    }

    private static Brush Linear(Color start, Color end, Point from, Point to)
        => new LinearGradientBrush(start, end, from, to);

    private static bool Head(string key, string head)
        => key == head || key.StartsWith(head + "_", StringComparison.Ordinal);

    private static bool Intersects(Rect a, Rect viewport)
        => a.Right >= viewport.Left && a.Left <= viewport.Right
        && a.Bottom >= viewport.Top && a.Top <= viewport.Bottom;

    private static FormattedText Text(string text, double emSize, Brush brush)
        => new FormattedText(text ?? "", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), emSize, brush, 1.0);

    private static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
