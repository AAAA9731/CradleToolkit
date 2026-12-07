using CradleLoader.Particles;
using System.Globalization;
using CradleToolkit.Localization;

namespace CradleToolkit.Particles.CEffectEditor;

/// <summary>A row in the "Effects in this file" list, for one section header in the source.</summary>
internal sealed class CEffectSectionRow
{
    internal CEffectSectionRow(CEffectSection section)
    {
        Kind = section.Kind;
        KindLabel = section.Kind switch
        {
            CEffectSectionKind.Timeline => Strings.Particles_Timeline2,
            CEffectSectionKind.AttackGhost => Strings.Particles_AttackGhost2,
            _ => Strings.Particles_Particle2,
        };
        Name = section.Key;
        Line = section.Line;
        LineLabel = string.Format(Strings.Particles_LineNumber, section.Line.ToString(CultureInfo.InvariantCulture));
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
