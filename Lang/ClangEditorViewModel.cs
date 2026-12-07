using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CradleToolkit.Localization;

namespace CradleToolkit.Lang
{
    /// <summary>A language a .clang supports: code + display name + enabled switch (whether it has a column in the table and takes part in generation).</summary>
    public partial class ClangLanguageViewModel : ObservableObject
    {
        [ObservableProperty][NotifyPropertyChangedFor(nameof(Label))] private string code = "";
        [ObservableProperty][NotifyPropertyChangedFor(nameof(Label))] private string displayName = "";
        [ObservableProperty] private bool enabled = true;

        /// <summary>Number of Keys with no text in this language, refreshed by <see cref="ClangEditorViewModel.RefreshLanguageStats"/>, shown as a small badge on the language bar.</summary>
        [ObservableProperty][NotifyPropertyChangedFor(nameof(HasMissing))] private int missingCount;

        /// <summary>Name shown on the language bar: falls back to the code when no display name is set, so no chip is blank.</summary>
        public string Label => string.IsNullOrWhiteSpace(DisplayName) ? Code : DisplayName;

        public bool HasMissing => MissingCount > 0;
    }

    /// <summary>Data model of the .clang table editor: one .clang file is one table, rows = Keys, language columns appear dynamically per <see cref="Languages"/>.</summary>
    public partial class ClangEditorViewModel : ObservableObject
    {
        [ObservableProperty] private bool isDirty;

        /// <summary>The hint on the right of the status bar ("Saved and generated code" and the like); display only, not saved.</summary>
        [ObservableProperty] private string statusMessage = "";

        /// <summary>True when the file could not be read on first open: the table and toolbar collapse, nothing is saved, and <see cref="StatusMessage"/> holds the reason.</summary>
        [ObservableProperty][NotifyPropertyChangedFor(nameof(CanEdit))] private bool isReadOnly;

        /// <summary>Whether editing is allowed (not read-only).</summary>
        public bool CanEdit => !IsReadOnly;

        /// <summary>Suspends stats and the dirty marker during loading/bulk import, to avoid recomputing row by row and counting "just opened" as modified.</summary>
        bool suspendTracking;

        // ---------- Undo ----------
        // Like .cct, uses snapshots of the whole document (stored as .clang text): one is pushed before each change, and undo/redo parse the whole thing back.
        // Consecutive changes to the same cell within one second (typing) merge into one step; see BeginEdit.
        const int UndoLimit = 200;
        static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(1);

        readonly List<string> undo = new();
        readonly List<string> redo = new();

        // The edit target last pushed (or merged): row plus column name. Cleared after a new step, undo or redo, so the next change does not merge with it.
        object? lastEditTarget;
        DateTime lastEditTime;

        // Changes between BeginGroup and its release merge into the undo point pushed at the start.
        bool grouping;

        public ClangEditorViewModel()
        {
            Rows.CollectionChanged += Rows_CollectionChanged;
            Languages.CollectionChanged += Languages_CollectionChanged;
        }

        public ObservableCollection<ClangRowViewModel> Rows { get; } = new();

        public ObservableCollection<ClangLanguageViewModel> Languages { get; } = new();

        /// <summary>For the status bar and empty-state hints.</summary>
        public int RowCount => Rows.Count;

        public bool IsEmpty => Rows.Count == 0;

        public int EnabledLanguageCount => Languages.Count(l => l.Enabled && !string.IsNullOrEmpty(l.Code));

        /// <summary>Whether undo/redo is possible (not when read-only).</summary>
        public bool CanUndo => undo.Count > 0 && !IsReadOnly;

        public bool CanRedo => redo.Count > 0 && !IsReadOnly;

        /// <summary>
        /// Reads the file into the table. When <paramref name="isReload"/> is false (first open) and the file cannot be read, switches to read-only with the reason
        /// and shows no empty table (saving an empty table would overwrite the original); when true (reload after an external change), rethrows the exception as is,
        /// leaving the table untouched; the pane shows a prompt and keeps the editor's version.
        /// </summary>
        public void LoadFromFile(string path, bool isReload)
        {
            ClangDocument doc;
            string? readError = null;
            try
            {
                doc = ClangDocument.Load(path);
            }
            catch (Exception ex) when (!isReload)
            {
                doc = new ClangDocument();
                readError = ex.Message;
            }

            Populate(doc);
            IsReadOnly = readError != null;
            StatusMessage = readError ?? "";
            IsDirty = false;

            undo.Clear();
            redo.Clear();
            lastEditTarget = null;
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
        }

        /// <summary>Swaps a whole document into the table (shared by reading the file, undo and redo). Pushes no undo point and does not mark modified.</summary>
        void Populate(ClangDocument doc)
        {
            suspendTracking = true;
            try
            {
                Rows.Clear();
                Languages.Clear();

                foreach (ClangLanguage lang in doc.Languages)
                {
                    Languages.Add(new ClangLanguageViewModel { Code = lang.Code, DisplayName = lang.DisplayName, Enabled = lang.Enabled });
                }

                foreach (ClangEntry e in doc.Entries)
                {
                    if (string.IsNullOrEmpty(e.Key)) continue;
                    var row = new ClangRowViewModel { Key = e.Key, Comment = e.Comment, NeutralValue = e.NeutralValue ?? "" };
                    row.ReplaceLanguageValues(e.Values);
                    Rows.Add(row);
                }
            }
            finally
            {
                suspendTracking = false;
            }

            RefreshCounts();
        }

