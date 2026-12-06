using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Cui.CuiVisualEditor;
using EnvDTE;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Addons.ProjectSystem;

/// <summary>
/// .citem/.cplugin/.cskill 的回调文件 <c>X.citem.cs</c>：作者手写的 partial 类，生成代码转调里面的
/// OnUse/OnExplode/OnEquip/OnEnable/OnTrigger。编辑器的回调按钮和保存前的 <see cref="AddonFileCoordinator.Prepare"/> 都走这里。
/// 回调文件在 VS 里开着时读写编辑器里的内容（含没存的改动），否则读写磁盘。
/// </summary>
internal static class AddonCodeBehind
{
    /// <summary>生成器在拿不到默认命名空间时用的命名空间，回调文件骨架和它一致。</summary>
    public const string FallbackNamespace = "Cradle.Generated";

    /// <summary>手雷的主回调名，和 ItemDefinitionDocument.CallbackName 一致；<see cref="CallbackNameOf"/> 不认手雷，手雷要显式传它。</summary>
    public const string GrenadeCallbackName = "OnExplode";

    /// <summary>食物的主回调名，和 ItemDefinitionDocument.CallbackName 一致；<see cref="CallbackNameOf"/> 不认食物，食物要显式传它。</summary>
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

    /// <summary>文件名能不能当类名；不能时不建回调文件，生成器会报错让作者改名。</summary>
    public static bool HasUsableClassName(string definitionPath) => AddonIdentifier.IsValidName(ClassNameOf(definitionPath));

    public static string CallbackNameOf(AddonDocumentKind kind) => kind switch
    {
        AddonDocumentKind.Item => "OnUse",
        AddonDocumentKind.Plugin => "OnEquip",
        _ => "OnEnable",
    };

    /// <summary>
    /// 保证回调文件存在、里面有回调方法（没有就补在类的右花括号前，已有的不动），definitionItem 不为 null 时挂到定义文件下面。
    /// 返回回调文件路径和方法所在行（从 1 数）。
    /// </summary>
    /// <param name="callback">要保证的方法，默认是这种定义的主回调（OnUse/OnEquip/OnEnable）；手雷传 OnExplode，食物传 OnEat，技能的按键回调传 OnTrigger。</param>
    /// <exception cref="InvalidOperationException">文件里找不到 partial class。</exception>
    public static (string Path, int Line) Ensure(string definitionPath, string namespaceName, AddonDocumentKind kind, ProjectItem? definitionItem, string? callback = null)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string codeBehindPath = PathOf(definitionPath);
        string className = ClassNameOf(definitionPath);
        callback ??= CallbackNameOf(kind);
        Signature signature = callback == SkillDefinitionDocument.TriggerCallbackName ? TriggerSignature
            : callback == GrenadeCallbackName ? GrenadeSignature
            : callback == FoodCallbackName ? FoodSignature
            : SignatureOf(kind);

        TextDocument? buffer = OpenBuffer(codeBehindPath);
        if (buffer == null && !File.Exists(codeBehindPath))
        {
            File.WriteAllText(codeBehindPath, Skeleton(namespaceName, className, callback, signature), new UTF8Encoding(true));
            ToolkitOutput.Info("Created " + Path.GetFileName(codeBehindPath) + " with " + callback + ".");
        }

        string text = buffer != null ? ReadBuffer(buffer) : File.ReadAllText(codeBehindPath);
        int line = FindMethodLine(text, className, callback);
        if (line <= 0)
        {
            string code = BlankCommentsAndStrings(text);
            if (CuiViewModelSync.ClassBodyOf(code, className, out int closeBrace) == null)
            {
                throw new InvalidOperationException(
                    Path.GetFileName(codeBehindPath) + " has no \"partial class " + className + "\" to add " + callback + " to.");
            }

            // 插在类的右花括号那一行前面，缩进按那一行再加一级；右花括号前面还有代码时插在花括号前面。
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

            if (buffer != null)
            {
                InsertIntoBuffer(buffer, text, insertAt, stub);
            }
            else
            {
                File.WriteAllText(codeBehindPath, text.Substring(0, insertAt) + stub + text.Substring(insertAt), new UTF8Encoding(true));
            }

            string updated = text.Substring(0, insertAt) + stub + text.Substring(insertAt);
            ToolkitOutput.Info("Added " + callback + " to " + Path.GetFileName(codeBehindPath) + ".");
            line = FindMethodLine(updated, className, callback);
        }

        if (definitionItem != null)
        {
            AttachToDefinition(definitionItem, definitionPath, codeBehindPath);
        }

        return (codeBehindPath, line);
    }

    /// <summary>
    /// 类 <paramref name="className"/> 里方法 <paramref name="method"/> 的声明所在行（从 1 数），没有时为 -1。
    /// 只在这个类的花括号里找，跳过注释和字符串；方法前面可以有特性和修饰符，调用（return X(、x.X(）不算。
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

    /// <summary>注释和字符串、字符字面量换成空格（换行保留），长度不变，下标和原文一一对应。</summary>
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
                // 原始字符串："""...""" 或更多引号，按开头的引号数配对。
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

    /// <summary>回调文件的内容：VS 里开着时是编辑器里的（含没存的改动），否则是磁盘上的；文件不存在时为 null。</summary>
    public static string? ReadText(string codeBehindPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        TextDocument? buffer = OpenBuffer(codeBehindPath);
        if (buffer != null)
        {
            return ReadBuffer(buffer);
        }

        return File.Exists(codeBehindPath) ? File.ReadAllText(codeBehindPath) : null;
    }

    /// <summary>VS 里开着的这个文件的文本缓冲；没开着时为 null。地图的 C# 事件文件（MapCodeBehind）也用。</summary>
    internal static TextDocument? OpenBuffer(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            if (Package.GetGlobalService(typeof(DTE)) is not DTE dte)
            {
                return null;
            }

            foreach (Document document in dte.Documents)
            {
                if (string.Equals(document.FullName, path, StringComparison.OrdinalIgnoreCase))
                {
                    return document.Object("TextDocument") as TextDocument;
                }
            }
        }
        catch (Exception ex)
        {
            ToolkitOutput.Warning("couldn't look up the open editor buffer of " + Path.GetFileName(path) + ", so the file on disk is used: " + ex.Message);
        }

        return null;
    }

    internal static string ReadBuffer(TextDocument buffer)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return buffer.StartPoint.CreateEditPoint().GetText(buffer.EndPoint);
    }

    /// <summary>在缓冲区 <paramref name="index"/>（按 <paramref name="text"/> 的下标）处插入；按行号和行内位置定位，和换行写法无关。</summary>
    internal static void InsertIntoBuffer(TextDocument buffer, string text, int index, string insertion)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        int line = 1;
        int lineStart = 0;
        for (int i = 0; i < index; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        EditPoint point = buffer.StartPoint.CreateEditPoint();
        point.MoveToLineAndOffset(line, index - lineStart + 1);
        point.Insert(insertion);
    }

    /// <summary>挂到定义文件下面：已挂在它下面的不动；项目里有但没挂的补 DependentUpon；不在项目里的先加进项目。挂不上不影响回调本身。</summary>
    private static void AttachToDefinition(ProjectItem definitionItem, string definitionPath, string codeBehindPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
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
            ToolkitOutput.Warning("couldn't nest " + Path.GetFileName(codeBehindPath) + " under " + Path.GetFileName(definitionPath) + ": " + ex.Message);
        }
    }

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
