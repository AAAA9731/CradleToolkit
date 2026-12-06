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

namespace CradleToolkit.Magic;

/// <summary>
/// 文件组协调器：<c>.cmagic</c> 的新建、保存和重命名都经过这里。
///
/// 它负责的是"三个文件与项目项元数据始终自洽"这件事——作者手写的 <c>.cmagic.cs</c> 存在、
/// 生成物挂在根项目项下面且不可见、根项目项挂着生成器。这些如果散落在包的事件处理里，
/// 就会出现"模板新建能用、手动添加现有文件不能用"这类只在某条路径上成立的行为。
///
/// 这里不报诊断。文件名当不了类名之类的问题会让生成器失败并在 Error List 留下一行说明；
/// 作者写的 C# 有问题则由编译器说。
/// </summary>
internal static class MagicFileCoordinator
{
    /// <summary>
    /// 跑生成器之前的准备：确保作者文件存在、挂进项目、并补上缺失的 <c>RunAsync</c>。
    /// 作为 <c>GeneratorBindings</c> 的 <c>BeforeGenerate</c> 调用。
    /// </summary>
    internal static void Prepare(ProjectItem definitionItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? definitionPath = TryGetPath(definitionItem);
        if (!MagicFileGroup.IsDefinition(definitionPath) || !MagicFileGroup.HasUsableClassName(definitionPath))
        {
            // 文件名当不了 C# 类名时不建 code-behind：生成器会拒绝并说清要改文件名。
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
            ToolkitOutput.Error("couldn't set up " + Path.GetFileName(codeBehindPath) + ": " + ex.Message);
        }

        Nest(definitionItem, codeBehindPath, generated: false);
    }

    /// <summary>生成器跑完之后：把生成物挂到根项目项下面并标成自动生成、不可见。</summary>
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
    /// 刚从模板加进项目：id 还是模板里的占位（<c>local.magic</c>）时换成"项目名.文件名"，免得几个新文件撞 id。
    /// 在 VS 打开新文件之前调，所以直接写磁盘，不会和编辑器冲突。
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
            document = MagicDefinitionDocument.Parse(File.ReadAllText(path));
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
            File.WriteAllText(path, document.ToXml(), new UTF8Encoding(false));
            ToolkitOutput.Info("Set the Id of " + Path.GetFileName(path) + " to " + id + ".");
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            ToolkitOutput.Error("couldn't set the Id of " + Path.GetFileName(path) + " to " + id + ": " + ex.Message + ". Set it by hand.");
        }
    }

    /// <summary>
    /// 根 <c>.cmagic</c> 被重命名：把两个关联文件跟着改名。
    ///
    /// 任何目标文件已存在时整个关联重命名取消、保留现有文件——覆盖掉一个同名的、可能是作者别的
    /// 魔法的 <c>.cmagic.cs</c> 是不可撤销的。这种情况下关联文件还叫旧名字，生成器随后会因为
    /// 找不到 code-behind 而报出来。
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

        // 类名跟着文件名走：不改的话新 .cmagic.cs 里仍是旧类名，生成的那一半 partial 就对不上了。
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
    /// 生成代码落到哪个命名空间：和单文件生成器收到的默认命名空间一致，即 <c>CustomToolNamespace</c>，
    /// 或项目的 <c>DefaultNamespace</c> 加上定义文件所在的子文件夹（见 <see cref="CuiCodeBehindSync.NamespaceFor"/>）；
    /// 拿不到或不合法时用兜底命名空间。
    ///
    /// 这个结果必须与生成器收到的 <c>wszDefaultNamespace</c> 一致——作者文件的
    /// <c>namespace</c> 是按这里的结论写出去的，两边不一致时生成的那一半 partial 会落到
    /// 另一个命名空间，编译期表现为"找不到 RunAsync"。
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
    /// 把 <c>.cmagic.cs</c> 里的类名 <paramref name="oldClass"/> 整词替换成 <paramref name="newClass"/>。
    /// VS 里开着时改编辑器缓冲区（由用户保存），没开着时改磁盘且保留原来的 BOM。
    /// </summary>
    private static void RenameClassInCodeBehind(string codeBehindPath, string oldClass, string newClass)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            TextDocument? buffer = AddonCodeBehind.OpenBuffer(codeBehindPath);
            if (buffer != null)
            {
                string text = AddonCodeBehind.ReadBuffer(buffer);
                string updated = MapCodeBehind.RenameClass(text, oldClass, newClass);
                if (updated != text)
                {
                    EditPoint start = buffer.StartPoint.CreateEditPoint();
                    start.ReplaceText(buffer.EndPoint, updated, (int)vsEPReplaceTextOptions.vsEPReplaceTextKeepMarkers);
                }

                return;
            }

            bool hasBom = HasUtf8Bom(codeBehindPath);
            string disk = File.ReadAllText(codeBehindPath);
            string renamed = MapCodeBehind.RenameClass(disk, oldClass, newClass);
            if (renamed != disk)
            {
                SafeFile.WriteAllText(codeBehindPath, renamed, new UTF8Encoding(hasBom));
            }
        }
        catch (Exception ex)
        {
            ToolkitOutput.Error("couldn't rename class " + oldClass + " to " + newClass + " in " + Path.GetFileName(codeBehindPath) + ": " + ex.Message + ". Rename it by hand.");
        }
    }

    private static bool HasUtf8Bom(string path)
    {
        byte[] head = new byte[3];
        using FileStream stream = File.OpenRead(path);
        return stream.Read(head, 0, 3) == 3 && head[0] == 0xEF && head[1] == 0xBB && head[2] == 0xBF;
    }

    // 挂不上（文件还没被项目系统收进项目）时，生成之后包里的 NestOutputs 会过一会儿再挂。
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
            // 按路径找：SDK 风格项目里没挂上的文件在项目根下，不在定义文件的子项里。不在项目里的（刚建的 .cmagic.cs）加到项目里。
            if (ProjectItemNesting.Find(solution, childPath) == null)
            {
                definitionItem.ContainingProject?.ProjectItems.AddFromFile(childPath);
            }
        }
        catch (Exception ex)
        {
            ToolkitOutput.Warning("couldn't add " + Path.GetFileName(childPath) + " to the project yet (" + ex.Message + "). Toolkit will try again shortly.");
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
                // 交给 DTE 改名：它会同时改磁盘文件和项目文件里的项，比我们自己搬文件再补项目项少一步失步。
                child.Name = Path.GetFileName(newPath);
                SetProperty(child, "DependentUpon", Path.GetFileName(TryGetPath(definitionItem)));
                ToolkitOutput.Info("Renamed " + Path.GetFileName(oldPath) + " to " + Path.GetFileName(newPath) + ".");
                return;
            }

            File.Move(oldPath, newPath);
            ToolkitOutput.Info("Renamed " + Path.GetFileName(oldPath) + " to " + Path.GetFileName(newPath) + ".");
        }
        catch (Exception ex)
        {
            ToolkitOutput.Error("couldn't rename " + Path.GetFileName(oldPath) + " to " + Path.GetFileName(newPath) + ": " + ex.Message + ". Rename both by hand.");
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
            // 某些项目系统在项还没实体化时枚举会抛；当作"没有这个子项"。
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
            // 不同项目系统暴露的属性集不一样（CPS 缺 AutoGen 之类）；缺一个不影响其余。
        }
    }

    private static string? TryGetPath(ProjectItem? item)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            // DTE 的 FileNames 下标从 1 开始。
            return item?.FileNames[1];
        }
        catch
        {
            return null;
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
