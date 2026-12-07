using System;
using System.IO;
using System.Text;
using EnvDTE;
using Microsoft.VisualStudio.Shell;
using CradleLoader.Magic.Authoring;
using CradleToolkit.Addons.ProjectSystem;
using CradleToolkit.Cui.CuiVisualEditor;
using CradleToolkit.Magic.CodeBehind;
using CradleToolkit.Map.Editor;
using CradleToolkit.Localization;

namespace CradleToolkit.Magic;

/// <summary>
/// File group coordinator: creating, saving and renaming <c>.cmagic</c> all go through here.
///
/// It keeps "the three files and project item metadata consistent": the author's <c>.cmagic.cs</c> exists,
/// the generated file is nested under the root project item and hidden, and the root project item has the generator. Scattered across the package's event handlers,
/// this would lead to behavior that holds on only one path, such as "works when created from the template, not when adding an existing file".
///
/// No diagnostics here. Problems such as a file name that cannot be a class name make the generator fail and leave a line in the Error List;
/// problems in the author's C# are reported by the compiler.
/// </summary>
internal static class MagicFileCoordinator
{
    /// <summary>
    /// Preparation before running the generator: make sure the author's file exists, is in the project, and has <c>RunAsync</c>.
    /// Called as <c>BeforeGenerate</c> of <c>GeneratorBindings</c>.
    /// </summary>
    internal static void Prepare(ProjectItem definitionItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? definitionPath = TryGetPath(definitionItem);
        if (!MagicFileGroup.IsDefinition(definitionPath) || !MagicFileGroup.HasUsableClassName(definitionPath))
        {
            // Don't create the code-behind when the file name cannot be a C# class name: the generator rejects it and says to rename the file.
            return;
        }

        string className = MagicFileGroup.ClassNameOf(definitionPath);
        string namespaceName = ResolveNamespace(definitionItem);
        string codeBehindPath = MagicFileGroup.CodeBehindPathOf(definitionPath);

        try
        {
            MagicCodeBehindSync.EnsureFile(codeBehindPath, namespaceName, className);
            MagicCodeBehindSync.EnsureRunMethod(codeBehindPath, namespaceName, className);
        }
        catch (Exception ex)
        {
            ToolkitOutput.Error(Strings.Magic_CouldnTSetUp + Path.GetFileName(codeBehindPath) + Strings.Magic_Symbol3 + ex.Message);
        }

        Nest(definitionItem, codeBehindPath, generated: false);
    }

    /// <summary>After the generator runs: nests the generated file under the root project item and marks it auto-generated and hidden.</summary>
    internal static void AfterGenerate(ProjectItem definitionItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? definitionPath = TryGetPath(definitionItem);
        if (MagicFileGroup.IsDefinition(definitionPath))
        {
            Nest(definitionItem, MagicFileGroup.GeneratedPathOf(definitionPath), generated: true);
        }
    }

    /// <summary>
    /// Just added from the template: if the id is still the template placeholder (<c>local.magic</c>), replace it with "ProjectName.FileName" so several new files don't share an id.
    /// Called before VS opens the new file, normally writing to disk directly; if it is already open, <see cref="ProjectFileText"/> edits the editor buffer.
    /// </summary>
    internal static void OnAdded(ProjectItem item)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? path = TryGetPath(item);
        if (path == null || !MagicFileGroup.IsDefinition(path))
        {
            return;
        }

        MagicDefinitionDocument document;
        try
        {
            document = MagicDefinitionDocument.Parse(ProjectFileText.Read(path));
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is MagicFormatException)
        {
            return;
        }

        if (!string.Equals(document.Id, MagicDefinitionDocument.TemplateId, StringComparison.Ordinal))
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

        string id = IdSegment(projectName, "mymod") + "." + IdSegment(Path.GetFileNameWithoutExtension(path), "magic");
        if (!MagicIdentifier.IsValidMagicId(id))
        {
            return;
        }

