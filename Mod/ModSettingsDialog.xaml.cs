using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace CradleToolkit.Mod;

/// <summary>
/// Mod Settings：编辑模组清单 About\About.xml，以及只对本机有效的设置（游戏目录、编译后部署，存在 .csproj.user）。
/// 底部的 Export .cmod 先保存再交给 <see cref="CmodExporter"/>。
/// </summary>
public partial class ModSettingsDialog : DialogWindow
{
    internal enum Outcome
    {
        Canceled,
        Saved,
        Export,
    }

    const string Title0 = "CradleLoader Mod Settings";

    readonly ModProject project;
    readonly ModAbout about;
    readonly ModSettingsViewModel model;
    readonly CancellationTokenSource searchCancel = new();

    internal Outcome Result { get; private set; } = Outcome.Canceled;

    ModSettingsDialog(ModProject project, ModAbout? existing, bool firstRun)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        InitializeComponent();
        this.project = project;
        about = existing ?? new ModAbout { Id = ModRules.SuggestId(project.Name), Name = project.Name };

        string? fallback = GameFolder.FromPathFileAbove(project.Directory, out string? pathFile);
        string fallbackSource = pathFile != null ? pathFile : "this computer's default";
        fallback ??= GameFolder.ReadMachineDefault();

        model = new ModSettingsViewModel(fallback, fallbackSource)
        {
            Id = about.Id,
            Version = about.Version,
            ModName = about.Name,
            Author = about.Author,
            Description = about.Description.Replace("\r\n", "\n").Replace("\n", "\r\n"),
            Url = about.Url,
            GameVersion = about.GameVersion,
            GameDir = project.GetUserProperty(ModProject.GameDirProperty) ?? "",
            Deploy = string.Equals(project.GetUserProperty(ModProject.DeployProperty), "true", StringComparison.OrdinalIgnoreCase),
        };
        foreach (ModAboutDependency dependency in about.Dependencies)
        {
            model.Dependencies.Add(new ModDependencyRow { Id = dependency.Id, MinVersion = dependency.MinVersion });
        }

        // 清单里还没写游戏版本时，先填上选中那份游戏的版本：一个包只对应一个游戏版本。
        if (model.GameVersion.Trim().Length == 0 && model.DetectedGameVersion != null)
        {
            model.GameVersion = model.DetectedGameVersion;
        }
        model.Validate();
        DataContext = model;

        Title = $"{Title0} - {project.Name}";
        SubtitleText.Text = existing == null
            ? $"{project.Name}: About\\About.xml doesn't exist yet; Save creates it."
            : firstRun
                ? $"{project.Name}: pick the AliceInCradle folder so the project can reference the game and CradleLoader."
                : $"{project.Name}: these fields are saved to About\\About.xml, the package's manifest.";
        // 哪儿都没设置游戏目录（多半是第一次用）：在本机找一找，找到就直接填上。
        if (model.EffectiveGameDir == null)
        {
            model.SearchingGame = true;
            Loaded += (_, _) => _ = SearchGameAsync();
            Closed += (_, _) => searchCancel.Cancel();
        }

