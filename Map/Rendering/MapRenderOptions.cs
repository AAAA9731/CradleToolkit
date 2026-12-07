using System;

namespace CradleToolkit.Map.Rendering;

/// <summary>Options for building draw items.</summary>
public sealed class MapRenderOptions
{
    /// <summary>Layer visibility by layer index. All visible when null.</summary>
    public Func<int, bool>? LayerVisible { get; set; }

    /// <summary>When true, invisible chips are drawn as dashed boxes.</summary>
    public bool ShowInvisible { get; set; }

    /// <summary>
    /// When true, no_draw layers are drawn at 30% opacity; when false, the whole layer is not drawn (as in the game).
    /// </summary>
    public bool DimNoDrawLayers { get; set; }
}
