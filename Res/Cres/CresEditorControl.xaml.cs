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
using CradleToolkit.Localization;

namespace CradleToolkit.Res.Cres;

/// <summary>.cres grid: one row per file. Changes in the folder (files copied in, deleted, images edited) are tracked with a FileSystemWatcher.</summary>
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

        // Copying many files at once fires a burst of events; collect them and refresh together on the next Tick.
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

    /// <summary>The Save button on the toolbar: <see cref="CresEditorPane"/> hands it to VS to save, same as Ctrl+S.</summary>
    public event EventHandler? SaveRequested;

    /// <summary>Reads the file (<paramref name="isReload"/> means the same as in <see cref="CresEditorViewModel.LoadFromFile"/>). Throws when a reload fails, leaving the editor unchanged.</summary>
    public void LoadFromFile(string path, bool isReload)
    {
        ViewModel.LoadFromFile(path, isReload);
        Watch(ViewModel.FolderDir);
    }

    /// <summary>Writes to disk (called by <see cref="CresEditorPane"/> when VS saves).</summary>
    public void SaveToFile(string path)
    {
        ResourceGrid.CommitEdit(DataGridEditingUnit.Row, true);
        ViewModel.SaveToFile(path);
        ViewModel.StatusMessage = string.Format(Strings.Res_Saved, ViewModel.ClassName, DateTime.Now);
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

    // FileSystemWatcher calls back on the thread pool; just note it, and a timer on the UI thread refreshes.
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
        string.Format(Strings.Res_AlreadyHasADifferentYesReplace, ViewModel.FolderDisplay, fileName),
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
            Title = Strings.Res_AddFilesTo + ViewModel.FolderDisplay,
            Multiselect = true,
            Filter = Strings.Res_ResourcesPngJpgJpegOggWav,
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

    /// <summary>The VS Delete command: removes the selected entries (same as the button and the Delete key; files stay in the folder). Returns false when nothing is selected.</summary>
    public bool EditCommand(CradleEditCommand command, bool execute)
    {
        if (command != CradleEditCommand.Delete || ViewModel.IsReadOnly || SelectedRows().Count == 0) return false;
        if (execute) Remove_Click(this, new RoutedEventArgs());
        return true;
    }

    /// <summary>Undo and redo: called from <see cref="CresEditorPane"/> for VS's Ctrl+Z, Ctrl+Y and the Edit menu.</summary>
    public void Undo() => RunUndoStep(ViewModel.Undo);

    public void Redo() => RunUndoStep(ViewModel.Redo);

    // Undo replaces the row objects in the grid; the selected rows are found again by file path.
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
            ViewModel.StatusMessage = Strings.Res_SelectTheEntriesToRemoveFirst;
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
            ViewModel.StatusMessage = Strings.Res_Copied + (selected.Count == 1 ? text : selected.Count + Strings.Res_References);
        }
        catch (Exception ex)
        {
            ViewModel.StatusMessage = Strings.Res_CouldnTCopy + ex.Message;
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
                ViewModel.StatusMessage = Strings.Res_CouldnTOpenTheFile + ex.Message;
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

        // While renaming, Delete deletes characters.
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
    /// The control lives in a VS document pane with no Window ancestor; a file dialog without an owner gets pushed to the taskbar by foreground activation protection.
    /// An invisible placeholder Window built on the hosting HwndSource is used as the owner (same approach as ClangEditorControl).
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
