namespace CradleToolkit.Cui;

/// <summary>生成 C# 源码文本时共用的字面量转义和标识符净化，各生成器都用这一份。</summary>
internal static class CSharpLiteral
{
    /// <summary>转义成能直接塞进 C# 双引号字符串字面量里的形式；null 视作空串。</summary>
    public static string Escape(string value) =>
        (value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>
    /// 把任意名字（元素 Name、图节点 key）压成合法的 C# 标识符：非字母数字下划线一律换成
    /// 下划线，开头是数字时再补一个下划线前缀。空名字返回 "Unnamed"。
    /// </summary>
    public static string SanitizeIdentifier(string name)
    {
        if (string.IsNullOrEmpty(name)) return "Unnamed";

        var sb = new System.Text.StringBuilder(name.Length + 1);
        foreach (char c in name)
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');

        if (char.IsDigit(sb[0])) sb.Insert(0, '_');
        return sb.ToString();
    }
}
