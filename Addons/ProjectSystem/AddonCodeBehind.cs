using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Cui.CuiVisualEditor;
#if !CRADLE_VSCODE
using EnvDTE;
using Microsoft.VisualStudio.Shell;
#endif
using CradleToolkit.Localization;

namespace CradleToolkit.Addons.ProjectSystem;

/// <summary>
/// The callback file <c>X.citem.cs</c> for .citem/.cplugin/.cskill: a hand-written partial class whose
/// OnUse/OnExplode/OnEquip/OnEnable/OnTrigger the generated code forwards to. The editor's callback buttons and <see cref="AddonFileCoordinator.Prepare"/> before save both go through here.
/// When the callback file is open in VS, reads and writes the editor's content (including unsaved changes); otherwise the disk.
/// </summary>
internal static class AddonCodeBehind
{
    /// <summary>Namespace the generator uses when the default namespace is unavailable; the callback file skeleton matches it.</summary>
    public const string FallbackNamespace = "Cradle.Generated";

    /// <summary>The grenade's main callback name, matching ItemDefinitionDocument.CallbackName; <see cref="CallbackNameOf"/> does not handle grenades, so pass it explicitly.</summary>
    public const string GrenadeCallbackName = "OnExplode";

    /// <summary>The food's main callback name, matching ItemDefinitionDocument.CallbackName; <see cref="CallbackNameOf"/> does not handle food, so pass it explicitly.</summary>
    public const string FoodCallbackName = "OnEat";

    private sealed class Signature
    {
        public Signature(string returnType, string parameters, string body, string summary)
        {
            ReturnType = returnType;
            Parameters = parameters;
            Body = body;
            Summary = summary;
        }

        public string ReturnType { get; }

        public string Parameters { get; }

        public string Body { get; }

        public string Summary { get; }
    }

    public static string PathOf(string definitionPath) => definitionPath + ".cs";

    public static string ClassNameOf(string definitionPath) => Path.GetFileNameWithoutExtension(definitionPath);

    /// <summary>Whether the file name can be a class name; if not, no callback file is created and the generator reports an error asking the author to rename.</summary>
    public static bool HasUsableClassName(string definitionPath) => AddonIdentifier.IsValidName(ClassNameOf(definitionPath));

    public static string CallbackNameOf(AddonDocumentKind kind) => kind switch
    {
        AddonDocumentKind.Item => "OnUse",
        AddonDocumentKind.Plugin => "OnEquip",
        _ => "OnEnable",
    };

    /// <summary>
    /// Ensures the callback file exists and contains the callback method (added before the class's closing brace if missing; existing ones are untouched), and nests it under the definition file when definitionItem is not null.
    /// Returns the callback file path and the method's line (1-based).
    /// </summary>
    /// <param name="callback">Method to ensure; defaults to this definition kind's main callback (OnUse/OnEquip/OnEnable); pass OnExplode for grenades, OnEat for food, and OnTrigger for a skill's key callback.</param>
    /// <exception cref="InvalidOperationException">No partial class in the file.</exception>
    public static (string Path, int Line) Ensure(string definitionPath, string namespaceName, AddonDocumentKind kind,
#if !CRADLE_VSCODE
        ProjectItem? definitionItem,
#endif
        string? callback = null)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif

        string codeBehindPath = PathOf(definitionPath);
        string className = ClassNameOf(definitionPath);
        callback ??= CallbackNameOf(kind);
        Signature signature = callback == SkillDefinitionDocument.TriggerCallbackName ? TriggerSignature
            : callback == GrenadeCallbackName ? GrenadeSignature
            : callback == FoodCallbackName ? FoodSignature
            : SignatureOf(kind);

        if (!ProjectFileText.Exists(codeBehindPath))
        {
            ProjectFileText.Write(codeBehindPath, Skeleton(namespaceName, className, callback, signature), new UTF8Encoding(true));
            ToolkitOutput.Info(Strings.Addons_Created + Path.GetFileName(codeBehindPath) + Strings.Addons_With + callback + Strings.Addons_Symbol5);
        }

