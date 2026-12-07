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

/// <summary>Where the game folder comes from, in the same order as CradleMod.targets.</summary>
internal enum GameDirSource
{
    None,
    Project,
    PathFile,
    MachineDefault,
}

/// <summary>
/// A CradleLoader mod project: its folder has Main.cminfo (mod info) or CradleMod.targets.
/// Local settings (game folder, deploy after build) are in the project's .csproj.user; MSBuild imports that file automatically and CradleMod.targets reads values from it.
/// </summary>
internal sealed class ModProject
{
    public const string GameDirProperty = "AicGameDir";
    public const string DeployProperty = "CradleModDeploy";
    public const string ExportDirProperty = "CradleModExportDir";

    /// <summary>Mod info file name. Only this one counts at the project root; CradleMod.targets and ModInfoGuard both look for this name.</summary>
    public const string InfoFileName = "Main.cminfo";

    ModProject(Project? project, string projectFile)
    {
        Project = project;
        ProjectFile = projectFile;
        Directory = Path.GetDirectoryName(projectFile)!;
    }

    /// <summary>The project loaded in the solution; null when not loaded, in which case local settings can only be written directly to .csproj.user.</summary>
    public Project? Project { get; }

    public string ProjectFile { get; }

    public string Directory { get; }

    public string Name => Path.GetFileNameWithoutExtension(ProjectFile);

    /// <summary>Full path of the mod info file Main.cminfo.</summary>
    public string InfoPath => InfoPathIn(Directory);

    public static string InfoPathIn(string directory) => Path.Combine(directory, InfoFileName);

    /// <summary>Whether the folder is a mod project folder: it has Main.cminfo or CradleMod.targets (new projects always have it).</summary>
    public static bool IsModFolder(string directory) => File.Exists(InfoPathIn(directory)) || File.Exists(Path.Combine(directory, "CradleMod.targets"));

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
        return IsModFolder(dir) ? new ModProject(project, file) : null;
    }

    /// <summary>All mod projects in the solution (including those in solution folders).</summary>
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
            // Enumeration may fail while the solution is closing or loading; treat it as none.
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

    /// <summary>The first mod project among the projects selected in Solution Explorer (for a selected file, its project).</summary>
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
    /// For the editor page: whether <paramref name="infoPath"/> is the Main.cminfo at some mod project's root. Returns that project if so; otherwise (another file name,
    /// in a subfolder, no project file in the same folder) returns null and the whole page is read-only. Projects loaded in the solution come with their DTE project (local settings go through the project system);
    /// unloaded ones write .csproj.user directly.
    /// </summary>
    public static ModProject? ForInfoFile(string infoPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!IsProjectInfoFile(infoPath))
        {
            return null;
        }

        string projectFile = ProjectFileIn(Path.GetDirectoryName(infoPath)!)!;

        DTE2? dte = RunningDte();
        ModProject? loaded = dte == null
            ? null
            : All(dte).FirstOrDefault(m => string.Equals(m.ProjectFile, projectFile, StringComparison.OrdinalIgnoreCase));
        return loaded ?? new ModProject(null, projectFile);
    }

    // Outside VS (offline checks, genharness) ServiceProvider.GlobalProvider throws for lack of VS assemblies;
    // treat that as no solution: the project writes .csproj.user directly.
    private static DTE2? RunningDte()
    {
        try
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return ServiceProvider.GlobalProvider?.GetService(typeof(DTE)) as DTE2;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether it is the Main.cminfo at some mod project's root: the file name is Main.cminfo (case-insensitive) and the same folder has a project file.
    /// Other names, files in subfolders and folders without a project file do not count; the editor page is read-only and ModInfoGuard does not block.
    /// </summary>
    public static bool IsProjectInfoFile(string path) =>
        string.Equals(Path.GetFileName(path), InfoFileName, StringComparison.OrdinalIgnoreCase)
        && ProjectFileIn(Path.GetDirectoryName(path) ?? string.Empty) != null;

    /// <summary>The project file (.csproj) in a folder: one importing CradleMod.targets first, otherwise the first by file name; null when none.</summary>
    public static string? ProjectFileIn(string directory)
    {
        if (!System.IO.Directory.Exists(directory))
        {
            return null;
        }

        string[] files = System.IO.Directory.GetFiles(directory, "*.csproj").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (string file in files)
        {
            try
            {
                if (File.ReadAllText(file).Contains("CradleMod.targets", StringComparison.OrdinalIgnoreCase))
                {
                    return file;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return files.FirstOrDefault();
    }

    /// <summary>
    /// The template declares the Res\ folder in the .csproj, but empty folders cannot go into the template package; when the folder is missing on disk Solution Explorer
    /// shows it as "missing", so it is created here.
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

    /// <summary>The game folder in effect; null when none is set.</summary>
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
    /// Reads the value written in .csproj.user (not the evaluated value, which mixes in fallbacks such as aic_path.txt). Returns null when not written or empty.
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
    /// Writes .csproj.user; removes the entry when value is empty. Goes through the project system first (IVsBuildPropertyStorage) so the project reevaluates with the new value right away
    /// and references resolve accordingly; edits the file directly when the project system does not support it.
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
                // RemoveProperty may fail when the entry did not exist; that is not an error.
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

        // Write into memory first, then swap into the file (SafeFile), so .csproj.user is not truncated when writing fails midway;
        // this file has a BOM, matching the bytes previously written directly.
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(true), Indent = true, IndentChars = "  ", NewLineChars = "\r\n" };
        byte[] bytes;
        using (var memory = new MemoryStream())
        {
            using (XmlWriter writer = XmlWriter.Create(memory, settings))
            {
                document.Save(writer);
            }

            bytes = memory.ToArray();
        }

        SafeFile.WriteAllBytes(UserFile, bytes);
    }

    /// <summary>The project system may not flush .csproj.user to disk right after changing it; save so command-line builds and the next read see the new value.</summary>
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
        if (Project == null || Package.GetGlobalService(typeof(SVsSolution)) is not IVsSolution solution)
        {
            return null;
        }

        return ErrorHandler.Succeeded(solution.GetProjectOfUniqueName(Project.UniqueName, out IVsHierarchy hierarchy)) ? hierarchy : null;
    }
}
