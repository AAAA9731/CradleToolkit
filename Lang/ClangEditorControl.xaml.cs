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
using CradleToolkit.Localization;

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
            ViewModel.StatusMessage = string.Format(Strings.Lang_Saved, DateTime.Now);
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
                ViewModel.StatusMessage = Strings.Lang_SelectTheRowsToDeleteIn;
                return;
            }

            string what = selected.Count == 1 ? $"\"{selected[0].Key}\"" : string.Format(Strings.Lang_TheseKeys, selected.Count);
            if (MessageBox.Show(string.Format(Strings.Lang_DeleteTheTextAlreadyFilledIn, what), Strings.Lang_CLangEditor,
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
                ViewModel.StatusMessage = Strings.Lang_SelectARowInTheGrid;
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
                MessageBox.Show(string.Format(Strings.Lang_TheKeyCouldNotBeChanged, dialog.Key, row.Key),
                                Strings.Lang_CLangEditor, MessageBoxButton.OK, MessageBoxImage.Warning);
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
                0 => Strings.Lang_NoLanguagesAdded,
                1 => Strings.Lang_Added1Language,
                _ => string.Format(Strings.Lang_AddedLanguages, added),
            };
        }

        void RemoveLanguage_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.Tag is not ClangLanguageViewModel lang) return;

            if (MessageBox.Show(
                    string.Format(Strings.Lang_RemoveLanguageThisColumnDisappearsFrom, lang.Label, lang.Code) +
                    Strings.Lang_ButTheTextAlreadyFilledIn,
                    Strings.Lang_CLangEditor, MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;

            ViewModel.RemoveLanguage(lang);
        }

        void ExportCsv_Click(object sender, RoutedEventArgs e)
        {
            KeyGrid.CommitEdit(DataGridEditingUnit.Row, true);

            var dialog = new SaveFileDialog
            {
                Title = Strings.Lang_ExportAsCSV,
                Filter = Strings.Lang_CSVFileCsvCsvAllFiles,
                DefaultExt = ".csv",
                FileName = string.IsNullOrEmpty(filePath) ? "clang.csv" : Path.GetFileNameWithoutExtension(filePath) + ".csv",
                OverwritePrompt = true,
            };

            if (ShowFileDialog(dialog) != true) return;

            try
            {
                ClangCsvIo.Export(ViewModel, dialog.FileName);
                ViewModel.StatusMessage = string.Format(Strings.Lang_ExportedTo, Path.GetFileName(dialog.FileName));
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.Lang_ExportFailed, ex.Message), Strings.Lang_CLangEditor, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        void ImportCsv_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = Strings.Lang_ImportFromCSV,
                Filter = Strings.Lang_CSVFileCsvCsvAllFiles,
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
                ViewModel.StatusMessage = string.Format(Strings.Lang_ImportFinishedRowsAddedRowsUpdated, added, updated, newLanguages);
            }
            catch (Exception ex)
            {
                MessageBox.Show(string.Format(Strings.Lang_ImportFailed, ex.Message), Strings.Lang_CLangEditor, MessageBoxButton.OK, MessageBoxImage.Error);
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
            string message = problem + Strings.Lang_TheChangeWasCancelled;
#pragma warning disable VSTHRD001, VSTHRD110 // Intentionally queued after the edit ends at low priority; the result is not awaited
            Dispatcher.BeginInvoke(new Action(() =>
                MessageBox.Show(message, Strings.Lang_CLangEditor, MessageBoxButton.OK, MessageBoxImage.Warning)), DispatcherPriority.Background);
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