        string text = ProjectFileText.Read(codeBehindPath);
        int line = FindMethodLine(text, className, callback);
        if (line <= 0)
        {
            string code = BlankCommentsAndStrings(text);
            if (CuiViewModelSync.ClassBodyOf(code, className, out int closeBrace) == null)
            {
                throw new InvalidOperationException(
                    string.Format(Strings.Addons_NoPartialClassToAdd, Path.GetFileName(codeBehindPath), className, callback));
            }

            // Insert before the line with the class's closing brace, indented one level deeper than that line; if code precedes the brace on that line, insert right before the brace.
            string newline = text.Contains("\r\n") ? "\r\n" : "\n";
            int lineStart = text.LastIndexOf('\n', closeBrace) + 1;
            string classIndent = text.Substring(lineStart, closeBrace - lineStart);
            int insertAt = lineStart;
            if (classIndent.Trim().Length > 0)
            {
                insertAt = closeBrace;
                classIndent = string.Empty;
            }

            string unit = classIndent.Contains("\t") || Regex.IsMatch(text, @"(?m)^\t") ? "\t" : "    ";
            string stub = newline + Method(callback, signature, classIndent + unit, newline);
            if (insertAt == closeBrace)
            {
                stub += classIndent;
            }

            string updated = text.Substring(0, insertAt) + stub + text.Substring(insertAt);
            ProjectFileText.Write(codeBehindPath, updated, new UTF8Encoding(true));
            ToolkitOutput.Info(Strings.Addons_Added + callback + Strings.Addons_To4 + Path.GetFileName(codeBehindPath) + Strings.Addons_Symbol5);
            line = FindMethodLine(updated, className, callback);
        }

#if !CRADLE_VSCODE
        if (definitionItem != null)
        {
            AttachToDefinition(definitionItem, definitionPath, codeBehindPath);
        }
#endif

        return (codeBehindPath, line);
    }

    /// <summary>
    /// Line (1-based) of the declaration of method <paramref name="method"/> in class <paramref name="className"/>; -1 if absent.
    /// Searches only inside this class's braces, skipping comments and strings; attributes and modifiers may precede the method; calls (return X(, x.X() do not count.
    /// </summary>
    public static int FindMethodLine(string text, string className, string method)
    {
        string code = BlankCommentsAndStrings(text);
        string? body = CuiViewModelSync.ClassBodyOf(code, className, out int closeBrace);
        if (body == null)
        {
            return -1;
        }

        int bodyStart = closeBrace - body.Length;
        var declaration = new Regex(
            @"(?m)^[ \t]*(?:\[[^\]\r\n]*\][ \t]*)*(?:[\w<>\[\],.?]+[ \t]+)*?(?<type>[\w<>\[\],.?]+)[ \t]+" + Regex.Escape(method) + @"[ \t]*\(");
        foreach (Match match in declaration.Matches(body))
        {
            if (match.Groups["type"].Value is "return" or "new" or "await" or "throw" or "else" or "yield" or "case" or "goto" or "in" or "is" or "as")
            {
                continue;
            }

            int index = bodyStart + match.Index;
            int count = 1;
            for (int i = 0; i < index; i++)
            {
                if (text[i] == '\n')
                {
                    count++;
                }
            }

            return count;
        }

        return -1;
    }

    /// <summary>Replaces comments, strings and char literals with spaces (keeping newlines); the length is unchanged so indices map one-to-one to the original.</summary>
    public static string BlankCommentsAndStrings(string text)
    {
        char[] chars = text.ToCharArray();
        int i = 0;
        while (i < chars.Length)
        {
            char c = chars[i];
            if (c == '/' && i + 1 < chars.Length && chars[i + 1] == '/')
            {
                while (i < chars.Length && chars[i] != '\n')
                {
                    Blank(chars, i++);
                }
            }
            else if (c == '/' && i + 1 < chars.Length && chars[i + 1] == '*')
            {
                int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? chars.Length : end + 2;
                while (i < end)
                {
                    Blank(chars, i++);
                }
            }
            else if (c == '"' && i + 2 < chars.Length && chars[i + 1] == '"' && chars[i + 2] == '"')
            {
                // Raw strings: """...""" or more quotes, matched by the number of opening quotes.
                int quotes = 0;
                while (i + quotes < chars.Length && chars[i + quotes] == '"')
                {
                    quotes++;
                }

                int end = text.IndexOf(new string('"', quotes), i + quotes, StringComparison.Ordinal);
                end = end < 0 ? chars.Length : end + quotes;
                while (i < end)
                {
                    Blank(chars, i++);
                }
            }
            else if (c == '"' || c == '\'')
            {
                bool verbatim = c == '"' && i > 0 && (chars[i - 1] == '@' || (chars[i - 1] == '$' && i > 1 && chars[i - 2] == '@'));
                Blank(chars, i++);
                while (i < chars.Length)
                {
                    char d = chars[i];
                    if (!verbatim && d == '\\' && i + 1 < chars.Length)
                    {
                        Blank(chars, i++);
                        Blank(chars, i++);
                        continue;
                    }

                    if (d == c)
                    {
                        if (verbatim && i + 1 < chars.Length && chars[i + 1] == '"')
                        {
                            Blank(chars, i++);
                            Blank(chars, i++);
                            continue;
                        }

                        Blank(chars, i++);
                        break;
                    }

                    if (!verbatim && d == '\n')
                    {
                        break;
                    }

                    Blank(chars, i++);
                }
            }
            else
            {
                i++;
            }
        }

        return new string(chars);
    }

    private static void Blank(char[] chars, int index)
    {
        if (chars[index] != '\n' && chars[index] != '\r')
        {
            chars[index] = ' ';
        }
    }

    /// <summary>Content of the callback file: the editor's (including unsaved changes) when open in VS, otherwise the disk's; null when the file does not exist.</summary>
    public static string? ReadText(string codeBehindPath)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        return ProjectFileText.Exists(codeBehindPath) ? ProjectFileText.Read(codeBehindPath) : null;
    }

    /// <summary>Nests under the definition file: already nested items are left alone; items in the project but not nested get DependentUpon; items not in the project are added first. Failing to nest does not affect the callback itself.</summary>
