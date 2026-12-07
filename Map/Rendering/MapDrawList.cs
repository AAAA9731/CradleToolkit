using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Assets;

namespace CradleToolkit.Map.Rendering;

/// <summary>Label point (labelPoint). Not part of draw batches; overlaid separately by <see cref="MapRenderer.RenderLabelPoints"/>.</summary>
public sealed class MapLabelPoint
{
    internal MapLabelPoint(int layerIndex, int elementIndex, CmapElement element, Rect bounds)
    {
        LayerIndex = layerIndex;
        ElementIndex = elementIndex;
        Element = element;
        Bounds = bounds;
    }

    public int LayerIndex { get; }

    public int ElementIndex { get; }

    public CmapElement Element { get; }

    public string Key => Element.Key;

    /// <summary>Rectangle in map pixels. A point with zero width or height has only a position.</summary>
    public Rect Bounds { get; }
}

/// <summary>Converts a .cmap document into back-to-front draw items.</summary>
public static class MapDrawList
{
    private const double CellPixels = 28;

    // Opacity of no_draw layers when DimNoDrawLayers is on.
    private const double NoDrawOpacity = 0.3;

    /// <summary>
    /// Builds draw items ordered back to front by batch; within a batch, from the last layer to layer 0, then by element order within a layer;
    /// parts of the same chip go background, ground, top, light, overlay.
    /// Chip positions use TmapWriter's formula (a chip's x y is the occupied grid's top-left, a picture's x y is its center).
    /// </summary>
    public static IReadOnlyList<MapDrawItem> Build(CmapDocument doc, MapChipCatalog catalog, MapRenderOptions? options)
    {
        if (doc == null) throw new ArgumentNullException(nameof(doc));
        if (catalog == null) throw new ArgumentNullException(nameof(catalog));
        MapRenderOptions opts = options ?? new MapRenderOptions();

        var entries = new List<(MapDrawItem Item, int Sub)>();
        double width = doc.Width * CellPixels;
        double height = doc.Height * CellPixels;
        entries.Add((new MapDrawItem
        {
            Kind = MapDrawKind.Background,
            Batch = MapBatch.Background,
            LayerIndex = -1,
            ElementIndex = -1,
            CenterX = width / 2,
            CenterY = height / 2,
            Width = width,
            Height = height,
            Bounds = new Rect(0, 0, width, height),
            Opacity = 1,
            Color = MapColors.Parse(doc.Background),
        }, 0));

        for (int li = 0; li < doc.Layers.Count; li++)
        {
            if (opts.LayerVisible != null && !opts.LayerVisible(li)) continue;

            CmapLayer layer = doc.Layers[li];
            MapLayerMeta meta = MapLayerMeta.Parse(layer.Comment);
            double layerOpacity = 1;
            if (meta.NoDraw)
            {
                if (!opts.DimNoDrawLayers) continue;
                layerOpacity = NoDrawOpacity;
            }
            int[] grids = MapLayerRouting.LayerGrids(meta);

            for (int ei = 0; ei < layer.Elements.Count; ei++)
            {
                CmapElement element = layer.Elements[ei];
                switch (element.Kind)
                {
                    case CmapElementKind.Chip:
                    case CmapElementKind.Picture:
                        AddPlaced(entries, li, ei, element, grids, layerOpacity, catalog, opts);
                        break;
                    case CmapElementKind.Gradation:
                        AddGradation(entries, li, ei, element, layerOpacity);
                        break;
                    case CmapElementKind.SubMap:
                        AddSubMap(entries, li, ei, element, layerOpacity);
                        break;
                }
            }
        }

        return entries
            .OrderBy(e => (int)e.Item.Batch)
            .ThenByDescending(e => e.Item.LayerIndex)
            .ThenBy(e => e.Item.ElementIndex)
            .ThenBy(e => e.Sub)
            .Select(e => e.Item)
            .ToList();
    }

    /// <summary>Lists all label points (ignoring layer visibility).</summary>
    public static IReadOnlyList<MapLabelPoint> LabelPoints(CmapDocument doc)
    {
        if (doc == null) throw new ArgumentNullException(nameof(doc));

        var points = new List<MapLabelPoint>();
        for (int li = 0; li < doc.Layers.Count; li++)
        {
            CmapLayer layer = doc.Layers[li];
            for (int ei = 0; ei < layer.Elements.Count; ei++)
            {
                CmapElement element = layer.Elements[ei];
                if (element.Kind != CmapElementKind.LabelPoint) continue;
                points.Add(new MapLabelPoint(li, ei, element, CellRect(element, element.Width, element.Height)));
            }
        }
        return points;
    }

