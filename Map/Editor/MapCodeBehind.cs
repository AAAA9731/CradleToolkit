using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CradleLoader.Map.Authoring;
using CradleToolkit.Addons.ProjectSystem;
using CradleToolkit.Cui;
using CradleToolkit.Cui.CuiVisualEditor;
using EnvDTE;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Map.Editor;

/// <summary>地图 C# 事件的触发方式，和运行时的 CradleLoader.Map.Scripts.MapEventTrigger 同名同义（Toolkit 不引用运行时程序集）。</summary>
internal enum MapEventKind
{
    /// <summary>每次进图。</summary>
    Enter,

    /// <summary>在标签点区域里按调查键。</summary>
    Check,

    /// <summary>踩进标签点区域。</summary>
    Stand,
}

/// <summary>检查器请编辑器在 X.cmap.cs 里加一个 C# 事件（已有就跳过去）。</summary>
internal sealed class MapEventRequestEventArgs : EventArgs
{
    public MapEventRequestEventArgs(MapEventKind kind, string? labelKey)
    {
        Kind = kind;
        LabelKey = labelKey;
    }

    public MapEventKind Kind { get; }

    /// <summary>标签点 key，可以写成 <c>层名..key</c>；<see cref="MapEventKind.Enter"/> 时为 null。</summary>
    public string? LabelKey { get; }
}

/// <summary>
/// 地图的 C# 事件文件 <c>X.cmap.cs</c>：和生成的 <c>X.cmap.g.cs</c> 是同一个 <c>internal static partial class X</c>，
/// 作者在里面写 <c>[CLMapEvent(Key, ...)]</c> 方法；<c>Key</c> 是生成的常量（.cmap 里的地图 key），改 key 不用动这个文件。
/// 编辑器的 "C# events"、检查器的 "Add ... event" 按钮和 .cmap 改名时的跟随（<see cref="CradleToolkitPackage"/>）都走这里。
/// 文件在 VS 里开着时读写编辑器里的内容（含没存的改动），否则读写磁盘。
/// </summary>
internal static class MapCodeBehind
{
    /// <summary>生成器拿不到默认命名空间时用的命名空间（同 <see cref="Generation.CradleCmapGenerator"/>）。</summary>
    public const string FallbackNamespace = "Cradle.Generated";

    public static string PathOf(string cmapPath) => cmapPath + ".cs";

    /// <summary>
    /// 类名，由文件名得出，生成器（<see cref="Generation.CradleCmapGenerator"/>）也用它。生成的类里有 Key、Payload、Xml、Enter 四个成员，
    /// 类和成员同名编译不过（CS0542），所以这几个名字后面加 "_"；C# 关键字 <see cref="CSharpLiteral.SanitizeIdentifier"/> 已经加过了。
    /// </summary>
    public static string ClassNameOf(string cmapPath)
    {
        string name = CSharpLiteral.SanitizeIdentifier(Path.GetFileNameWithoutExtension(cmapPath));
        return GeneratedMemberNames.Contains(name) ? name + "_" : name;
    }

    /// <summary>
    /// 标签点 key 在 <paramref name="document"/> 里实际绑到哪个点，写成 "图层下标..key"；找不到时为 null。规则同原版 Map2d.getPoint：
    /// "层名..key" 只看第一个叫这个名字的图层（层名只能是字母、数字、下划线），"下标~..key" 按图层下标，只写 key 时取层序上第一个有这个 key 的图层。
    /// 同一层里重名的点运行时只留最后一个，所以按图层和 key 区分就够了。
    /// </summary>
    public static string? CanonicalLabel(CmapDocument document, string label)
    {
        Match named = PointLayerPattern.Match(label);
        if (named.Success)
        {
            string layerName = named.Groups[1].Value;
            return PointIn(document, document.Layers.FindIndex(layer => layer.Name == layerName), label.Substring(named.Length));
        }

        Match indexed = PointLayerIndexPattern.Match(label);
        if (indexed.Success)
        {
            int index = int.TryParse(indexed.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) ? parsed : -1;
            return PointIn(document, index, label.Substring(indexed.Length));
        }

        for (int i = 0; i < document.Layers.Count; i++)
        {
            string? point = PointIn(document, i, label);
            if (point != null)
            {
                return point;
            }
        }

        return null;
    }