#if !CRADLE_VSCODE
    private static void AttachToDefinition(ProjectItem definitionItem, string definitionPath, string codeBehindPath)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        try
        {
            if (CuiCodeBehindSync.HasChildNamed(definitionItem, Path.GetFileName(codeBehindPath)))
            {
                return;
            }

            ProjectItem item = definitionItem.DTE?.Solution?.FindProjectItem(codeBehindPath)
                ?? definitionItem.ProjectItems.AddFromFile(codeBehindPath);
            CuiCodeBehindSync.NestCodeBehind(item, definitionPath);
        }
        catch (Exception ex)
        {
            ToolkitOutput.Warning(Strings.Addons_CouldnTNest + Path.GetFileName(codeBehindPath) + Strings.Addons_Under + Path.GetFileName(definitionPath) + Strings.Addons_Symbol9 + ex.Message);
        }
    }

#endif
    private static readonly Signature TriggerSignature = new Signature(
        "void",
        "ISkillContext context",
        "",
        "Runs when the player presses the skill's trigger keys while the skill is on (or code calls CLAddonsAPI.TriggerSkill).");

    private static readonly Signature GrenadeSignature = new Signature(
        "void",
        "IGrenadeExplosion explosion",
        "",
        "Runs once when this grenade explodes: explosion.X/Y is where, explosion.Grade its grade.");

    private static readonly Signature FoodSignature = new Signature(
        "void",
        "IFoodEaten food",
        "",
        "Runs when the player eats or drinks this food: food.Amount is how much of it fitted in the stomach.");

    private static Signature SignatureOf(AddonDocumentKind kind) => kind switch
    {
        AddonDocumentKind.Item => new Signature(
            "ItemUseResult",
            "IItemUseContext context",
            "return ItemUseResult.Succeeded;",
            "Runs when the player uses this item. Return Succeeded when the use worked; that also unlocks skills set to unlock when this item is used."),
        AddonDocumentKind.Plugin => new Signature(
            "void",
            "IPluginContext context, IBehaviorLifetime lifetime",
            "",
            "Runs when the plugin is equipped, and again after a save is loaded. Pass anything that must stop when the plugin is removed to lifetime.Track(...)."),
        _ => new Signature(
            "void",
            "ISkillContext context, IBehaviorLifetime lifetime",
            "",
            "Runs when the skill is turned on, and again after a save is loaded. Pass anything that must stop when the skill is turned off to lifetime.Track(...)."),
    };

    private static string Skeleton(string namespaceName, string className, string callback, Signature signature)
    {
        const string nl = "\r\n";
        string ns = string.IsNullOrWhiteSpace(namespaceName) ? FallbackNamespace : namespaceName.Trim();
        var text = new StringBuilder();
        text.Append("using CradleLoader.Addons.Runtime;").Append(nl).Append(nl)
            .Append("namespace ").Append(ns).Append(nl).Append('{').Append(nl)
            .Append("    public sealed partial class ").Append(className).Append(nl)
            .Append("    {").Append(nl)
            .Append(Method(callback, signature, "        ", nl))
            .Append("    }").Append(nl)
            .Append('}').Append(nl);
        return text.ToString();
    }

    private static string Method(string callback, Signature signature, string indent, string newline)
    {
        var text = new StringBuilder();
        string unit = indent.EndsWith("\t", StringComparison.Ordinal) ? "\t" : "    ";
        text.Append(indent).Append("// ").Append(signature.Summary).Append(newline)
            .Append(indent).Append("private ").Append(signature.ReturnType).Append(' ').Append(callback)
            .Append('(').Append(signature.Parameters).Append(')').Append(newline)
            .Append(indent).Append('{').Append(newline);
        if (signature.Body.Length > 0)
        {
            text.Append(indent).Append(unit).Append(signature.Body).Append(newline);
        }

        text.Append(indent).Append('}').Append(newline);
        return text.ToString();
    }
}
