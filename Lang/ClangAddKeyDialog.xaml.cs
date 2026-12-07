using System;
using System.Windows;
using Microsoft.VisualStudio.PlatformUI;
using CradleToolkit.Localization;

namespace CradleToolkit.Lang
{
    /// <summary>
    /// "Add Key" dialog: declares the Key, description and neutral value in one go, replacing the old makeshift of borrowing a long text box as the input,
    /// which allowed only a Key. Duplicate/blank Key checks run while typing: if the error appeared only on clicking "Add",
    /// the user would have filled all three boxes before finding the Key clashes and having to start over.
    /// </summary>
    public partial class ClangAddKeyDialog : DialogWindow
    {
        readonly Func<string, bool> keyExists;

        /// <param name="keyExists">Whether a Key already exists in the current document, for live validation.</param>
        public ClangAddKeyDialog(Func<string, bool> keyExists)
        {
            this.keyExists = keyExists;
            InitializeComponent();
            Loaded += (s, e) => KeyBox.Focus();
        }

        public string Key { get; private set; } = "";

        public string Comment { get; private set; }

        public string NeutralValue { get; private set; } = "";

        void KeyBox_TextChanged(object sender, RoutedEventArgs e)
        {
            string key = KeyBox.Text?.Trim() ?? "";

            string error = null;
            if (key.Length > 0 && keyExists != null && keyExists(key))
            {
                error = string.Format(Strings.Lang_IsAlreadyInThisFilePick, key);
            }

            KeyError.Text = error ?? "";
            KeyError.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
            OkButton.IsEnabled = key.Length > 0 && error == null;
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