        document.Id = id;
        try
        {
            ProjectFileText.Write(path, document.ToXml(), new UTF8Encoding(false));
            ToolkitOutput.Info(Strings.Magic_SetTheIdOf + Path.GetFileName(path) + Strings.Magic_To2 + id + Strings.Magic_Symbol);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            ToolkitOutput.Error(Strings.Magic_CouldnTSetTheIdOf + Path.GetFileName(path) + Strings.Magic_To2 + id + Strings.Magic_Symbol3 + ex.Message + Strings.Magic_SetItByHand);
        }
    }

    /// <summary>
    /// The root <c>.cmagic</c> was renamed: renames the two associated files along with it.
    ///
    /// If any target file already exists, the whole associated rename is canceled and existing files are kept: overwriting a <c>.cmagic.cs</c> with the same name,
    /// possibly another magic of the author's, cannot be undone. The associated files then keep the old name, and the generator later
    /// reports the missing code-behind.
    /// </summary>
    internal static void OnRenamed(ProjectItem definitionItem, string oldName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? newPath = TryGetPath(definitionItem);
        if (!MagicFileGroup.IsDefinition(newPath) || string.IsNullOrEmpty(oldName))
        {
            return;
        }

        string? directory = Path.GetDirectoryName(newPath);
        if (string.IsNullOrEmpty(directory))
        {
            return;
        }

        string oldDefinitionPath = Path.Combine(directory, oldName);
        if (!MagicFileGroup.IsDefinition(oldDefinitionPath))
        {
            return;
        }

        string[] oldPaths =
        {
            MagicFileGroup.CodeBehindPathOf(oldDefinitionPath),
            MagicFileGroup.GeneratedPathOf(oldDefinitionPath),
        };

        string[] newPaths =
        {
            MagicFileGroup.CodeBehindPathOf(newPath),
            MagicFileGroup.GeneratedPathOf(newPath),
        };

        for (int i = 0; i < oldPaths.Length; i++)
        {
            if (File.Exists(newPaths[i])
                && !string.Equals(oldPaths[i], newPaths[i], StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        for (int i = 0; i < oldPaths.Length; i++)
        {
            RenameChild(definitionItem, oldPaths[i], newPaths[i]);
        }

        // The class name follows the file name: otherwise the new .cmagic.cs still has the old class name and the generated half of the partial class won't match.
        string oldClass = MagicFileGroup.ClassNameOf(oldDefinitionPath);
        string newClass = MagicFileGroup.ClassNameOf(newPath);
        if (!string.Equals(oldClass, newClass, StringComparison.Ordinal)
            && MagicIdentifier.IsValidName(oldClass)
            && MagicIdentifier.IsValidName(newClass)
            && File.Exists(newPaths[0]))
        {
            RenameClassInCodeBehind(newPaths[0], oldClass, newClass);
        }
    }

    /// <summary>
    /// The namespace generated code goes into: the same default namespace the single-file generator receives, i.e. <c>CustomToolNamespace</c>,
    /// or the project's <c>DefaultNamespace</c> plus the definition file's subfolder (see <see cref="CuiCodeBehindSync.NamespaceFor"/>);
    /// the fallback namespace when unavailable or invalid.
    ///
    /// This must match the <c>wszDefaultNamespace</c> the generator receives: the author file's
    /// <c>namespace</c> is written from this result, and when they differ the generated half of the partial class lands in
    /// another namespace, which shows up at compile time as "RunAsync not found".
    /// </summary>
    internal static string ResolveNamespace(ProjectItem definitionItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string candidate = CuiCodeBehindSync.NamespaceFor(definitionItem);
        return !string.IsNullOrEmpty(candidate) && MagicIdentifier.IsValidNamespace(candidate)
            ? candidate
            : MagicCodeBehindContract.FallbackNamespace;
    }

    /// <summary>
    /// Replaces the class name <paramref name="oldClass"/> with <paramref name="newClass"/> as a whole word in <c>.cmagic.cs</c>.
    /// Edits the editor buffer when open in VS (the user saves it), otherwise edits the disk file keeping its original BOM.
    /// </summary>
    private static void RenameClassInCodeBehind(string codeBehindPath, string oldClass, string newClass)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            // Reads and writes go through ProjectFileText: the editor buffer when open (including unsaved changes), the disk file otherwise, keeping the original BOM when writing.
            string text = ProjectFileText.Read(codeBehindPath);
            string updated = MapCodeBehind.RenameClass(text, oldClass, newClass);
            if (updated != text)
            {
                ProjectFileText.Write(codeBehindPath, updated);
            }
        }
        catch (Exception ex)
        {
            ToolkitOutput.Error(Strings.Magic_CouldnTRenameClass + oldClass + Strings.Magic_To3 + newClass + Strings.Magic_In + Path.GetFileName(codeBehindPath) + Strings.Magic_Symbol4 + ex.Message + Strings.Magic_RenameItByHand);
        }
    }

    // If it can't be nested yet (the project system hasn't picked up the file), the package's NestOutputs nests it a bit later after generation.
    private static void Nest(ProjectItem definitionItem, string childPath, bool generated)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? definitionPath = TryGetPath(definitionItem);
        if (definitionPath == null || !File.Exists(childPath))
        {
            return;
        }

        Solution? solution = SolutionOf(definitionItem);
        try
        {
            // Find by path: in SDK-style projects an unnested file is at the project root, not under the definition file. Files not in the project (a just-created .cmagic.cs) are added.
            if (ProjectItemNesting.Find(solution, childPath) == null)
            {
                definitionItem.ContainingProject?.ProjectItems.AddFromFile(childPath);
            }
        }
        catch (Exception ex)
        {
            ToolkitOutput.Warning(Strings.Magic_CouldnTAdd + Path.GetFileName(childPath) + Strings.Magic_ToTheProjectYet + ex.Message + Strings.Magic_ToolkitWillTryAgainShortly);
        }

        ProjectItemNesting.Nest(solution, definitionPath, childPath, generated);
    }

    private static Solution? SolutionOf(ProjectItem item)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            return item.DTE.Solution;
        }
        catch
        {
            return null;
        }
    }

    private static void RenameChild(ProjectItem definitionItem, string oldPath, string newPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (!File.Exists(oldPath) || string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            ProjectItem? child = ProjectItemNesting.Find(SolutionOf(definitionItem), oldPath) ?? FindChild(definitionItem, Path.GetFileName(oldPath));
            if (child != null)
            {
                // Let DTE do the rename: it changes both the disk file and the item in the project file, one less thing to fall out of sync than moving files and fixing project items ourselves.
                child.Name = Path.GetFileName(newPath);
                SetProperty(child, "DependentUpon", Path.GetFileName(TryGetPath(definitionItem)));
                ToolkitOutput.Info(Strings.Magic_Renamed + Path.GetFileName(oldPath) + Strings.Magic_To3 + Path.GetFileName(newPath) + Strings.Magic_Symbol);
                return;
            }

            File.Move(oldPath, newPath);
            ToolkitOutput.Info(Strings.Magic_Renamed + Path.GetFileName(oldPath) + Strings.Magic_To3 + Path.GetFileName(newPath) + Strings.Magic_Symbol);
        }
        catch (Exception ex)
        {
            ToolkitOutput.Error(Strings.Magic_CouldnTRename + Path.GetFileName(oldPath) + Strings.Magic_To3 + Path.GetFileName(newPath) + Strings.Magic_Symbol3 + ex.Message + Strings.Magic_RenameBothByHand);
        }
    }

    private static ProjectItem? FindChild(ProjectItem parent, string? fileName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            foreach (ProjectItem child in parent.ProjectItems)
            {
                if (string.Equals(child.Name, fileName, StringComparison.OrdinalIgnoreCase))
                {
                    return child;
                }
            }
        }
        catch
        {
            // Some project systems throw when enumerating before items are realized; treat that as "no such child".
        }

        return null;
    }

    private static void SetProperty(ProjectItem item, string name, object value)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            Property? property = item.Properties?.Item(name);
            if (property != null && !Equals(property.Value, value))
            {
                property.Value = value;
            }
        }
        catch
        {
            // Project systems expose different property sets (CPS lacks AutoGen and so on); missing one doesn't affect the rest.
        }
    }

    private static string? TryGetPath(ProjectItem? item)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            // DTE's FileNames index starts at 1.
            return item?.FileNames[1];
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Turns a name into one id segment: keeps only lowercase letters and digits. Uses fallback when the result is empty; prefixes fallback when it starts with a digit.</summary>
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
