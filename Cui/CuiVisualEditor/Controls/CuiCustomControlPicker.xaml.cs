using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CradleToolkit.Res;

namespace CradleToolkit.Cui.CuiVisualEditor.Controls
{
    /// <summary>
    /// Type picker for Custom: lists the classes in the project that implement <c>CradleLoader.UI.ICuiCustomControl</c> (<see cref="CradleCustomControlCatalog"/>),
    /// with search; the selected full name is stored in <see cref="CuiElement.BackendType"/>. Works like <see cref="CuiResourcePicker"/>, without thumbnails.
    /// </summary>
    public partial class CuiCustomControlPicker : UserControl
    {
        public static readonly DependencyProperty SelectedTypeProperty = DependencyProperty.Register(
            nameof(SelectedType), typeof(string), typeof(CuiCustomControlPicker),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedTypeChanged));

        /// <summary>Path of the <c>.cui</c> being edited, used to find the project.</summary>
        public static readonly DependencyProperty SourceFilePathProperty = DependencyProperty.Register(
            nameof(SourceFilePath), typeof(string), typeof(CuiCustomControlPicker),
            new FrameworkPropertyMetadata(null, OnSourceFilePathChanged));

        public string SelectedType
        {
            get => (string)GetValue(SelectedTypeProperty);
            set => SetValue(SelectedTypeProperty, value);
        }

        public string SourceFilePath
        {
            get => (string)GetValue(SourceFilePathProperty);
            set => SetValue(SourceFilePathProperty, value);
        }

        /// <summary>Raised when the user picks or clears in the dropdown; not raised when a binding changes the value (same as <see cref="CuiResourcePicker.SelectedReferenceChanged"/>).</summary>
        public event EventHandler SelectedTypeChanged;

        private readonly ObservableCollection<TypeImplementation> _results = new ObservableCollection<TypeImplementation>();
        private CradleCustomControlCatalog _catalog;
        private bool _committing;

        public CuiCustomControlPicker()
        {
            InitializeComponent();
            ResultList.ItemsSource = _results;
            // The catalog is a static per-project cache: subscribe only while shown, so closed editors are not kept referenced by it.
            Loaded += (s, e) =>
            {
                Subscribe(true);
                UpdateDisplay();
            };
            Unloaded += (s, e) => Subscribe(false);
        }

        private void Subscribe(bool on)
        {
            if (_catalog == null)
                return;
            _catalog.Changed -= Catalog_Changed;
            if (on)
                _catalog.Changed += Catalog_Changed;
        }

