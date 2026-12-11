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
#if !CRADLE_VSCODE
using EnvDTE;
using Microsoft.VisualStudio.Shell;
#endif
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Editor;

/// <summary>Trigger types of map C# events; same names and meanings as the runtime CradleLoader.Map.Scripts.MapEventTrigger (the Toolkit doesn't reference the runtime assembly).</summary>
internal enum MapEventKind
{
    /// <summary>On every map entry.</summary>
    Enter,

    /// <summary>Pressing the check key inside the label point's area.</summary>
    Check,

    /// <summary>Stepping into the label point's area.</summary>
    Stand,
}

/// <summary>The inspector asks the editor to add a C# event in X.cmap.cs (or jump to it if it exists).</summary>
internal sealed class MapEventRequestEventArgs : EventArgs
{
    public MapEventRequestEventArgs(MapEventKind kind, string? labelKey)
    {
        Kind = kind;
        LabelKey = labelKey;
    }

    public MapEventKind Kind { get; }

    /// <summary>Label point key, can be written as <c>layerName..key</c>; null for <see cref="MapEventKind.Enter"/>.</summary>
    public string? LabelKey { get; }
}

/// <summary>
/// The map's C# event file <c>X.cmap.cs</c>: the same <c>internal static partial class X</c> as the generated <c>X.cmap.g.cs</c>,
/// where the author writes <c>[CLMapEvent(Key, ...)]</c> methods; <c>Key</c> is a generated constant (the map key in the .cmap), so changing the key doesn't touch this file.
/// The editor's "C# events", the inspector's "Add ... event" buttons and following a .cmap rename (<see cref="CradleToolkitPackage"/>) all go through here.
/// When the file is open in VS, reads and writes the editor's content (including unsaved changes); otherwise reads and writes the disk.
/// </summary>
internal static class MapCodeBehind
{
    /// <summary>Namespace used when the generator can't get a default namespace (same as <see cref="Generation.CradleCmapGenerator"/>).</summary>
    public const string FallbackNamespace = "Cradle.Generated";

    public static string PathOf(string cmapPath) => cmapPath + ".cs";

    /// <summary>
    /// Class name, derived from the file name; the generator (<see cref="Generation.CradleCmapGenerator"/>) uses it too. The generated class has four members, Key, Payload, Xml, Enter,
    /// and a class with the same name as a member doesn't compile (CS0542), so these names get a "_" suffix; C# keywords already got one from <see cref="CSharpLiteral.SanitizeIdentifier"/>.
    /// </summary>
    public static string ClassNameOf(string cmapPath)
    {
        string name = CSharpLiteral.SanitizeIdentifier(Path.GetFileNameWithoutExtension(cmapPath));
        return GeneratedMemberNames.Contains(name) ? name + "_" : name;
    }

    /// <summary>
    /// Which point a label point key actually binds to in <paramref name="document"/>, written as "layerIndex..key"; null when not found. Same rules as the game's Map2d.getPoint:
    /// "layerName..key" looks only at the first layer with that name (layer names can only be letters, digits, underscores), "index~..key" uses the layer index, and a bare key takes the first layer in layer order that has the key.
    /// At runtime only the last of same-named points in one layer is kept, so distinguishing by layer and key is enough.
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

    // ---- Plain text (testable offline) ----

    /// <summary>Content of a new file (CRLF): usings, namespace, explanatory comment, empty partial class.</summary>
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