        public void SaveToFile(string path)
        {
            BuildDocument(strict: true).Save(path);

            IsDirty = false;
        }

        /// <summary>
        /// Converts the table to the document model. When <paramref name="strict"/> is true (saving), a row without a Key fails the whole save and the file stays as is.
        /// When false (undo points), records it as is and blocks it at save time.
        /// </summary>
        ClangDocument BuildDocument(bool strict)
        {
            var doc = new ClangDocument();

            foreach (ClangLanguageViewModel lang in Languages)
            {
                if (string.IsNullOrWhiteSpace(lang.Code)) continue;
                doc.Languages.Add(new ClangLanguage { Code = lang.Code, DisplayName = lang.DisplayName, Enabled = lang.Enabled });
            }

            for (int i = 0; i < Rows.Count; i++)
            {
                ClangRowViewModel row = Rows[i];

                // A row without a Key must not be dropped silently (all its text would be lost): fail the whole save, keep the file as is, and let the user add the Key or delete the row.
                if (strict && string.IsNullOrWhiteSpace(row.Key))
                    throw new InvalidOperationException(string.Format(Strings.Lang_RowHasNoKeyFillIn, i + 1));

                var entry = new ClangEntry(row.Key, row.NeutralValue, row.Comment);
                foreach (var kv in row.LanguageValues)
                {
                    entry.Values[kv.Key] = kv.Value;
                }
                doc.Entries.Add(entry);
            }

            return doc;
        }

        /// <summary>Adds a Key (optionally with a description and neutral value, all filled in at once in the "Add Key" dialog).</summary>
        public ClangRowViewModel AddKey(string key, string comment = null, string neutralValue = null)
        {
            if (string.IsNullOrWhiteSpace(key) || ContainsKey(key)) return null;

            var row = new ClangRowViewModel
            {
                Key = key,
                Comment = string.IsNullOrWhiteSpace(comment) ? null : comment,
                NeutralValue = neutralValue ?? "",
            };
            BeginEdit();
            Rows.Add(row);
            IsDirty = true;
            return row;
        }

        public bool ContainsKey(string key) => Rows.Any(r => string.Equals(r.Key, key, StringComparison.Ordinal));

        public void RemoveKey(ClangRowViewModel row)
        {
            if (!Rows.Contains(row)) return;
            BeginEdit();
            Rows.Remove(row);
            IsDirty = true;
        }

        /// <summary>Checks whether <paramref name="newKey"/> can be this row's Key: not empty and not a duplicate of another row. Returns null when usable, otherwise the reason (English, shown to the user directly).</summary>
        public string? KeyProblem(ClangRowViewModel row, string newKey)
        {
            if (string.IsNullOrWhiteSpace(newKey)) return Strings.Lang_KeyCannotBeEmpty;
            if (Rows.Any(r => r != row && r.Key == newKey)) return string.Format(Strings.Lang_IsAlreadyTheKeyOfAnother, newKey);
            return null;
        }

        public bool RenameKey(ClangRowViewModel row, string newKey)
        {
            if (KeyProblem(row, newKey) != null) return false;
            row.Key = newKey;
            IsDirty = true;
            return true;
        }

        /// <summary>Adds a language (duplicate codes removed, case-insensitive); new languages are enabled by default.</summary>
        public bool AddLanguage(string code, string displayName)
        {
            code = code?.Trim();
            if (string.IsNullOrEmpty(code) || ContainsLanguage(code))
                return false;

            BeginEdit();
            Languages.Add(new ClangLanguageViewModel
            {
                Code = code,
                DisplayName = string.IsNullOrWhiteSpace(displayName) ? code : displayName,
                Enabled = true,
            });
            IsDirty = true;
            return true;
        }

        public bool ContainsLanguage(string code) =>
            !string.IsNullOrEmpty(code) && Languages.Any(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Removes a language: only takes it off the language list (its column disappears from the table and it no longer takes part in generation); text already written
        /// for each row stays in <see cref="ClangRowViewModel.LanguageValues"/>, so a language removed by accident
        /// comes back by adding the same code again with <see cref="AddLanguage"/>.
        /// </summary>
        public void RemoveLanguage(ClangLanguageViewModel language)
        {
            if (!Languages.Contains(language)) return;
            BeginEdit();
            Languages.Remove(language);
            IsDirty = true;
        }

        /// <summary>For bulk changes such as CSV import: stats are not recomputed per row in between, but refreshed once at the end.</summary>
        public void BeginBatch() => suspendTracking = true;

        public void EndBatch()
        {
            suspendTracking = false;
            RefreshCounts();
        }

        /// <summary>Recomputes "how many entries each language is still missing" from the row text; the language bar badges read this.</summary>
        public void RefreshLanguageStats()
        {
            foreach (ClangLanguageViewModel lang in Languages)
            {
                if (string.IsNullOrEmpty(lang.Code))
                {
                    lang.MissingCount = 0;
                    continue;
                }

                lang.MissingCount = Rows.Count(r => string.IsNullOrWhiteSpace(r[lang.Code]));
            }
        }

        void RefreshCounts()
        {
            RefreshLanguageStats();
            OnPropertyChanged(nameof(RowCount));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(EnabledLanguageCount));
        }

