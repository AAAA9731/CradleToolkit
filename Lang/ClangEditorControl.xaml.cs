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
    /// <summary>.clang 表格：行 = Key，列 = Key/说明/中性值 + 按启用语言动态出现的列，一份 .clang 文件对应一张表。</summary>
    public partial class ClangEditorControl : UserControl
    {
        public ClangEditorViewModel ViewModel { get; } = new();
        string filePath;

        // DataGridColumn 没有 Tag 属性（不是 FrameworkElement），标记不了"这是动态语言列"，
        // 自己维护一份列表来跟踪由 RebuildLanguageColumns 加进去的列，方便下次重建时精确摘除。
        readonly List<DataGridColumn> languageColumns = new();

        string searchText = "";

        public ClangEditorControl()
        {
            InitializeComponent();
            DataContext = ViewModel;

            ViewModel.Languages.CollectionChanged += Languages_CollectionChanged;
        }

        /// <summary>工具栏上的"保存"：由 <see cref="ClangEditorPane"/> 交给 VS 保存，和 Ctrl+S 一样。</summary>
        public event EventHandler? SaveRequested;

        /// <summary>
        /// 这个控件承载在 VS 的文档窗格里，视觉树上没有真正的 Window 祖先，
        /// 不给 owner 的文件对话框会撞上 Windows 的前台激活保护（窗口建出来了却只在任务栏闪，
        /// 看起来像"点了没反应"）。用承载它的 HwndSource 句柄造一个不可见的占位 Window 当 owner，
        /// EnsureHandle() 就够了，不需要真的 Show()。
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

        /// <summary>读文件（<paramref name="isReload"/> 含义同 <see cref="ClangEditorViewModel.LoadFromFile"/>）。重新载入失败时抛出，编辑器保持原样。</summary>
        public void LoadFromFile(string path, bool isReload)
        {
            ViewModel.LoadFromFile(path, isReload);
            filePath = path;
            RebuildLanguageColumns();
        }

        /// <summary>
        /// 存盘（VS 保存时由 <see cref="ClangEditorPane"/> 调）。代码生成不在这里跑：包里的"保存时生成"（CradleToolkitPackage.OnDocumentSaved）
        /// 已经对 .clang 统一处理，这里再跑一次只会生成两遍。
        /// </summary>
        public void SaveToFile(string path)
        {
            ViewModel.SaveToFile(path);
            filePath = path;
            ViewModel.StatusMessage = $"Saved - {DateTime.Now:HH:mm:ss}";
        }

        /// <summary>
        /// 文件改名、另存为之后调：导出 CSV 的默认文件名按这个路径走，不更新的话会沿用旧名字。
        /// 只换路径，不重新读文件。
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

            // 搜索开着而且新行不匹配的话，加完会"看不见"，这时候把搜索清掉更符合预期。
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
                ViewModel.StatusMessage = "Select the rows to delete in the grid first";
                return;
            }

            string what = selected.Count == 1 ? $"\"{selected[0].Key}\"" : $"these {selected.Count} keys";
            if (MessageBox.Show($"Delete {what}? The text already filled in for every language will be deleted too.", "CLang Editor",
                                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;

            KeyGrid.CommitEdit(DataGridEditingUnit.Row, true);
            using (ViewModel.BeginGroup())
            {
                foreach (ClangRowViewModel row in selected)
                    ViewModel.RemoveKey(row);
            }
        }

        /// <summary>撤销、重做：由 <see cref="ClangEditorPane"/> 从 VS 的 Ctrl+Z、Ctrl+Y 和编辑菜单调过来。</summary>
        public void Undo() => RunUndoStep(ViewModel.Undo);

        public void Redo() => RunUndoStep(ViewModel.Redo);

        // 撤销会换掉表格里的行对象，选中的行按 Key 找回来。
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
        /// 把选中这一行的全部文案摊到一个窗口里改。按"行"而不是按"当前那一格"：表格是整行选中的，
        /// 当前格在哪儿用户看不见；而且点工具栏那一下焦点会离开表格，按格子走的话目标就丢了。
        /// </summary>
        void EditRow_Click(object sender, RoutedEventArgs e)
        {
            // 正在编辑的那一格先提交，免得对话框读到的是改之前的旧值。
            KeyGrid.CommitEdit(DataGridEditingUnit.Row, true);

            if (KeyGrid.SelectedItem is not ClangRowViewModel row)
            {
                ViewModel.StatusMessage = "Select a row in the grid first, then click \"Edit this row\"";
                return;
            }

            var dialog = new ClangEntryEditorDialog(
                row,
                ViewModel.Languages,
                key => ViewModel.Rows.Any(r => r != row && string.Equals(r.Key, key, StringComparison.Ordinal)));

            if (dialog.ShowModal() != true) return;

            // 对话框里已经实时校验过重名了，这里再挡一次纯属兜底：万一没改成，其余文案照样落地，
            // 不要因为一个 Key 把用户刚敲的一堆译文丢掉。整行的改动算一步撤销。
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
                MessageBox.Show($"The key could not be changed to \"{dialog.Key}\" (duplicate or empty); keeping the original \"{row.Key}\". Other changes were saved.",
                                "CLang Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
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
                0 => "No languages added",
                1 => "Added 1 language",
                _ => $"Added {added} languages",
            };
        }

        void RemoveLanguage_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.Tag is not ClangLanguageViewModel lang) return;

            if (MessageBox.Show(
                    $"Remove language \"{lang.Label}\" ({lang.Code})? This column disappears from the grid and no longer takes part in code generation, " +
                    "but the text already filled in on each row stays in the file -- adding it back with the same code will bring it back.",
                    "CLang Editor", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
                return;

            ViewModel.RemoveLanguage(lang);
        }

        void ExportCsv_Click(object sender, RoutedEventArgs e)
        {
            KeyGrid.CommitEdit(DataGridEditingUnit.Row, true);

            var dialog = new SaveFileDialog
            {
                Title = "Export as CSV",
                Filter = "CSV file (*.csv)|*.csv|All files (*.*)|*.*",
                DefaultExt = ".csv",
                FileName = string.IsNullOrEmpty(filePath) ? "clang.csv" : Path.GetFileNameWithoutExtension(filePath) + ".csv",
                OverwritePrompt = true,
            };

            if (ShowFileDialog(dialog) != true) return;

            try
            {
                ClangCsvIo.Export(ViewModel, dialog.FileName);
                ViewModel.StatusMessage = $"Exported to {Path.GetFileName(dialog.FileName)}";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Export failed: {ex.Message}", "CLang Editor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        void ImportCsv_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import from CSV",
                Filter = "CSV file (*.csv)|*.csv|All files (*.*)|*.*",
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
                ViewModel.StatusMessage = $"Import finished: {added} rows added, {updated} rows updated, {newLanguages} languages added";
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Import failed: {ex.Message}", "CLang Editor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 表格里直接改 Key 的检查（规则同"编辑这一行"的 RenameKey）：空或和别的行重名就取消这次编辑，弹框说明。
        /// Key 列只在提交时才写回数据，所以这里把输入框改回原来的 Key，提交的就是原值。弹框放到编辑结束之后再弹，
        /// 免得在 CellEditEnding 里弹框，焦点一转移输入框会再提交一次。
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
            string message = problem + " The change was cancelled.";
#pragma warning disable VSTHRD001, VSTHRD110 // 要的就是"排到编辑结束之后、低优先级"，不等结果
            Dispatcher.BeginInvoke(new Action(() =>
                MessageBox.Show(message, "CLang Editor", MessageBoxButton.OK, MessageBoxImage.Warning)), DispatcherPriority.Background);
#pragma warning restore VSTHRD001, VSTHRD110
        }

        void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            searchText = SearchBox.Text?.Trim() ?? "";

            // 有单元格正在编辑时改 Filter 会抛（集合视图不允许在编辑事务中改筛选），先提交掉。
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
        /// 按 <see cref="ClangEditorViewModel.Languages"/> 里启用的语言重建 DataGrid 的动态列，
        /// 固定列（Key/说明/中性值）不动。列用索引器绑定（<see cref="ClangRowViewModel.this[string]"/>），
        /// <c>Binding Path="[langCode]"</c> 是 WPF 绑定动态字典型属性的标准写法；显示/编辑外观和
        /// 中性值列共用同一套样式——所有文案都是可换行文本，没有例外。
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
