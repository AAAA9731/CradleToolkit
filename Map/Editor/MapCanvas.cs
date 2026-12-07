using System;
using System.Windows;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Assets;

namespace CradleToolkit.Map.Editor;

public sealed class MapCursorEventArgs : EventArgs
{
    public MapCursorEventArgs(Point? cell) => Cell = cell;

    /// <summary>Map cell coordinates under the cursor (may be fractional); null when not over the canvas.</summary>
    public Point? Cell { get; }
}

/// <summary>
/// Map canvas: draws the map and overlays and implements the editing tools.
/// Coordinates: map pixels (1 cell = 28 px); screen coordinates = map pixels * Zoom + origin.
/// Tool logic is in the internal PointerDown/PointerMove/PointerUp/KeyCommand, independent of a real mouse.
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
        // The canvas takes only single-key shortcuts and no IME input: in Chinese IME mode letter keys become Key.ImeProcessed and open the candidate window.
        System.Windows.Input.InputMethod.SetIsInputMethodEnabled(this, false);
        ClipToBounds = true;
        // Attach an empty menu first so that WPF recognizes the canvas as a menu owner on the first right-click; contents are filled in OnContextMenuOpening.
        ContextMenu = new System.Windows.Controls.ContextMenu();
    }

    /// <summary>Editing session. Switching sessions ends the current drag (keeping edits made).</summary>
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

    /// <summary>Chip image cache. When the catalog differs from the session's Catalog, the canvas builds a temporary one.</summary>
    public MapChipImages? Images
    {
        get => _images;
        set
        {
            _images = value;
            InvalidateVisual();
        }
    }

    /// <summary>Zoom factor, 0.05 to 8; anchored at the view center.</summary>
    public double Zoom
    {
        get => _zoom;
        set => SetZoom(value, new Point(ActualWidth / 2, ActualHeight / 2));
    }

    public event EventHandler? ViewChanged;

    public event EventHandler<MapCursorEventArgs>? CursorMoved;

    /// <summary>Zooms so the whole map is visible and centered. Maps larger than about 977x620 cells don't fit even at 0.05.</summary>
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

    /// <summary>Moves the given cell coordinates to the view center.</summary>
    public void CenterOn(double cellX, double cellY)
    {
        _origin = new Point(
            ActualWidth / 2 - cellX * CellPixels * _zoom,
            ActualHeight / 2 - cellY * CellPixels * _zoom);
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Changes zoom, keeping the map point under anchor (screen coordinates) in place.</summary>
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

    /// <summary>Map pixel rectangle of the view.</summary>
    private Rect VisibleMapRect() => new Rect(ToMap(new Point(0, 0)), ToMap(new Point(ActualWidth, ActualHeight)));

    private static double Clamp(double zoom) => Math.Max(MinZoom, Math.Min(MaxZoom, zoom));

    /// <summary>Rebuilds the draw list when elements, layers, map, catalog or view change; selection and tool changes only redraw.</summary>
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
