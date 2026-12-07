using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Cui.CuiVisualEditor;
using EnvDTE;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

namespace CradleToolkit.Addons.ProjectSystem;

/// <summary>Project housekeeping for .citem/.cplugin/.cskill: replaces the template's placeholder id on creation, moves the callback file along on rename, and adds the callback file before save.</summary>
internal static class AddonFileCoordinator
{
    /// <summary>
    /// Just added from a template: if the id is still the template placeholder (local.item and the like), replace it with "ProjectName.FileName" so several new files do not share an id.
    /// Called before VS opens the new file, so it normally writes the disk directly; if already open, <see cref="ProjectFileText"/> edits the editor buffer.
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
            ProjectFileText.Write(path, AddonDocumentFiles.ToXml(document), new UTF8Encoding(false));
            ToolkitOutput.Info(Strings.Addons_SetTheIdOf + Path.GetFileName(path) + Strings.Addons_To + id + Strings.Addons_Symbol5);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            ToolkitOutput.Error(Strings.Addons_CouldnTSetTheIdOf + Path.GetFileName(path) + Strings.Addons_To + id + Strings.Addons_Symbol + ex.Message + Strings.Addons_SetItByHand);
        }
    }

    /// <summary>
    /// The definition file was renamed: the callback file <c>OldName.citem.cs</c> is renamed too (unless VS already renamed it with its children),
    /// and the old class name inside (including constructor names) becomes the new class name; the class name is the file name. If a callback file with the new name already exists, nothing changes and the generator reports it.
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
                    // Let DTE do the rename: the disk file and the project item change together.
                    child.Name = Path.GetFileName(newCodeBehind);
                    ToolkitOutput.Info(Strings.Addons_Renamed + Path.GetFileName(oldCodeBehind) + Strings.Addons_To2 + Path.GetFileName(newCodeBehind) + Strings.Addons_Symbol5);
                }
                else
                {
                    File.Move(oldCodeBehind, newCodeBehind);
                    ToolkitOutput.Info(Strings.Addons_Renamed + Path.GetFileName(oldCodeBehind) + Strings.Addons_To2 + Path.GetFileName(newCodeBehind) + Strings.Addons_Symbol5);
                }
            }

            if (File.Exists(newCodeBehind) && AddonIdentifier.IsValidName(oldClass) && AddonIdentifier.IsValidName(newClass))
            {
                RenameClass(newCodeBehind, oldClass, newClass);
            }

            // A leftover X.citem.g.cs generated under the old name would register the same id twice; the generator then regenerates under the new name.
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
            ToolkitOutput.Error(Strings.Addons_CouldnTCarry + Path.GetFileName(oldCodeBehind) + Strings.Addons_AlongWithTheRenameTo + Path.GetFileName(newCodeBehind) + Strings.Addons_Symbol + ex.Message + Strings.Addons_RenameBothByHand);
        }
    }

    /// <summary>Before save (<c>GeneratorBinding.BeforeGenerate</c>): with callbacks on, ensures the callback file and method exist and are nested under the definition file.</summary>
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

        // Failures (such as the class missing from the callback file) are not reported here: the generator checks for the callback method and reports it in the Error List.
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
            ToolkitOutput.Error(Strings.Addons_CouldnTSetUp + Path.GetFileName(AddonCodeBehind.PathOf(path)) + Strings.Addons_Symbol + ex.Message);
        }
    }

    /// <summary>Replaces whole-word occurrences of the old class name (outside comments and strings) with the new one. When the file is open in VS, edits the editor's content.</summary>
    private static void RenameClass(string codeBehindPath, string oldClass, string newClass)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string text = ProjectFileText.Read(codeBehindPath);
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

        ProjectFileText.Write(codeBehindPath, updated.ToString(), new UTF8Encoding(true));
    }

    /// <summary>Returns false when unreadable, leaving the error to the generator.</summary>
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
            document = AddonDocumentFiles.Parse(kind, ProjectFileText.Read(path));
            return true;
        }
        catch (Exception ex) when (ex is AddonFormatException || ex is IOException || ex is UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Turns a name into one segment of an id: keeps only lowercase letters and digits. Uses fallback when the result is empty; prefixes fallback when it starts with a digit.</summary>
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
