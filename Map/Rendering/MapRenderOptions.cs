using System;

namespace CradleToolkit.Map.Rendering;

/// <summary>构建绘制项时的选项。</summary>
public sealed class MapRenderOptions
{
    /// <summary>图层可见性，参数为图层下标。为 null 时全部可见。</summary>
    public Func<int, bool>? LayerVisible { get; set; }

    /// <summary>为 true 时，invisible 芯片画成虚线框。</summary>
    public bool ShowInvisible { get; set; }

    /// <summary>
    /// 为 true 时，no_draw 图层以 30% 不透明度画出；为 false 时整层不画（与游戏一致）。
    /// </summary>
    public bool DimNoDrawLayers { get; set; }
}
