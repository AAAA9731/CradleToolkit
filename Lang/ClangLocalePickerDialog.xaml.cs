using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using Microsoft.VisualStudio.PlatformUI;
using CradleToolkit.Localization;

namespace CradleToolkit.Lang
{
    /// <summary>
    /// "Add language" dialog: the game's built-in languages are listed to click (multi-select), with codes from
    /// <see cref="ClangLocaleCatalog"/>, so users need not remember whether <c>zh-tc</c> is tc or tw;
    /// a manual code entry is kept as a fallback for third-party language packs.
    /// </summary>
    public partial class ClangLocalePickerDialog : DialogWindow
    {
        /// <summary>A row in the list. The ToggleButton binds to this object directly; display details like Visibility are precomputed, saving a pile of converters.</summary>
        public sealed class LocaleOption
        {
            // The parameter type is an internal catalog entry, so the constructor can only be internal (the class itself stays public
            // so XAML bindings can read public properties by reflection).
            internal LocaleOption(ClangLocaleInfo info, bool alreadyAdded)
            {
                Code = info.Code;
                Badge = info.Badge;
                DisplayName = info.DisplayName;
                Note = alreadyAdded ? null : info.Note;
                AlreadyAdded = alreadyAdded;
            }

            public string Code { get; }
            public string Badge { get; }
            public string DisplayName { get; }
            public string Note { get; }
            public bool AlreadyAdded { get; }

            /// <summary>Languages already in the document cannot be picked again.</summary>
            public bool IsSelectable => !AlreadyAdded;

            public bool IsSelected { get; set; }

            public Visibility NoteVisibility => string.IsNullOrEmpty(Note) ? Visibility.Collapsed : Visibility.Visible;

            public Visibility AddedTagVisibility => AlreadyAdded ? Visibility.Visible : Visibility.Collapsed;
        }

        readonly ObservableCollection<LocaleOption> options = new();
        readonly Func<string, bool> languageExists;
        readonly bool singleSelect;

        /// <param name="languageExists">Whether a language code already exists in the current document.</param>
        /// <param name="title">Title bar and page title; null for the default "Add language".</param>
        /// <param name="description">The description line under the title; null for the default sentence.</param>
        /// <param name="singleSelect">
        /// Only one can be selected. Used by questions like "which language is this batch of text written in" for Quick localize, where picking two languages makes no sense.
        /// </param>
        /// <param name="okText">Confirm button text; null for the default Add.</param>
        public ClangLocalePickerDialog(
            Func<string, bool> languageExists,
            string title = null,
            string description = null,
            bool singleSelect = false,
            string okText = null)
        {
            this.languageExists = languageExists;
            this.singleSelect = singleSelect;
            InitializeComponent();

            if (!string.IsNullOrEmpty(title))
            {
                Title = title;
                TitleText.Text = title;
            }

            if (!string.IsNullOrEmpty(description))
                DescriptionText.Text = description;

            if (!string.IsNullOrEmpty(okText))
                OkButton.Content = okText;

            foreach (ClangLocaleInfo info in ClangLocaleCatalog.BuiltIn)
                options.Add(new LocaleOption(info, languageExists?.Invoke(info.Code) == true));

            LocaleList.ItemsSource = options;
        }

        /// <summary>Languages the user selected/typed this time, in list order, with the custom one last.</summary>
        public IReadOnlyList<(string Code, string DisplayName)> SelectedLocales { get; private set; } =
            Array.Empty<(string, string)>();

        void LocaleCard_Click(object sender, RoutedEventArgs e)
        {
            // In single-select mode exclusivity is kept by code instead of a RadioButton template: there is only one list template,
            // so both modes look and feel exactly the same.
            if (singleSelect && sender is System.Windows.Controls.Primitives.ToggleButton clicked
                && clicked.IsChecked == true && clicked.DataContext is LocaleOption picked)
            {
                foreach (LocaleOption option in options)
                {
                    if (!ReferenceEquals(option, picked))
                        option.IsSelected = false;
                }

                LocaleList.Items.Refresh();
            }

            RefreshState();
        }

        void CustomCode_TextChanged(object sender, RoutedEventArgs e) => RefreshState();

        void RefreshState()
        {
            string custom = CustomCodeBox.Text?.Trim() ?? "";

            string error = null;
            if (custom.Length > 0)
            {
                if (languageExists?.Invoke(custom) == true)
                    error = string.Format(Strings.Lang_LanguageCodeIsAlreadyInThis, custom);
                else if (options.Any(o => !o.AlreadyAdded && o.IsSelected && string.Equals(o.Code, custom, StringComparison.OrdinalIgnoreCase)))
                    error = string.Format(Strings.Lang_LanguageCodeIsAlreadySelectedAbove, custom);
            }

            ErrorText.Text = error ?? "";
            ErrorText.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
            OkButton.IsEnabled = error == null && (custom.Length > 0 || options.Any(o => o.IsSelected));
        }

        void Ok_Click(object sender, RoutedEventArgs e)
        {
            var picked = options.Where(o => o.IsSelected && !o.AlreadyAdded)
                                .Select(o => (o.Code, o.DisplayName))
                                .ToList();

            // In single-select mode the typed code wins: when the author both clicked a card and typed, the later typing is what they want.
            if (singleSelect && !string.IsNullOrEmpty(CustomCodeBox.Text?.Trim()))
                picked.Clear();

            string custom = CustomCodeBox.Text?.Trim() ?? "";
            if (custom.Length > 0)
            {
                string name = CustomNameBox.Text?.Trim();
                if (string.IsNullOrEmpty(name))
                    name = ClangLocaleCatalog.DisplayNameFor(custom) ?? custom;

                picked.Add((custom, name));
            }

            SelectedLocales = picked;
            DialogResult = true;
        }
    }
}
