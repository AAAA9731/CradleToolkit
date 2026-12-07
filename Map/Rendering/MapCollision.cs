using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Assets;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Rendering;

/// <summary>
/// Collision preview. Merge rules are ported from m2d's M2Pt.calcConfig and CCON.calcConfig; value meanings are in .work/map-editor/cmap-model.md §4.
/// </summary>
public static class MapCollision
{
    private const double CellPixels = 28;

    private const int Empty = 0;
    private const int Through = 4;
    private const int Ground = 10;
    private const int Thunder = 20;
    private const int ImitateBox = 14;
    private const int BoxUnder = 30;
    private const int MistfillStopper = 31;
    private const int Front = 60;
    private const int Water = 61;
    private const int GasStopper = 62;
    private const int WaterOnGasStopper = 63;
    private const int ImitateLiftBox = 110;
    private const int Lift = 120;
    private const int LiftBox = 121;
    private const int LiftOnThunder = 122;
    private const int WaterCutLift = 123;
    private const int Fence = 124;
    private const int Spike = 125;
    private const int LiftOnWater = 126;
    private const int Block = 128;
    private const int Hole = 140;
    private const int SpikeTop = 155;
    private const int Ceil = 160;
    private const int BlazingImitateBox = 199;
    private const int Blazing = 200;
    private const int BlazingLift = 201;

    // The game's CCON.isSlope and isLiftSlope use X.BTW(min, t, max), half-open: min counts, max itself does not.
    // 110 is ImitateLiftBox (lift box), not a slope; 95 is the solid slope from flipping 78 horizontally (SlopeFlip), not a lift.
    private const int SlopeMin = 64;
    private const int SlopeMax = 110;
    private const int LiftSlopeMin = 79;
    private const int LiftSlopeMax = 95;

    // Heights of a slope's left and right ends (fraction of cell height), indexed by value - 64. 0 at the left end is the bottom edge, 1 the top edge.
    // Unlisted values (82 to 91, 110) are (0, 0), matching the default branch of CCON.getSlopeLevel.
    private static readonly (float Left, float Right)[] SlopeTable =
    {
        (0f, 0.5f), // 64
        (0.5f, 1f), // 65
        (0f, 1f / 3f), // 66
        (1f / 3f, 2f / 3f), // 67
        (2f / 3f, 1f), // 68
        (0f, 0.25f), // 69
        (0.25f, 0.5f), // 70
        (0.5f, 0.75f), // 71
        (0.75f, 1f), // 72
        (0f, 0.2f), // 73
        (0.2f, 0.4f), // 74
        (0.4f, 0.6f), // 75
        (0.6f, 0.8f), // 76
        (0.8f, 1f), // 77
        (0f, 1f), // 78
        (0.5f, 1f), // 79
        (0f, 0.5f), // 80
        (0f, 1f), // 81
        (0f, 0f), // 82
        (0f, 0f), // 83
        (0f, 0f), // 84
        (0f, 0f), // 85
        (0f, 0f), // 86
        (0f, 0f), // 87
        (0f, 0f), // 88
        (0f, 0f), // 89
        (0f, 0f), // 90
        (0f, 0f), // 91
        (1f, 0.5f), // 92
        (0.5f, 0f), // 93
        (1f, 0f), // 94
        (1f, 0f), // 95
        (1f, 0.5f), // 96
        (0.5f, 0f), // 97
        (1f, 2f / 3f), // 98
        (2f / 3f, 1f / 3f), // 99
        (1f / 3f, 0f), // 100
        (1f, 0.75f), // 101
        (0.75f, 0.5f), // 102
        (0.5f, 0.25f), // 103
        (0.25f, 0f), // 104
        (1f, 0.8f), // 105
        (0.8f, 0.6f), // 106
        (0.6f, 0.4f), // 107
        (0.4f, 0.2f), // 108
        (0.2f, 0f), // 109
        (0f, 0f), // 110
    };

    private static readonly Brush SolidFill = Solid(0xB4, 0x1C, 0x20, 0x2A);
    private static readonly Brush GroundFill = Solid(0x7A, 0x1C, 0x20, 0x2A);
    private static readonly Brush CeilFill = Solid(0x50, 0x1C, 0x20, 0x2A);
    private static readonly Brush WaterFill = Solid(0x70, 0x30, 0x80, 0xFF);
    private static readonly Brush ThunderFill = Solid(0x90, 0xFF, 0xE0, 0x00);
    private static readonly Brush BlazeFill = Solid(0x90, 0xFF, 0x80, 0x00);
    private static readonly Brush FaintDot = Solid(0x80, 0xFF, 0xFF, 0xFF);

