using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CradleToolkit.Addons.ProjectSystem;
using EnvDTE;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// Companion files that follow a .cui rename (same approach as MapCodeBehind.OnRenamed and MagicFileCoordinator.OnRenamed):
/// Foo.cui.cs is renamed to Bar.cui.cs and the partial class name inside becomes BAR (for the class name rule see <see cref="CradleCuiGenerator.ComputeClassName"/>);
/// the view model FooViewModel.cs is renamed to BarViewModel.cs with its class renamed (see <see cref="CuiViewModelSync.DefaultClassName"/>), and the class name part of the Window's ViewModel property in the .cui changes too.
/// Only the names in the class declaration and constructors change; references elsewhere are left alone. If a file with the new name already exists, it is not overwritten; a warning asks the author to merge.
/// </summary>
internal static class CuiCodeBehindRename
{
    private static readonly Regex RootViewModelPattern = new Regex(
        @"<Window\b[^>]*?\bViewModel\s*=\s*""(?<value>[^""]*)""", RegexOptions.CultureInvariant);

    /// <summary>Called after a .cui is renamed, before EnableAndGenerate, so the generator does not first add a new empty skeleton.</summary>
    internal static void OnRenamed(ProjectItem item, string oldName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            string newCui = item.FileNames[1];
            string? directory = Path.GetDirectoryName(newCui);
            if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(directory)
                || !string.Equals(Path.GetExtension(newCui), ".cui", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetExtension(oldName), ".cui", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string oldCui = Path.Combine(directory, oldName);
            RenameCodeBehind(item, oldCui, newCui);
            RenameViewModel(item, oldCui, newCui);
        }
        catch (Exception ex)
        {
            ToolkitOutput.Error(string.Format(Strings.Cui_CouldnTCarryTheCodeBehind, oldName, ex.Message));
        }
    }

    /// <summary>Foo.cui.cs is renamed along with it, and the partial class name inside changes. If VS already renamed the file, only the class name changes.</summary>
    private static void RenameCodeBehind(ProjectItem item, string oldCui, string newCui)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string newPath = newCui + ".cs";
        if (!MoveCompanion(item, oldCui + ".cs", newPath))
        {
            // No file (EnsureCodeBehindFile creates a new one at generation, already with the new class name), or both exist (warning already reported).
            return;
        }

        // Nest it back under the new .cui: DependentUpon may still have the old name.
        ProjectItem? codeBehind = item.DTE?.Solution?.FindProjectItem(newPath);
        if (codeBehind != null)
        {
            CuiCodeBehindSync.NestCodeBehind(codeBehind, newCui);
        }

