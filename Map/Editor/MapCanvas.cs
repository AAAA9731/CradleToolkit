using System;
using System.Windows;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Assets;

namespace CradleToolkit.Map.Editor;

public sealed class MapCursorEventArgs : EventArgs
{
    public MapCursorEventArgs(Point? cell) => Cell = cell;

    /// <summary>光标所在的地图格坐标（可带小数）；不在画布上时为 null。</summary>
    public Point? Cell { get; }
}

/// <summary>
/// 地图画布：绘制地图和叠加层，实现各编辑工具。
/// 坐标：地图像素（1 格 = 28 px），屏幕坐标 = 地图像素 * Zoom + 原点。
/// 工具逻辑在 internal 的 PointerDown/PointerMove/PointerUp/KeyCommand 里，不依赖真实鼠标。
/// </summary>
public sealed partial class MapCanvas : FrameworkElement
{
    internal const double CellPixels = 28;
    internal const double MinZoom = 0.05;
    internal const double MaxZoom = 8;

    private MapEditSession? _session;
    private MapChipImages? _images;
    private double _zoom = 1;
    private Point _origin;

    public MapCanvas()
    {
        Focusable = true;
        // 画布只收单键快捷键，不接输入法：中文模式下字母键会变成 Key.ImeProcessed 并弹候选框。
        System.Windows.Input.InputMethod.SetIsInputMethodEnabled(this, false);
        ClipToBounds = true;
        // 先挂一个空菜单，第一次右键时 WPF 才认得画布是弹菜单的元素；内容在 OnContextMenuOpening 里填。
        ContextMenu = new System.Windows.Controls.ContextMenu();
    }

    /// <summary>编辑会话。换会话时结束当前拖动（保留已做的编辑）。</summary>
    public MapEditSession? Session
    {
        get => _session;
        set
        {
            if (ReferenceEquals(_session, value)) return;
            StopDrag();
            if (_session != null) _session.Changed -= OnSessionChanged;
            _session = value;
            if (_session != null) _session.Changed += OnSessionChanged;
            _collisionDirty = true;
            MarkItemsDirty();
        }
    }

    /// <summary>芯片图缓存。目录与会话的 Catalog 不一致时，画布临时建一份。</summary>
    public MapChipImages? Images
    {
        get => _images;
        set
        {
            _images = value;
            InvalidateVisual();
        }
    }

    /// <summary>缩放倍数，范围 0.05 到 8；以视野中心为锚点。</summary>
    public double Zoom
    {
        get => _zoom;
        set => SetZoom(value, new Point(ActualWidth / 2, ActualHeight / 2));
    }

    public event EventHandler? ViewChanged;

    public event EventHandler<MapCursorEventArgs>? CursorMoved;

    /// <summary>缩放到整张地图可见并居中。超过约 977x620 格的地图在 0.05 倍时也放不下。</summary>
    public void FitToMap()
    {
        CmapDocument? doc = _session?.Document;
        if (doc != null)
        {
            const double margin = 16;
            double mapW = doc.Width * CellPixels;
            double mapH = doc.Height * CellPixels;
            double zoom = Clamp(Math.Min((ActualWidth - 2 * margin) / mapW, (ActualHeight - 2 * margin) / mapH));
            _zoom = zoom;
            _origin = new Point((ActualWidth - mapW * zoom) / 2, (ActualHeight - mapH * zoom) / 2);
        }
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
        CursorMoved?.Invoke(this, new MapCursorEventArgs(null));
    }

    /// <summary>把指定格坐标移到视野中心。</summary>
    public void CenterOn(double cellX, double cellY)
    {
        _origin = new Point(
            ActualWidth / 2 - cellX * CellPixels * _zoom,
            ActualHeight / 2 - cellY * CellPixels * _zoom);
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>改缩放，保持 anchor（屏幕坐标）下的地图点不动。</summary>
    private void SetZoom(double value, Point anchor)
    {
        double zoom = Clamp(value);
        if (Math.Abs(zoom - _zoom) < 1e-9) return;
        Point mapPoint = ToMap(anchor);
        _zoom = zoom;
        _origin = new Point(anchor.X - mapPoint.X * zoom, anchor.Y - mapPoint.Y * zoom);
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private Point ToMap(Point screen) => new Point((screen.X - _origin.X) / _zoom, (screen.Y - _origin.Y) / _zoom);

    /// <summary>视野对应的地图像素矩形。</summary>
    private Rect VisibleMapRect() => new Rect(ToMap(new Point(0, 0)), ToMap(new Point(ActualWidth, ActualHeight)));

    private static double Clamp(double zoom) => Math.Max(MinZoom, Math.Min(MaxZoom, zoom));

    /// <summary>元素、图层、地图、目录、视图变化时重建绘制列表；选择和工具变化只重画。</summary>
    private void OnSessionChanged(object? sender, MapChangedEventArgs e)
    {
        const MapChangeKind rebuild = MapChangeKind.Elements | MapChangeKind.Layers | MapChangeKind.Map
            | MapChangeKind.Catalog | MapChangeKind.View;
        if ((e.Kind & (MapChangeKind.Elements | MapChangeKind.Layers | MapChangeKind.Map | MapChangeKind.Catalog)) != 0)
            _collisionDirty = true;
        if ((e.Kind & rebuild) != 0) MarkItemsDirty();
        else InvalidateVisual();
    }
}
