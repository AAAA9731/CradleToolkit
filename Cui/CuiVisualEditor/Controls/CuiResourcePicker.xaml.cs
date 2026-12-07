using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace CradleToolkit.Cui.CuiVisualEditor.Controls
{
    /// <summary>
    /// Resource picker for Image: lists the image resource fields in the project (<see cref="CradleResourceCatalog"/>); the selected reference is stored in <see cref="CuiElement.ImageResource"/>.
    /// Uses a button with a Popup (search box, list) instead of a <c>ComboBox</c>: it needs search, a thumbnail and mount path per item, and arrow keys, Enter and Esc.
    /// </summary>
    public partial class CuiResourcePicker : UserControl
    {
        public static readonly DependencyProperty SelectedReferenceProperty = DependencyProperty.Register(
            nameof(SelectedReference), typeof(string), typeof(CuiResourcePicker),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnSelectedReferenceChanged));

        /// <summary>Path of the <c>.cui</c> being edited, used to find the project.</summary>
        public static readonly DependencyProperty SourceFilePathProperty = DependencyProperty.Register(
            nameof(SourceFilePath), typeof(string), typeof(CuiResourcePicker),
            new FrameworkPropertyMetadata(null, OnSourceFilePathChanged));

        public string SelectedReference
        {
            get => (string)GetValue(SelectedReferenceProperty);
            set => SetValue(SelectedReferenceProperty, value);
        }

        public string SourceFilePath
        {
            get => (string)GetValue(SourceFilePathProperty);
            set => SetValue(SourceFilePathProperty, value);
        }

        /// <summary>Raised when the user picks or clears in the dropdown (<see cref="Commit"/>); not raised when a binding changes <see cref="SelectedReference"/> (selecting another element).</summary>
        public event EventHandler SelectedReferenceChanged;

        private readonly ObservableCollection<CradleImageResource> _results = new ObservableCollection<CradleImageResource>();
        private CradleResourceCatalog _catalog;
        private bool _committing;

        public CuiResourcePicker()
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

        private static void OnSelectedReferenceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var picker = (CuiResourcePicker)d;
            if (picker._committing)
                picker.SelectedReferenceChanged?.Invoke(picker, EventArgs.Empty);
            else
                picker.UpdateDisplay();
        }

        private static void OnSourceFilePathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
            => ((CuiResourcePicker)d).RebindCatalog(e.NewValue as string);

        private void RebindCatalog(string cuiFilePath)
        {
            Subscribe(false);

            _catalog = string.IsNullOrEmpty(cuiFilePath) ? null : CradleResourceCatalog.ForCuiFile(cuiFilePath);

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

        /// <summary>Collapsed display: the thumbnail and short name if it is in the list; otherwise (field renamed or deleted) shown as is with ⚠, without clearing the value.</summary>
        private void UpdateDisplay()
        {
            string reference = SelectedReference ?? "";
            ClearButton.Visibility = reference.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

            if (reference.Length == 0)
            {
                SelectedText.Text = "(none)";
                SelectedText.ToolTip = null;
                SelectedThumbBorder.Visibility = Visibility.Collapsed;
                SelectedThumb.Source = null;
                return;
            }

            if (_catalog != null && _catalog.TryGet(reference, out CradleImageResource resource))
            {
                SelectedText.Text = resource.DisplayName;
                SelectedText.ToolTip = resource.Reference + "\n" + resource.Detail;
                SelectedThumb.Source = resource.Thumbnail;
                SelectedThumbBorder.Visibility = resource.Thumbnail == null ? Visibility.Collapsed : Visibility.Visible;
                return;
            }

            SelectedText.Text = "⚠ " + reference;
            SelectedText.ToolTip = "This resource field was not found in the project. It may have been renamed or removed.";
            SelectedThumbBorder.Visibility = Visibility.Collapsed;
            SelectedThumb.Source = null;
        }

        private void OpenButton_Click(object sender, RoutedEventArgs e) => DropDown.IsOpen = !DropDown.IsOpen;

        private void DropDown_Opened(object sender, EventArgs e)
        {
            SearchBox.Text = "";
            ApplyFilter();
            SelectCurrentInList();
            // Focus() right after the Popup opens does not get focus; queue it at Input priority so typing in the search box works right after opening.
            Dispatcher.BeginInvoke(new Action(() => SearchBox.Focus()), DispatcherPriority.Input);
        }

        private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

        private void ApplyFilter()
        {
            string[] terms = SplitTerms(SearchBox.Text);
            IReadOnlyList<CradleImageResource> all = _catalog?.Images ?? new List<CradleImageResource>();

            _results.Clear();
            foreach (CradleImageResource resource in all)
            {
                if (resource.Matches(terms))
                    _results.Add(resource);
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
                ? "This project has no MImage resource fields. Add [CLResource(\"file\")] MImage fields to a class tagged with [CLResourceFolder(\"folder\")]."
                : "No resource matches the search.";
        }

        private static string[] SplitTerms(string search)
        {
            if (string.IsNullOrWhiteSpace(search))
                return null;
            return search.ToLowerInvariant().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private void SelectCurrentInList()
        {
            string reference = SelectedReference ?? "";
            for (int i = 0; i < _results.Count; i++)
            {
                if (string.Equals(_results[i].Reference, reference, StringComparison.Ordinal))
                {
                    ResultList.SelectedIndex = i;
                    ResultList.ScrollIntoView(_results[i]);
                    return;
                }
            }
        }

        // Pick on PreviewMouseLeftButtonUp, not SelectionChanged: moving the highlight with the arrow keys also fires the latter, writing the value and recording an undo step on every key press.
        private void ResultList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (ItemUnder(e.OriginalSource as DependencyObject) is CradleImageResource resource)
            {
                Commit(resource.Reference);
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
            if (ResultList.SelectedItem is CradleImageResource resource)
                Commit(resource.Reference);
        }

        private void ClearButton_Click(object sender, RoutedEventArgs e) => Commit("");

        private void Commit(string reference)
        {
            DropDown.IsOpen = false;

            // Picked the current one: no write, no undo step.
            if (string.Equals(SelectedReference ?? "", reference, StringComparison.Ordinal))
                return;

            _committing = true;
            try
            {
                SetCurrentValue(SelectedReferenceProperty, reference);
                UpdateDisplay();
            }
            finally
            {
                _committing = false;
            }
        }
    }
}
