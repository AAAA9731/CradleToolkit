using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using CradleToolkit.Editors;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CradleToolkit.Res.Cres;

/// <summary>.cres 表格：一行一个文件。文件夹里的变化（拷进来、删掉、改图）用 FileSystemWatcher 跟上。</summary>
public partial class CresEditorControl : UserControl
{
    private const string Caption = "Resources";

    private readonly DispatcherTimer refreshTimer;
    private FileSystemWatcher? watcher;
    private int folderChanged;

    public CresEditorControl()
    {
        InitializeComponent();
        DataContext = ViewModel;

        // 一次拷很多文件会连发事件，攒到下一次 Tick 一起刷新。
        refreshTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(400) };
        refreshTimer.Tick += (_, _) =>
        {
            if (Interlocked.Exchange(ref folderChanged, 0) == 1)
            {
                ViewModel.RefreshFiles();
            }
        };
    }

    public CresEditorViewModel ViewModel { get; } = new();

    /// <summary>工具栏上的"保存"：由 <see cref="CresEditorPane"/> 交给 VS 保存，和 Ctrl+S 一样。</summary>
    public event EventHandler? SaveRequested;

    /// <summary>读文件（<paramref name="isReload"/> 含义同 <see cref="CresEditorViewModel.LoadFromFile"/>）。重新载入失败时抛出，编辑器保持原样。</summary>
    public void LoadFromFile(string path, bool isReload)
    {
        ViewModel.LoadFromFile(path, isReload);
        Watch(ViewModel.FolderDir);
    }

    /// <summary>存盘（VS 保存时由 <see cref="CresEditorPane"/> 调）。</summary>
    public void SaveToFile(string path)
    {
        ResourceGrid.CommitEdit(DataGridEditingUnit.Row, true);
        ViewModel.SaveToFile(path);
        ViewModel.StatusMessage = $"Saved {ViewModel.ClassName} - {DateTime.Now:HH:mm:ss}";
    }

    public void UpdateFilePath(string path)
    {
        ViewModel.UpdateFilePath(path);
        Watch(ViewModel.FolderDir);
    }

    public void Close()
    {
        refreshTimer.Stop();
        Watch(null);
    }

    private void Watch(string? dir)
    {
        refreshTimer.Stop();
        if (watcher != null)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Dispose();
            watcher = null;
        }

        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            return;
        }

        try
        {
            watcher = new FileSystemWatcher(dir)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            refreshTimer.Start();
            FileSystemEventHandler changed = (_, _) => OnFolderChanged();
            watcher.Created += changed;
            watcher.Deleted += changed;
            watcher.Changed += changed;
            watcher.Renamed += (_, _) => OnFolderChanged();
            watcher.EnableRaisingEvents = true;
        }
        catch
        {
            watcher = null;
        }
    }

    // FileSystemWatcher 在线程池上回调，只记一笔，由界面线程上的定时器去刷新。
    private void OnFolderChanged() => Interlocked.Exchange(ref folderChanged, 1);

    private List<CresRowViewModel> SelectedRows() => ResourceGrid.SelectedItems.OfType<CresRowViewModel>().ToList();

    private void Select(IReadOnlyList<CresRowViewModel> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        ResourceGrid.SelectedItems.Clear();
        foreach (CresRowViewModel row in rows)
        {
            ResourceGrid.SelectedItems.Add(row);
        }

        ResourceGrid.ScrollIntoView(rows[rows.Count - 1]);
    }

    private MessageBoxResult AskReplace(string fileName) => MessageBox.Show(
        $"{ViewModel.FolderDisplay} already has a different {fileName}.\n\nYes: replace it with the new file.\nNo: keep the file that's already there.\nCancel: stop adding.",
        Caption, MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

    private void AddFiles(IEnumerable<string> paths)
    {
        ResourceGrid.CommitEdit(DataGridEditingUnit.Row, true);
        Select(ViewModel.AddFiles(paths, AskReplace));
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add files to " + ViewModel.FolderDisplay,
            Multiselect = true,
            Filter = "Resources (*.png;*.jpg;*.jpeg;*.ogg;*.wav;*.pxls;*.pxl;*.mp4)|*.png;*.jpg;*.jpeg;*.ogg;*.wav;*.pxls;*.pxl;*.mp4|All files (*.*)|*.*",
            InitialDirectory = ViewModel.FolderDir ?? "",
        };

        if (ShowFileDialog(dialog) == true)
        {
            AddFiles(dialog.FileNames);
        }
    }

    private void AddUnlisted_Click(object sender, RoutedEventArgs e)
    {
        ResourceGrid.CommitEdit(DataGridEditingUnit.Row, true);
        Select(ViewModel.AddUnlisted());
    }

    /// <summary>VS 的 Delete 命令：删除选中的条目（和按钮、Delete 键一样，文件留在文件夹里）。没有选中条目时返回 false。</summary>
    public bool EditCommand(CradleEditCommand command, bool execute)
    {
        if (command != CradleEditCommand.Delete || ViewModel.IsReadOnly || SelectedRows().Count == 0) return false;
        if (execute) Remove_Click(this, new RoutedEventArgs());
        return true;
    }

    /// <summary>撤销、重做：由 <see cref="CresEditorPane"/> 从 VS 的 Ctrl+Z、Ctrl+Y 和编辑菜单调过来。</summary>
    public void Undo() => RunUndoStep(ViewModel.Undo);

    public void Redo() => RunUndoStep(ViewModel.Redo);

    // 撤销会换掉表格里的行对象，选中的行按文件路径找回来。
    private void RunUndoStep(Action step)
    {
        ResourceGrid.CommitEdit(DataGridEditingUnit.Row, true);
        HashSet<string> files = SelectedRows().Select(row => row.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        step();
        Select(ViewModel.Rows.Where(row => files.Contains(row.File)).ToList());
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        List<CresRowViewModel> selected = SelectedRows();
        if (selected.Count == 0)
        {
            ViewModel.StatusMessage = "Select the entries to remove first.";
            return;
        }

        ResourceGrid.CommitEdit(DataGridEditingUnit.Row, true);
        ViewModel.Remove(selected);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        string? dir = ViewModel.FolderDir;
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
        {
            Process.Start("explorer.exe", "\"" + dir + "\"");
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ResourceGrid.CommitEdit(DataGridEditingUnit.Row, true);
        SaveRequested?.Invoke(this, EventArgs.Empty);
    }

    private void CopyReference_Click(object sender, RoutedEventArgs e)
    {
        List<CresRowViewModel> selected = SelectedRows();
        if (selected.Count == 0)
        {
            return;
        }

        string text = string.Join(Environment.NewLine, selected.Select(row => row.Reference));
        try
        {
            Clipboard.SetText(text);
            ViewModel.StatusMessage = "Copied " + (selected.Count == 1 ? text : selected.Count + " references");
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = "Couldn't copy: " + ex.Message;
        }
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        CresRowViewModel? row = SelectedRows().FirstOrDefault();
        if (row?.FullPath != null && File.Exists(row.FullPath))
        {
            try
            {
                Process.Start(new ProcessStartInfo(row.FullPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ViewModel.StatusMessage = "Couldn't open the file: " + ex.Message;
            }
        }
    }

    private void ShowInExplorer_Click(object sender, RoutedEventArgs e)
    {
        CresRowViewModel? row = SelectedRows().FirstOrDefault();
        if (row?.FullPath != null && File.Exists(row.FullPath))
        {
            Process.Start("explorer.exe", "/select,\"" + row.FullPath + "\"");
        }
        else
        {
            OpenFolder_Click(sender, e);
        }
    }

    private void ResourceGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || ViewModel.IsReadOnly)
        {
            return;
        }

        // 正在改名时 Delete 是删字。
        if (Keyboard.FocusedElement is TextBox)
        {
            return;
        }

        Remove_Click(sender, e);
        e.Handled = true;
    }

    private void Control_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = ViewModel.CanAdd && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Control_Drop(object sender, DragEventArgs e)
    {
        if (ViewModel.CanAdd && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            AddFiles(paths);
            e.Handled = true;
        }
    }

    /// <summary>
    /// 控件在 VS 文档窗格里，没有 Window 祖先；文件对话框不给 owner 会被前台激活保护压到任务栏。
    /// 用承载它的 HwndSource 造一个不可见的占位 Window 当 owner（做法同 ClangEditorControl）。
    /// </summary>
    private bool? ShowFileDialog(CommonDialog dialog)
    {
        if (PresentationSource.FromVisual(this) is not HwndSource hwndSource)
        {
            return dialog.ShowDialog();
        }

        var owner = new Window
        {
            Width = 0,
            Height = 0,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        new WindowInteropHelper(owner) { Owner = hwndSource.Handle }.EnsureHandle();
        return dialog.ShowDialog(owner);
    }
}