    /// <summary>Default event method names: OnEnter, OnCheck_&lt;key&gt;, OnStand_&lt;key&gt; (key is the part after <c>..</c>, turned into a valid identifier).</summary>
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
    /// Line (1-based) of the method declaration in class <paramref name="className"/> bound to this event (same trigger, same label point); -1 when none.
    /// Attributes in comments don't count. When <paramref name="canonicalLabel"/> is given (usually <see cref="CanonicalLabel"/> for the current map), label points are compared by the point they actually bind to.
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
            // [CLMapEvent( in comments and strings is already blank in code; skip when code[...] is not '['.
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
    /// Plans adding this event at the end of the class: returns false when it exists, with <paramref name="line"/> the existing method's line;
    /// otherwise returns true with the insertion position (index into <paramref name="text"/>) and the text to insert, and <paramref name="line"/> is the new method's declaration line after insertion.
    /// <paramref name="canonicalLabel"/> is the same as for <see cref="FindEventLine"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file has no partial class <paramref name="className"/>.</exception>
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
            throw new InvalidOperationException(Strings.Map_TheCEventsFileHasNo + className + Strings.Map_ToAddTheEventTo);
        }

        string baseName = MethodNameOf(kind, labelKey);
        string method = baseName;
        // A method with the class's name doesn't compile either (CS0542, such as adding an Enter event to OnEnter.cmap); add a suffix as for duplicates.
        for (int i = 0; method == className || AddonCodeBehind.FindMethodLine(text, className, method) > 0; i++)
        {
            method = baseName + "_" + i;
        }

        // Same as AddonCodeBehind.Ensure: insert at the start of the line with the class's closing brace; when code precedes the brace, insert just before the brace.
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

    /// <summary><see cref="PlanEvent"/> plus insertion: returns the text with the event added (unchanged when it exists); <paramref name="line"/> is the method declaration's line.</summary>
    public static string AddEvent(string text, string className, MapEventKind kind, string? labelKey, out int line, Func<string, string?>? canonicalLabel = null)
    {
        if (!PlanEvent(text, className, kind, labelKey, out int insertAt, out string insertion, out line, canonicalLabel))
        {
            return text;
        }

        return text.Substring(0, insertAt) + insertion + text.Substring(insertAt);
    }

    /// <summary>Replaces whole-word <paramref name="oldClass"/> outside comments and strings with <paramref name="newClass"/>.</summary>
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

    /// <summary>Line (1-based) of the <c>class className</c> declaration; 1 when none.</summary>
    public static int ClassLine(string text, string className)
    {
        string code = AddonCodeBehind.BlankCommentsAndStrings(text);
        Match match = Regex.Match(code, @"\bclass[ \t]+" + Regex.Escape(className) + @"\b");
        return match.Success ? LineOf(text, match.Index) : 1;
    }

    // ---- VS ----

#if !CRADLE_VSCODE
    /// <summary>
    /// Namespace for a new file, which must match the generator's: the namespace of the existing generated X.cmap.g.cs when there is one; otherwise by project (<see cref="Cui.CuiVisualEditor.CuiCodeBehindSync.NamespaceFor"/>);
    /// <see cref="FallbackNamespace"/> when neither is available.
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
            // Unreadable counts as missing; fall back to the project below.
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
    /// Ensures X.cmap.cs exists (writes the skeleton when missing); when <paramref name="kind"/> is not null, ensures the event exists (added at the end of the class when missing), then nests it under the .cmap.
    /// Returns the file path and the line to jump to: the event method's declaration line, or the class declaration line when <paramref name="kind"/> is null.
    /// <paramref name="canonicalLabel"/> is the same as for <see cref="FindEventLine"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file has no partial class X.</exception>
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
            ToolkitOutput.Warning(Strings.Map_CouldnTFind + Path.GetFileName(cmapPath) + Strings.Map_InTheSolution + ex.Message);
        }

        if (!ProjectFileText.Exists(path))
        {
            ProjectFileText.Write(path, Skeleton(NamespaceFor(cmapPath, cmapItem), className, Path.GetFileName(cmapPath)), new UTF8Encoding(true));
            ToolkitOutput.Info(Strings.Map_Created + Path.GetFileName(path) + Strings.Map_Symbol4);
        }

        string text = ProjectFileText.Read(path);
        int line;
        if (kind == null)
        {
            line = ClassLine(text, className);
        }
        else if (PlanEvent(text, className, kind.Value, labelKey, out int insertAt, out string insertion, out line, canonicalLabel))
        {
            ProjectFileText.Write(path, text.Substring(0, insertAt) + insertion + text.Substring(insertAt), new UTF8Encoding(true));
        }

        // The generated file predates Key (not partial, no Key): without regenerating, adding X.cmap.cs fails to compile.
        if (cmapItem != null && GeneratedLacksKey(cmapPath))
        {
            CradleToolkitPackage.EnableAndGenerate(cmapItem);
        }

        CradleToolkitPackage.NestCompanionsSoon(dte?.Solution, cmapPath);
        return (path, line);
    }

    /// <summary>The generated X.cmap.g.cs doesn't exist, or predates the Key constant. Unreadable counts as fine (no regeneration).</summary>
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

    /// <summary>Opens the file in VS and jumps to line <paramref name="line"/>.</summary>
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

    /// <summary>After a .cmap rename: renames X.cmap.cs along with it and replaces the class name inside. Does nothing when a .cmap.cs with the new name already exists.</summary>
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

                // Let DTE do the rename: the disk file and the project item change together.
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
            ToolkitOutput.Error(Strings.Map_CouldnTCarryTheCEvents + oldName + Strings.Map_AlongWithTheRename + ex.Message + Strings.Map_RenameTheCmapCsAndIts);
        }
    }

