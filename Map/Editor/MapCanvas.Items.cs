using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Assets;
using CradleToolkit.Map.Rendering;

namespace CradleToolkit.Map.Editor;

/// <summary>Draw list cache, element bounds and hit testing.</summary>
public sealed partial class MapCanvas
{
    private IReadOnlyList<MapDrawItem> _items = Array.Empty<MapDrawItem>();
    private List<MapLabelPoint> _labels = new List<MapLabelPoint>();
    private readonly Dictionary<CmapElement, Rect> _bounds = new Dictionary<CmapElement, Rect>(new ReferenceComparer<CmapElement>());
    private bool _itemsDirty = true;
    private MapChipImages? _fallbackImages;

    private void MarkItemsDirty()
    {
        _itemsDirty = true;
        InvalidateVisual();
    }

    /// <summary>Rebuilds the draw list when stale. Called by OnRender and on pointer down; not on mouse moves during a stroke, to avoid an O(n) rebuild on every move.</summary>
    internal void EnsureItems()
    {
        if (!_itemsDirty) return;
        _itemsDirty = false;
        RebuildItems();
    }

    private void RebuildItems()
    {
        _items = Array.Empty<MapDrawItem>();
        _labels = new List<MapLabelPoint>();
        _bounds.Clear();
        MapEditSession? session = _session;
        if (session == null) return;

        CmapDocument doc = session.Document;
        MapChipCatalog? catalog = session.Catalog;
        if (catalog != null)
        {
            _items = MapDrawList.Build(doc, catalog, new MapRenderOptions
            {
                LayerVisible = session.IsLayerVisible,
                ShowInvisible = session.ShowInvisible,
            });
            foreach (MapDrawItem item in _items)
            {
                // Extra layers (light, overlay and so on) belong to the same element as the main image; bounds follow the main image.
                if (item.Element == null || item.Kind == MapDrawKind.ChipExtra) continue;
                _bounds[item.Element] = item.Bounds;
            }
        }

        foreach (MapLabelPoint point in MapDrawList.LabelPoints(doc))
        {
            if (!session.IsLayerVisible(point.LayerIndex)) continue;
            _labels.Add(point);
            _bounds[point.Element] = point.Bounds;
        }
    }

    /// <summary>Chip image source: the control's Images when they match the current catalog, otherwise a temporary one.</summary>
    private MapChipImages ImagesFor(MapChipCatalog catalog)
    {
        if (_images != null && ReferenceEquals(_images.Catalog, catalog)) return _images;
        if (_fallbackImages == null || !ReferenceEquals(_fallbackImages.Catalog, catalog))
            _fallbackImages = new MapChipImages(catalog);
        return _fallbackImages;
    }

    /// <summary>
    /// Hit testing; returns the topmost element (draw list in reverse). layerOk decides which layers are selectable;
    /// markers come first when labels is true and ShowLabels is on; when chipsOnly is true, only chips and pictures count.
    /// Elements already deleted in the current stroke are skipped.
    /// </summary>
    internal MapElementRef? HitTest(Point p, Func<int, bool> layerOk, bool labels, bool chipsOnly)
    {
        MapEditSession? session = _session;
        if (session == null) return null;

        if (labels && session.ShowLabels)
        {
            double r = 3 / _zoom;
            for (int i = _labels.Count - 1; i >= 0; i--)
            {
                MapLabelPoint point = _labels[i];
                if (layerOk(point.LayerIndex) && HitBox(point.Bounds, r).Contains(p))
                    return new MapElementRef(point.LayerIndex, point.Element);
            }
        }

        for (int i = _items.Count - 1; i >= 0; i--)
        {
            MapDrawItem item = _items[i];
            CmapElement? element = item.Element;
            if (element == null || item.LayerIndex < 0) continue;
            if (chipsOnly && element.Kind != CmapElementKind.Chip && element.Kind != CmapElementKind.Picture) continue;
            if (!layerOk(item.LayerIndex) || _strokeRemoved.Contains(element)) continue;
            if (item.Bounds.Contains(p)) return new MapElementRef(item.LayerIndex, element);
        }
        return null;
    }

    /// <summary>For tests: the topmost element at the given map pixel on visible, unlocked layers.</summary>
    internal MapElementRef? HitTestAt(Point mapPixel)
    {
        EnsureItems();
        return HitTest(mapPixel, VisibleUnlocked, labels: true, chipsOnly: false);
    }

    private bool VisibleUnlocked(int layer) => _session != null && _session.IsLayerVisible(layer) && !_session.IsLayerLocked(layer);

    /// <summary>Bounds of an element (map pixels). Estimated from cell coordinates and visual size when there is no draw item.</summary>
    private Rect BoundsOf(MapElementRef r)
    {
        if (_bounds.TryGetValue(r.Element, out Rect rect)) return rect;
        CmapElement e = r.Element;
        return new Rect(
            e.X * CellPixels,
            e.Y * CellPixels,
            Math.Max(e.VisualWidth, 1.0 / CellPixels) * CellPixels,
            Math.Max(e.VisualHeight, 1.0 / CellPixels) * CellPixels);
    }

    /// <summary>Markers (zero width or height) count as 6-pixel squares on screen.</summary>
    private static Rect HitBox(Rect rect, double radius)
        => rect.Width > 0 && rect.Height > 0 ? rect : new Rect(rect.X - radius, rect.Y - radius, 2 * radius, 2 * radius);

    /// <summary>Elements intersecting the bounds (or containing the point), each element once.</summary>
    private List<MapElementRef> ElementsIn(Rect area, bool labels)
    {
        var result = new List<MapElementRef>();
        var seen = new HashSet<CmapElement>(new ReferenceComparer<CmapElement>());
        foreach (MapDrawItem item in _items)
        {
            CmapElement? element = item.Element;
            if (element == null || item.LayerIndex < 0) continue;
            if (Overlaps(item.Bounds, area) && seen.Add(element)) result.Add(new MapElementRef(item.LayerIndex, element));
        }
        if (labels && _session != null && _session.ShowLabels)
        {
            foreach (MapLabelPoint point in _labels)
            {
                if (Overlaps(HitBox(point.Bounds, 3 / _zoom), area) && seen.Add(point.Element))
                    result.Add(new MapElementRef(point.LayerIndex, point.Element));
            }
        }
        return result;
    }

    private static bool Overlaps(Rect item, Rect area)
        => item.Width > 0 && item.Height > 0 ? area.IntersectsWith(item) : area.Contains(item.Location);

    /// <summary>Compares by reference (net472 has no ReferenceEqualityComparer).</summary>
    private sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
    {
        public bool Equals(T? x, T? y) => ReferenceEquals(x, y);

        public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
