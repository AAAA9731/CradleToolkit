using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace CradleToolkit.Mod;

/// <summary>游戏目录取自哪里，次序同 CradleMod.targets。</summary>
internal enum GameDirSource
{
    None,
    Project,
    PathFile,
    MachineDefault,
}

/// <summary>
/// 解决方案里的一个 CradleLoader 模组项目：项目目录下有 About\About.xml 或 CradleMod.targets。
/// 本机设置（游戏目录、编译后部署）存在项目的 .csproj.user 里；MSBuild 会自动导入这个文件，CradleMod.targets 从中取值。
/// </summary>
internal sealed class ModProject
{
    public const string GameDirProperty = "AicGameDir";
    public const string DeployProperty = "CradleModDeploy";
    public const string ExportDirProperty = "CradleModExportDir";

    ModProject(Project project, string projectFile)
    {
        Project = project;
        ProjectFile = projectFile;
        Directory = Path.GetDirectoryName(projectFile)!;
    }

    public Project Project { get; }

    public string ProjectFile { get; }

    public string Directory { get; }

    public string Name => Path.GetFileNameWithoutExtension(ProjectFile);

    public string AboutPath => Path.Combine(Directory, "About", "About.xml");

    public string UserFile => ProjectFile + ".user";

    public static ModProject? From(Project? project)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (project == null)
        {
            return null;
        }

        string file;
        try
        {
            file = project.FullName;
        }
        catch (Exception)
        {
            return null;
        }

        if (string.IsNullOrEmpty(file) || !file.EndsWith("proj", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string dir = Path.GetDirectoryName(file)!;
        bool isMod = File.Exists(Path.Combine(dir, "About", "About.xml")) || File.Exists(Path.Combine(dir, "CradleMod.targets"));
        return isMod ? new ModProject(project, file) : null;
    }

    /// <summary>解决方案里全部模组项目（含解决方案文件夹里的）。</summary>
    public static List<ModProject> All(DTE2 dte)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        var result = new List<ModProject>();
        try
        {
            foreach (Project project in dte.Solution.Projects)
            {
                Collect(project, result);
            }
        }
        catch (Exception)
        {
            // 解决方案正在关闭或加载时枚举可能失败，当作没有。
        }
        return result;
    }

    static void Collect(Project project, List<ModProject> result)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (string.Equals(project.Kind, ProjectKinds.vsProjectKindSolutionFolder, StringComparison.OrdinalIgnoreCase))
        {
            foreach (ProjectItem item in project.ProjectItems)
            {
                if (item.SubProject != null)
                {
                    Collect(item.SubProject, result);
                }
            }
            return;
        }