        // ---------- Undo ----------

        /// <summary>
        /// Called before a change: records the whole document before the change as an undo point and clears the redo stack. <paramref name="target"/> is what is being changed (row plus column name):
        /// consecutive changes to the same target within one second (typing) merge into the previous undo point instead of pushing a new one.
        /// </summary>
        internal void BeginEdit(object? target = null)
        {
            if (suspendTracking || grouping) return;

            DateTime now = DateTime.UtcNow;
            bool merge = target != null && target.Equals(lastEditTarget) && now - lastEditTime < MergeWindow;
            lastEditTime = now;
            if (merge) return;

            undo.Add(BuildDocument(strict: false).ToXmlString());
            if (undo.Count > UndoLimit) undo.RemoveAt(0);
            redo.Clear();
            lastEditTarget = target;
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
        }

        /// <summary>For an operation that changes several places (whole-row edit, multi-select delete, multi-select add language): pushes one undo point at the start, and changes before release merge into it.</summary>
        internal IDisposable BeginGroup()
        {
            BeginEdit();
            grouping = true;
            return new UndoGroup(this);
        }

        void EndGroup()
        {
            grouping = false;
            lastEditTarget = null;

            // If nothing changed in the group (e.g. the imported CSV was empty), drop the empty undo point so Ctrl+Z is not wasted.
            if (undo.Count > 0 && undo[undo.Count - 1] == BuildDocument(strict: false).ToXmlString())
                undo.RemoveAt(undo.Count - 1);
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
        }

        public void Undo() => Restore(undo, redo);

        public void Redo() => Restore(redo, undo);

        // Record the current state on the other stack and swap the popped one back into the table.
        void Restore(List<string> from, List<string> to)
        {
            if (from.Count == 0 || IsReadOnly) return;

            string current = BuildDocument(strict: false).ToXmlString();
            string target = from[from.Count - 1];
            from.RemoveAt(from.Count - 1);
            to.Add(current);

            Populate(ClangDocument.Parse(target));
            lastEditTarget = null;
            IsDirty = true;
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
        }

        private sealed class UndoGroup : IDisposable
        {
            private readonly ClangEditorViewModel owner;

            public UndoGroup(ClangEditorViewModel owner) => this.owner = owner;

            public void Dispose() => owner.EndGroup();
        }

        void Row_PropertyChanging(object sender, PropertyChangingEventArgs e)
        {
            // Record an undo point before the change; the cell's name is [language code], and only consecutive changes to the same cell within one second merge.
            BeginEdit((sender, e.PropertyName));
        }

        void Rows_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
            {
                foreach (ClangRowViewModel row in e.OldItems)
                {
                    row.PropertyChanged -= Row_PropertyChanged;
                    row.PropertyChanging -= Row_PropertyChanging;
                }
            }

            if (e.NewItems != null)
            {
                foreach (ClangRowViewModel row in e.NewItems)
                {
                    row.PropertyChanged += Row_PropertyChanged;
                    row.PropertyChanging += Row_PropertyChanging;
                }
            }

            if (suspendTracking) return;
            RefreshCounts();
        }

        // Editing a cell directly in the table counts as a change: without this, Ctrl+S after editing text would be treated by VS as "not dirty, nothing to save".
        void Row_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (suspendTracking) return;
            IsDirty = true;
            RefreshLanguageStats();
        }

        void Languages_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
            {
                foreach (ClangLanguageViewModel lang in e.OldItems)
                {
                    lang.PropertyChanged -= Language_PropertyChanged;
                    lang.PropertyChanging -= Language_PropertyChanging;
                }
            }

            if (e.NewItems != null)
            {
                foreach (ClangLanguageViewModel lang in e.NewItems)
                {
                    lang.PropertyChanged += Language_PropertyChanged;
                    lang.PropertyChanging += Language_PropertyChanging;
                }
            }

            if (suspendTracking) return;
            RefreshCounts();
        }

        void Language_PropertyChanging(object sender, PropertyChangingEventArgs e)
        {
            // Same as Language_PropertyChanged: the stats badge is derived and does not count as an undo point.
            if (e.PropertyName == nameof(ClangLanguageViewModel.MissingCount)) return;

            BeginEdit((sender, e.PropertyName));
        }

        void Language_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            // MissingCount is derived by us; do not let it mark the document modified.
            if (suspendTracking
                || e.PropertyName == nameof(ClangLanguageViewModel.MissingCount)
                || e.PropertyName == nameof(ClangLanguageViewModel.HasMissing)
                || e.PropertyName == nameof(ClangLanguageViewModel.Label))
                return;

            IsDirty = true;
            OnPropertyChanged(nameof(EnabledLanguageCount));
        }
    }
}
