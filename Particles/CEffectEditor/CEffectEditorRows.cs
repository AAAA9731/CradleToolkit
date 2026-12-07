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
            CEffectSectionKind.Timeline => "Timeline",
            CEffectSectionKind.AttackGhost => "Attack ghost",
            _ => "Particle",
        };
        Name = section.Key;
        Line = section.Line;
        LineLabel = "line " + section.Line.ToString(CultureInfo.InvariantCulture);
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
