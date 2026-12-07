using System;
using System.Globalization;

namespace CradleToolkit.Map.Rendering;

/// <summary>
/// Layer META (layer.comment, one "key value" per line). Keeps only keys that affect draw routing and visibility.
/// A bare key name (such as light, ground) counts as 1.
/// </summary>
internal sealed class MapLayerMeta
{
    public bool SuperBackground { get; private set; }

    public bool Background { get; private set; }

    public bool Ground { get; private set; }

    /// <summary>overtop: 0 none, 1 T2TT, 2 ALLTT, 3 ALLT (overtop 3 or -1).</summary>
    public int Overtop { get; private set; }

    public bool OnLight { get; private set; }

    public bool Lt2Top { get; private set; }

    public bool Lt2Ground { get; private set; }

    public bool NoDraw { get; private set; }

    public static MapLayerMeta Parse(string comment)
    {
        var meta = new MapLayerMeta();
        if (string.IsNullOrEmpty(comment)) return meta;

        foreach (string raw in comment.Split('\n'))
        {
            string[] parts = raw.Trim().Split(new[] { ' ', '\t' }, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;

            string key = parts[0];
            string value = parts.Length > 1 ? parts[1].Trim() : "1";
            int number = ParseInt(value);
            switch (key)
            {
                case "background":
                    meta.Background = number != 0;
                    meta.SuperBackground = ParseFloat(value) >= 2f;
                    break;
                case "ground":
                    meta.Ground = number != 0;
                    break;
                case "overtop":
                    meta.Overtop = number switch
                    {
                        1 => 1,
                        2 => 2,
                        3 => 3,
                        -1 => 3,
                        _ => 0,
                    };
                    break;
                case "light":
                    meta.OnLight = number != 0;
                    break;
                case "lt2top":
                    meta.Lt2Top = number != 0;
                    break;
                case "lt2ground":
                    meta.Lt2Ground = number != 0;
                    break;
                case "no_draw":
                    meta.NoDraw = number != 0;
                    break;
            }
        }
        return meta;
    }

    private static int ParseInt(string value)
        => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : 0;

    private static float ParseFloat(string value)
        => float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;
}

/// <summary>
/// Converts layer META and chip flags into draw batches.
/// Indices of the mesh table s follow the parameter order of M2Puts.fineDrawLayerTarget (MdB, MdG, MdT, MdLB, MdLT, MdTT);
/// values are where each index's mesh actually goes. Each assignment mirrors a pointer assignment in the game; the order must not change.
/// </summary>
internal static class MapLayerRouting
{
    private const int GB = 0;
    private const int GG = 1;
    private const int GT = 2;
    private const int GL = 3;
    private const int GLT = 4;
    private const int GTT = 5;

    // The five parts of a chip: background, ground, top, light, overlay.
    private static readonly int[] PartGrid = { GB, GG, GT, GL, GTT };

    /// <summary>Computes the mesh table from layer META (M2MapLayer.reentryAllChips).</summary>
    public static int[] LayerGrids(MapLayerMeta meta)
    {
        int[] s = { GB, GG, GT, GL, GLT, GTT };

        if (meta.SuperBackground)
        {
            s[GL] = s[GB]; s[GLT] = s[GL]; s[GTT] = s[GLT]; s[GT] = s[GTT]; s[GG] = s[GT];
        }
        else if (meta.Background)
        {
            s[GTT] = s[GB]; s[GT] = s[GTT]; s[GG] = s[GT]; s[GLT] = s[GL];
        }
        else if (meta.Ground)
        {
            s[GB] = s[GG]; s[GTT] = s[GB]; s[GT] = s[GTT]; s[GL] = s[GLT];
        }
        else if (meta.Overtop == 2)
        {
            s[GB] = s[GTT]; s[GT] = s[GB]; s[GG] = s[GT]; s[GL] = s[GLT];
        }
        else if (meta.Overtop == 1)
        {
            s[GT] = s[GTT]; s[GL] = s[GLT];
        }
        else if (meta.Overtop == 3)
        {
            s[GTT] = s[GT]; s[GB] = s[GTT]; s[GG] = s[GB]; s[GLT] = s[GL];
        }
        else if (meta.OnLight)
        {
            s[GB] = s[GL]; s[GT] = s[GB]; s[GG] = s[GT];
        }

        if (meta.Lt2Top)
        {
            s[GLT] = s[GT]; s[GL] = s[GLT];
        }
        if (meta.Lt2Ground)
        {
            s[GLT] = s[GG]; s[GL] = s[GLT];
        }
        return s;
    }

    /// <summary>Adjusts the mesh table by the chip's META flags (M2Puts.fineDrawLayerTarget).</summary>
    /// <param name="meshType">0 and 1 are B, 2 is G, 3 is T.</param>
    public static void ApplyChipFlags(int[] s, int meshType, bool lit, bool overtop, bool merge)
    {
        if (merge)
        {
            if (lit)
            {
                if (meshType >= 2)
                {
                    s[GL] = s[GLT]; s[GT] = s[GL]; s[GG] = s[GT]; s[GB] = s[GG];
                }
                else
                {
                    s[GLT] = s[GL]; s[GT] = s[GLT]; s[GG] = s[GT]; s[GB] = s[GG];
                }
            }
            else if (overtop)
            {
                s[GT] = s[GTT]; s[GG] = s[GT]; s[GB] = s[GG]; s[GL] = s[GLT];
            }
            else if (meshType == 3)
            {
                s[GG] = s[GT]; s[GB] = s[GG];
            }
            else if (meshType == 2)
            {
                s[GT] = s[GG]; s[GB] = s[GT];
            }
            else
            {
                s[GT] = s[GB]; s[GG] = s[GT];
            }
        }

        if (lit)
        {
            // Light's L goes to the game's MyDrawerL (MyDrawerLT for overlays), bypassing layer routing.
            int physical = overtop ? GLT : GL;
            s[GB] = physical; s[GG] = physical; s[GL] = physical;
            s[GT] = GLT; s[GTT] = GLT;
        }

        if (merge) return;

        if (overtop)
        {
            s[GL] = s[GLT];
            if (meshType == 3) s[GT] = s[GTT];
            else if (meshType == 2) s[GG] = s[GTT];
            else s[GB] = s[GTT];
        }
        else if (meshType == 2)
        {
            s[GL] = s[GLT];
        }
    }

    /// <summary>Part of the main image: 0 background (mesh 0, 1), 1 ground (mesh 2), 2 top (mesh 3).</summary>
    public static int MainPart(int meshType) => meshType <= 1 ? 0 : meshType - 1;

    /// <summary>Part for an extra layer kind; -1 for unknown kinds.</summary>
    public static int ExtraPart(string kind) => kind switch
    {
        "background" => 0,
        "ground" => 1,
        "top" => 2,
        "light" => 3,
        "overtop" => 4,
        _ => -1,
    };

    /// <summary>Draw batch a part goes to.</summary>
    public static MapBatch PartBatch(int[] s, int part) => ToBatch(s[PartGrid[part]]);

    private static MapBatch ToBatch(int grid) => grid switch
    {
        GB => MapBatch.B,
        GG => MapBatch.G,
        GT => MapBatch.T,
        GL => MapBatch.L,
        GLT => MapBatch.LT,
        _ => MapBatch.TT,
    };
}
