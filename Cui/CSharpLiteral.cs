using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace CradleToolkit.Cui;

/// <summary>Literal escaping and identifier checks used when generating C# source.</summary>
internal static class CSharpLiteral
{
    // C# identifier: starts with a letter or underscore, followed by letters, digits and underscores (Unicode, so Chinese works too).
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

    /// <summary>C# reserved keywords (cannot be used directly as identifiers).</summary>
    public static bool IsKeyword(string name) => Keywords.Contains(name);

    /// <summary>Usable directly as a C# identifier: well-formed and not a keyword.</summary>
    public static bool IsIdentifier(string name) => !string.IsNullOrEmpty(name) && IdentifierPattern.IsMatch(name) && !Keywords.Contains(name);

    /// <summary>Usable as a type name: one or more identifiers joined by dots, optionally prefixed with <c>global::</c>.</summary>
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

    /// <summary>Escapes into a form that fits directly in a C# double-quoted string literal; null is treated as an empty string.</summary>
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
                    // Other control characters and line separators are written as \uXXXX, otherwise a regular string literal would break across lines.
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
    /// Turns any name into a valid C# identifier: characters other than letters, digits and underscores become underscores, and a leading digit gets an underscore in front; an empty name returns "Unnamed".
    /// When the result is a C# keyword, an underscore is appended (not <c>@</c>). When the result will get a prefix, suffix or be uppercased, use <see cref="SanitizeIdentifierPart"/>.
    /// </summary>
    public static string SanitizeIdentifier(string name)
    {
        string result = SanitizeIdentifierPart(name);
        return Keywords.Contains(result) ? result + "_" : result;
    }

    /// <summary>
    /// Same as <see cref="SanitizeIdentifier"/>, but keywords are returned unchanged: for places that add a prefix or suffix ("On" + name + "Click", name + "ViewModel") or uppercase the result,
    /// which is no longer a keyword afterwards, so these names in existing projects do not change.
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