#endif
    // ---- Private helpers ----

    /// <summary>Member names in the generated class (<see cref="Generation.CradleCmapGenerator"/>); the class name can't equal them.</summary>
    private static readonly HashSet<string> GeneratedMemberNames = new HashSet<string>(StringComparer.Ordinal) { "Key", "Payload", "Xml", "Enter" };

    /// <summary>The game's M2DBase.RegFindPointLayer and RegFindPointLayerIndex: the "layerName.." and "index~.." before a label point key.</summary>
    private static readonly Regex PointLayerPattern = new Regex(@"^(\w+) *\.\. *");

    private static readonly Regex PointLayerIndexPattern = new Regex(@"^(\d+)~\.\. *");

    /// <summary>Start of [CLMapEvent( (matched on the source text; the caller then checks with code that the [ isn't in a comment or string).</summary>
    private static readonly Regex AttributePattern = new Regex(
        @"\[\s*(?:global::)?(?:CradleLoader\.Map\.Scripts\.)?CLMapEvent(?:Attribute)?\s*\(", RegexOptions.CultureInvariant);

    /// <summary>Trigger argument with whitespace removed, optionally preceded by a qualified name.</summary>
    private static readonly Regex TriggerPattern = new Regex(@"(?:^|[.:])MapEventTrigger\.(Enter|Check|Stand)$", RegexOptions.CultureInvariant);

    /// <summary>Line of the first method declaration after the attribute (matched on code, where comments are already blank).</summary>
    private static readonly Regex DeclarationPattern = new Regex(
        @"(?m)^[ \t]*(?:[\w<>\[\],.?]+[ \t]+)+[\w]+[ \t]*\(", RegexOptions.CultureInvariant);

#if !CRADLE_VSCODE
    private static void RenameClassInFile(string path, string oldClass, string newClass)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string text = ProjectFileText.Read(path);
        string updated = RenameClass(text, oldClass, newClass);
        if (updated == text)
        {
            return;
        }

        ProjectFileText.Write(path, updated, new UTF8Encoding(true));
    }

#endif
    /// <summary>Text of an event method (each line with indent and newline): comment, attribute, empty method body.</summary>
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
    /// Splits arguments (top-level commas) starting from the '(' at openParen in code; each argument comes with the source text (Raw, for string contents) and the code with comments and strings blanked (Code, for structure).
    /// null when there is no matching ')'.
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

    /// <summary>Value of a string literal argument ("...", @"..."); null when it isn't a literal (such as Name = "...", null).</summary>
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

    /// <summary>Unescapes common C# escapes (\\ \" \' \n \r \t \0).</summary>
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
    /// Whether two label point keys are the same event. When <paramref name="canonical"/> can resolve <paramref name="wanted"/>, compares by the point actually bound:
    /// an old event with a bare key binds to the first point with that key in layer order, so adding an event for a same-key point on another layer must not count as it; an old event bound to no point doesn't count either.
    /// When it can't resolve, compares text: keys are equal, or the parts after <c>..</c> are equal and at least one side has no layer.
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

    /// <summary>"index..key" when layer <paramref name="layerIndex"/> has a label point with key <paramref name="key"/>; otherwise (including an out-of-range index) null.</summary>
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

    /// <summary>The part after the last <c>..</c> in a label point key; the whole key when there is no layer.</summary>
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

    /// <summary>Line of the first method declaration after the attribute; the attribute's line when not found (or past the class's closing brace).</summary>
    private static int LineAfterAttribute(string text, string code, int from, int closeBrace, int attributeIndex)
    {
        Match declaration = DeclarationPattern.Match(code, from);
        int index = declaration.Success && declaration.Index < closeBrace ? declaration.Index : attributeIndex;
        return LineOf(text, index);
    }

    /// <summary>Line (1-based) of an index.</summary>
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
