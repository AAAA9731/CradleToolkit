using System.Windows;
using System.Windows.Media;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Assets;

namespace CradleToolkit.Map.Rendering;

/// <summary>绘制项的种类。</summary>
public enum MapDrawKind
{
    /// <summary>地图背景色，整张地图的矩形。</summary>
    Background,

    /// <summary>chip 元素的主图。</summary>
    Chip,

    /// <summary>芯片的附加层（背景、地面、顶层、光照、覆盖层）。</summary>
    ChipExtra,

    /// <summary>picture 元素的主图。</summary>
    Picture,

    /// <summary>渐变（gradation）。</summary>
    Gradation,

    /// <summary>子地图（subMap）占位框。</summary>
    SubMapMarker,

    /// <summary>芯片图不在目录里；画 visualWidth x visualHeight 格的占位框。</summary>
    MissingImage,
}

/// <summary>
/// 绘制批次，枚举顺序即由后往前的绘制顺序。
/// BGrd、GGrd、TGrd、UGrd 是渐变的 BACK、GROUND、TOP、SKY 网格。
/// </summary>
public enum MapBatch
{
    Background,
    UGrd,
    B,
    BGrd,
    G,
    GGrd,
    T,
    TGrd,
    L,
    TT,
    LT,
}

/// <summary>
/// 一个绘制项。坐标单位是地图像素；角度是度，顺时针为正。
/// 芯片类项的绘制方式：先按 FlipX 水平翻转，再绕 (CenterX, CenterY) 旋转 Rotation。
/// </summary>
public sealed class MapDrawItem
{
    public MapDrawKind Kind { get; internal set; }

    public MapBatch Batch { get; internal set; }

    /// <summary>图层下标（.cmap 中 layer 的顺序）；背景为 -1。</summary>
    public int LayerIndex { get; internal set; }

    /// <summary>元素在图层中的下标；背景为 -1。附加层用所属元素的下标。</summary>
    public int ElementIndex { get; internal set; }

    public CmapElement? Element { get; internal set; }

    /// <summary>芯片信息；缺图的元素为 null。</summary>
    public MapChipInfo? Chip { get; internal set; }

    /// <summary>仅 ChipExtra。</summary>
    public MapChipExtra? Extra { get; internal set; }

    /// <summary>图像（或矩形）中心。</summary>
    public double CenterX { get; internal set; }

    public double CenterY { get; internal set; }

    /// <summary>顺时针角度。芯片为象限数乘 90，图片为 rotation 的度数。</summary>
    public double Rotation { get; internal set; }

    public bool FlipX { get; internal set; }

    /// <summary>0 到 1。已包含 no_draw 图层的系数（0.3）和 family "shadow" 的系数（0.5）。</summary>
    public double Opacity { get; internal set; }

    /// <summary>未旋转时的绘制宽度（像素）。</summary>
    public double Width { get; internal set; }

    public double Height { get; internal set; }

    /// <summary>旋转后的外接矩形（地图像素），用于裁剪和点选。</summary>
    public Rect Bounds { get; internal set; }

    /// <summary>invisible 芯片在 ShowInvisible 时只画虚线框，不画图像。</summary>
    public bool IsOutline { get; internal set; }

    /// <summary>仅 Background：地图背景色。</summary>
    public Color Color { get; internal set; }
}
