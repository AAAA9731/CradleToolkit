using CradleLoader.Particles;
using System.Globalization;

namespace CradleToolkit.Particles.CEffectEditor;

/// <summary>"Effects in this file" 列表的一行，对应源码里的一处分节头。</summary>
internal sealed class CEffectSectionRow
{
    internal CEffectSectionRow(CEffectSection section)
    {
        Kind = section.Kind;
        KindLabel = section.Kind switch
        {
            CEffectSectionKind.Timeline => "Timeline",
            CEffectSectionKind.AttackGhost => "Attack ghost",
            _ => "Particle",
        };
        Name = section.Key;
        Line = section.Line;
        LineLabel = "line " + section.Line.ToString(CultureInfo.InvariantCulture);
    }

    internal CEffectSectionKind Kind { get; }

    /// <summary>种类名：Particle / Timeline / Attack ghost。</summary>
    public string KindLabel { get; }

    /// <summary>分节键名，不含 SETTER. 和 AGD. 前缀。</summary>
    public string Name { get; }

    /// <summary>分节头所在行，从 1 开始。</summary>
    internal int Line { get; }

    public string LineLabel { get; }
}
