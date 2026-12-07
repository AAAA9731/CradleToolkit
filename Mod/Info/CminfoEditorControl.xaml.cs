using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

namespace CradleToolkit.Mod.Info;

/// <summary>
/// Editor page for Main.cminfo: the mod info fields, below them settings for this computer only (game folder, deploy after build), and Export .cmod at the bottom.
/// Saving and undo are handled by <see cref="CminfoEditorPane"/> through VS; this class only handles the UI and fields.
/// </summary>
public partial class CminfoEditorControl : UserControl
{
    public CminfoEditorControl()
    {
        InitializeComponent();
        DataContext = ViewModel;
    }

    public ModSettingsViewModel ViewModel { get; } = new ModSettingsViewModel();

    /// <summary>Export .cmod at the bottom was clicked. Exporting saves first, which the pane does (it must go through VS's save).</summary>
    public event EventHandler? ExportRequested;

    public void LoadFromFile(string path, bool isReload)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.LoadFromFile(path, isReload);
    }

    public void SaveToFile(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.SaveToFile(path);
    }

    public void UpdateFilePath(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.UpdatePath(path);
    }

    public void Close() => ViewModel.Close();

    void Export_Click(object sender, RoutedEventArgs e) => ExportRequested?.Invoke(this, EventArgs.Empty);

    void UseDetectedGameVersion_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.DetectedGameVersion != null)
        {
            ViewModel.GameVersion = ViewModel.DetectedGameVersion;
        }
    }

    void AddDependency_Click(object sender, RoutedEventArgs e) => ViewModel.Dependencies.Add(new ModDependencyRow());

    void RemoveDependency_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ModDependencyRow row })
        {
            ViewModel.Dependencies.Remove(row);
        }
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Strings.Mod_SelectAliceInCradleExe,
            Filter = Strings.Mod_AliceInCradleAliceInCradleExeProgramsExeExe,
            CheckFileExists = true,
        };
        string? current = ViewModel.EffectiveGameDir;
        if (current != null && Directory.Exists(current))
        {
            dialog.InitialDirectory = current;
        }

        if (dialog.ShowDialog(Window.GetWindow(this)) == true)
        {
            ViewModel.GameDir = Path.GetDirectoryName(dialog.FileName) ?? "";
            if (ViewModel.GameVersion.Trim().Length == 0 && ViewModel.DetectedGameVersion != null)
            {
                ViewModel.GameVersion = ViewModel.DetectedGameVersion;
            }
        }
    }

    void UseInstall_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: GameInstallOption option })
        {
            // After switching, the newly chosen install leaves the alternatives and the previous one (with the game installed) goes back into them.
            string previous = GameFolder.Normalize(ViewModel.GameDir);
            ViewModel.GameDir = option.Directory;
            ViewModel.ApplyFoundInstalls(ViewModel.OtherInstalls
                .Select(o => GameFolder.Inspect(o.Directory))
                .Concat(previous.Length != 0 ? new[] { GameFolder.Inspect(previous) } : Array.Empty<GameFolderInfo>())
                .Where(info => info.IsGame)
                .ToList());
        }
    }
}