        UserFileText.Text = fallback == null
            ? $"Saved in {Path.GetFileName(project.UserFile)}, only for this computer."
            : $"Saved in {Path.GetFileName(project.UserFile)}, only for this computer. Leave the folder empty to use the one shown in grey.";
    }

    /// <summary>打开窗口；选了 Export 的话保存后接着导出。</summary>
    internal static void Show(AsyncPackage package, ModProject project, bool firstRun = false)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        ModAbout? existing;
        try
        {
            existing = ModAbout.Load(project.AboutPath);
        }
        catch (Exception ex)
        {
            // 读不出来就不开窗口，免得保存时把作者手写的内容整个覆盖掉。
            VsShellUtilities.ShowMessageBox(package,
                $"About\\About.xml can't be read:\n{ex.Message}\n\nFix it in the editor first.",
                Title0, OLEMSGICON.OLEMSGICON_WARNING, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
            return;
        }

        var dialog = new ModSettingsDialog(project, existing, firstRun);
        if (dialog.ShowModal() == true && dialog.Result == Outcome.Export)
        {
            CmodExporter.Export(package, project);
        }
    }

    async Task SearchGameAsync()
    {
        List<GameFolderInfo> installs;
        try
        {
            installs = await Task.Run(() => GameFolder.FindInstalls(TimeSpan.FromSeconds(8), searchCancel.Token));
        }
        catch (Exception)
        {
            installs = new List<GameFolderInfo>();
        }

        if (!searchCancel.IsCancellationRequested)
        {
            model.ApplyFoundInstalls(installs);
        }
    }

    bool Apply()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        model.Validate();
        if (!model.IsValid)
        {
            return false;
        }

        if (model.EffectiveGameDir == null
            && MessageBox.Show(this,
                "The AliceInCradle folder isn't set, so the project can't reference the game and CradleLoader and won't build.\n\nSave anyway?",
                Title0, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return false;
        }

        about.Id = model.Id.Trim();
        about.Version = model.Version.Trim();
        about.Name = model.ModName;
        about.Author = model.Author;
        about.Description = model.Description;
        about.Url = model.Url;
        about.GameVersion = model.GameVersion.Trim();
        about.Dependencies.Clear();
        about.Dependencies.AddRange(model.Dependencies
            .Where(row => row.Id.Trim().Length != 0)
            .Select(row => new ModAboutDependency(row.Id.Trim(), row.MinVersion.Trim())));

        try
        {
            about.Save(project.AboutPath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Saving About\\About.xml failed:\n{ex.Message}", Title0, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        string gameDir = GameFolder.Normalize(model.GameDir);
        try
        {
            project.SetUserProperty(ModProject.GameDirProperty, gameDir.Length == 0 ? null : gameDir);
            project.SetUserProperty(ModProject.DeployProperty, model.Deploy ? "true" : null);
            project.SaveProjectFiles();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Saving {Path.GetFileName(project.UserFile)} failed:\n{ex.Message}", Title0, MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        project.EnsureResFolder();

        // 选过的有效游戏目录记成本机默认，之后新建的模组项目直接能编译。
        if (gameDir.Length != 0 && GameFolder.Inspect(gameDir).IsGame)
        {
            try
            {
                GameFolder.WriteMachineDefault(gameDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        return true;
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (Apply())
        {
            Result = Outcome.Saved;
            DialogResult = true;
        }
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (Apply())
        {
            Result = Outcome.Export;
            DialogResult = true;
        }
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Select AliceInCradle.exe",
            Filter = "AliceInCradle|AliceInCradle.exe|Programs (*.exe)|*.exe",
            CheckFileExists = true,
        };
        string? current = model.EffectiveGameDir;
        if (current != null && Directory.Exists(current))
        {
            dialog.InitialDirectory = current;
        }

        if (dialog.ShowDialog(this) == true)
        {
            model.GameDir = Path.GetDirectoryName(dialog.FileName) ?? "";
            if (model.GameVersion.Trim().Length == 0 && model.DetectedGameVersion != null)
            {
                model.GameVersion = model.DetectedGameVersion;
            }
        }
    }

    void UseInstall_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GameInstallOption option })
        {
            string previous = GameFolder.Normalize(model.GameDir);
            model.GameDir = option.Directory;
            model.ApplyFoundInstalls(model.OtherInstalls
                .Select(o => GameFolder.Inspect(o.Directory))
                .Concat(previous.Length != 0 ? new[] { GameFolder.Inspect(previous) } : Array.Empty<GameFolderInfo>())
                .Where(info => info.IsGame)
                .ToList());
        }
    }

    void UseDetectedGameVersion_Click(object sender, RoutedEventArgs e)
    {
        if (model.DetectedGameVersion != null)
        {
            model.GameVersion = model.DetectedGameVersion;
        }
    }

    void AddDependency_Click(object sender, RoutedEventArgs e) => model.Dependencies.Add(new ModDependencyRow());

    void RemoveDependency_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ModDependencyRow row })
        {
            model.Dependencies.Remove(row);
        }
    }
}
