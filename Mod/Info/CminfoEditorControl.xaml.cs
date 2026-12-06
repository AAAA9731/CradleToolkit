using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Mod.Info;

/// <summary>
/// Main.cminfo 的编辑页：模组信息各项，下面是只对这台电脑有效的设置（游戏目录、编译后部署），底部是导出 .cmod。
/// 存盘、撤消由 <see cref="CminfoEditorPane"/> 经 VS 处理；这里只管界面和字段。
/// </summary>
public partial class CminfoEditorControl : UserControl
{
    public CminfoEditorControl()
    {
        InitializeComponent();
        DataContext = ViewModel;
    }

    public ModSettingsViewModel ViewModel { get; } = new ModSettingsViewModel();

    /// <summary>点了底部的 Export .cmod。导出要先存，由窗格做（要走 VS 的保存）。</summary>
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
            Title = "Select AliceInCradle.exe",
            Filter = "AliceInCradle|AliceInCradle.exe|Programs (*.exe)|*.exe",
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
            // 换过以后，刚选的那份从备选里去掉，原来的那份（装了游戏的）放回备选。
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
