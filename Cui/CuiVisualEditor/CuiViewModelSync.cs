using EnvDTE;
using Microsoft.VisualStudio.Shell;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// .cui 的视图模型类：找源文件、新建、列出属性、补属性、挂到 .cui 下面。
/// 约定 Foo.cui 的视图模型是同目录的 FooViewModel.cs（类名 FooViewModel），新建 .cui 时由项模板一起建好。
/// 源码用正则扫，只认"public 类型 名字 {"或"public 类型 名字 =>"这种写法的属性，和 CSharpResourceScanner 一样不接 Roslyn。
/// </summary>
internal static class CuiViewModelSync
{
    public const string Suffix = "ViewModel";

    static readonly Regex PropertyPattern = new Regex(
        @"public\s+(?:(?:new|virtual|override|sealed|static|required)\s+)*(?<type>[A-Za-z_][\w.]*(?:<[^;{}()=]*?>)?(?:\[\])?\??)\s+(?<name>[A-Za-z_]\w*)\s*(?:\{|=>)",
        RegexOptions.CultureInvariant);

    static readonly Regex NamespacePattern = new Regex(@"^\s*namespace\s+(?<ns>[\w.]+)\s*[;{]", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    // 不锚定行首：`namespace A { namespace B {` 写在同一行时，后面的声明也要算进去。
    static readonly Regex NamespaceDeclaration = new Regex(@"\bnamespace\s+[\w.]+\s*[;{]", RegexOptions.CultureInvariant);

    // 数 namespace 前先去掉注释和字符串，注释里写的 "namespace X;" 不算。
    static readonly Regex CommentOrString = new Regex(
        @"//[^\n]*|/\*.*?\*/|@""(?:[^""]|"""")*""|""(?:\\.|[^\\""\n])*""|'(?:\\.|[^\\'\n])'",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>Foo.cui → FooViewModel。</summary>
    public static string DefaultClassName(string cuiPath) => CSharpLiteral.SanitizeIdentifierPart(Path.GetFileNameWithoutExtension(cuiPath)) + Suffix;

    /// <summary>类型全名里最后一段（类名）。</summary>
    public static string ShortName(string typeName)
    {
        string name = (typeName ?? "").Trim();
        if (name.StartsWith("global::", StringComparison.Ordinal))
            name = name.Substring("global::".Length);
        int dot = name.LastIndexOf('.');
        return dot < 0 ? name : name.Substring(dot + 1);
    }

    /// <summary>源文件里 namespace 声明的个数（嵌套的、并列的都算）；文件不存在时为 0。</summary>
    public static int NamespaceCount(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            if (!ProjectFileText.Exists(path))
                return 0;
            return NamespaceDeclaration.Matches(CommentOrString.Replace(ProjectFileText.Read(path), " ")).Count;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    /// <summary>源文件里第一个 namespace 声明；没有时为 null。</summary>
    public static string NamespaceOf(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            if (!ProjectFileText.Exists(path))
                return null;
            Match match = NamespacePattern.Match(ProjectFileText.Read(path));
            return match.Success ? match.Groups["ns"].Value : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// 视图模型类所在的文件：先看 .cui 同目录下的"类名.cs"，再在项目里搜"class 类名"。找不到为 null。
    /// </summary>
    public static string FindSource(string cuiPath, string typeName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string shortName = ShortName(typeName);
        if (shortName.Length == 0)
            return null;

        // 类型名带了命名空间时，只认声明在这个命名空间里的文件：同名的类在别的命名空间里，不能拿来改。
        string? ns = TypeNamespace(typeName);

        string direct = Path.Combine(Path.GetDirectoryName(cuiPath) ?? "", shortName + ".cs");
        if (ProjectFileText.Exists(direct) && DeclaresClass(direct, shortName) && InNamespace(direct, ns))
            return direct;

        string root = CuiProjectLocator.ResolveProjectDir(cuiPath);
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return null;

        try
        {
            foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                if (CuiProjectLocator.IsBuildOutput(root, file) || file.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (DeclaresClass(file, shortName) && InNamespace(file, ns))
                    return file;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return null;
    }

    /// <summary>ns 为 null（类型名没带命名空间）时不限；否则文件里第一个 namespace 必须是它。</summary>
    static bool InNamespace(string file, string? ns) => ns == null || NamespaceOf(file) == ns;

    /// <summary>类型全名里的命名空间部分；只写了类名时为 null。</summary>
    static string? TypeNamespace(string typeName)
    {
        string name = (typeName ?? "").Trim();
        if (name.StartsWith("global::", StringComparison.Ordinal))
            name = name.Substring("global::".Length);
        int dot = name.LastIndexOf('.');
        return dot > 0 ? name.Substring(0, dot) : null;
    }

    static bool DeclaresClass(string file, string shortName)
    {
        try
        {
            return Regex.IsMatch(ProjectFileText.Read(file), $@"\bclass\s+{Regex.Escape(shortName)}\b");
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// 保证视图模型类存在：已经能找到就返回它所在的文件；找不到就在 .cui 同目录建"类名.cs"
    /// （命名空间取类型全名里的，没写就取 <paramref name="fallbackNamespace"/>），<paramref name="created"/> 为 true。
    /// </summary>
    public static string EnsureSource(string cuiPath, string typeName, string fallbackNamespace, out bool created)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        created = false;
        string existing = FindSource(cuiPath, typeName);
        if (existing != null)
            return existing;

        string shortName = ShortName(typeName);
        string ns = TypeNamespace(typeName) ?? fallbackNamespace;

        // 文件已经在、只是里面没有这个类（类改过名、文件没改）：覆盖会丢掉里面的代码，所以不写，交给作者处理。
        string path = Path.Combine(Path.GetDirectoryName(cuiPath) ?? "", shortName + ".cs");
        if (ProjectFileText.Exists(path))
            throw new InvalidOperationException($"{shortName}.cs already exists but doesn't declare class {shortName}, so it was not overwritten. Rename the class in it, or set ViewModel to the class it declares.");
        ProjectFileText.Write(path, Skeleton(ns, shortName, Path.GetFileName(cuiPath)), new UTF8Encoding(true));
        ToolkitOutput.Info($"Created {Path.GetFileName(path)} for the ViewModel of {Path.GetFileName(cuiPath)}.");
        created = true;
        return path;
    }

    /// <summary>新建视图模型文件的内容，和项模板里的 ViewModel.cs 一致。</summary>
    public static string Skeleton(string ns, string className, string cuiFileName)
    {
        var sb = new StringBuilder();
        sb.Append("using System.Collections.ObjectModel;\r\n");
        sb.Append("using CradleLoader.UI;\r\n\r\n");
        bool hasNamespace = !string.IsNullOrEmpty(ns);
        string indent = hasNamespace ? "    " : "";
        if (hasNamespace)
            sb.Append("namespace ").Append(ns).Append("\r\n{\r\n");
        sb.Append(indent).Append("/// <summary>\r\n");
        sb.Append(indent).Append("/// ").Append(cuiFileName).Append(" 的视图模型：界面上的绑定（属性面板 Bindings 页）指向这里的属性。\r\n");
        sb.Append(indent).Append("/// 属性用 Set(ref 字段, value) 赋值，绑定的控件跟着变。\r\n");
        sb.Append(indent).Append("/// </summary>\r\n");
        sb.Append(indent).Append("public sealed class ").Append(className).Append(" : CuiViewModel\r\n");
        sb.Append(indent).Append("{\r\n");
        sb.Append(indent).Append("}\r\n");
        if (hasNamespace)
            sb.Append("}\r\n");
        return sb.ToString();
    }

    /// <summary>类里声明的公开属性（名字、类型），按出现顺序。</summary>
    public static List<(string Name, string Type)> ListProperties(string path, string shortName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var result = new List<(string, string)>();
        string body = ClassBody(path, shortName, out _);
        if (body == null)
            return result;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in PropertyPattern.Matches(body))
        {
            string name = match.Groups["name"].Value;
            if (name == shortName || !seen.Add(name))
                continue;
            result.Add((name, match.Groups["type"].Value));
        }

        return result;
    }

    /// <summary>
    /// 类里没有 <paramref name="propertyName"/> 就按 <paramref name="kind"/> 加一个（追加在类的末尾），返回是否新加了。
    /// </summary>
    public static bool EnsureProperty(string path, string shortName, string propertyName, CuiBindingKind kind)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (ListProperties(path, shortName).Any(p => p.Name == propertyName))
            return false;

        string text = ProjectFileText.Read(path);
        if (ClassBody(path, shortName, out int closeBrace) == null)
            throw new InvalidOperationException($"class {shortName} was not found in {Path.GetFileName(path)}.");

        // 类成员的缩进：类声明那一行的缩进再加一级（文件用 Tab 缩进时加一个 Tab，否则四格）。
        int classLine = text.LastIndexOf('\n', ClassStart(text, shortName)) + 1;
        string classIndent = new string(text.Skip(classLine).TakeWhile(c => c == ' ' || c == '\t').ToArray());
        string indent = classIndent + (classIndent.Contains('\t') ? "\t" : "    ");
        string newline = text.Contains("\r\n") ? "\r\n" : "\n";
        int lineStart = text.LastIndexOf('\n', closeBrace) + 1;
        bool braceOnOwnLine = text.Substring(lineStart, closeBrace - lineStart).Trim().Length == 0;

        string field = FieldName(propertyName, text);
        var sb = new StringBuilder();
        bool emptyBody = text.Substring(text.IndexOf('{', ClassStart(text, shortName)) + 1, closeBrace - text.IndexOf('{', ClassStart(text, shortName)) - 1).Trim().Length == 0;
        if (!emptyBody)
            sb.Append(newline);

        switch (kind)
        {
            case CuiBindingKind.Command:
                sb.Append(indent).Append("CuiCommand ").Append(field).Append(';').Append(newline).Append(newline);
                sb.Append(indent).Append("public CuiCommand ").Append(propertyName).Append(" => ").Append(field)
                  .Append(" ??= new CuiCommand(").Append(CommandMethodName(propertyName)).Append(");").Append(newline).Append(newline);
                sb.Append(indent).Append("void ").Append(CommandMethodName(propertyName)).Append("()").Append(newline);
                sb.Append(indent).Append('{').Append(newline);
                sb.Append(indent).Append('}').Append(newline);
                break;

            case CuiBindingKind.Items:
                sb.Append(indent).Append("/// <summary>列表的数据。把 object 换成具体的数据项类型，行里的绑定才能写数据项的属性。</summary>").Append(newline);
                sb.Append(indent).Append("public ObservableCollection<object> ").Append(propertyName)
                  .Append(" { get; } = new ObservableCollection<object>();").Append(newline);
                break;

            default:
                (string type, string initial) = kind switch
                {
                    CuiBindingKind.Text => ("string", " = \"\""),
                    CuiBindingKind.Flag => ("bool", ""),
                    CuiBindingKind.FlagOn => ("bool", " = true"),
                    CuiBindingKind.Number => ("float", ""),
                    CuiBindingKind.Index => ("int", ""),
                    _ => ("object", ""),
                };
                sb.Append(indent).Append(type).Append(' ').Append(field).Append(initial).Append(';').Append(newline).Append(newline);
                sb.Append(indent).Append("public ").Append(type).Append(' ').Append(propertyName)
                  .Append(" { get => ").Append(field).Append("; set => Set(ref ").Append(field).Append(", value); }").Append(newline);
                break;
        }

        // 右花括号和别的代码在同一行（比如 "class Foo : CuiViewModel { }"）时，新成员放在花括号前面另起的几行里。
        string updated = braceOnOwnLine
            ? text.Substring(0, lineStart) + sb + text.Substring(lineStart)
            : text.Substring(0, closeBrace).TrimEnd(' ', '\t') + newline + sb + classIndent + text.Substring(closeBrace);
        ProjectFileText.Write(path, updated);
        return true;
    }

    static string CommandMethodName(string propertyName)
        => propertyName.EndsWith("Command", StringComparison.Ordinal) && propertyName.Length > "Command".Length
            ? propertyName.Substring(0, propertyName.Length - "Command".Length)
            : "On" + propertyName;

    // 小驼峰；和已有标识符或关键字撞上时前面加下划线。
    static string FieldName(string propertyName, string text)
    {
        string camel = char.ToLowerInvariant(propertyName[0]) + propertyName.Substring(1);
        if (camel == propertyName || Regex.IsMatch(text, $@"\b{Regex.Escape(camel)}\b") || IsKeyword(camel))
            camel = "_" + camel;
        return camel;
    }

    // value 在 setter 里是参数名，字段也不能叫它。
    static bool IsKeyword(string name) => CSharpLiteral.IsKeyword(name) || name == "value";

    static int ClassStart(string text, string shortName)
    {
        Match match = Regex.Match(text, $@"\bclass\s+{Regex.Escape(shortName)}\b");
        return match.Success ? match.Index : -1;
    }

    static string ClassBody(string path, string shortName, out int closeBrace)
    {
        closeBrace = -1;
        return ProjectFileText.Exists(path) ? ClassBodyOf(ProjectFileText.Read(path), shortName, out closeBrace) : null;
    }

    /// <summary>
    /// <paramref name="text"/> 里 class <paramref name="shortName"/> 花括号里面的内容，<paramref name="closeBrace"/> 是类的右花括号位置；
    /// 找不到时为 null。按花括号配对找，跳过字符串、字符和注释。
    /// </summary>
    internal static string ClassBodyOf(string text, string shortName, out int closeBrace)
    {
        closeBrace = -1;
        int start = ClassStart(text, shortName);
        if (start < 0)
            return null;

        int open = text.IndexOf('{', start);
        if (open < 0)
            return null;

        int depth = 0;
        for (int i = open; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
            {
                i = text.IndexOf('\n', i);
                if (i < 0) break;
                continue;
            }
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                i = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (i < 0) break;
                i++;
                continue;
            }
            if (c == '"' || c == '\'')
            {
                i = SkipLiteral(text, i);
                continue;
            }
            if (c == '{') depth++;
            else if (c == '}' && --depth == 0)
            {
                closeBrace = i;
                return text.Substring(open + 1, i - open - 1);
            }
        }

        return null;
    }

    static int SkipLiteral(string text, int start)
    {
        char quote = text[start];
        bool verbatim = quote == '"' && start > 0 && text[start - 1] == '@';
        for (int i = start + 1; i < text.Length; i++)
        {
            if (!verbatim && text[i] == '\\')
            {
                i++;
                continue;
            }
            if (text[i] == quote)
            {
                if (verbatim && i + 1 < text.Length && text[i + 1] == '"')
                {
                    i++;
                    continue;
                }
                return i;
            }
        }
        return text.Length;
    }

    /// <summary>FooViewModel.cs 和 Foo.cui 在同一个文件夹时，把前者挂到后者下面（DependentUpon）。不是这种文件就什么都不做。</summary>
    public static void NestIfViewModel(ProjectItem item)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string path;
        try
        {
            path = item.FileNames[1];
        }
        catch (Exception)
        {
            return;
        }

        string fileName = Path.GetFileName(path) ?? "";
        if (!fileName.EndsWith(Suffix + ".cs", StringComparison.OrdinalIgnoreCase))
            return;

        string baseName = fileName.Substring(0, fileName.Length - (Suffix + ".cs").Length);
        string cuiName = baseName + ".cui";
        if (baseName.Length == 0 || !File.Exists(Path.Combine(Path.GetDirectoryName(path) ?? "", cuiName)))
            return;

        try
        {
            Property dependentUpon = item.Properties.Item("DependentUpon");
            if (!string.Equals(dependentUpon.Value as string, cuiName, StringComparison.OrdinalIgnoreCase))
                dependentUpon.Value = cuiName;
        }
        catch (Exception ex)
        {
            ToolkitOutput.Warning($"couldn't nest {fileName} under {cuiName}: {ex.Message}");
        }
    }

    /// <summary>把视图模型文件加进 .cui 所在的项目（已经在就不动），挂到 .cui 下面。</summary>
    public static void AddToProject(ProjectItem cuiItem, string viewModelPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (cuiItem == null)
            return;

        try
        {
            ProjectItem added = cuiItem.DTE.Solution.FindProjectItem(viewModelPath)
                ?? cuiItem.ContainingProject.ProjectItems.AddFromFile(viewModelPath);
            NestIfViewModel(added);
        }
        catch (Exception ex)
        {
            ToolkitOutput.Warning($"couldn't add {Path.GetFileName(viewModelPath)} to the project: {ex.Message}");
        }
    }
}

/// <summary>新加视图模型属性时用的类型，按绑定的目标定。</summary>
internal enum CuiBindingKind
{
    Text,
    Flag,
    FlagOn,
    Number,
    Index,
    Command,
    Items,
}
