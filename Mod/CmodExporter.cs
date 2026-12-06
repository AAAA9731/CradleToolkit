using System;
using System.IO;
using System.Linq;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace CradleToolkit.Mod;

/// <summary>
/// Export .cmod：编译模组项目（解决方案有 Release 配置就用 Release），再把编译时 CradleMod.targets 打好的
/// &lt;Id&gt;.cmod 存到作者选的位置。打包规则只有 CradleMod.targets 一份，命令行编译和这里得到的包完全一样。
/// </summary>
internal static class CmodExporter
{
    const string Title = "Export .cmod";

    public static void Export(IServiceProvider package, ModProject project)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (Package.GetGlobalService(typeof(EnvDTE.DTE)) is not DTE2 dte)
        {
            return;
        }

        // 编译要走解决方案里的项目；没加进解决方案的项目只能看、不能导出。
        if (project.Project == null)
        {
            Warn(package, $"{project.Name} isn't part of the open solution, so it can't be built. Add it to the solution first.");
            return;
        }

        ModAbout? about;
        try
        {
            about = ModAbout.Load(project.InfoPath);
        }
        catch (Exception ex)
        {
            Warn(package, $"Main.cminfo can't be read:\n{ex.Message}");
            return;
        }
        if (about == null)
        {
            Warn(package, "Main.cminfo not found in the project root. It holds the mod's Id, name and version.");
            return;
        }
        if (ModRules.CheckId(about.Id) is { } idProblem || !ModRules.IsVersion(about.Version))
        {
            Warn(package, (ModRules.CheckId(about.Id) ?? $"Version '{about.Version}' is not a semantic version such as 1.0.0.") + "\n\nFix it in Main.cminfo.");
            return;
        }

        SolutionBuild build = dte.Solution.SolutionBuild;
        if (build.BuildState == vsBuildState.vsBuildStateInProgress)
        {
            Warn(package, "A build is already running. Try again when it finishes.");
            return;
        }

        string? destination = AskDestination(project, about);
        if (destination == null)
        {
            return;
        }

        try
        {
            dte.ExecuteCommand("File.SaveAll");
        }
        catch (Exception)
        {
            // 没有要存的东西时命令不可用，会抛，忽略。
        }

        string configuration = PickConfiguration(build);
        DateTime started = DateTime.Now.AddSeconds(-2);

        // DTE 的 BuildProject 没法给 MSBuild 传属性，所以导出时临时关掉"编译后部署到 Mods"（本机设置，存在 .csproj.user），
        // 编完一定恢复。否则 Release 包会覆盖 Mods 里正在用的开发包。打包本身不受影响，bin\cmod 下照样生成。
        string? deployWas = project.GetUserProperty(ModProject.DeployProperty);
        if (deployWas != null)
        {
            project.SetUserProperty(ModProject.DeployProperty, null);
        }
        try
        {
            dte.StatusBar.Text = $"Building {project.Name} ({configuration}) for export...";
            build.BuildProject(configuration, project.Project.UniqueName, true);
        }
        finally
        {
            if (deployWas != null)
            {
                project.SetUserProperty(ModProject.DeployProperty, deployWas);
            }
        }

        if (build.LastBuildInfo != 0)
        {
            dte.StatusBar.Text = "Export .cmod: build failed.";
            Warn(package, $"Building {project.Name} ({configuration}) failed. See the Error List.");
            return;
        }

        string? built = FindBuiltPackage(project, about.Id.Trim(), configuration, started);
        if (built == null)
        {
            Warn(package, $"The build succeeded, but no {about.Id.Trim()}.cmod was produced under {project.Name}\\bin.\n\n" +
                          "The packing step lives in CradleMod.targets; make sure the project still imports it.");
            return;
        }

        try
        {
            File.Copy(built, destination, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Warn(package, $"Copying the package to {destination} failed:\n{ex.Message}");
            return;
        }

        project.SetUserProperty(ModProject.ExportDirProperty, Path.GetDirectoryName(destination));
        project.SaveProjectFiles();
        dte.StatusBar.Text = $"Exported {Path.GetFileName(destination)}";

        int answer = VsShellUtilities.ShowMessageBox(package,
            $"Exported {about.Id.Trim()} {about.Version.Trim()} ({configuration}) to\n{destination}\n\nShow it in File Explorer?",
            Title, OLEMSGICON.OLEMSGICON_INFO, OLEMSGBUTTON.OLEMSGBUTTON_YESNO, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_SECOND);
        if (answer == 6)
        {
            System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{destination}\"");
        }
    }

    static string? AskDestination(ModProject project, ModAbout about)
    {
        string? folder = project.GetUserProperty(ModProject.ExportDirProperty);
        if (folder == null || !Directory.Exists(folder))
        {
            folder = project.Directory;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = Title,
            Filter = "CradleLoader mod package (*.cmod)|*.cmod",
            DefaultExt = ".cmod",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"{about.Id.Trim()}-{about.Version.Trim()}.cmod",
            InitialDirectory = folder,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <summary>导出是给别人用的包，有 Release 就用 Release；没有就用当前配置。</summary>
    static string PickConfiguration(SolutionBuild build)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        foreach (SolutionConfiguration configuration in build.SolutionConfigurations)
        {
            if (string.Equals(configuration.Name, "Release", StringComparison.OrdinalIgnoreCase))
            {
                return configuration.Name;
            }
        }
        return build.ActiveConfiguration.Name;
    }

    /// <summary>
    /// 找刚编出来的包：bin 下 cmod\&lt;Id&gt;.cmod 里这次编译之后写出的、最新的那个，优先输出路径在这个配置下面的。
    /// 输出目录改到了 bin 以外时，按项目配置的 OutputPath 再找一次。
    /// </summary>
    static string? FindBuiltPackage(ModProject project, string id, string configuration, DateTime started)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string fileName = id + ".cmod";
        var candidates = new System.Collections.Generic.List<string>();

        string bin = Path.Combine(project.Directory, "bin");
        if (Directory.Exists(bin))
        {
            candidates.AddRange(Directory.EnumerateFiles(bin, fileName, SearchOption.AllDirectories)
                .Where(f => string.Equals(Path.GetFileName(Path.GetDirectoryName(f)), "cmod", StringComparison.OrdinalIgnoreCase)));
        }

        try
        {
            if (project.Project is { } dteProject)
            {
                string platform = dteProject.ConfigurationManager.ActiveConfiguration.PlatformName;
                Configuration config = dteProject.ConfigurationManager.Item(configuration, platform);
                if (config.Properties.Item("OutputPath").Value is string output && output.Length != 0)
                {
                    string file = Path.Combine(Path.GetFullPath(Path.Combine(project.Directory, output)), "cmod", fileName);
                    if (File.Exists(file))
                    {
                        candidates.Add(file);
                    }
                }
            }
        }
        catch (Exception)
        {
            // 拿不到配置属性就只靠上面的搜索。
        }

        string marker = Path.DirectorySeparatorChar + configuration + Path.DirectorySeparatorChar;
        return candidates
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(f => File.GetLastWriteTime(f) >= started)
            .OrderByDescending(f => f.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
            .ThenByDescending(File.GetLastWriteTime)
            .FirstOrDefault();
    }

    static void Warn(IServiceProvider package, string message)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        VsShellUtilities.ShowMessageBox(package, message, Title,
            OLEMSGICON.OLEMSGICON_WARNING, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
    }
}
