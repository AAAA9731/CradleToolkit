using CradleToolkit.Cui.Wire;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace CradleToolkit.Cui.CuiVisualEditor.Controls
{
    /// <summary>
    /// 一行：Primary（单列时的值，配对时的 Key）、Secondary（配对时的 Desc）。改了直接调 <see cref="_onChanged"/>，
    /// 不订阅 PropertyChanged：ObservableCollection.Clear() 发的 Reset 不带 OldItems，退订不了。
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
    /// Titles、Keys、Descs、DescKeys 这些 ";" 分隔的字段：一行一项，可以拖动排序。<see cref="ItemsText"/> 是主列（配对时是 Key）；
    /// <see cref="IsPaired"/> 时还有 <see cref="SecondaryItemsText"/>（Checks、Radio 的 Keys 和 Descs 按下标对应，一起排序）。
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
            nameof(PrimaryCaption), typeof(string), typeof(CuiStringListEditor), new PropertyMetadata("Key"));

        public static readonly DependencyProperty SecondaryCaptionProperty = DependencyProperty.Register(
            nameof(SecondaryCaption), typeof(string), typeof(CuiStringListEditor), new PropertyMetadata("Desc"));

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

        /// <summary>用户增删、编辑、拖动某一行时触发；绑定整体换列表（换选元素）时不触发。</summary>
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
