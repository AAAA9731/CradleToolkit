using System;
using System.Collections.Generic;
using CradleLoader.Magic.Authoring;
using CradleToolkit.Magic.Generation;

namespace CradleToolkit.Magic;

/// <summary>自定义静态属性的问题种类。</summary>
internal enum MagicPropertyIssueKind
{
    /// <summary>名字不是合法的 C# 标识符（或是关键字）。</summary>
    InvalidName,

    /// <summary>名字和另一行重复。</summary>
    DuplicateName,

    /// <summary>名字和生成的成员或类名同名。</summary>
    ReservedName,

    /// <summary>值和类型对不上；Float 的 NaN 和无穷也算。</summary>
    ValueMismatch,
}

/// <summary>一条问题：第 <see cref="Index"/> 行（从 0 数）的 <see cref="Kind"/> 问题。</summary>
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
/// 自定义静态属性的校验，编辑器（表格的红字）和生成器（报错）共用同一份规则，两边不会各说各话。
///
/// 数字类型只认有限值：<c>NaN</c>、<c>Infinity</c> 能被 float.TryParse 解析出来，但写进生成代码就是 <c>NaNf</c>，编译不过。
/// </summary>
internal static class MagicCustomPropertyRules
{
    /// <summary>检查一组自定义属性；没有问题时返回空列表。同名的每一行都会各报一条。</summary>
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

    /// <summary>该文本作为该类型的值是否合法。Float 必须是有限数；String 只拒绝 null（按空串处理）。</summary>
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

    /// <summary>基本浮点字段和 Float 属性共用：NaN 与无穷都不是能写进生成代码的值。</summary>
    internal static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

    /// <summary>生成器报错用的一句话，说清是哪个属性、哪里不对。</summary>
    internal static string Describe(MagicCustomProperty property, MagicPropertyIssueKind kind)
    {
        string name = property.Name ?? string.Empty;
        switch (kind)
        {
            case MagicPropertyIssueKind.InvalidName:
                return "Property name '" + name + "' is not a valid C# identifier; rename it.";

            case MagicPropertyIssueKind.DuplicateName:
                return "Property name '" + name + "' is used more than once; names must be unique.";

            case MagicPropertyIssueKind.ReservedName:
                return "Property '" + name + "' has a name the generated class already uses; rename it.";

            default:
                return "Property '" + name + "' has value '" + (property.Value ?? string.Empty) + "', which is not a valid "
                    + MagicPropertyValue.TypeToText(property.Type) + " value.";
        }
    }

    /// <summary>有问题的第一条，转成生成器的报错文字；没有问题时为 null。</summary>
    internal static string? FirstProblem(IReadOnlyList<MagicCustomProperty> properties, string className)
    {
        List<MagicPropertyIssue> issues = Check(properties, className);
        return issues.Count == 0 ? null : Describe(properties[issues[0].Index], issues[0].Kind);
    }
}
