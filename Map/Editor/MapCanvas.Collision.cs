using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Rendering;

namespace CradleToolkit.Map.Editor;

/// <summary>碰撞叠加：合并结果缓存、光标读数，以及空白处快速添加出生点和门。</summary>
public sealed partial class MapCanvas
{
    private const string SpawnKey = "start";
    private const string DoorKeyPrefix = "ExitD_door";
    private const string DoorComment = "goto \naim R";
    private const string SpawnExistsReason = "A spawn point (start) already exists. This selects it.";

    private byte[,]? _collision;
    private bool _collisionDirty = true;

    private static readonly Brush ReadoutFill = Frozen(new SolidColorBrush(Color.FromArgb(0xC8, 0x10, 0x10, 0x14)));

    /// <summary>显示碰撞时取合并结果；元素、图层、地图尺寸或目录变化后才重算。</summary>
    private byte[,]? CollisionGrid(MapEditSession session)
    {
        if (!session.ShowCollision) return null;
        if (_collisionDirty || _collision == null)
        {
            _collision = MapCollision.Compute(session.Document, session.Catalog);
            _collisionDirty = false;
        }
        return _collision;
    }

    /// <summary>光标所在格的合并值和名称，画在光标旁（屏幕坐标，不随缩放变化）。</summary>
    private void DrawCollisionReadout(DrawingContext dc, byte[,] grid)
    {
        if (!_cursorMap.HasValue || _panning) return;
        (int cx, int cy) = CellOf(_cursorMap.Value);
        if (cx < 0 || cy < 0 || cx >= grid.GetLength(0) || cy >= grid.GetLength(1)) return;

        string text = "(" + cx.ToString(CultureInfo.InvariantCulture) + ", " + cy.ToString(CultureInfo.InvariantCulture) + ")  "
            + MapCollision.Describe(grid[cx, cy]);
        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface,
            12, Brushes.White, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        Point at = new Point(_origin.X + _cursorMap.Value.X * _zoom + 14, _origin.Y + _cursorMap.Value.Y * _zoom + 10);
        dc.DrawRectangle(ReadoutFill, null, new Rect(at.X - 4, at.Y - 2, formatted.Width + 8, formatted.Height + 4));
        dc.DrawText(formatted, at);
    }

    /// <summary>光标所在格放出生点（start，1×2 格，焦点 -1）。已有 start 时选中它，不新增。</summary>
    private void AddSpawnAt(Point mapPixel)
    {
        MapEditSession session = _session!;
        MapElementRef? existing = FindLabel(session.Document, SpawnKey);
        if (existing.HasValue)
        {
            session.Select(new[] { existing.Value });
            return;
        }

        int layer = session.CurrentLayer;
        if (session.IsLayerLocked(layer)) return;
        (int cx, int cy) = CellOf(mapPixel);
        session.AddLabelPoint(layer, SpawnKey, new Rect(cx, cy, 1, 2));
    }

    /// <summary>
    /// 光标所在格放门（ExitD_door 加未用的编号，2×3 格），注释为 goto 和 aim 占位行。
    /// 加标记点和写注释是一步撤销，门保持选中，检查器显示它。
    /// </summary>
    private void AddDoorAt(Point mapPixel)
    {
        MapEditSession session = _session!;
        int layer = session.CurrentLayer;
        if (session.IsLayerLocked(layer)) return;

        (int cx, int cy) = CellOf(mapPixel);
        string key = DoorKeyPrefix + UnusedDoorNumber(session.Document).ToString(CultureInfo.InvariantCulture);
        session.BeginStroke("Add door");
        try
        {
            CmapElement door = session.AddLabelPoint(layer, key, new Rect(cx, cy, 2, 3));
            session.Replace(new MapElementRef(layer, door), e => e.Comment = DoorComment);
        }
        finally
        {
            session.EndStroke();
        }
    }

    /// <summary>空白处菜单项。已有 start 时仍叫 Add spawn point here，但提示它会选中已有的。</summary>
    private MapCanvasMenuItem SpawnMenuItem(MapEditSession session, Point mapPixel)
    {
        bool locked = session.IsLayerLocked(session.CurrentLayer);
        if (FindLabel(session.Document, SpawnKey).HasValue)
            return new MapCanvasMenuItem("Add spawn point here", () => AddSpawnAt(mapPixel), true, SpawnExistsReason);
        return new MapCanvasMenuItem("Add spawn point here", () => AddSpawnAt(mapPixel), !locked,
            locked ? LockedLayerReason : null);
    }

    private MapCanvasMenuItem DoorMenuItem(MapEditSession session, Point mapPixel)
    {
        bool locked = session.IsLayerLocked(session.CurrentLayer);
        return new MapCanvasMenuItem("Add door here", () => AddDoorAt(mapPixel), !locked,
            locked ? LockedLayerReason : null);
    }

    /// <summary>第一个 key 相同的标记点，没有则返回 null。</summary>
    private static MapElementRef? FindLabel(CmapDocument doc, string key)
    {
        for (int li = 0; li < doc.Layers.Count; li++)
        {
            foreach (CmapElement element in doc.Layers[li].Elements)
            {
                if (element.Kind == CmapElementKind.LabelPoint && element.Key == key)
                    return new MapElementRef(li, element);
            }
        }
        return null;
    }

    /// <summary>从 1 开始，第一个文档里没有的 ExitD_door 编号。</summary>
    private static int UnusedDoorNumber(CmapDocument doc)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (CmapLayer layer in doc.Layers)
        {
            foreach (CmapElement element in layer.Elements)
            {
                if (element.Kind == CmapElementKind.LabelPoint) keys.Add(element.Key);
            }
        }
        int n = 1;
        while (keys.Contains(DoorKeyPrefix + n.ToString(CultureInfo.InvariantCulture))) n++;
        return n;
    }
}
