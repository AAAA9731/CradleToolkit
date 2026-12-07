using CradleLoader.Particles;
using System.Globalization;

namespace CradleToolkit.Particles.CEffectEditor;

/// <summary>A row in the "Effects in this file" list, for one section header in the source.</summary>
internal sealed class CEffectSectionRow
{
    internal CEffectSectionRow(CEffectSection section)
    {
        Kind = section.Kind;
        KindLabel = section.Kind switch
        {
            CEffectSectionKind.Timeline => "时间线",
            CEffectSectionKind.AttackGhost => "攻击残影",
            _ => "粒子",
        };
        Name = section.Key;
        Line = section.Line;
        LineLabel = "第 " + section.Line.ToString(CultureInfo.InvariantCulture) + " 行";
    }

    internal CEffectSectionKind Kind { get; }

    /// <summary>Kind name: Particle / Timeline / Attack ghost.</summary>
    public string KindLabel { get; }

    /// <summary>Section key name, without the SETTER. and AGD. prefixes.</summary>
    public string Name { get; }

    /// <summary>Line of the section header, 1-based.</summary>
    internal int Line { get; }

    public string LineLabel { get; }
}