    // ---- 纯文本（离线可测） ----

    /// <summary>新文件的内容（CRLF）：using、命名空间、说明注释、空的 partial 类。</summary>
    public static string Skeleton(string namespaceName, string className, string cmapFileName)
    {
        string ns = string.IsNullOrWhiteSpace(namespaceName) ? FallbackNamespace : namespaceName.Trim();
        string[] lines =
        {
            "using CradleLoader.Map.Scripts;",
            "",
            "namespace " + ns,
            "{",
            "    // C# events for the map in " + cmapFileName + ". CradleLoader registers every [CLMapEvent] method in this class when the game starts.",
            "    // Key is the map key of the .cmap (a constant in the generated code), so changing the map key needs no edit here.",
            "    // e.Run(\"...\") queues vanilla event commands; e.GetStoryFlag/SetStoryFlag read and write story flags; e.GetVariable/SetVariable read and write event variables.",
            "    internal static partial class " + className,
            "    {",
            "    }",
            "}",
        };
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>事件方法的默认名字：OnEnter、OnCheck_&lt;key&gt;、OnStand_&lt;key&gt;（key 取 <c>..</c> 后面那段，换成合法标识符）。</summary>
    public static string MethodNameOf(MapEventKind kind, string? labelKey)
    {
        if (kind == MapEventKind.Enter)
        {
            return "OnEnter";
        }

        string key = KeyPartOf(labelKey ?? string.Empty);
        string identifier = key.Length == 0 ? "Point" : CSharpLiteral.SanitizeIdentifierPart(key);
        return (kind == MapEventKind.Check ? "OnCheck_" : "OnStand_") + identifier;
    }

    /// <summary>
    /// 类 <paramref name="className"/> 里绑这个事件（同触发方式、同标签点）的方法声明所在行（从 1 数）；没有时为 -1。
    /// 注释里的特性不算。给了 <paramref name="canonicalLabel"/>（通常是按当前地图的 <see cref="CanonicalLabel"/>）时，标签点按实际绑到的点比较。
    /// </summary>
    public static int FindEventLine(string text, string className, MapEventKind kind, string? labelKey, Func<string, string?>? canonicalLabel = null)
    {
        string code = AddonCodeBehind.BlankCommentsAndStrings(text);
        string? body = CuiViewModelSync.ClassBodyOf(code, className, out int closeBrace);
        if (body == null)
        {
            return -1;
        }

        int bodyStart = closeBrace - body.Length;
        foreach (Match attribute in AttributePattern.Matches(text))
        {
            // 注释和字符串里的 [CLMapEvent( 在 code 里已经是空白，这里 code[...] 不是 '[' 就跳过。
            if (attribute.Index < bodyStart || attribute.Index >= closeBrace || code[attribute.Index] != '[')
            {
                continue;
            }

            List<(string Raw, string Code)>? arguments = SplitArguments(text, code, attribute.Index + attribute.Length - 1, out int close);
            if (arguments == null || arguments.Count < 2)
            {
                continue;
            }

            Match trigger = TriggerPattern.Match(Regex.Replace(arguments[1].Code, @"\s+", string.Empty));
            if (!trigger.Success || KindOf(trigger.Groups[1].Value) != kind)
            {
                continue;
            }

            string? foundLabel = arguments.Count > 2 ? LiteralValue(arguments[2].Raw) : null;
            bool same = kind == MapEventKind.Enter
                ? foundLabel == null
                : foundLabel != null && SameLabel(foundLabel, labelKey ?? string.Empty, canonicalLabel);
            if (same)
            {
                return LineAfterAttribute(text, code, close + 1, closeBrace, attribute.Index);
            }
        }

        return -1;
    }

    /// <summary>
    /// 规划在类末尾加这个事件：已有时返回 false，<paramref name="line"/> 是已有方法的行；
    /// 没有时返回 true，给出插入位置（按 <paramref name="text"/> 的下标）、要插的文本，<paramref name="line"/> 是插入后新方法声明的行。
    /// <paramref name="canonicalLabel"/> 同 <see cref="FindEventLine"/>。
    /// </summary>
    /// <exception cref="InvalidOperationException">文件里没有 partial class <paramref name="className"/>。</exception>
    public static bool PlanEvent(string text, string className, MapEventKind kind, string? labelKey, out int insertAt, out string insertion, out int line,
        Func<string, string?>? canonicalLabel = null)
    {
        insertAt = -1;
        insertion = string.Empty;
        line = FindEventLine(text, className, kind, labelKey, canonicalLabel);
        if (line > 0)
        {
            return false;
        }

        string code = AddonCodeBehind.BlankCommentsAndStrings(text);
        string? body = CuiViewModelSync.ClassBodyOf(code, className, out int closeBrace);
        if (body == null)
        {
            throw new InvalidOperationException("The C# events file has no \"partial class " + className + "\" to add the event to.");
        }

        string baseName = MethodNameOf(kind, labelKey);
        string method = baseName;
        // 方法和类同名也编译不过（CS0542，比如 OnEnter.cmap 加 Enter 事件），和重名一样加后缀。
        for (int i = 0; method == className || AddonCodeBehind.FindMethodLine(text, className, method) > 0; i++)
        {
            method = baseName + "_" + i;
        }

        // 同 AddonCodeBehind.Ensure：插在类的右花括号那一行行首；花括号前面还有代码时插在花括号前面。
        string newline = text.Contains("\r\n") ? "\r\n" : "\n";
        int lineStart = text.LastIndexOf('\n', closeBrace) + 1;
        string head = text.Substring(lineStart, closeBrace - lineStart);
        string indent = head.Substring(0, head.Length - head.TrimStart(' ', '\t').Length);
        bool codeBeforeBrace = head.Trim().Length > 0;
        string unit = indent.Contains("\t") || Regex.IsMatch(text, @"(?m)^\t") ? "\t" : "    ";
        bool emptyClass = text.Substring(closeBrace - body.Length, body.Length).Trim().Length == 0;

        var stub = new StringBuilder();
        if (!emptyClass || codeBeforeBrace)
        {
            stub.Append(newline);
        }

        stub.Append(EventText(kind, labelKey, method, indent + unit, newline));
        insertAt = codeBeforeBrace ? closeBrace : lineStart;
        if (codeBeforeBrace)
        {
            stub.Append(indent);
        }

        insertion = stub.ToString();
        string declaration = "public static void " + method + "(";
        line = LineOf(text.Substring(0, insertAt) + insertion, insertAt + insertion.IndexOf(declaration, StringComparison.Ordinal));
        return true;
    }

    /// <summary><see cref="PlanEvent"/> 加插入：返回加好的文本（已有时原样返回），<paramref name="line"/> 是方法声明的行。</summary>
    public static string AddEvent(string text, string className, MapEventKind kind, string? labelKey, out int line, Func<string, string?>? canonicalLabel = null)
    {
        if (!PlanEvent(text, className, kind, labelKey, out int insertAt, out string insertion, out line, canonicalLabel))
        {
            return text;
        }

        return text.Substring(0, insertAt) + insertion + text.Substring(insertAt);
    }

    /// <summary>注释和字符串之外整词的 <paramref name="oldClass"/> 换成 <paramref name="newClass"/>。</summary>
    public static string RenameClass(string text, string oldClass, string newClass)
    {
        if (string.IsNullOrEmpty(oldClass))
        {
            return text;
        }

        string code = AddonCodeBehind.BlankCommentsAndStrings(text);
        MatchCollection matches = Regex.Matches(code, @"(?<![\w@.])" + Regex.Escape(oldClass) + @"(?!\w)");
        if (matches.Count == 0)
        {
            return text;
        }

        var updated = new StringBuilder(text);
        for (int i = matches.Count - 1; i >= 0; i--)
        {
            updated.Remove(matches[i].Index, oldClass.Length).Insert(matches[i].Index, newClass);
        }

        return updated.ToString();
    }

    /// <summary><c>class className</c> 声明所在行（从 1 数）；没有时为 1。</summary>
    public static int ClassLine(string text, string className)
    {
        string code = AddonCodeBehind.BlankCommentsAndStrings(text);
        Match match = Regex.Match(code, @"\bclass[ \t]+" + Regex.Escape(className) + @"\b");
        return match.Success ? LineOf(text, match.Index) : 1;
    }

    // ---- VS ----

    /// <summary>
    /// 新文件用的命名空间，要和生成器用的一致：已有生成的 X.cmap.g.cs 时取它的 namespace；否则按项目（<see cref="Cui.CuiVisualEditor.CuiCodeBehindSync.NamespaceFor"/>）；
    /// 都拿不到时是 <see cref="FallbackNamespace"/>。
    /// </summary>
    public static string NamespaceFor(string cmapPath, ProjectItem? cmapItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? directory = Path.GetDirectoryName(cmapPath);
        string generated = Path.Combine(directory ?? string.Empty, Path.GetFileName(cmapPath) + ".g.cs");
        try
        {
            if (File.Exists(generated))
            {
                Match match = Regex.Match(File.ReadAllText(generated), @"(?m)^\s*namespace\s+([\w.]+)");
                if (match.Success)
                {
                    return match.Groups[1].Value;
                }
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            // 读不到就当没有，下面按项目来。
        }

        if (cmapItem != null)
        {
            string fromProject = CuiCodeBehindSync.NamespaceFor(cmapItem);
            if (!string.IsNullOrWhiteSpace(fromProject))
            {
                return fromProject.Trim();
            }
        }

        return FallbackNamespace;
    }

    /// <summary>
    /// 保证 X.cmap.cs 存在（没有就写骨架），<paramref name="kind"/> 不为 null 时保证有这个事件（没有就加在类末尾），再挂到 .cmap 下面。
    /// 返回文件路径和要跳到的行：事件方法的声明行，<paramref name="kind"/> 为 null 时是类的声明行。
    /// <paramref name="canonicalLabel"/> 同 <see cref="FindEventLine"/>。
    /// </summary>
    /// <exception cref="InvalidOperationException">文件里没有 partial class X。</exception>
    public static (string Path, int Line) Ensure(string cmapPath, MapEventKind? kind, string? labelKey, Func<string, string?>? canonicalLabel = null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string path = PathOf(cmapPath);
        string className = ClassNameOf(cmapPath);
        DTE? dte = null;
        ProjectItem? cmapItem = null;
        try
        {
            dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            cmapItem = dte?.Solution?.FindProjectItem(cmapPath);
        }
        catch (Exception ex)
        {
            ToolkitOutput.Warning("couldn't find " + Path.GetFileName(cmapPath) + " in the solution: " + ex.Message);
        }

        TextDocument? buffer = AddonCodeBehind.OpenBuffer(path);
        if (buffer == null && !File.Exists(path))
        {
            File.WriteAllText(path, Skeleton(NamespaceFor(cmapPath, cmapItem), className, Path.GetFileName(cmapPath)), new UTF8Encoding(true));
            ToolkitOutput.Info("Created " + Path.GetFileName(path) + ".");
        }

        string text = buffer != null ? AddonCodeBehind.ReadBuffer(buffer) : File.ReadAllText(path);
        int line;
        if (kind == null)
        {
            line = ClassLine(text, className);
        }
        else if (PlanEvent(text, className, kind.Value, labelKey, out int insertAt, out string insertion, out line, canonicalLabel))
        {
            if (buffer != null)
            {
                AddonCodeBehind.InsertIntoBuffer(buffer, text, insertAt, insertion);
            }
            else
            {
                File.WriteAllText(path, text.Substring(0, insertAt) + insertion + text.Substring(insertAt), new UTF8Encoding(true));
            }
        }

        // 生成文件是加 Key 之前的版本（不是 partial、没有 Key）：不重新生成的话，加了 X.cmap.cs 就编译不过。
        if (cmapItem != null && GeneratedLacksKey(cmapPath))
        {
            CradleToolkitPackage.EnableAndGenerate(cmapItem);
        }

        CradleToolkitPackage.NestCompanionsSoon(dte?.Solution, cmapPath);
        return (path, line);
    }

    /// <summary>生成的 X.cmap.g.cs 不存在，或者是加 Key 常量之前的版本。读不到时当作没问题（不去重新生成）。</summary>
    private static bool GeneratedLacksKey(string cmapPath)
    {
        string generated = Path.Combine(Path.GetDirectoryName(cmapPath) ?? string.Empty, Path.GetFileName(cmapPath) + ".g.cs");
        try
        {
            return !File.Exists(generated) || File.ReadAllText(generated).IndexOf("public const string Key", StringComparison.Ordinal) < 0;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>在 VS 里打开文件，跳到 <paramref name="line"/> 行。</summary>
    public static void Open(string path, int line)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (Package.GetGlobalService(typeof(DTE)) is not DTE dte)
        {
            return;
        }

        dte.ItemOperations.OpenFile(path);
        if (dte.ActiveDocument?.Selection is TextSelection selection)
        {
            selection.GotoLine(Math.Max(1, line), true);
        }
    }

    /// <summary>.cmap 改名后：X.cmap.cs 跟着改名，里面的类名跟着换。新名字的 .cmap.cs 已经有了时不动。</summary>
    public static void OnRenamed(ProjectItem item, string oldName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            string newCmap = item.FileNames[1];
            string? directory = Path.GetDirectoryName(newCmap);
            if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(directory)
                || !string.Equals(Path.GetExtension(newCmap), ".cmap", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetExtension(oldName), ".cmap", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string oldCmap = Path.Combine(directory, oldName);
            string oldCodeBehind = PathOf(oldCmap);
            string newCodeBehind = PathOf(newCmap);
            string oldClass = ClassNameOf(oldCmap);
            string newClass = ClassNameOf(newCmap);

            if (File.Exists(oldCodeBehind) && !string.Equals(oldCodeBehind, newCodeBehind, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(newCodeBehind))
                {
                    return;
                }

                // 交给 DTE 改名：磁盘文件和项目里的项一起改。
                ProjectItem? child = item.DTE?.Solution?.FindProjectItem(oldCodeBehind);
                if (child != null)
                {
                    child.Name = Path.GetFileName(newCodeBehind);
                }
                else
                {
                    File.Move(oldCodeBehind, newCodeBehind);
                }
            }

            if (File.Exists(newCodeBehind) && !string.Equals(oldClass, newClass, StringComparison.Ordinal))
            {
                RenameClassInFile(newCodeBehind, oldClass, newClass);
            }
        }
        catch (Exception ex)
        {
            ToolkitOutput.Error("couldn't carry the C# events of " + oldName + " along with the rename: " + ex.Message + ". Rename the .cmap.cs and its class by hand.");
        }
    }

    // ---- 私有辅助 ----

    /// <summary>生成的类里的成员名（<see cref="Generation.CradleCmapGenerator"/>），类名不能和它们相同。</summary>
    private static readonly HashSet<string> GeneratedMemberNames = new HashSet<string>(StringComparer.Ordinal) { "Key", "Payload", "Xml", "Enter" };

    /// <summary>原版 M2DBase.RegFindPointLayer、RegFindPointLayerIndex：标签点 key 前面的 "层名.." 和 "下标~.."。</summary>
    private static readonly Regex PointLayerPattern = new Regex(@"^(\w+) *\.\. *");

    private static readonly Regex PointLayerIndexPattern = new Regex(@"^(\d+)~\.\. *");

    /// <summary>[CLMapEvent( 的开头（按原文匹配；调用方再用 code 确认那个 [ 不在注释或字符串里）。</summary>
    private static readonly Regex AttributePattern = new Regex(
        @"\[\s*(?:global::)?(?:CradleLoader\.Map\.Scripts\.)?CLMapEvent(?:Attribute)?\s*\(", RegexOptions.CultureInvariant);

    /// <summary>去掉空白后的触发方式参数，前面可以有限定名。</summary>
    private static readonly Regex TriggerPattern = new Regex(@"(?:^|[.:])MapEventTrigger\.(Enter|Check|Stand)$", RegexOptions.CultureInvariant);

    /// <summary>特性后面第一个方法声明的行（在 code 上匹配，注释已经是空白）。</summary>
    private static readonly Regex DeclarationPattern = new Regex(
        @"(?m)^[ \t]*(?:[\w<>\[\],.?]+[ \t]+)+[\w]+[ \t]*\(", RegexOptions.CultureInvariant);

    private static void RenameClassInFile(string path, string oldClass, string newClass)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        TextDocument? buffer = AddonCodeBehind.OpenBuffer(path);
        string text = buffer != null ? AddonCodeBehind.ReadBuffer(buffer) : File.ReadAllText(path);
        string updated = RenameClass(text, oldClass, newClass);
        if (updated == text)
        {
            return;
        }

        if (buffer != null)
        {
            EditPoint start = buffer.StartPoint.CreateEditPoint();
            start.ReplaceText(buffer.EndPoint, updated, (int)vsEPReplaceTextOptions.vsEPReplaceTextKeepMarkers);
        }
        else
        {
            File.WriteAllText(path, updated, new UTF8Encoding(true));
        }
    }

    /// <summary>事件方法的文本（每行都带 indent 和 newline）：注释、特性、空的方法体。</summary>
    private static string EventText(MapEventKind kind, string? labelKey, string method, string indent, string newline)
    {
        string label = labelKey ?? string.Empty;
        string[] lines;
        switch (kind)
        {
            case MapEventKind.Enter:
                lines = new[]
                {
                    "// Runs every time the player enters this map.",
                    "[CLMapEvent(Key, MapEventTrigger.Enter)]",
                };
                break;
            case MapEventKind.Check:
                lines = new[]
                {
                    "// Runs when the player presses the check key inside label point \"" + label + "\".",
                    "[CLMapEvent(Key, MapEventTrigger.Check, \"" + CSharpLiteral.Escape(label) + "\")]",
                };
                break;
            default:
                lines = new[]
                {
                    "// Runs when the player steps into label point \"" + label + "\".",
                    "[CLMapEvent(Key, MapEventTrigger.Stand, \"" + CSharpLiteral.Escape(label) + "\")]",
                };
                break;
        }

        var text = new StringBuilder();
        foreach (string line in lines)
        {
            text.Append(indent).Append(line).Append(newline);
        }

        text.Append(indent).Append("public static void ").Append(method).Append("(MapEventContext e)").Append(newline);
        text.Append(indent).Append('{').Append(newline);
        text.Append(indent).Append('}').Append(newline);
        return text.ToString();
    }

    /// <summary>
    /// 从 code 里 openParen 处的 '(' 起切参数（顶层逗号），每个参数同时给出原文（Raw，取字符串内容用）和盖掉注释字符串后的 code（Code，判断结构用）。
    /// 找不到配对的 ')' 时为 null。
    /// </summary>
    private static List<(string Raw, string Code)>? SplitArguments(string text, string code, int openParen, out int closeParen)
    {
        var arguments = new List<(string Raw, string Code)>();
        int depth = 0;
        int start = openParen + 1;
        for (int i = start; i < code.Length; i++)
        {
            char c = code[i];
            if (c == '(' || c == '[' || c == '{')
            {
                depth++;
            }
            else if (c == ')' || c == ']' || c == '}')
            {
                if (depth == 0)
                {
                    if (c == ')')
                    {
                        arguments.Add((text.Substring(start, i - start), code.Substring(start, i - start)));
                        closeParen = i;
                        return arguments;
                    }

                    break;
                }

                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                arguments.Add((text.Substring(start, i - start), code.Substring(start, i - start)));
                start = i + 1;
            }
        }

        closeParen = -1;
        return null;
    }

    /// <summary>字符串字面量参数的值（"..."、@"..."）；不是字面量（比如 Name = "..."、null）时为 null。</summary>
    private static string? LiteralValue(string raw)
    {
        string s = raw.Trim();
        if (s.Length >= 3 && s[0] == '@' && s[1] == '"' && s[s.Length - 1] == '"')
        {
            return s.Substring(2, s.Length - 3).Replace("\"\"", "\"");
        }

        if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
        {
            return Unescape(s.Substring(1, s.Length - 2));
        }

        return null;
    }

    /// <summary>还原常用的 C# 转义（\\ \" \' \n \r \t \0）。</summary>
    private static string Unescape(string body)
    {
        var text = new StringBuilder(body.Length);
        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];
            if (c != '\\' || i + 1 >= body.Length)
            {
                text.Append(c);
                continue;
            }

            char next = body[++i];
            switch (next)
            {
                case 'n': text.Append('\n'); break;
                case 'r': text.Append('\r'); break;
                case 't': text.Append('\t'); break;
                case '0': text.Append('\0'); break;
                default: text.Append(next); break;
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// 两个标签点 key 是不是同一个事件。<paramref name="canonical"/> 解析得了 <paramref name="wanted"/> 时按实际绑到的点比较：
    /// 只写 key 的旧事件绑在层序第一个同 key 的点上，给别的图层里同 key 的点加事件时不能算成它；绑不到任何点的旧事件也不算。
    /// 解析不了时按文字比较：key 完全相等，或者 <c>..</c> 后面那段相等且至少一边没写图层。
    /// </summary>
    private static bool SameLabel(string found, string wanted, Func<string, string?>? canonical)
    {
        if (string.Equals(found, wanted, StringComparison.Ordinal))
        {
            return true;
        }

        string? wantedPoint = canonical?.Invoke(wanted);
        if (wantedPoint != null)
        {
            return string.Equals(canonical!(found), wantedPoint, StringComparison.Ordinal);
        }

        bool foundHasLayer = found.Contains("..");
        bool wantedHasLayer = wanted.Contains("..");
        return (!foundHasLayer || !wantedHasLayer)
            && string.Equals(KeyPartOf(found), KeyPartOf(wanted), StringComparison.Ordinal);
    }

    /// <summary>第 <paramref name="layerIndex"/> 层里有 key 为 <paramref name="key"/> 的标签点时是 "下标..key"，否则（包括下标越界）为 null。</summary>
    private static string? PointIn(CmapDocument document, int layerIndex, string key)
    {
        if (layerIndex < 0 || layerIndex >= document.Layers.Count)
        {
            return null;
        }

        foreach (CmapElement element in document.Layers[layerIndex].Elements)
        {
            if (element.Kind == CmapElementKind.LabelPoint && element.Key == key)
            {
                return layerIndex.ToString(CultureInfo.InvariantCulture) + ".." + key;
            }
        }

        return null;
    }

    /// <summary>标签点 key 里最后一个 <c>..</c> 后面那段；没有图层时是整个 key。</summary>
    private static string KeyPartOf(string labelKey)
    {
        int layer = labelKey.LastIndexOf("..", StringComparison.Ordinal);
        return layer < 0 ? labelKey : labelKey.Substring(layer + 2);
    }

    private static MapEventKind KindOf(string trigger) => trigger switch
    {
        "Enter" => MapEventKind.Enter,
        "Check" => MapEventKind.Check,
        _ => MapEventKind.Stand,
    };

    /// <summary>特性之后第一个方法声明的行；找不到（或跑出类的右花括号）时是特性所在行。</summary>
    private static int LineAfterAttribute(string text, string code, int from, int closeBrace, int attributeIndex)
    {
        Match declaration = DeclarationPattern.Match(code, from);
        int index = declaration.Success && declaration.Index < closeBrace ? declaration.Index : attributeIndex;
        return LineOf(text, index);
    }

    /// <summary>下标所在行（从 1 数）。</summary>
    private static int LineOf(string text, int index)
    {
        int line = 1;
        for (int i = 0; i < index && i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                line++;
            }
        }

        return line;
    }
}
