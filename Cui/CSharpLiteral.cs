using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace CradleToolkit.Cui;

/// <summary>生成 C# 源码时用的字面量转义和标识符检查。</summary>
internal static class CSharpLiteral
{
    // C# 标识符：字母或下划线开头，后面是字母、数字、下划线（Unicode，中文也行）。
    private static readonly Regex IdentifierPattern = new Regex(@"^[\p{L}\p{Nl}_][\p{L}\p{Nl}\p{Mn}\p{Mc}\p{Nd}\p{Pc}\p{Cf}]*$");

    private static readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
        "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
        "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
        "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
        "using", "virtual", "void", "volatile", "while",
    };

    /// <summary>C# 的保留关键字（不能直接当标识符）。</summary>
    public static bool IsKeyword(string name) => Keywords.Contains(name);

    /// <summary>能直接当 C# 标识符用：格式对，又不是关键字。</summary>
    public static bool IsIdentifier(string name) => !string.IsNullOrEmpty(name) && IdentifierPattern.IsMatch(name) && !Keywords.Contains(name);

    /// <summary>能当类型名用：一个或几个用点连起来的标识符，前面可以有 <c>global::</c>。</summary>
    public static bool IsQualifiedName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        if (name.StartsWith("global::", StringComparison.Ordinal))
            name = name.Substring("global::".Length);
        foreach (string part in name.Split('.'))
        {
            if (!IsIdentifier(part))
                return false;
        }

        return true;
    }

    /// <summary>转义成能直接塞进 C# 双引号字符串字面量里的形式；null 视作空串。</summary>
    public static string Escape(string value)
    {
        var sb = new System.Text.StringBuilder((value ?? "").Length);
        foreach (char c in value ?? "")
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    // 其余控制字符和行分隔符写成 \uXXXX，不然普通字符串字面量会断行。
                    if (char.IsControl(c) || c == '\u2028' || c == '\u2029')
                        sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else
                        sb.Append(c);
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// 任意名字变成合法的 C# 标识符：字母、数字、下划线以外的换成下划线，数字开头时前面加下划线；空名字返回 "Unnamed"。
    /// 结果是 C# 关键字时在后面加下划线（不加 <c>@</c>）。结果要再拼前缀、后缀或转大写的，用 <see cref="SanitizeIdentifierPart"/>。
    /// </summary>
    public static string SanitizeIdentifier(string name)
    {
        string result = SanitizeIdentifierPart(name);
        return Keywords.Contains(result) ? result + "_" : result;
    }

    /// <summary>
    /// 同 <see cref="SanitizeIdentifier"/>，但关键字原样返回：给还要拼前缀、后缀（"On" + 名字 + "Click"、名字 + "ViewModel"）或转大写的地方用，
    /// 拼完已经不是关键字了，这样已有项目里这些名字也不会变。
    /// </summary>
    public static string SanitizeIdentifierPart(string name)
    {
        if (string.IsNullOrEmpty(name)) return "Unnamed";

        var sb = new System.Text.StringBuilder(name.Length + 1);
        foreach (char c in name)
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');

        if (char.IsDigit(sb[0])) sb.Insert(0, '_');
        return sb.ToString();
    }
}