    private static void AddPlaced(
        List<(MapDrawItem Item, int Sub)> entries,
        int layerIndex,
        int elementIndex,
        CmapElement element,
        int[] layerGrids,
        double layerOpacity,
        MapChipCatalog catalog,
        MapRenderOptions options)
    {
        bool picture = element.Kind == CmapElementKind.Picture;
        MapChipInfo? chip = catalog.Resolve(element.Image);

        // Missing images are treated as meshType 2 (ground).
        int meshType = chip?.MeshType ?? 2;
        int[] grids = (int[])layerGrids.Clone();
        MapLayerRouting.ApplyChipFlags(grids, meshType,
            chip?.IsLit ?? false, chip?.IsOvertop ?? false, chip?.IsMergeToOne ?? false);
        int mainPart = MapLayerRouting.MainPart(meshType);

        if (chip == null)
        {
            // A picture's X/Y is the center, a chip's is the top-left.
            Rect missing = picture
                ? new Rect((element.X - element.VisualWidth / 2) * CellPixels, (element.Y - element.VisualHeight / 2) * CellPixels,
                    element.VisualWidth * CellPixels, element.VisualHeight * CellPixels)
                : CellRect(element, element.VisualWidth, element.VisualHeight);
            entries.Add((new MapDrawItem
            {
                Kind = MapDrawKind.MissingImage,
                Batch = MapLayerRouting.PartBatch(grids, mainPart),
                LayerIndex = layerIndex,
                ElementIndex = elementIndex,
                Element = element,
                CenterX = missing.X + missing.Width / 2,
                CenterY = missing.Y + missing.Height / 2,
                Width = missing.Width,
                Height = missing.Height,
                Bounds = missing,
                Opacity = layerOpacity,
            }, mainPart));
            return;
        }

        if (chip.IsInvisible && !options.ShowInvisible) return;

        double opacity = element.Opacity / 100.0 * layerOpacity;
        if (chip.Family == "shadow") opacity *= 0.5;

        double rotation;
        double cx;
        double cy;
        if (picture)
        {
            rotation = element.Rotation;
            cx = element.X * CellPixels;
            cy = element.Y * CellPixels;
        }
        else
        {
            int quarter = ((element.Rotation % 4) + 4) % 4;
            rotation = quarter * 90;
            ChipCenter(chip, element.X, element.Y, quarter, element.Flip, out cx, out cy);
        }

        var main = new MapDrawItem
        {
            Kind = picture ? MapDrawKind.Picture : MapDrawKind.Chip,
            Batch = MapLayerRouting.PartBatch(grids, mainPart),
            LayerIndex = layerIndex,
            ElementIndex = elementIndex,
            Element = element,
            Chip = chip,
            CenterX = cx,
            CenterY = cy,
            Rotation = rotation,
            FlipX = element.Flip,
            Opacity = opacity,
            Width = chip.Width,
            Height = chip.Height,
            Bounds = RotatedBounds(cx, cy, chip.Width, chip.Height, rotation),
            IsOutline = chip.IsInvisible,
        };
        entries.Add((main, mainPart));
        if (chip.IsInvisible) return;

        double rad = rotation * Math.PI / 180.0;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);
        foreach (MapChipExtra extra in chip.Extras)
        {
            int part = MapLayerRouting.ExtraPart(extra.Kind);
            // Extra layers in the same part as the main image are not drawn: the game replaces that layer with the main image.
            if (part < 0 || part == mainPart) continue;

            // Offsets are flipped first, then rotated.
            double dx = element.Flip ? -extra.Dx : extra.Dx;
            double dy = extra.Dy;
            double ex = cx + dx * cos - dy * sin;
            double ey = cy + dx * sin + dy * cos;
            entries.Add((new MapDrawItem
            {
                Kind = MapDrawKind.ChipExtra,
                Batch = MapLayerRouting.PartBatch(grids, part),
                LayerIndex = layerIndex,
                ElementIndex = elementIndex,
                Element = element,
                Chip = chip,
                Extra = extra,
                CenterX = ex,
                CenterY = ey,
                Rotation = rotation,
                FlipX = element.Flip,
                Opacity = opacity,
                Width = extra.Width,
                Height = extra.Height,
                Bounds = RotatedBounds(ex, ey, extra.Width, extra.Height, rotation),
            }, part));
        }
    }

    private static void AddGradation(
        List<(MapDrawItem Item, int Sub)> entries, int layerIndex, int elementIndex, CmapElement element, double layerOpacity)
    {
        Rect rect = CellRect(element, element.Width, element.Height);
        MapBatch batch = element.Order switch
        {
            0 => MapBatch.B,
            1 => MapBatch.G,
            2 => MapBatch.T,
            3 => MapBatch.UGrd,
            4 => MapBatch.BGrd,
            5 => MapBatch.GGrd,
            _ => MapBatch.TGrd,
        };
        entries.Add((new MapDrawItem
        {
            Kind = MapDrawKind.Gradation,
            Batch = batch,
            LayerIndex = layerIndex,
            ElementIndex = elementIndex,
            Element = element,
            CenterX = rect.X + rect.Width / 2,
            CenterY = rect.Y + rect.Height / 2,
            Width = rect.Width,
            Height = rect.Height,
            Bounds = rect,
            Opacity = layerOpacity,
        }, 0));
    }

    private static void AddSubMap(
        List<(MapDrawItem Item, int Sub)> entries, int layerIndex, int elementIndex, CmapElement element, double layerOpacity)
    {
        Rect rect = CellRect(element, element.VisualWidth, element.VisualHeight);
        MapBatch batch = element.Order switch
        {
            0 => MapBatch.UGrd,
            1 => MapBatch.BGrd,
            2 => MapBatch.GGrd,
            _ => MapBatch.TGrd,
        };
        entries.Add((new MapDrawItem
        {
            Kind = MapDrawKind.SubMapMarker,
            Batch = batch,
            LayerIndex = layerIndex,
            ElementIndex = elementIndex,
            Element = element,
            CenterX = rect.X + rect.Width / 2,
            CenterY = rect.Y + rect.Height / 2,
            Width = rect.Width,
            Height = rect.Height,
            Bounds = rect,
            Opacity = layerOpacity,
        }, 0));
    }

    /// <summary>
    /// Center of the chip (center of the rotated image). r is the quadrant count; flip applies before rotation.
    /// Same formula as CalculateChipDrawPosition in CradleLoader/CradleLoader/Map/Internal/TmapWriter.cs.
    /// </summary>
    private static void ChipCenter(MapChipInfo chip, double x, double y, int r, bool flip, out double cx, out double cy)
    {
        bool sideways = (r & 1) == 1;
        int width = sideways ? chip.Height : chip.Width;
        int height = sideways ? chip.Width : chip.Height;
        int gridW = (sideways ? chip.Rows : chip.Columns) * (int)CellPixels;
        int gridH = (sideways ? chip.Columns : chip.Rows) * (int)CellPixels;

        int sign = flip ? -1 : 1;
        int sx;
        int sy;
        switch (r)
        {
            case 1: sx = -1; sy = sign; break;
            case 2: sx = -sign; sy = -1; break;
            case 3: sx = 1; sy = -sign; break;
            default: sx = sign; sy = 1; break;
        }

        int shiftW = sideways ? chip.ShiftY : chip.ShiftX;
        int shiftH = sideways ? chip.ShiftX : chip.ShiftY;
        int shiftX = sx < 0 ? gridW - width - shiftW : shiftW;
        int shiftY = sy < 0 ? gridH - height - shiftH : shiftH;
        int offX = shiftX < 0 ? -(gridW - width + shiftX) : shiftX;
        int offY = shiftY < 0 ? -(gridH - height + shiftY) : shiftY;

        double drawX = Math.Floor(x * CellPixels + 0.5) + offX;
        double drawY = Math.Floor(y * CellPixels + 0.5) + offY;
        cx = drawX + width / 2.0;
        cy = drawY + height / 2.0;
    }

    private static Rect CellRect(CmapElement element, double widthCells, double heightCells)
        => new Rect(element.X * CellPixels, element.Y * CellPixels, widthCells * CellPixels, heightCells * CellPixels);

    private static Rect RotatedBounds(double cx, double cy, double w, double h, double degrees)
    {
        double rad = degrees * Math.PI / 180.0;
        double c = Math.Abs(Math.Cos(rad));
        double s = Math.Abs(Math.Sin(rad));
        double bw = w * c + h * s;
        double bh = w * s + h * c;
        return new Rect(cx - bw / 2, cy - bh / 2, bw, bh);
    }
}
