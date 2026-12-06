using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CradleToolkit.Addons.ProjectSystem;
using EnvDTE;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// .cui 改名后跟着改的配套文件（和 MapCodeBehind.OnRenamed、MagicFileCoordinator.OnRenamed 的做法一样）：
/// Foo.cui.cs 改名成 Bar.cui.cs，里面 partial 类的类名换成 BAR（类名的算法见 <see cref="CradleCuiGenerator.ComputeClassName"/>）；
/// 视图模型 FooViewModel.cs 改名成 BarViewModel.cs、类名跟着换（见 <see cref="CuiViewModelSync.DefaultClassName"/>），.cui 里 Window 的 ViewModel 属性的类名部分也换。
/// 只换类声明和构造函数的名字，别处的引用不动。新名字的文件已经在了就不覆盖，报警告让作者自己合并。
/// </summary>
internal static class CuiCodeBehindRename
{
    private static readonly Regex RootViewModelPattern = new Regex(
        @"<Window\b[^>]*?\bViewModel\s*=\s*""(?<value>[^""]*)""", RegexOptions.CultureInvariant);

    /// <summary>.cui 改名之后调，要在 EnableAndGenerate 之前，免得生成器先补出一份新的空骨架。</summary>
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
            ToolkitOutput.Error($"couldn't carry the code-behind and view model of {oldName} along with the rename: {ex.Message}. Rename their files and classes by hand.");
        }
    }

    /// <summary>Foo.cui.cs 跟着改名，里面 partial 类的类名跟着换。VS 已经连带改了名字的就只改类名。</summary>
    private static void RenameCodeBehind(ProjectItem item, string oldCui, string newCui)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string newPath = newCui + ".cs";
        if (!MoveCompanion(item, oldCui + ".cs", newPath))
        {
            // 没有文件（生成时 EnsureCodeBehindFile 会建一份新的，类名已经是新的），或者两个都在（已报警告）。
            return;
        }

        // 挂回新的 .cui 下面：DependentUpon 可能还是旧名字。
        ProjectItem? codeBehind = item.DTE?.Solution?.FindProjectItem(newPath);
        if (codeBehind != null)
        {
            CuiCodeBehindSync.NestCodeBehind(codeBehind, newCui);
        }

        RenameDeclarations(newPath, CradleCuiGenerator.ComputeClassName(oldCui), CradleCuiGenerator.ComputeClassName(newCui));
    }

    /// <summary>
    /// FooViewModel.cs 改名、类名跟着换，.cui 的 ViewModel 属性的类名部分跟着改。.cui 的 ViewModel 写的是别的类时，
    /// 它不是这个 .cui 的视图模型，不动。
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

        // 没挪过的在旧名字的文件里，VS 已经连带挪过的在新名字的文件里；两边都要确认里面真的声明了旧类名。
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
            // 保留命名空间前缀（TestMod.ShopViewModel → TestMod.StoreViewModel），只换最后的类名。没写 ViewModel 的不加。
            string type = typed.Substring(0, typed.Length - oldClass.Length) + newClass;
            ProjectFileText.Write(newCui, cuiText.Substring(0, value.Index) + type + cuiText.Substring(value.Index + value.Length));
            ToolkitOutput.Info($"Changed the ViewModel of {Path.GetFileName(newCui)} from {typed} to {type}.");
        }
    }

    /// <summary>用 DTE 改名（磁盘文件和项目项一起改）；不在项目里时直接移动文件。</summary>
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
    /// 配套文件跟着 .cui 改名：旧名字的文件还在、新名字的没有，就挪过去（DTE 改名，项目里的项和磁盘一起改）；
    /// 新名字的已经在了（VS 连带挪过）就不动；两个都在就两个都不动，报警告。
    /// 返回 true：文件现在在新名字的位置，接着改里面的类名；false：没有文件，或者两个都在。
    /// </summary>
    private static bool MoveCompanion(ProjectItem item, string oldPath, string newPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        bool newHere = ProjectFileText.Exists(newPath);

        // 只改大小写时两个名字指向同一个文件，不用挪。
        if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase) || !ProjectFileText.Exists(oldPath))
        {
            return newHere;
        }

        if (newHere)
        {
            ToolkitOutput.Warning($"{Path.GetFileName(oldPath)} and {Path.GetFileName(newPath)} both exist, so neither was renamed. Merge them by hand.");
            return false;
        }

        MoveFile(item, oldPath, newPath);
        ToolkitOutput.Info($"Renamed {Path.GetFileName(oldPath)} to {Path.GetFileName(newPath)}.");
        return true;
    }

    /// <summary>文件存在，并且（注释和字符串之外）声明了 class <paramref name="className"/>。</summary>
    private static bool DeclaresClass(string path, string className)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return ProjectFileText.Exists(path)
            && Regex.IsMatch(AddonCodeBehind.BlankCommentsAndStrings(ProjectFileText.Read(path)), @"\bclass\s+" + Regex.Escape(className) + @"\b");
    }

    /// <summary>
    /// 文件里 class 声明的类名（和类里构造函数的名字）换成 <paramref name="newClass"/>。注释、字符串和别处的引用不动；没有要换的就不写。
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
        ToolkitOutput.Info($"Renamed class {oldClass} to {newClass} in {Path.GetFileName(path)}.");
    }
}
