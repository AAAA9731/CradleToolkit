using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Cui.CuiVisualEditor;
using EnvDTE;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Addons.ProjectSystem;

/// <summary>.citem/.cplugin/.cskill 在项目里的善后：新建时换掉模板里的占位 id，改名时带着回调文件走，保存前补回调文件。</summary>
internal static class AddonFileCoordinator
{
    /// <summary>
    /// 刚从模板加进项目：id 还是模板里的占位（local.item 之类）时换成"项目名.文件名"，免得几个新文件撞 id。
    /// 在 VS 打开新文件之前调，所以直接写磁盘，不会和编辑器冲突。
    /// </summary>
    public static void OnAdded(ProjectItem item)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (!TryRead(item, out string path, out AddonDocumentKind kind, out AddonDefinitionDocument? document) || document == null)
        {
            return;
        }

        if (!string.Equals(document.Id, AddonDocumentFiles.Template(kind).Id, StringComparison.Ordinal))
        {
            return;
        }

        string projectName;
        try
        {
            projectName = item.ContainingProject?.Name ?? string.Empty;
        }
        catch
        {
            projectName = string.Empty;
        }

        string id = IdSegment(projectName, "mymod") + "." + IdSegment(Path.GetFileNameWithoutExtension(path), kind.ToString().ToLowerInvariant());
        if (!AddonIdentifier.IsValidId(id))
        {
            return;
        }

