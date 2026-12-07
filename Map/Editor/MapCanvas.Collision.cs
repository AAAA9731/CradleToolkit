using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Rendering;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Editor;

/// <summary>Collision overlay: cached merge result, cursor readout, and quick adding of spawn points and doors on empty space.</summary>
public sealed partial class MapCanvas
{
    private const string SpawnKey = "start";
    private const string DoorKeyPrefix = "ExitD_door";
    private const string DoorComment = "goto \naim R";
    private static readonly string SpawnExistsReason = Strings.Map_ASpawnPointStartAlreadyExists;

    private byte[,]? _collision;
    private bool _collisionDirty = true;

    private static readonly Brush ReadoutFill = Frozen(new SolidColorBrush(Color.FromArgb(0xC8, 0x10, 0x10, 0x14)));

    /// <summary>Gets the merge result when collision is shown; recomputed only after elements, layers, map size or catalog change.</summary>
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

    /// <summary>Merged value and name of the cell under the cursor, drawn next to the cursor (screen coordinates, not affected by zoom).</summary>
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

    /// <summary>Places a spawn point (start, 1×2 cells, focus -1) at the cursor cell. When a start already exists, selects it instead of adding one.</summary>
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
    /// Places a door (ExitD_door plus an unused number, 2×3 cells) at the cursor cell, with goto and aim placeholder lines as comment.
    /// Adding the marker and writing the comment are one undo step; the door stays selected and the inspector shows it.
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

    /// <summary>Empty-space menu item. Still called Add spawn point here when a start exists, but the tooltip says it selects the existing one.</summary>
    private MapCanvasMenuItem SpawnMenuItem(MapEditSession session, Point mapPixel)
    {
        bool locked = session.IsLayerLocked(session.CurrentLayer);
        if (FindLabel(session.Document, SpawnKey).HasValue)
            return new MapCanvasMenuItem(Strings.Map_AddSpawnPointHere, () => AddSpawnAt(mapPixel), true, SpawnExistsReason);
        return new MapCanvasMenuItem(Strings.Map_AddSpawnPointHere, () => AddSpawnAt(mapPixel), !locked,
            locked ? LockedLayerReason : null);
    }

    private MapCanvasMenuItem DoorMenuItem(MapEditSession session, Point mapPixel)
    {
        bool locked = session.IsLayerLocked(session.CurrentLayer);
        return new MapCanvasMenuItem(Strings.Map_AddDoorHere, () => AddDoorAt(mapPixel), !locked,
            locked ? LockedLayerReason : null);
    }

    /// <summary>The first marker with the same key; null when none.</summary>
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

    /// <summary>The first ExitD_door number, starting from 1, not in the document.</summary>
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