    private static readonly Pen SurfacePen = MakePen(Solid(0xFF, 0xFF, 0xFF, 0xFF), 3);
    private static readonly Pen LiftPen = MakePen(Solid(0xFF, 0x00, 0xC8, 0xFF), 3);
    private static readonly Pen CeilPen = MakePen(Solid(0xFF, 0xB0, 0x7C, 0xFF), 3);
    private static readonly Pen SpikePen = MakePen(Solid(0xFF, 0xFF, 0x30, 0x30), 2);
    private static readonly Pen FencePen = MakePen(Solid(0xFF, 0xC8, 0xA0, 0x60), 2);
    private static readonly Pen GasPen = MakePen(Solid(0xFF, 0x80, 0xD0, 0xFF), 1.5, new DashStyle(new double[] { 3, 2 }, 0));
    private static readonly Pen BoxPen = MakePen(Solid(0xFF, 0xFF, 0xD0, 0x60), 1.5);
    private static readonly Pen BlazeLinePen = MakePen(Solid(0xFF, 0xFF, 0x80, 0x00), 1.5);
    private static readonly Pen FrontPen = MakePen(Solid(0x60, 0xFF, 0xFF, 0xFF), 1);
    private static readonly Pen HolePen = MakePen(Solid(0xFF, 0xFF, 0xFF, 0xFF), 1.5);
    private static readonly Pen UnknownPen = MakePen(Solid(0xFF, 0xFF, 0x00, 0xFF), 1, new DashStyle(new double[] { 2, 2 }, 0));