        if (From(project) is { } mod)
        {
            result.Add(mod);
        }
    }

    /// <summary>解决方案资源管理器里选中的项目（选中的是文件就取它所在的项目）里第一个模组项目。</summary>
    public static ModProject? Selected(DTE2 dte)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            if (dte.ActiveSolutionProjects is Array projects)
            {
                foreach (object item in projects)
                {
                    if (item is Project project && From(project) is { } mod)
                    {
                        return mod;
                    }
                }
            }
        }
        catch (Exception)
        {
        }
        return null;
    }

    /// <summary>
    /// 模板在 .csproj 里声明了 Res\ 文件夹，但空文件夹进不了模板包；磁盘上没有这个目录时解决方案资源管理器
    /// 会把它画成"缺失"，这里补建出来。
    /// </summary>
    public void EnsureResFolder()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Path.Combine(Directory, "Res"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>实际生效的游戏目录；都没设置时返回 null。</summary>
    public string? ResolveGameDir(out GameDirSource source, out string? pathFile)
    {
        pathFile = null;
        string? dir = GetUserProperty(GameDirProperty);
        if (dir != null)
        {
            source = GameDirSource.Project;
            return GameFolder.Normalize(dir);
        }

        dir = GameFolder.FromPathFileAbove(Directory, out pathFile);
        if (dir != null)
        {
            source = GameDirSource.PathFile;
            return dir;
        }

        dir = GameFolder.ReadMachineDefault();
        source = dir == null ? GameDirSource.None : GameDirSource.MachineDefault;
        return dir;
    }

    /// <summary>
    /// 读 .csproj.user 里写着的值（不是求值结果：求值结果会混进 aic_path.txt 之类的后备来源）。没写或为空返回 null。
    /// </summary>
    public string? GetUserProperty(string name)
    {
        try
        {
            if (!File.Exists(UserFile))
            {
                return null;
            }

            XElement? element = XDocument.Load(UserFile).Root?
                .Elements().Where(e => e.Name.LocalName == "PropertyGroup")
                .SelectMany(group => group.Elements())
                .LastOrDefault(e => e.Name.LocalName == name);
            string? value = element?.Value.Trim();
            return string.IsNullOrEmpty(value) ? null : value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// 写 .csproj.user；value 为空时删掉这一项。先交给项目系统（IVsBuildPropertyStorage），项目会马上按新值重新求值，
    /// 引用随之解析；项目系统不支持时直接改文件。
    /// </summary>
    public void SetUserProperty(string name, string? value)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        value = value?.Trim();
        if (!TrySetThroughProjectSystem(name, value))
        {
            WriteUserFile(name, value);
        }
    }

    bool TrySetThroughProjectSystem(string name, string? value)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            if (Hierarchy() is not IVsBuildPropertyStorage storage)
            {
                return false;
            }

            const uint userFile = (uint)_PersistStorageType.PST_USER_FILE;
            if (string.IsNullOrEmpty(value))
            {
                // 本来就没有这一项时 RemoveProperty 可能返回失败，这不算错。
                return ErrorHandler.Succeeded(storage.RemoveProperty(name, string.Empty, userFile)) || GetUserProperty(name) == null;
            }

            return ErrorHandler.Succeeded(storage.SetPropertyValue(name, string.Empty, userFile, value));
        }
        catch (Exception)
        {
            return false;
        }
    }

    void WriteUserFile(string name, string? value)
    {
        XDocument document = File.Exists(UserFile)
            ? XDocument.Load(UserFile)
            : new XDocument(new XDeclaration("1.0", "utf-8", null), new XElement("Project"));
        XElement root = document.Root!;
        XNamespace ns = root.Name.Namespace;

        List<XElement> groups = root.Elements().Where(e => e.Name.LocalName == "PropertyGroup").ToList();
        foreach (XElement group in groups)
        {
            group.Elements().Where(e => e.Name.LocalName == name).Remove();
        }

        if (!string.IsNullOrEmpty(value))
        {
            XElement? target = groups.FirstOrDefault(g => g.Attribute("Condition") == null);
            if (target == null)
            {
                target = new XElement(ns + "PropertyGroup");
                root.Add(target);
            }
            target.Add(new XElement(ns + name, value));
        }

        foreach (XElement group in groups.Where(g => !g.HasElements && g.Attribute("Condition") == null))
        {
            group.Remove();
        }

        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(true), Indent = true, IndentChars = "  ", NewLineChars = "\r\n" };
        using XmlWriter writer = XmlWriter.Create(UserFile, settings);
        document.Save(writer);
    }

    /// <summary>项目系统改了 .csproj.user 之后不一定马上落盘；存一下，命令行编译和下次读取看到的才是新值。</summary>
    public void SaveProjectFiles()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            if (Package.GetGlobalService(typeof(SVsSolution)) is IVsSolution solution && Hierarchy() is { } hierarchy)
            {
                solution.SaveSolutionElement((uint)__VSSLNSAVEOPTIONS.SLNSAVEOPT_SaveIfDirty, hierarchy, 0);
            }
        }
        catch (Exception)
        {
        }
    }

    IVsHierarchy? Hierarchy()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (Package.GetGlobalService(typeof(SVsSolution)) is not IVsSolution solution)
        {
            return null;
        }

        return ErrorHandler.Succeeded(solution.GetProjectOfUniqueName(Project.UniqueName, out IVsHierarchy hierarchy)) ? hierarchy : null;
    }
}