        private static void OnSelectedTypeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var picker = (CuiCustomControlPicker)d;
            if (picker._committing)
                picker.SelectedTypeChanged?.Invoke(picker, EventArgs.Empty);
            else
                picker.UpdateDisplay();
        }

        private static void OnSourceFilePathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
            => ((CuiCustomControlPicker)d).RebindCatalog(e.NewValue as string);

        private void RebindCatalog(string cuiFilePath)
        {
            Subscribe(false);

            _catalog = string.IsNullOrEmpty(cuiFilePath) ? null : CradleCustomControlCatalog.ForCuiFile(cuiFilePath);

            Subscribe(IsLoaded);
            UpdateDisplay();
        }

        // The callback runs on a thread-pool thread; switch back to the UI thread to fetch the list again.
        private void Catalog_Changed(object sender, EventArgs e)
            => Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateDisplay();
                if (DropDown.IsOpen)
                    ApplyFilter();
            }));

        /// <summary>Collapsed display: the short name if it is in the list; otherwise (class renamed, deleted or hand-written) shown as is with ⚠, without clearing the value.</summary>
        private void UpdateDisplay()
        {
            string qualifiedName = SelectedType ?? "";
            ClearButton.Visibility = qualifiedName.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

            if (qualifiedName.Length == 0)
            {
                SelectedText.Text = "(none)";
                SelectedText.ToolTip = null;
                return;
            }

            if (_catalog != null && _catalog.TryGet(qualifiedName, out TypeImplementation type))
            {
                SelectedText.Text = type.DisplayName;
                SelectedText.ToolTip = type.QualifiedName;
                return;
            }

            SelectedText.Text = "⚠ " + qualifiedName;
            SelectedText.ToolTip = "This type was not found in the project (or the project could not be scanned yet). It may have been renamed, removed, or not implement CradleLoader.UI.ICuiCustomControl.";
        }

        private void OpenButton_Click(object sender, RoutedEventArgs e) => DropDown.IsOpen = !DropDown.IsOpen;

        private void DropDown_Opened(object sender, EventArgs e)
        {
            SearchBox.Text = "";
            ApplyFilter();
            SelectCurrentInList();
            // Focus() right after the Popup opens does not get focus; queue it at Input priority.
            Dispatcher.BeginInvoke(new Action(() => SearchBox.Focus()), DispatcherPriority.Input);
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

        private void ApplyFilter()
        {
            string[] terms = SplitTerms(SearchBox.Text);
            IReadOnlyList<TypeImplementation> all = _catalog?.Types ?? new List<TypeImplementation>();

            _results.Clear();
            foreach (TypeImplementation type in all)
            {
                if (Matches(type, terms))
                    _results.Add(type);
            }

            if (_results.Count > 0)
            {
                EmptyHint.Visibility = Visibility.Collapsed;
                if (ResultList.SelectedIndex < 0)
                    ResultList.SelectedIndex = 0;
                return;
            }

            EmptyHint.Visibility = Visibility.Visible;
            EmptyHint.Text = all.Count == 0
                ? "This project has no class implementing CradleLoader.UI.ICuiCustomControl yet. Write one (public, non-abstract, non-generic, with a public parameterless constructor) and it will show up here."
                : "No type matches the search.";
        }

        private static bool Matches(TypeImplementation type, string[] terms)
        {
            if (terms == null)
                return true;

            string haystack = (type.QualifiedName + " " + type.DisplayName).ToLowerInvariant();
            foreach (string term in terms)
            {
                if (haystack.IndexOf(term, StringComparison.Ordinal) < 0)
                    return false;
            }
            return true;
        }

        private static string[] SplitTerms(string search)
        {
            if (string.IsNullOrWhiteSpace(search))
                return null;
            return search.ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private void SelectCurrentInList()
        {
            string qualifiedName = SelectedType ?? "";
            for (int i = 0; i < _results.Count; i++)
            {
                if (string.Equals(_results[i].QualifiedName, qualifiedName, StringComparison.Ordinal))
                {
                    ResultList.SelectedIndex = i;
                    ResultList.ScrollIntoView(_results[i]);
                    return;
                }
            }
        }

        // Pick on PreviewMouseLeftButtonUp, not SelectionChanged: moving the highlight with the arrow keys also fires the latter, writing the value on every key press.
        private void ResultList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (ItemUnder(e.OriginalSource as DependencyObject) is TypeImplementation type)
            {
                Commit(type.QualifiedName);
                e.Handled = true;
            }
        }

        private static object ItemUnder(DependencyObject source)
        {
            while (source != null && !(source is ListBoxItem))
                source = System.Windows.Media.VisualTreeHelper.GetParent(source);
            return (source as ListBoxItem)?.DataContext;
        }

        private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Down:
                    MoveSelection(1);
                    e.Handled = true;
                    break;
                case Key.Up:
                    MoveSelection(-1);
                    e.Handled = true;
                    break;
                case Key.Enter:
                    CommitSelected();
                    e.Handled = true;
                    break;
                case Key.Escape:
                    DropDown.IsOpen = false;
                    e.Handled = true;
                    break;
            }
        }

        private void ResultList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                CommitSelected();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                DropDown.IsOpen = false;
                e.Handled = true;
            }
        }

        private void MoveSelection(int delta)
        {
            if (_results.Count == 0)
                return;

            int index = ResultList.SelectedIndex + delta;
            if (index < 0) index = 0;
            if (index >= _results.Count) index = _results.Count - 1;
            ResultList.SelectedIndex = index;
            ResultList.ScrollIntoView(_results[index]);
        }

        private void CommitSelected()
        {
            if (ResultList.SelectedItem is TypeImplementation type)
                Commit(type.QualifiedName);
        }

        private void ClearButton_Click(object sender, RoutedEventArgs e) => Commit("");

        private void Commit(string qualifiedName)
        {
            DropDown.IsOpen = false;

            if (string.Equals(SelectedType ?? "", qualifiedName, StringComparison.Ordinal))
                return;

            _committing = true;
            try
            {
                SetCurrentValue(SelectedTypeProperty, qualifiedName);
                UpdateDisplay();
            }
            finally
            {
                _committing = false;
            }
        }
    }
}