    /// <summary>
    /// Computes the merged collision value of each cell, indexed [x, y] (cells). Counts only chips (pictures don't take part), skipping chips with MeshType 0
    /// and layers whose META contains fake or no_consider_config 1. Rectangles of WalkDecline_* markers count as 128.
    /// Chips are not counted when catalog is null.
    /// </summary>
    public static byte[,] Compute(CmapDocument doc, MapChipCatalog? catalog)
    {
        if (doc == null) throw new ArgumentNullException(nameof(doc));

        int w = doc.Width;
        int h = doc.Height;
        var main = new int[w, h];
        var lift = new int[w, h];
        foreach (CmapLayer layer in doc.Layers)
        {
            bool considered = !IsExcludedLayer(layer.Comment);
            foreach (CmapElement element in layer.Elements)
            {
                if (element.Kind == CmapElementKind.Chip)
                {
                    if (considered && catalog != null) AddChip(main, lift, element, catalog);
                }
                else if (element.Kind == CmapElementKind.LabelPoint
                    && element.Key.StartsWith("WalkDecline_", StringComparison.Ordinal))
                {
                    AddRect(main, lift, element);
                }
            }
        }

        var grid = new byte[w, h];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++) grid[x, y] = (byte)(lift[x, y] > 0 ? lift[x, y] : main[x, y]);
        }
        return grid;
    }

    /// <summary>
    /// Draws the collision overlay. viewportMapPixels is the view in map pixel coordinates; only cells intersecting it are drawn.
    /// The caller should already have transformed dc to map pixel coordinates.
    /// </summary>
    public static void Draw(DrawingContext dc, byte[,] grid, Rect viewportMapPixels)
    {
        if (dc == null) throw new ArgumentNullException(nameof(dc));
        if (grid == null) throw new ArgumentNullException(nameof(grid));

        int w = grid.GetLength(0);
        int h = grid.GetLength(1);
        double fx0 = Math.Max(0, Math.Floor(viewportMapPixels.Left / CellPixels));
        double fy0 = Math.Max(0, Math.Floor(viewportMapPixels.Top / CellPixels));
        double fx1 = Math.Min(w - 1, Math.Floor(viewportMapPixels.Right / CellPixels));
        double fy1 = Math.Min(h - 1, Math.Floor(viewportMapPixels.Bottom / CellPixels));
        if (fx0 > fx1 || fy0 > fy1) return;

        for (int y = (int)fy0; y <= (int)fy1; y++)
        {
            for (int x = (int)fx0; x <= (int)fx1; x++)
            {
                int v = grid[x, y];
                if (v != Empty) DrawCell(dc, v, new Rect(x * CellPixels, y * CellPixels, CellPixels, CellPixels));
            }
        }
    }

    /// <summary>The value's name and number, such as "block (128)", for the canvas readout.</summary>
    public static string Describe(byte value)
    {
        int v = value;
        string name;
        if (IsSlope(v) && v != ImitateLiftBox)
        {
            (float l, float r) = SlopeHeights(v);
            string span = Math.Round(l * 100).ToString(CultureInfo.InvariantCulture) + "-"
                + Math.Round(r * 100).ToString(CultureInfo.InvariantCulture);
            name = (IsLiftSlope(v) ? Strings.Map_LiftSlope : Strings.Map_Slope) + span;
        }
        else
        {
            name = v switch
            {
                Empty => Strings.Map_Empty,
                Through => Strings.Map_Through,
                Ground => Strings.Map_Ground,
                ImitateBox => Strings.Map_ImitateBox,
                Thunder => Strings.Map_Thunder,
                BoxUnder => Strings.Map_BoxUnder,
                MistfillStopper => Strings.Map_MistfillStopper,
                Front => Strings.Map_Front,
                Water => Strings.Map_Water,
                GasStopper => Strings.Map_GasStopper,
                WaterOnGasStopper => Strings.Map_WaterGasStopper,
                ImitateLiftBox => Strings.Map_ImitateLiftBox,
                Lift => Strings.Map_Lift,
                LiftBox => Strings.Map_LiftBox,
                LiftOnThunder => Strings.Map_LiftOnThunder,
                WaterCutLift => Strings.Map_WaterCutLift,
                Fence => Strings.Map_Fence,
                Spike => Strings.Map_Spike,
                LiftOnWater => Strings.Map_LiftOnWater,
                Block => Strings.Map_Block,
                Hole => Strings.Map_Hole,
                SpikeTop => Strings.Map_SpikeTop,
                Ceil => Strings.Map_Ceiling,
                BlazingImitateBox => Strings.Map_BlazingImitateBox,
                Blazing => Strings.Map_Blazing,
                BlazingLift => Strings.Map_BlazingLift,
                _ => Strings.Map_Unknown,
            };
        }
        return name + Strings.Map_Symbol9 + v.ToString(CultureInfo.InvariantCulture) + Strings.Map_Symbol10;
    }

    /// <summary>
    /// Same as M2Pt.calcConfig: lifts (non-slope lift) merge separately into lift; when the cell has another value greater than 4 the lift is void;
    /// when valid, the whole cell takes the lift's merged value. lift = -1 means void.
    /// </summary>
    private static void Contribute(int[,] main, int[,] lift, int x, int y, int v)
    {
        if (IsLift(v) && !IsSlope(v))
        {
            if (lift[x, y] >= 0) lift[x, y] = Merge(lift[x, y], v);
            return;
        }
        if (lift[x, y] >= 0 && v > Through) lift[x, y] = -1;
        main[x, y] = Merge(main[x, y], v);
    }

    private static void AddRect(int[,] main, int[,] lift, CmapElement element)
    {
        int x0 = (int)Math.Max(0, Math.Floor(element.X));
        int y0 = (int)Math.Max(0, Math.Floor(element.Y));
        int x1 = (int)Math.Min(main.GetLength(0), Math.Ceiling(element.X + element.Width));
        int y1 = (int)Math.Min(main.GetLength(1), Math.Ceiling(element.Y + element.Height));
        for (int y = y0; y < y1; y++)
        {
            for (int x = x0; x < x1; x++) Contribute(main, lift, x, y, Block);
        }
    }

    /// <summary>
    /// Adds the bytes of each occupied cell of a chip to the cells. Rotation only changes where values are read, not the byte values; flipping mirrors horizontally within the unrotated image
    /// and applies slopeFlip to slope bytes. The occupied grid's top-left is (X, Y).
    /// </summary>
    private static void AddChip(int[,] main, int[,] lift, CmapElement element, MapChipCatalog catalog)
    {
        MapChipInfo? chip = catalog.Resolve(element.Image);
        if (chip == null || chip.MeshType == 0) return;

        int cols = chip.Columns;
        int rows = chip.Rows;
        if (cols <= 0 || rows <= 0 || chip.Config.Length < cols * rows) return;

        int rot = ((element.Rotation % 4) + 4) % 4;
        bool sideways = (rot & 1) != 0;
        int footW = sideways ? rows : cols;
        int footH = sideways ? cols : rows;
        int left = (int)Math.Floor(element.X + 0.5);
        int top = (int)Math.Floor(element.Y + 0.5);
        int mapW = main.GetLength(0);
        int mapH = main.GetLength(1);

        for (int y = 0; y < footH; y++)
        {
            int gy = top + y;
            if (gy < 0 || gy >= mapH) continue;
            for (int x = 0; x < footW; x++)
            {
                int gx = left + x;
                if (gx < 0 || gx >= mapW) continue;

                ToImageCell(rot, x, y, cols, rows, out int cx, out int cy);
                if (element.Flip) cx = cols - 1 - cx;
                int v = chip.Config[cy * cols + cx];
                if (element.Flip && IsSlope(v)) v = SlopeFlip(v);
                if (v > 0) Contribute(main, lift, gx, gy, v);
            }
        }
    }

    /// <summary>
    /// After r clockwise rotations, (x, y) in the occupied grid corresponds to (cx, cy) in the unrotated image.
    /// cols and rows are the column and row counts of the unrotated image.
    /// </summary>
    private static void ToImageCell(int r, int x, int y, int cols, int rows, out int cx, out int cy)
    {
        switch (r)
        {
            case 1:
                cx = y;
                cy = rows - 1 - x;
                break;
            case 2:
                cx = cols - 1 - x;
                cy = rows - 1 - y;
                break;
            case 3:
                cx = cols - 1 - y;
                cy = x;
                break;
            default:
                cx = x;
                cy = y;
                break;
        }
    }

    /// <summary>CCON.calcConfig: merges two values. First orders them so c &lt;= nc; keeps c when equal or when nc is FRONT.</summary>
    private static int Merge(int c, int nc)
    {
        if (c > nc) (c, nc) = (nc, c);
        if (c == nc || nc == Front) return c;
        if (c == Empty || c == Through) return nc;
        if (c == Thunder && nc == Lift) return LiftOnThunder;
        if (c == Water && nc == Lift) return LiftOnWater;
        if ((c == GasStopper || c == MistfillStopper) && nc == Lift) return WaterCutLift;
        if (c == Water && nc == GasStopper) return WaterOnGasStopper;
        if ((c == Lift || c == LiftOnThunder) && nc == Spike) return Block;
        if ((c == Lift || c == LiftOnThunder) && nc == SpikeTop) return Ceil;
        if (IsLift(c) && !IsLift(nc)) return nc;
        if (IsSlope(c) && IsSlope(nc)) return MergeSlope(c, nc);
        return nc;
    }

    /// <summary>Chooses between two slopes by their left and right end heights; 128 (solid) on conflict.</summary>
    private static int MergeSlope(int c, int nc)
    {
        (float l1, float r1) = SlopeHeights(c);
        (float l2, float r2) = SlopeHeights(nc);
        if (l1 == l2) return r2 < r1 ? nc : c;
        if (r1 == r2) return l2 < l1 ? nc : c;
        if (l2 < l1 && r2 < r1) return nc;
        if (!(l2 > l1) || !(r2 > r1)) return Block;
        return c;
    }

    /// <summary>CCON.slopeFlip: swaps a slope's left and right.</summary>
    private static int SlopeFlip(int t) => t switch
    {
        64 => 97, 65 => 96, 66 => 100, 67 => 99, 68 => 98, 69 => 104, 70 => 103, 71 => 102, 72 => 101,
        73 => 109, 74 => 108, 75 => 107, 76 => 106, 77 => 105, 78 => 95, 79 => 92, 80 => 93, 81 => 94,
        92 => 79, 93 => 80, 94 => 81, 95 => 78, 96 => 65, 97 => 64, 98 => 68, 99 => 67, 100 => 66,
        101 => 72, 102 => 71, 103 => 70, 104 => 69, 105 => 77, 106 => 76, 107 => 75, 108 => 74, 109 => 73,
        _ => t,
    };

    private static bool IsSlope(int t) => t >= SlopeMin && t < SlopeMax;

    private static bool IsLiftSlope(int t) => t >= LiftSlopeMin && t < LiftSlopeMax;

    private static bool IsLift(int t) => t is 120 or 121 or 110 or 122 or 126 or 201 or 123 || IsLiftSlope(t);

    private static bool IsWater(int t) => t == Water || t == LiftOnWater;

    private static bool IsBox(int t) => t is 121 or 30 or 201 or 14 or 110 or 199;

    private static (float Left, float Right) SlopeHeights(int t)
        => t >= SlopeMin && t < SlopeMax ? SlopeTable[t - SlopeMin] : (0f, 0f);

    /// <summary>The layer's META contains fake, or no_consider_config is 1 (a bare key name counts as 1).</summary>
    private static bool IsExcludedLayer(string comment)
    {
        if (string.IsNullOrEmpty(comment)) return false;
        foreach (string raw in comment.Split('\n'))
        {
            string[] parts = raw.Trim().Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;
            if (parts[0] == "fake") return true;
            if (parts[0] == "no_consider_config" && (parts.Length == 1 || parts[1].Trim() == "1")) return true;
        }
        return false;
    }

    private static void DrawCell(DrawingContext dc, int v, Rect r)
    {
        if (IsSlope(v) && v != ImitateLiftBox)
        {
            DrawSlope(dc, v, r);
            return;
        }

        bool drawn = true;
        switch (v)
        {
            case Through:
                dc.DrawEllipse(FaintDot, null, Center(r), 2.5, 2.5);
                break;
            case Front:
                dc.DrawRectangle(null, FrontPen, Inset(r, 3));
                break;
            case Block:
                dc.DrawRectangle(SolidFill, null, r);
                break;
            case Ground:
                dc.DrawRectangle(GroundFill, null, r);
                dc.DrawLine(SurfacePen, r.TopLeft, r.TopRight);
                break;
            case Hole:
                dc.DrawRectangle(GroundFill, null, r);
                dc.DrawLine(SurfacePen, r.TopLeft, r.TopRight);
                dc.DrawEllipse(null, HolePen, Center(r), 4, 4);
                break;
            case Ceil:
                dc.DrawRectangle(CeilFill, null, r);
                dc.DrawLine(CeilPen, r.BottomLeft, r.BottomRight);
                break;
            case Fence:
                dc.DrawLine(FencePen, new Point(r.Left + r.Width / 2, r.Top), new Point(r.Left + r.Width / 2, r.Bottom));
                break;
            case Spike:
                DrawTeeth(dc, r, top: true);
                break;
            case SpikeTop:
                DrawTeeth(dc, r, top: false);
                break;
            case Thunder:
                dc.DrawRectangle(ThunderFill, null, r);
                break;
            case Blazing:
                dc.DrawRectangle(BlazeFill, null, r);
                break;
            default:
                drawn = false;
                break;
        }

        if (v == GasStopper || v == MistfillStopper || v == WaterOnGasStopper)
        {
            dc.DrawRectangle(null, GasPen, Inset(r, 2));
            drawn = true;
        }
        if (IsWater(v) || v == WaterOnGasStopper)
        {
            dc.DrawRectangle(WaterFill, null, r);
            drawn = true;
        }
        if (IsBox(v))
        {
            dc.DrawRectangle(null, v == BlazingLift || v == BlazingImitateBox ? BlazeLinePen : BoxPen, Inset(r, 2));
            drawn = true;
        }
        if (IsLift(v))
        {
            dc.DrawLine(LiftPen, r.TopLeft, r.TopRight);
            drawn = true;
        }
        if (!drawn) dc.DrawRectangle(null, UnknownPen, Inset(r, 1));
    }

    /// <summary>Slope: solid below the incline from left height l to right height r (lift slopes draw only the line).</summary>
    private static void DrawSlope(DrawingContext dc, int v, Rect r)
    {
        (float l, float rr) = SlopeHeights(v);
        var a = new Point(r.Left, r.Bottom - r.Height * l);
        var b = new Point(r.Right, r.Bottom - r.Height * rr);
        bool lift = IsLiftSlope(v);
        if (!lift)
        {
            var g = new StreamGeometry();
            using (StreamGeometryContext ctx = g.Open())
            {
                ctx.BeginFigure(a, true, true);
                ctx.LineTo(b, false, false);
                ctx.LineTo(r.BottomRight, false, false);
                ctx.LineTo(r.BottomLeft, false, false);
            }
            g.Freeze();
            dc.DrawGeometry(GroundFill, null, g);
        }
        dc.DrawLine(lift ? LiftPen : SurfacePen, a, b);
    }

    /// <summary>Spikes: teeth on the top edge when top is true (upright spikes), otherwise on the bottom edge (hanging spikes).</summary>
    private static void DrawTeeth(DrawingContext dc, Rect r, bool top)
    {
        const int teeth = 4;
        double baseY = top ? r.Top : r.Bottom;
        double tipY = top ? r.Top + 7 : r.Bottom - 7;
        double step = r.Width / teeth;
        for (int i = 0; i < teeth; i++)
        {
            double x = r.Left + i * step;
            dc.DrawLine(SpikePen, new Point(x, baseY), new Point(x + step / 2, tipY));
            dc.DrawLine(SpikePen, new Point(x + step / 2, tipY), new Point(x + step, baseY));
        }
    }

    private static Point Center(Rect r) => new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);

    private static Rect Inset(Rect r, double d) => new Rect(r.Left + d, r.Top + d, r.Width - 2 * d, r.Height - 2 * d);

    private static Brush Solid(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen MakePen(Brush brush, double thickness, DashStyle? dash = null)
    {
        var pen = new Pen(brush, thickness);
        if (dash != null) pen.DashStyle = dash;
        pen.Freeze();
        return pen;
    }
}
