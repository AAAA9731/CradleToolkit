using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Threading;

namespace CradleToolkit.Lang
{
    /// <summary>.clang table: rows = Keys, columns = Key/description/neutral value + one column per enabled language, added dynamically; one .clang file is one table.</summary>
    public partial class ClangEditorControl : UserControl
    {
        public ClangEditorViewModel ViewModel { get; } = new();
        string filePath;

        // DataGridColumn has no Tag property (it is not a FrameworkElement) to mark "this is a dynamic language column",
        // so keep a list of the columns added by RebuildLanguageColumns, to remove exactly those on the next rebuild.
        readonly List<DataGridColumn> languageColumns = new();

        string searchText = "";

        public ClangEditorControl()
        {
            InitializeComponent();
            DataContext = ViewModel;

            ViewModel.Languages.CollectionChanged += Languages_CollectionChanged;
        }

        /// <summary>The toolbar's Save: <see cref="ClangEditorPane"/> hands it to VS to save, same as Ctrl+S.</summary>
        public event EventHandler? SaveRequested;

        /// <summary>
        /// This control is hosted in a VS document pane and has no real Window ancestor in the visual tree;
        /// a file dialog without an owner runs into Windows' foreground activation protection (the window is created but only flashes in the taskbar,
        /// looking like "clicking does nothing"). An invisible placeholder Window built from the hosting HwndSource handle serves as owner;
        /// EnsureHandle() is enough, no real Show() needed.
        /// </summary>
        bool? ShowFileDialog(CommonDialog dialog)
        {
            System.Windows.Window owner = CreateDialogOwner();
            return owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        }

        System.Windows.Window CreateDialogOwner()
        {
            if (PresentationSource.FromVisual(this) is not HwndSource hwndSource)
                return null;

            var owner = new System.Windows.Window
            {
                Width = 0,
                Height = 0,
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                ShowActivated = false,
            };
            new WindowInteropHelper(owner) { Owner = hwndSource.Handle }.EnsureHandle();
            return owner;
        }

        /// <summary>Reads the file (<paramref name="isReload"/> as in <see cref="ClangEditorViewModel.LoadFromFile"/>). Throws when a reload fails, leaving the editor unchanged.</summary>
        public void LoadFromFile(string path, bool isReload)
        {
            ViewModel.LoadFromFile(path, isReload);
            filePath = path;
            RebuildLanguageColumns();
        }

        /// <summary>
        /// Saves (called by <see cref="ClangEditorPane"/> when VS saves). Code generation does not run here: the package's "generate on save" (CradleToolkitPackage.OnDocumentSaved)
        /// already handles .clang, and running it here too would generate twice.
        /// </summary>
        public void SaveToFile(string path)
        {
            ViewModel.SaveToFile(path);
            filePath = path;
            ViewModel.StatusMessage = $"已保存 - {DateTime.Now:HH:mm:ss}";
        }

        /// <summary>
        /// Called after a rename or Save As: the default CSV export file name follows this path and would keep the old name otherwise.
        /// Only changes the path; does not reread the file.
        /// </summary>
        public void UpdateFilePath(string path)
        {
            filePath = path;
        }

        void AddKey_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ClangAddKeyDialog(ViewModel.ContainsKey);
            if (dialog.ShowModal() != true) return;

            ClangRowViewModel row = ViewModel.AddKey(dialog.Key, dialog.Comment, dialog.NeutralValue);
            if (row == null) return;

            // If search is on and the new row does not match, it would be "invisible" after adding; clearing the search is what the user expects.
            if (searchText.Length > 0 && !row.Matches(searchText))
            {
                SearchBox.Text = "";
            }

            KeyGrid.SelectedItem = row;
            KeyGrid.CurrentCell = new DataGridCellInfo(row, NeutralColumn);
            KeyGrid.ScrollIntoView(row);
        }

