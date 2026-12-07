using System;
using System.Collections.Generic;
using CradleLoader.Magic.Authoring;
using CradleToolkit.Magic.Generation;
using CradleToolkit.Localization;

namespace CradleToolkit.Magic;

/// <summary>Kinds of problems with custom static properties.</summary>
internal enum MagicPropertyIssueKind
{
    /// <summary>The name is not a valid C# identifier (or is a keyword).</summary>
    InvalidName,

    /// <summary>The name duplicates another row.</summary>
    DuplicateName,

    /// <summary>The name matches a generated member or the class name.</summary>
    ReservedName,

    /// <summary>The value does not match the type; NaN and infinity count for Float.</summary>
    ValueMismatch,
}

/// <summary>One problem: a <see cref="Kind"/> problem on row <see cref="Index"/> (0-based).</summary>
internal readonly struct MagicPropertyIssue
{
    public MagicPropertyIssue(int index, MagicPropertyIssueKind kind)
    {
        Index = index;
        Kind = kind;
    }

    public int Index { get; }

    public MagicPropertyIssueKind Kind { get; }
}

/// <summary>
/// Validation of custom static properties, shared by the editor (red text in the grid) and the generator (errors), so both report the same thing.
///
/// Numeric types accept only finite values: <c>NaN</c> and <c>Infinity</c> parse with float.TryParse but become <c>NaNf</c> in generated code, which does not compile.
/// </summary>
internal static class MagicCustomPropertyRules
{
    /// <summary>Checks a set of custom properties; returns an empty list when there are no problems. Every row with a duplicate name gets its own problem.</summary>
    internal static List<MagicPropertyIssue> Check(IReadOnlyList<MagicCustomProperty> properties, string className)
    {
        var issues = new List<MagicPropertyIssue>();

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (MagicCustomProperty property in properties)
        {
            string name = property.Name ?? string.Empty;
            if (name.Length > 0)
            {
                counts[name] = counts.TryGetValue(name, out int count) ? count + 1 : 1;
            }
        }

        for (int i = 0; i < properties.Count; i++)
        {
            MagicCustomProperty property = properties[i];
            string name = property.Name ?? string.Empty;

            if (!MagicIdentifier.IsValidName(name))
            {
                issues.Add(new MagicPropertyIssue(i, MagicPropertyIssueKind.InvalidName));
            }

            if (name.Length > 0 && counts[name] > 1)
            {
                issues.Add(new MagicPropertyIssue(i, MagicPropertyIssueKind.DuplicateName));
            }

            if (name.Length > 0 && MagicCSharpEmitter.IsReservedMemberName(name, className))
            {
                issues.Add(new MagicPropertyIssue(i, MagicPropertyIssueKind.ReservedName));
            }

            if (!IsValidValue(property.Type, property.Value))
            {
                issues.Add(new MagicPropertyIssue(i, MagicPropertyIssueKind.ValueMismatch));
            }
        }

        return issues;
    }

    /// <summary>Whether the text is a valid value of the type. Float must be finite; String rejects only null (treated as empty).</summary>
    internal static bool IsValidValue(MagicPropertyType type, string? text)
    {
        string value = text ?? string.Empty;
        if (!MagicPropertyValue.IsValid(type, value))
        {
            return false;
        }

        return type != MagicPropertyType.Float
            || (MagicPropertyValue.TryParseFloat(value, out float number) && IsFinite(number));
    }

    /// <summary>Shared by basic float fields and Float properties: NaN and infinity cannot be written into generated code.</summary>
    internal static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    /// <summary>A one-line generator error naming the property and what is wrong.</summary>
    internal static string Describe(MagicCustomProperty property, MagicPropertyIssueKind kind)
    {
        string name = property.Name ?? string.Empty;
        switch (kind)
        {
            case MagicPropertyIssueKind.InvalidName:
                return Strings.Magic_PropertyName + name + Strings.Magic_IsNotAValidCIdentifier;

            case MagicPropertyIssueKind.DuplicateName:
                return Strings.Magic_PropertyName + name + Strings.Magic_IsUsedMoreThanOnceNames;

            case MagicPropertyIssueKind.ReservedName:
                return Strings.Magic_Property + name + Strings.Magic_HasANameTheGeneratedClass;

            default:
                return Strings.Magic_Property + name + Strings.Magic_HasValue + (property.Value ?? string.Empty) + Strings.Magic_WhichIsNotAValid
                    + MagicPropertyValue.TypeToText(property.Type) + Strings.Magic_Value2;
        }
    }

    /// <summary>The first problem as generator error text; null when there are no problems.</summary>
    internal static string? FirstProblem(IReadOnlyList<MagicCustomProperty> properties, string className)
    {
        List<MagicPropertyIssue> issues = Check(properties, className);
        return issues.Count == 0 ? null : Describe(properties[issues[0].Index], issues[0].Kind);
    }
}