        RenameDeclarations(newPath, CradleCuiGenerator.ComputeClassName(oldCui), CradleCuiGenerator.ComputeClassName(newCui));
    }

    /// <summary>
    /// FooViewModel.cs is renamed with its class name, and the class name part of the .cui's ViewModel property changes. When the .cui's ViewModel names another class,
    /// it is not this .cui's view model and is left alone.
    /// </summary>
    private static void RenameViewModel(ProjectItem item, string oldCui, string newCui)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string directory = Path.GetDirectoryName(newCui) ?? string.Empty;
        string oldClass = CuiViewModelSync.DefaultClassName(oldCui);
        string newClass = CuiViewModelSync.DefaultClassName(newCui);
        if (oldClass == newClass)
        {
            return;
        }

        string cuiText = ProjectFileText.Read(newCui);
        Match root = RootViewModelPattern.Match(cuiText);
        Group value = root.Groups["value"];
        string typed = value.Value.Trim();
        if (typed.Length > 0 && CuiViewModelSync.ShortName(typed) != oldClass)
        {
            return;
        }

        // If not moved yet it is in the old-named file; if VS already moved it, in the new-named file. In both cases confirm the file really declares the old class name.
        string oldPath = Path.Combine(directory, oldClass + ".cs");
        string newPath = Path.Combine(directory, newClass + ".cs");
        string source = ProjectFileText.Exists(oldPath) ? oldPath : newPath;
        if (!DeclaresClass(source, oldClass) || !MoveCompanion(item, oldPath, newPath))
        {
            return;
        }

        RenameDeclarations(newPath, oldClass, newClass);

        ProjectItem? viewModelItem = item.DTE?.Solution?.FindProjectItem(newPath);
        if (viewModelItem != null)
        {
            CuiViewModelSync.NestIfViewModel(viewModelItem);
        }

        if (typed.Length > 0)
        {
            // Keep the namespace prefix (TestMod.ShopViewModel → TestMod.StoreViewModel) and change only the final class name. Do not add ViewModel where it was not written.
            string type = typed.Substring(0, typed.Length - oldClass.Length) + newClass;
            ProjectFileText.Write(newCui, cuiText.Substring(0, value.Index) + type + cuiText.Substring(value.Index + value.Length));
            ToolkitOutput.Info(string.Format(Strings.Cui_ChangedTheViewModelOfFromTo, Path.GetFileName(newCui), typed, type));
        }
    }

    /// <summary>Renames with DTE (disk file and project item together); moves the file directly when it is not in the project.</summary>
    private static void MoveFile(ProjectItem item, string from, string to)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        ProjectItem? child = item.DTE?.Solution?.FindProjectItem(from);
        if (child != null)
        {
            child.Name = Path.GetFileName(to);
        }
        else
        {
            File.Move(from, to);
        }
    }

    /// <summary>
    /// Companion file follows the .cui rename: if the old-named file exists and the new-named one does not, move it (DTE rename, project item and disk together);
    /// if the new-named one already exists (VS moved it along), leave it; if both exist, leave both and report a warning.
    /// Returns true when the file is now at the new name, so the class name inside is changed next; false when there is no file, or both exist.
    /// </summary>
    private static bool MoveCompanion(ProjectItem item, string oldPath, string newPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        bool newHere = ProjectFileText.Exists(newPath);

        // When only the case changes, both names point to the same file, so no move.
        if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase) || !ProjectFileText.Exists(oldPath))
        {
            return newHere;
        }

        if (newHere)
        {
            ToolkitOutput.Warning(string.Format(Strings.Cui_AndBothExistSoNeitherWas, Path.GetFileName(oldPath), Path.GetFileName(newPath)));
            return false;
        }

        MoveFile(item, oldPath, newPath);
        ToolkitOutput.Info(string.Format(Strings.Cui_RenamedTo, Path.GetFileName(oldPath), Path.GetFileName(newPath)));
        return true;
    }

    /// <summary>The file exists and declares class <paramref name="className"/> (outside comments and strings).</summary>
    private static bool DeclaresClass(string path, string className)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return ProjectFileText.Exists(path)
            && Regex.IsMatch(AddonCodeBehind.BlankCommentsAndStrings(ProjectFileText.Read(path)), @"\bclass\s+" + Regex.Escape(className) + @"\b");
    }

    /// <summary>
    /// Changes the class name of class declarations in the file (and constructor names in the class) to <paramref name="newClass"/>. Comments, strings and references elsewhere are left alone; nothing is written when there is nothing to change.
    /// </summary>
    private static void RenameDeclarations(string path, string oldClass, string newClass)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (oldClass.Length == 0 || oldClass == newClass)
        {
            return;
        }

        string text = ProjectFileText.Read(path);
        string name = Regex.Escape(oldClass);
        MatchCollection matches = Regex.Matches(
            AddonCodeBehind.BlankCommentsAndStrings(text),
            @"\bclass\s+(?<cls>" + name + @")\b|^[ \t]*(?:(?:public|private|protected|internal)[ \t]+)?(?<ctor>" + name + @")[ \t]*\(",
            RegexOptions.Multiline | RegexOptions.CultureInvariant);
        if (matches.Count == 0)
        {
            return;
        }

        var updated = new StringBuilder(text);
        for (int i = matches.Count - 1; i >= 0; i--)
        {
            Match match = matches[i];
            Group group = match.Groups["cls"].Success ? match.Groups["cls"] : match.Groups["ctor"];
            updated.Remove(group.Index, group.Length).Insert(group.Index, newClass);
        }

        ProjectFileText.Write(path, updated.ToString());
        ToolkitOutput.Info(string.Format(Strings.Cui_RenamedClassToIn, oldClass, newClass, Path.GetFileName(path)));
    }
}