        void RemoveKey_Click(object sender, RoutedEventArgs e)
        {
            List<ClangRowViewModel> selected = KeyGrid.SelectedItems.OfType<ClangRowViewModel>().ToList();
            if (selected.Count == 0)
            {
                ViewModel.StatusMessage = "请先在表格里选中要删除的行";
                return;
            }

            string what = selected.Count == 1 ? $"\"{selected[0].Key}\"" : $"这 {selected.Count} 个键";
            if (MessageBox.Show($"要删除 {what} 吗？每个语言里已经填好的文字也会一起删除。", "CLang 编辑器",
                                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;

            KeyGrid.CommitEdit(DataGridEditingUnit.Row, true);
            using (ViewModel.BeginGroup())
            {
                foreach (ClangRowViewModel row in selected)
                    ViewModel.RemoveKey(row);
            }
        }

        /// <summary>Undo and redo: called by <see cref="ClangEditorPane"/> from VS's Ctrl+Z, Ctrl+Y and the Edit menu.</summary>
        public void Undo() => RunUndoStep(ViewModel.Undo);

        public void Redo() => RunUndoStep(ViewModel.Redo);

        // Undo replaces the row objects in the table; the selected row is found again by Key.
        void RunUndoStep(Action step)
        {
            KeyGrid.CommitEdit(DataGridEditingUnit.Row, true);
            string[] keys = KeyGrid.SelectedItems.OfType<ClangRowViewModel>().Select(row => row.Key).ToArray();
            step();

            KeyGrid.SelectedItems.Clear();
            foreach (ClangRowViewModel row in ViewModel.Rows.Where(r => keys.Contains(r.Key)))
                KeyGrid.SelectedItems.Add(row);
        }

        void Save_Click(object sender, RoutedEventArgs e)
        {
            KeyGrid.CommitEdit(DataGridEditingUnit.Row, true);
            SaveRequested?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Spreads all text of the selected row into one window for editing. By row rather than by "current cell": the table selects whole rows,
        /// so the user cannot see the current cell; and clicking the toolbar moves focus out of the table, so a cell-based target would be lost.
        /// </summary>
        void EditRow_Click(object sender, RoutedEventArgs e)
        {
            // Commit the cell being edited first, so the dialog does not read the old value.
            KeyGrid.CommitEdit(DataGridEditingUnit.Row, true);

            if (KeyGrid.SelectedItem is not ClangRowViewModel row)
            {
                ViewModel.StatusMessage = "请先在表格里选中一行，然后点“编辑此行”";
                return;
            }

            var dialog = new ClangEntryEditorDialog(
                row,
                ViewModel.Languages,
                key => ViewModel.Rows.Any(r => r != row && string.Equals(r.Key, key, StringComparison.Ordinal)));

            if (dialog.ShowModal() != true) return;

            // The dialog already validated duplicates live; this check is only a fallback: if the rename fails, the rest of the text still lands,
            // so one Key does not throw away all the translations the user just typed. The whole row's change is one undo step.
            bool keyKept;
            using (ViewModel.BeginGroup())
            {
                keyKept = string.Equals(row.Key, dialog.Key, StringComparison.Ordinal) || ViewModel.RenameKey(row, dialog.Key);
                row.Comment = dialog.Comment;
                row.NeutralValue = dialog.NeutralValue;
                foreach (ClangEntryEditorDialog.LanguageField field in dialog.LanguageValues)
                {
                    row[field.Code] = field.Value ?? "";
                }
            }

            if (!keyKept)
            {
                MessageBox.Show($"无法把键改成 \"{dialog.Key}\"（重复或为空），仍保留原来的 \"{row.Key}\"。其他改动已保存。",
                                "CLang 编辑器", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            KeyGrid.SelectedItem = row;
            KeyGrid.ScrollIntoView(row);
        }

        void AddLanguage_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new ClangLocalePickerDialog(ViewModel.ContainsLanguage);
            if (dialog.ShowModal() != true) return;

            int added = 0;
            using (ViewModel.BeginGroup())
            {
                foreach ((string code, string name) in dialog.SelectedLocales)
                {
                    if (ViewModel.AddLanguage(code, name)) added++;
                }
            }

            ViewModel.StatusMessage = added switch
            {
                0 => "没有添加语言",
                1 => "已添加 1 个语言",
                _ => $"已添加 {added} 个语言",
            };
        }

        void RemoveLanguage_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.Tag is not ClangLanguageViewModel lang) return;

            if (MessageBox.Show(
                    $"要移除语言 \"{lang.Label}\"（{lang.Code}）吗？这一列会从表格里消失，也不再参与代码生成，" +
                    "但每一行里已经填好的文字仍保留在文件中，用同样的代码再添加回来就能恢复。",
                    "CLang 编辑器", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;

            ViewModel.RemoveLanguage(lang);
        }

        void ExportCsv_Click(object sender, RoutedEventArgs e)
        {
            KeyGrid.CommitEdit(DataGridEditingUnit.Row, true);

            var dialog = new SaveFileDialog
            {
                Title = "导出为 CSV",
                Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
                DefaultExt = ".csv",
                FileName = string.IsNullOrEmpty(filePath) ? "clang.csv" : Path.GetFileNameWithoutExtension(filePath) + ".csv",
                OverwritePrompt = true,
            };

            if (ShowFileDialog(dialog) != true) return;

            try
            {
                ClangCsvIo.Export(ViewModel, dialog.FileName);
                ViewModel.StatusMessage = $"已导出到 {Path.GetFileName(dialog.FileName)}";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"导出失败：{ex.Message}", "CLang 编辑器", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        void ImportCsv_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "从 CSV 导入",
                Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
                DefaultExt = ".csv",
                CheckFileExists = true,
                Multiselect = false,
            };

            if (ShowFileDialog(dialog) != true) return;

            try
            {
                KeyGrid.CommitEdit(DataGridEditingUnit.Row, true);
                int added, updated, newLanguages;
                using (ViewModel.BeginGroup())
                {
                    (added, updated, newLanguages) = ClangCsvIo.Import(ViewModel, dialog.FileName);
                }
                ViewModel.StatusMessage = $"导入完成：新增 {added} 行，更新 {updated} 行，新增 {newLanguages} 个语言";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"导入失败：{ex.Message}", "CLang 编辑器", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Check for editing a Key directly in the table (same rules as RenameKey in "Edit row"): when empty or duplicating another row, cancels the edit and shows a dialog.
        /// The Key column writes back only on commit, so the input box is reset to the original Key here and the original value is committed. The dialog shows after the edit ends,
        /// not inside CellEditEnding, where the focus change would make the input box commit again.
        /// </summary>
        void KeyGrid_CellEditEnding(object sender, DataGridCellEditEndingEventArgs e)
        {
            if (e.EditAction != DataGridEditAction.Commit || e.Column != KeyColumn) return;
            if (e.Row.Item is not ClangRowViewModel row || e.EditingElement is not TextBox box) return;

            string newKey = box.Text ?? "";
            if (newKey == row.Key) return;

            string? problem = ViewModel.KeyProblem(row, newKey);
            if (problem == null) return;

            box.Text = row.Key;
            string message = problem + " 已取消这次改动。";
#pragma warning disable VSTHRD001, VSTHRD110 // Intentionally queued after the edit ends at low priority; the result is not awaited
            Dispatcher.BeginInvoke(new Action(() =>
                MessageBox.Show(message, "CLang 编辑器", MessageBoxButton.OK, MessageBoxImage.Warning)), DispatcherPriority.Background);
#pragma warning restore VSTHRD001, VSTHRD110
        }

        void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            searchText = SearchBox.Text?.Trim() ?? "";

            // Changing Filter while a cell is being edited throws (the collection view does not allow filtering during an edit transaction); commit first.
            KeyGrid.CommitEdit(DataGridEditingUnit.Row, true);

            ICollectionView view = CollectionViewSource.GetDefaultView(ViewModel.Rows);
            if (view == null) return;

            string text = searchText;
            view.Filter = text.Length == 0 ? null : o => o is ClangRowViewModel row && row.Matches(text);
        }

        void ClearSearch_Click(object sender, RoutedEventArgs e)
        {
            SearchBox.Text = "";
            SearchBox.Focus();
        }

        void Languages_CollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
            {
                foreach (ClangLanguageViewModel lang in e.OldItems)
                    lang.PropertyChanged -= Language_PropertyChanged;
            }

            if (e.NewItems != null)
            {
                foreach (ClangLanguageViewModel lang in e.NewItems)
                    lang.PropertyChanged += Language_PropertyChanged;
            }

            RebuildLanguageColumns();
        }

        void Language_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ClangLanguageViewModel.Enabled)
                || e.PropertyName == nameof(ClangLanguageViewModel.DisplayName)
                || e.PropertyName == nameof(ClangLanguageViewModel.Code))
                RebuildLanguageColumns();
        }

        /// <summary>
        /// Rebuilds the DataGrid's dynamic columns from the enabled languages in <see cref="ClangEditorViewModel.Languages"/>;
        /// the fixed columns (Key/description/neutral value) stay. Columns bind through the indexer (<see cref="ClangRowViewModel.this[string]"/>);
        /// <c>Binding Path="[langCode]"</c> is the standard WPF way to bind dynamic dictionary-like properties. Display and edit styles are
        /// shared with the neutral value column: all text is wrapping text, no exceptions.
        /// </summary>
        void RebuildLanguageColumns()
        {
            foreach (DataGridColumn col in languageColumns)
                KeyGrid.Columns.Remove(col);
            languageColumns.Clear();

            foreach (ClangLanguageViewModel lang in ViewModel.Languages.Where(l => l.Enabled && !string.IsNullOrEmpty(l.Code)))
            {
                string code = lang.Code;
                var col = new DataGridTextColumn
                {
                    Header = lang.Label,
                    Binding = new Binding($"[{code}]") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
                    ElementStyle = (Style)FindResource("TextCellStyle"),
                    EditingElementStyle = (Style)FindResource("TextCellEditStyle"),
                    Width = 200,
                };

                KeyGrid.Columns.Add(col);
                languageColumns.Add(col);
            }
        }
    }
}