        document.Id = id;
        try
        {
            File.WriteAllText(path, AddonDocumentFiles.ToXml(document), new UTF8Encoding(false));
            ToolkitOutput.Info("Set the Id of " + Path.GetFileName(path) + " to " + id + ".");
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            ToolkitOutput.Error("couldn't set the Id of " + Path.GetFileName(path) + " to " + id + ": " + ex.Message + ". Set it by hand.");
        }
    }

    /// <summary>
    /// 定义文件改了名：回调文件 <c>旧名.citem.cs</c> 跟着改名（VS 已经连同子项一起改了的就不再改），
    /// 里面的旧类名（包括构造函数名）换成新类名，类名就是文件名。新名字的回调文件已经存在时不动，生成器会报出来。
    /// </summary>
    public static void OnRenamed(ProjectItem item, string oldName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string path;
        try
        {
            path = item.FileNames[1];
        }
        catch
        {
            return;
        }

        string? directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(directory)
            || !AddonDocumentFiles.TryKindOf(path, out AddonDocumentKind kind)
            || !AddonDocumentFiles.TryKindOf(oldName, out AddonDocumentKind oldKind) || kind != oldKind)
        {
            return;
        }

        string oldDefinition = Path.Combine(directory, oldName);
        string oldCodeBehind = AddonCodeBehind.PathOf(oldDefinition);
        string newCodeBehind = AddonCodeBehind.PathOf(path);
        string oldClass = AddonCodeBehind.ClassNameOf(oldDefinition);
        string newClass = AddonCodeBehind.ClassNameOf(path);
        if (string.Equals(oldClass, newClass, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            if (File.Exists(oldCodeBehind) && !string.Equals(oldCodeBehind, newCodeBehind, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(newCodeBehind))
                {
                    return;
                }

                ProjectItem? child = item.DTE?.Solution?.FindProjectItem(oldCodeBehind);
                if (child != null)
                {
                    // 交给 DTE 改名：磁盘文件和项目里的项一起改。
                    child.Name = Path.GetFileName(newCodeBehind);
                    ToolkitOutput.Info("Renamed " + Path.GetFileName(oldCodeBehind) + " to " + Path.GetFileName(newCodeBehind) + ".");
                }
                else
                {
                    File.Move(oldCodeBehind, newCodeBehind);
                    ToolkitOutput.Info("Renamed " + Path.GetFileName(oldCodeBehind) + " to " + Path.GetFileName(newCodeBehind) + ".");
                }
            }

            if (File.Exists(newCodeBehind) && AddonIdentifier.IsValidName(oldClass) && AddonIdentifier.IsValidName(newClass))
            {
                RenameClass(newCodeBehind, oldClass, newClass);
            }

            // 旧名字生成的 X.citem.g.cs 留着的话，同一个 id 会注册两次；生成器随后按新名字重新生成。
            string oldGenerated = oldDefinition + ".g.cs";
            if (File.Exists(oldGenerated) && !string.Equals(oldGenerated, path + ".g.cs", StringComparison.OrdinalIgnoreCase))
            {
                ProjectItem? generated = item.DTE?.Solution?.FindProjectItem(oldGenerated);
                if (generated != null)
                {
                    generated.Delete();
                }
                else
                {
                    File.Delete(oldGenerated);
                }
            }
        }
        catch (Exception ex)
        {
            ToolkitOutput.Error("couldn't carry " + Path.GetFileName(oldCodeBehind) + " along with the rename to " + Path.GetFileName(newCodeBehind) + ": " + ex.Message + ". Rename both by hand.");
        }
    }

    /// <summary>保存前（<c>GeneratorBinding.BeforeGenerate</c>）：开了回调就保证回调文件和方法都在、挂在定义文件下面。</summary>
    public static void Prepare(ProjectItem item)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (!TryRead(item, out string path, out AddonDocumentKind kind, out AddonDefinitionDocument? document)
            || document == null || !AddonCodeBehind.HasUsableClassName(path))
        {
            return;
        }

        bool trigger = document is SkillDefinitionDocument { HasTrigger: true };
        if (!document.HasCallback && !trigger)
        {
            return;
        }

        // 失败（比如回调文件里找不到这个类）时不在这里报：生成器会检查回调方法在不在，报进错误列表。
        try
        {
            string namespaceName = CuiCodeBehindSync.NamespaceFor(item);
            if (document.HasCallback)
            {
                AddonCodeBehind.Ensure(path, namespaceName, kind, item, document.CallbackName);
            }

            if (trigger)
            {
                AddonCodeBehind.Ensure(path, namespaceName, kind, item, SkillDefinitionDocument.TriggerCallbackName);
            }
        }
        catch (Exception ex)
        {
            ToolkitOutput.Error("couldn't set up " + Path.GetFileName(AddonCodeBehind.PathOf(path)) + ": " + ex.Message);
        }
    }

    /// <summary>把文件里（注释和字符串之外）整词的旧类名换成新类名。文件在 VS 里开着时改编辑器里的内容。</summary>
    private static void RenameClass(string codeBehindPath, string oldClass, string newClass)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        TextDocument? buffer = null;
        if (Package.GetGlobalService(typeof(DTE)) is DTE dte)
        {
            foreach (Document document in dte.Documents)
            {
                if (string.Equals(document.FullName, codeBehindPath, StringComparison.OrdinalIgnoreCase))
                {
                    buffer = document.Object("TextDocument") as TextDocument;
                    break;
                }
            }
        }

        string text = buffer != null ? buffer.StartPoint.CreateEditPoint().GetText(buffer.EndPoint) : File.ReadAllText(codeBehindPath);
        string code = AddonCodeBehind.BlankCommentsAndStrings(text);
        var updated = new StringBuilder(text);
        MatchCollection matches = Regex.Matches(code, @"(?<![\w@.])" + Regex.Escape(oldClass) + @"(?!\w)");
        if (matches.Count == 0)
        {
            return;
        }

        for (int i = matches.Count - 1; i >= 0; i--)
        {
            updated.Remove(matches[i].Index, oldClass.Length).Insert(matches[i].Index, newClass);
        }

        if (buffer != null)
        {
            EditPoint start = buffer.StartPoint.CreateEditPoint();
            start.ReplaceText(buffer.EndPoint, updated.ToString(), (int)vsEPReplaceTextOptions.vsEPReplaceTextKeepMarkers);
        }
        else
        {
            File.WriteAllText(codeBehindPath, updated.ToString(), new UTF8Encoding(true));
        }
    }

    /// <summary>读不出来时返回 false，交给生成器报错。</summary>
    private static bool TryRead(ProjectItem item, out string path, out AddonDocumentKind kind, out AddonDefinitionDocument? document)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        document = null;
        kind = default;
        try
        {
            path = item.FileNames[1];
        }
        catch
        {
            path = string.Empty;
            return false;
        }

        if (!AddonDocumentFiles.TryKindOf(path, out kind))
        {
            return false;
        }

        try
        {
            document = AddonDocumentFiles.Parse(kind, File.ReadAllText(path));
            return true;
        }
        catch (Exception ex) when (ex is AddonFormatException || ex is IOException || ex is UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>名字转成 id 的一段：只留小写字母和数字。结果为空时用 fallback；以数字开头时在前面加 fallback。</summary>
    private static string IdSegment(string name, string fallback)
    {
        var text = new StringBuilder();
        foreach (char c in (name ?? string.Empty).ToLowerInvariant())
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
            {
                text.Append(c);
            }
        }

        if (text.Length == 0)
        {
            return fallback;
        }

        return char.IsDigit(text[0]) ? fallback + text : text.ToString();
    }
}
