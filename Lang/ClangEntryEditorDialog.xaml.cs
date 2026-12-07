using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.PlatformUI;

namespace CradleToolkit.Lang
{
    /// <summary>
    /// "Edit row" dialog: spreads all text of the selected Key (Key/description/neutral value + each enabled language) into
    /// one window for editing.
    /// <para>
    /// Why the "whole row" instead of the "current cell": the table selects whole rows and the user cannot see which cell has the cursor; going by cell,
    /// clicking the button would also lose the target as focus leaves the table. Going by row matches the selection the user sees, and also removes
    /// the hassle of moving between several languages for one Key.
    /// </para>
    /// </summary>
    public partial class ClangEntryEditorDialog : DialogWindow
    {
        /// <summary>One editable box per language; <see cref="Value"/> is written back by the TextBox's two-way binding.</summary>
        public sealed class LanguageField
        {
            internal LanguageField(string code, string label, string value)
            {
                Code = code;
                Label = label;
                Value = value;
            }

            public string Code { get; }
            public string Label { get; }
            public string Value { get; set; }
        }

        readonly Func<string, bool> keyTakenByOthers;
        readonly ObservableCollection<LanguageField> fields = new();

        /// <param name="row">Row to edit; only its initial values are read, and the caller writes changes back after the dialog is confirmed.</param>
        /// <param name="languages">All languages in the current document (disabled ones are filtered out; only enabled ones are listed).</param>
        /// <param name="keyTakenByOthers">Whether this Key is already taken by "another row", for live duplicate validation.</param>
        public ClangEntryEditorDialog(
            ClangRowViewModel row,
            IEnumerable<ClangLanguageViewModel> languages,
            Func<string, bool> keyTakenByOthers)
        {
            this.keyTakenByOthers = keyTakenByOthers;
            InitializeComponent();

            TitleText.Text = string.IsNullOrEmpty(row.Key) ? "Edit this row" : row.Key;
            KeyBox.Text = row.Key ?? "";
            CommentBox.Text = row.Comment ?? "";
            NeutralBox.Text = row.NeutralValue ?? "";

            List<ClangLanguageViewModel> all = languages?.Where(l => !string.IsNullOrEmpty(l.Code)).ToList() ?? new();
            foreach (ClangLanguageViewModel lang in all.Where(l => l.Enabled))
            {
                fields.Add(new LanguageField(lang.Code, lang.Label, row[lang.Code]));
            }
            LanguageList.ItemsSource = fields;

            int disabled = all.Count(l => !l.Enabled);
            if (disabled > 0)
            {
                DisabledHint.Text = $"There are {disabled} more languages currently disabled and not listed here -- re-enable them on the language bar to make them appear.";
                DisabledHint.Visibility = Visibility.Visible;
            }

            Loaded += (s, e) =>
            {
                NeutralBox.Focus();
                NeutralBox.CaretIndex = NeutralBox.Text.Length;
            };
        }

        public string Key { get; private set; } = "";

        public string Comment { get; private set; }

        public string NeutralValue { get; private set; } = "";

        /// <summary>New text for each language after confirming, looked up by language code.</summary>
        public IReadOnlyList<LanguageField> LanguageValues => fields;

        void KeyBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            string key = KeyBox.Text?.Trim() ?? "";

            string error = null;
            if (key.Length == 0)
            {
                error = "Key cannot be empty.";
            }
            else if (keyTakenByOthers != null && keyTakenByOthers(key))
            {
                error = $"\"{key}\" is already the key of another row; pick another name.";
            }

            KeyError.Text = error ?? "";
            KeyError.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
            OkButton.IsEnabled = error == null;
        }

        void Ok_Click(object sender, RoutedEventArgs e)
        {
            Key = KeyBox.Text?.Trim() ?? "";
            Comment = string.IsNullOrWhiteSpace(CommentBox.Text) ? null : CommentBox.Text.Trim();
            NeutralValue = NeutralBox.Text ?? "";
            DialogResult = true;
        }
    }
}
