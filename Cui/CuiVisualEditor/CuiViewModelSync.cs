#if !CRADLE_VSCODE
using EnvDTE;
using Microsoft.VisualStudio.Shell;
#endif
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using CradleToolkit.Localization;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// View model class of a .cui: finds the source file, creates it, lists properties, adds properties, nests it under the .cui.
/// By convention the view model of Foo.cui is FooViewModel.cs in the same folder (class FooViewModel), created together by the item template when a .cui is created.
/// Source is scanned with regex and only recognizes properties written as "public Type Name {" or "public Type Name =>"; like CSharpResourceScanner, it does not use Roslyn.
/// </summary>
internal static class CuiViewModelSync
{
    public const string Suffix = "ViewModel";

    static readonly Regex PropertyPattern = new Regex(
        @"public\s+(?:(?:new|virtual|override|sealed|static|required)\s+)*(?<type>[A-Za-z_][\w.]*(?:<[^;{}()=]*?>)?(?:\[\])?\??)\s+(?<name>[A-Za-z_]\w*)\s*(?:\{|=>)",
        RegexOptions.CultureInvariant);

    static readonly Regex NamespacePattern = new Regex(@"^\s*namespace\s+(?<ns>[\w.]+)\s*[;{]", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    // Not anchored to the line start: when `namespace A { namespace B {` is on one line, the later declaration must count too.
    static readonly Regex NamespaceDeclaration = new Regex(@"\bnamespace\s+[\w.]+\s*[;{]", RegexOptions.CultureInvariant);

    // Remove comments and strings before counting namespaces, so "namespace X;" written in a comment does not count.
    static readonly Regex CommentOrString = new Regex(
        @"//[^\n]*|/\*.*?\*/|@""(?:[^""]|"""")*""|""(?:\\.|[^\\""\n])*""|'(?:\\.|[^\\'\n])'",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>Foo.cui → FooViewModel.</summary>
    public static string DefaultClassName(string cuiPath) => CSharpLiteral.SanitizeIdentifierPart(Path.GetFileNameWithoutExtension(cuiPath)) + Suffix;

    /// <summary>Last segment of a full type name (the class name).</summary>
    public static string ShortName(string typeName)
    {
        string name = (typeName ?? "").Trim();
        if (name.StartsWith("global::", StringComparison.Ordinal))
            name = name.Substring("global::".Length);
        int dot = name.LastIndexOf('.');
        return dot < 0 ? name : name.Substring(dot + 1);
    }

    /// <summary>Number of namespace declarations in the source file (nested and sibling ones both count); 0 when the file does not exist.</summary>
    public static int NamespaceCount(string path)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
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

    /// <summary>The first namespace declaration in the source file; null when there is none.</summary>
    public static string NamespaceOf(string path)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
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
    /// File containing the view model class: first "ClassName.cs" in the folder of the .cui, then a search of the project for "class ClassName". Null when not found.
    /// </summary>
    public static string FindSource(string cuiPath, string typeName)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        string shortName = ShortName(typeName);
        if (shortName.Length == 0)
            return null;

        // When the type name includes a namespace, only accept files declared in that namespace: a same-named class in another namespace must not be changed.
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

    /// <summary>No restriction when ns is null (type name without namespace); otherwise the file's first namespace must be it.</summary>
    static bool InNamespace(string file, string? ns) => ns == null || NamespaceOf(file) == ns;

    /// <summary>Namespace part of a full type name; null when only the class name is written.</summary>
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
    /// Ensures the view model class exists: if found, returns its file; otherwise creates "ClassName.cs" in the folder of the .cui
    /// (namespace from the full type name, or <paramref name="fallbackNamespace"/> if none) and sets <paramref name="created"/> to true.
    /// </summary>
    public static string EnsureSource(string cuiPath, string typeName, string fallbackNamespace, out bool created)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        created = false;
        string existing = FindSource(cuiPath, typeName);
        if (existing != null)
            return existing;

        string shortName = ShortName(typeName);
        string ns = TypeNamespace(typeName) ?? fallbackNamespace;

        // The file exists but does not contain this class (class renamed, file not): overwriting would lose its code, so do not write and leave it to the author.
        string path = Path.Combine(Path.GetDirectoryName(cuiPath) ?? "", shortName + ".cs");
        if (ProjectFileText.Exists(path))
            throw new InvalidOperationException(string.Format(Strings.Cui_CsAlreadyExistsButDoesnT, shortName));
        ProjectFileText.Write(path, Skeleton(ns, shortName, Path.GetFileName(cuiPath)), new UTF8Encoding(true));
        ToolkitOutput.Info(string.Format(Strings.Cui_CreatedForTheViewModelOf, Path.GetFileName(path), Path.GetFileName(cuiPath)));
        created = true;
        return path;
    }

    /// <summary>Content of a new view model file, matching ViewModel.cs in the item template.</summary>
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
        sb.Append(indent).Append("/// View model for ").Append(cuiFileName).Append(": bindings in the UI (Bindings tab of the property panel) point to properties here.\r\n");
        sb.Append(indent).Append("/// Assign properties with Set(ref field, value); bound controls follow the change.\r\n");
        sb.Append(indent).Append("/// </summary>\r\n");
        sb.Append(indent).Append("public sealed class ").Append(className).Append(" : CuiViewModel\r\n");
        sb.Append(indent).Append("{\r\n");
        sb.Append(indent).Append("}\r\n");
        if (hasNamespace)
            sb.Append("}\r\n");
        return sb.ToString();
    }

    /// <summary>Public properties declared in the class (name, type), in order of appearance.</summary>
    public static List<(string Name, string Type)> ListProperties(string path, string shortName)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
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
    /// When the class has no <paramref name="propertyName"/>, adds one per <paramref name="kind"/> (appended at the end of the class); returns whether one was added.
    /// </summary>
    public static bool EnsureProperty(string path, string shortName, string propertyName, CuiBindingKind kind)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        if (ListProperties(path, shortName).Any(p => p.Name == propertyName))
            return false;

        string text = ProjectFileText.Read(path);
        if (ClassBody(path, shortName, out int closeBrace) == null)
            throw new InvalidOperationException(string.Format(Strings.Cui_ClassWasNotFoundIn, shortName, Path.GetFileName(path)));

        // Indentation of class members: the class declaration line's indentation plus one level (one Tab if the file indents with tabs, otherwise four spaces).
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
                sb.Append(indent).Append("/// <summary>List data. Replace object with the concrete item type so bindings in the rows can write item properties.</summary>").Append(newline);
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

        // When the closing brace shares a line with other code (such as "class Foo : CuiViewModel { }"), new members go on new lines before the brace.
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

    // camelCase; prefix an underscore when it clashes with an existing identifier or keyword.
    static string FieldName(string propertyName, string text)
    {
        string camel = char.ToLowerInvariant(propertyName[0]) + propertyName.Substring(1);
        if (camel == propertyName || Regex.IsMatch(text, $@"\b{Regex.Escape(camel)}\b") || IsKeyword(camel))
            camel = "_" + camel;
        return camel;
    }

    // value is the parameter name in a setter, so the field cannot be named that either.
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
    /// Content inside the braces of class <paramref name="shortName"/> in <paramref name="text"/>; <paramref name="closeBrace"/> is the position of the class's closing brace;
    /// null when not found. Found by brace matching, skipping strings, chars and comments.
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

#if !CRADLE_VSCODE
    /// <summary>When FooViewModel.cs and Foo.cui are in the same folder, nests the former under the latter (DependentUpon). Does nothing for other files.</summary>
    public static void NestIfViewModel(ProjectItem item)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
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
            ToolkitOutput.Warning(string.Format(Strings.Cui_CouldnTNestUnder, fileName, cuiName, ex.Message));
        }
    }

    /// <summary>Adds the view model file to the project of the .cui (left alone if already there) and nests it under the .cui.</summary>
    public static void AddToProject(ProjectItem cuiItem, string viewModelPath)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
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
            ToolkitOutput.Warning(string.Format(Strings.Cui_CouldnTAddToTheProject, Path.GetFileName(viewModelPath), ex.Message));
        }
    }
#endif
}

/// <summary>Type for a newly added view model property, decided by the binding target.</summary>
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
