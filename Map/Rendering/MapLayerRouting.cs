using System;
using System.Globalization;

namespace CradleToolkit.Map.Rendering;

/// <summary>
/// 图层 META（layer.comment，每行 "键 值"）。只保留影响绘制路由和可见性的键。
/// 只写键名（如 light、ground）时值按 1 处理。
/// </summary>
internal sealed class MapLayerMeta
{
    public bool SuperBackground { get; private set; }

    public bool Background { get; private set; }

    public bool Ground { get; private set; }

    /// <summary>overtop：0 无，1 T2TT，2 ALLTT，3 ALLT（overtop 3 或 -1）。</summary>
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
/// 把图层 META 和芯片标志换算成绘制批次。
/// 网格表 s 的下标是 M2Puts.fineDrawLayerTarget 的参数顺序（MdB, MdG, MdT, MdLB, MdLT, MdTT），
/// 值是该下标对应的网格实际去向。每条赋值对应游戏端的指针赋值，顺序不能变。
/// </summary>
internal static class MapLayerRouting
{
    private const int GB = 0;
    private const int GG = 1;
    private const int GT = 2;
    private const int GL = 3;
    private const int GLT = 4;
    private const int GTT = 5;

    // 芯片的五个部分：背景、地面、顶层、光照、覆盖层。
    private static readonly int[] PartGrid = { GB, GG, GT, GL, GTT };

    /// <summary>按图层 META 算出网格表（M2MapLayer.reentryAllChips）。</summary>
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

    /// <summary>按芯片的 META 标志修改网格表（M2Puts.fineDrawLayerTarget）。</summary>
    /// <param name="meshType">0、1 为 B，2 为 G，3 为 T。</param>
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
            // 光照的 L 落到游戏的 MyDrawerL（覆盖层为 MyDrawerLT），不经过图层路由。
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

    /// <summary>主图所在的部分：0 背景（mesh 0、1），1 地面（mesh 2），2 顶层（mesh 3）。</summary>
    public static int MainPart(int meshType) => meshType <= 1 ? 0 : meshType - 1;

    /// <summary>附加层种类对应的部分；未知种类返回 -1。</summary>
    public static int ExtraPart(string kind) => kind switch
    {
        "background" => 0,
        "ground" => 1,
        "top" => 2,
        "light" => 3,
        "overtop" => 4,
        _ => -1,
    };

    /// <summary>部分落到的绘制批次。</summary>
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
