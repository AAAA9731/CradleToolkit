using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Assets;
using CradleToolkit.Map.Rendering;

namespace CradleToolkit.Map.Editor;

/// <summary>绘制列表缓存、元素范围和命中测试。</summary>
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

    /// <summary>绘制列表过期时重建。由 OnRender 和指针按下调用；笔画中的鼠标移动不调用，避免每次移动都 O(n) 重建。</summary>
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
                // 附加层（光照、覆盖等）与主图同属一个元素，范围以主图为准。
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

    /// <summary>芯片图来源：控件的 Images 与当前目录一致时用它，否则临时建一份。</summary>
    private MapChipImages ImagesFor(MapChipCatalog catalog)
    {
        if (_images != null && ReferenceEquals(_images.Catalog, catalog)) return _images;
        if (_fallbackImages == null || !ReferenceEquals(_fallbackImages.Catalog, catalog))
            _fallbackImages = new MapChipImages(catalog);
        return _fallbackImages;
    }

    /// <summary>
    /// 命中测试，返回最上面的元素（绘制列表倒序）。layerOk 决定哪些层可选；
    /// labels 为 true 且 ShowLabels 时标记点优先；chipsOnly 为 true 时只看 chip 和 picture。
    /// 已在当前笔画里删除的元素跳过。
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

    /// <summary>测试用：可见且未锁定的层上，指定地图像素处最上面的元素。</summary>
    internal MapElementRef? HitTestAt(Point mapPixel)
    {
        EnsureItems();
        return HitTest(mapPixel, VisibleUnlocked, labels: true, chipsOnly: false);
    }

    private bool VisibleUnlocked(int layer) => _session != null && _session.IsLayerVisible(layer) && !_session.IsLayerLocked(layer);

    /// <summary>元素的范围（地图像素）。找不到绘制项时按格坐标和视觉尺寸估算。</summary>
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

    /// <summary>标记点（宽或高为 0）在屏幕上按 6 像素的方块算。</summary>
    private static Rect HitBox(Rect rect, double radius)
        => rect.Width > 0 && rect.Height > 0 ? rect : new Rect(rect.X - radius, rect.Y - radius, 2 * radius, 2 * radius);

    /// <summary>与范围相交（或点在范围内）的元素，每个元素只一次。</summary>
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

    /// <summary>按引用比较（net472 没有 ReferenceEqualityComparer）。</summary>
    private sealed class ReferenceComparer<T> : IEqualityComparer<T> where T : class
    {
        public bool Equals(T? x, T? y) => ReferenceEquals(x, y);

        public int GetHashCode(T obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
