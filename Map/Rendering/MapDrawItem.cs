using System.Windows;
using System.Windows.Media;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Assets;

namespace CradleToolkit.Map.Rendering;

/// <summary>Kind of draw item.</summary>
public enum MapDrawKind
{
    /// <summary>Map background color, a rectangle covering the whole map.</summary>
    Background,

    /// <summary>Main image of a chip element.</summary>
    Chip,

    /// <summary>Extra layers of a chip (background, ground, top, light, overlay).</summary>
    ChipExtra,

    /// <summary>Main image of a picture element.</summary>
    Picture,

    /// <summary>Gradient (gradation).</summary>
    Gradation,

    /// <summary>Placeholder box for a sub-map (subMap).</summary>
    SubMapMarker,

    /// <summary>The chip image is not in the catalog; draws a placeholder box of visualWidth x visualHeight cells.</summary>
    MissingImage,
}

/// <summary>
/// Draw batches; the enum order is the back-to-front drawing order.
/// BGrd, GGrd, TGrd, UGrd are the BACK, GROUND, TOP, SKY meshes of gradients.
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
/// One draw item. Coordinates are in map pixels; angles are in degrees, clockwise positive.
/// Chip items are drawn by flipping horizontally per FlipX, then rotating by Rotation around (CenterX, CenterY).
/// </summary>
public sealed class MapDrawItem
{
    public MapDrawKind Kind { get; internal set; }

    public MapBatch Batch { get; internal set; }

    /// <summary>Layer index (order of layers in the .cmap); -1 for the background.</summary>
    public int LayerIndex { get; internal set; }

    /// <summary>Index of the element in its layer; -1 for the background. Extra layers use their element's index.</summary>
    public int ElementIndex { get; internal set; }

    public CmapElement? Element { get; internal set; }

    /// <summary>Chip info; null for elements with missing images.</summary>
    public MapChipInfo? Chip { get; internal set; }

    /// <summary>ChipExtra only.</summary>
    public MapChipExtra? Extra { get; internal set; }

    /// <summary>Center of the image (or rectangle).</summary>
    public double CenterX { get; internal set; }

    public double CenterY { get; internal set; }

    /// <summary>Clockwise angle. Quadrant count times 90 for chips, the rotation in degrees for pictures.</summary>
    public double Rotation { get; internal set; }

    public bool FlipX { get; internal set; }

    /// <summary>0 to 1. Already includes the factor for no_draw layers (0.3) and for family "shadow" (0.5).</summary>
    public double Opacity { get; internal set; }

    /// <summary>Draw width when unrotated (pixels).</summary>
    public double Width { get; internal set; }

    public double Height { get; internal set; }

    /// <summary>Bounding rectangle after rotation (map pixels), for clipping and hit testing.</summary>
    public Rect Bounds { get; internal set; }

    /// <summary>With ShowInvisible, invisible chips draw only a dashed box, not the image.</summary>
    public bool IsOutline { get; internal set; }

    /// <summary>Background only: the map background color.</summary>
    public Color Color { get; internal set; }
}
