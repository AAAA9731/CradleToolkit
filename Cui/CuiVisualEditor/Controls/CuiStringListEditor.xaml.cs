using CradleToolkit.Cui.Wire;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CradleToolkit.Localization;

namespace CradleToolkit.Cui.CuiVisualEditor.Controls
{
    /// <summary>
    /// One row: Primary (the value in single-column mode, the Key when paired) and Secondary (the Desc when paired). Changes call <see cref="_onChanged"/> directly;
    /// PropertyChanged is not subscribed: the Reset sent by ObservableCollection.Clear() has no OldItems, so it could not be unsubscribed.
    /// </summary>
    public partial class CuiStringListRow : ObservableObject
    {
        private readonly Action _onChanged;

        [ObservableProperty]
        private string _primary = "";

        [ObservableProperty]
        private string _secondary = "";

        public CuiStringListRow(Action onChanged)
        {
            _onChanged = onChanged;
        }

        partial void OnPrimaryChanged(string value) => _onChanged?.Invoke();

        partial void OnSecondaryChanged(string value) => _onChanged?.Invoke();
    }

    /// <summary>
    /// ";"-separated fields such as Titles, Keys, Descs and DescKeys: one entry per row, reorderable by dragging. <see cref="ItemsText"/> is the main column (the Key when paired);
    /// with <see cref="IsPaired"/> there is also <see cref="SecondaryItemsText"/> (Keys and Descs of Checks and Radio match by index and are reordered together).
    /// </summary>
    public partial class CuiStringListEditor : UserControl
    {
        public static readonly DependencyProperty ItemsTextProperty = DependencyProperty.Register(
            nameof(ItemsText), typeof(string), typeof(CuiStringListEditor),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextPropertyChanged));

        public static readonly DependencyProperty SecondaryItemsTextProperty = DependencyProperty.Register(
            nameof(SecondaryItemsText), typeof(string), typeof(CuiStringListEditor),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnTextPropertyChanged));

        public static readonly DependencyProperty IsPairedProperty = DependencyProperty.Register(
            nameof(IsPaired), typeof(bool), typeof(CuiStringListEditor), new PropertyMetadata(false));

        public static readonly DependencyProperty PrimaryCaptionProperty = DependencyProperty.Register(
            nameof(PrimaryCaption), typeof(string), typeof(CuiStringListEditor), new PropertyMetadata(Strings.Cui_Key));

        public static readonly DependencyProperty SecondaryCaptionProperty = DependencyProperty.Register(
            nameof(SecondaryCaption), typeof(string), typeof(CuiStringListEditor), new PropertyMetadata(Strings.Cui_Desc));

        public string ItemsText
        {
            get => (string)GetValue(ItemsTextProperty);
            set => SetValue(ItemsTextProperty, value);
        }

        public string SecondaryItemsText
        {
            get => (string)GetValue(SecondaryItemsTextProperty);
            set => SetValue(SecondaryItemsTextProperty, value);
        }

        public bool IsPaired
        {
            get => (bool)GetValue(IsPairedProperty);
            set => SetValue(IsPairedProperty, value);
        }

        public string PrimaryCaption
        {
            get => (string)GetValue(PrimaryCaptionProperty);
            set => SetValue(PrimaryCaptionProperty, value);
        }

        public string SecondaryCaption
        {
            get => (string)GetValue(SecondaryCaptionProperty);
            set => SetValue(SecondaryCaptionProperty, value);
        }

        /// <summary>Raised when the user adds, removes, edits or drags a row; not raised when a binding replaces the whole list (selecting another element).</summary>
        public event EventHandler ListChanged;

        private readonly ObservableCollection<CuiStringListRow> _rows = new ObservableCollection<CuiStringListRow>();
        private bool _isPushingText;
        private bool _isSyncingFromText;

        public CuiStringListEditor()
        {
            InitializeComponent();
            _rows.CollectionChanged += Rows_CollectionChanged;
            RowsListBox.ItemsSource = _rows;
            Loaded += (s, e) =>
            {
                RowsListBox.ItemTemplate = (DataTemplate)Resources[IsPaired ? "PairedRowTemplate" : "SingleRowTemplate"];
                RebuildRowsFromText();
            };
        }

        private static string[] SplitOrEmpty(string s) => string.IsNullOrEmpty(s) ? Array.Empty<string>() : s.Split(';');

        private void RebuildRowsFromText()
        {
            _isSyncingFromText = true;
            try
            {
                var primaryParts = SplitOrEmpty(ItemsText);
                var secondaryParts = IsPaired ? SplitOrEmpty(SecondaryItemsText) : Array.Empty<string>();
                int count = Math.Max(1, Math.Max(primaryParts.Length, secondaryParts.Length));

                _rows.Clear();
                for (int i = 0; i < count; i++)
                {
                    _rows.Add(new CuiStringListRow(OnRowChanged)
                    {
                        Primary = i < primaryParts.Length ? primaryParts[i] : "",
                        Secondary = i < secondaryParts.Length ? secondaryParts[i] : "",
                    });
                }
            }
            finally
            {
                _isSyncingFromText = false;
            }
        }

        private void OnRowChanged() => SerializeAndNotify();

        private void Rows_CollectionChanged(object sender, NotifyCollectionChangedEventArgs e) => SerializeAndNotify();

        private void SerializeAndNotify()
        {
            if (_isSyncingFromText) return;

            _isPushingText = true;
            try
            {
                SetCurrentValue(ItemsTextProperty, string.Join(";", _rows.Select(r => r.Primary ?? "")));
                if (IsPaired)
                    SetCurrentValue(SecondaryItemsTextProperty, string.Join(";", _rows.Select(r => r.Secondary ?? "")));
            }
            finally
            {
                _isPushingText = false;
            }

            ListChanged?.Invoke(this, EventArgs.Empty);
        }

        private static void OnTextPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var editor = (CuiStringListEditor)d;
            if (!editor._isPushingText && editor.IsLoaded)
                editor.RebuildRowsFromText();
        }

        private void AddRow_Click(object sender, RoutedEventArgs e) => _rows.Add(new CuiStringListRow(OnRowChanged));

        private void RemoveRow_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement fe && fe.DataContext is CuiStringListRow row)
                _rows.Remove(row);
        }
    }
}
