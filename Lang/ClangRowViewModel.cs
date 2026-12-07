using System;
using System.Collections.Generic;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CradleToolkit.Lang
{
    /// <summary>
    /// A row in the table = one Key. Language column values go through the indexer, matching the DataGrid dynamic columns' <c>Binding="[langCode]"</c>.
    /// <para>
    /// All text fields are "plain text that may contain line breaks", with no short/long types: break lines directly in the cell, and saving
    /// always uses CDATA, so users never declare whether an entry is long or short.
    /// </para>
    /// </summary>
    public partial class ClangRowViewModel : ObservableObject
    {
        [ObservableProperty] private string key = "";
        [ObservableProperty] private string comment;

        /// <summary>Neutral value: fallback text when no enabled language matches, equivalent to the single Value of the old format.</summary>
        [ObservableProperty] private string neutralValue = "";

        readonly Dictionary<string, string> languageValues = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Gets/sets text by language code, for the dynamically generated language columns (<c>DataGridTextColumn.Binding = new
        /// Binding("[langCode]")</c>). Languages never written read as an empty string, not null, so the DataGrid side need not
        /// null-check everywhere.
        /// </summary>
        public string this[string langCode]
        {
            get => !string.IsNullOrEmpty(langCode) && languageValues.TryGetValue(langCode, out string v) ? v : "";
            set
            {
                if (string.IsNullOrEmpty(langCode) || this[langCode] == (value ?? "")) return;

                // Notify before writing (the name is [language code]) so the undo point records the previous content and typing in the same cell merges.
                OnPropertyChanging($"[{langCode}]");
                languageValues[langCode] = value ?? "";
                OnPropertyChanged(Binding.IndexerName);
            }
        }

        /// <summary>Read-only view for saving and CSV export.</summary>
        public IReadOnlyDictionary<string, string> LanguageValues => languageValues;

        /// <summary>Replaces all language values at once (when loading the file or importing CSV), raising one indexer change notification.</summary>
        public void ReplaceLanguageValues(IEnumerable<KeyValuePair<string, string>> values)
        {
            languageValues.Clear();
            if (values != null)
            {
                foreach (KeyValuePair<string, string> kv in values)
                {
                    languageValues[kv.Key] = kv.Value ?? "";
                }
            }

            OnPropertyChanged(Binding.IndexerName);
        }

        /// <summary>For the search box: matches when the text appears (case-insensitive) in the Key, description, neutral value or any language's text.</summary>
        public bool Matches(string text)
        {
            if (string.IsNullOrEmpty(text)) return true;

            if (Contains(Key, text) || Contains(Comment, text) || Contains(NeutralValue, text)) return true;

            foreach (string value in languageValues.Values)
            {
                if (Contains(value, text)) return true;
            }

            return false;
        }

        static bool Contains(string haystack, string needle) =>
            !string.IsNullOrEmpty(haystack) && haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}
