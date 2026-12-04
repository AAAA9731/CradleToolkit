using CradleToolkit.Cui.Wire;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CradleToolkit.Cui.CuiVisualEditor.Controls
{
    /// <summary>
    /// RRGGBBAA 颜色框（Text 的 Color、BackgroundColor、BorderColor，ColorCell 的 DefColor）：色块加十六进制文本框，
    /// 点色块展开 R、G、B、A 四个滑条和数字框。
    /// </summary>
    public partial class CuiColorPicker : UserControl
    {
        public static readonly DependencyProperty HexRgbaProperty = DependencyProperty.Register(
            nameof(HexRgba), typeof(string), typeof(CuiColorPicker),
            new FrameworkPropertyMetadata("FFFFFFFF", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnHexRgbaChanged));

        public string HexRgba
        {
            get => (string)GetValue(HexRgbaProperty);
            set => SetValue(HexRgbaProperty, value);
        }

        /// <summary>用户在文本框或通道里改颜色时（PushHex）触发；绑定改 HexRgba（换选元素）时不触发。</summary>
        public event EventHandler HexRgbaChanged;

        private bool _syncingFromHex;
        private bool _updatingChannelsFromHex;

        public CuiColorPicker()
        {
            InitializeComponent();
            Loaded += (s, e) => SyncControlsFromHex(HexRgba);
        }

        private static string FormatHex(byte r, byte g, byte b, byte a) => $"{r:X2}{g:X2}{b:X2}{a:X2}";

        private static void OnHexRgbaChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var picker = (CuiColorPicker)d;
            if (picker._syncingFromHex)
                picker.HexRgbaChanged?.Invoke(picker, EventArgs.Empty);
            else
                picker.SyncControlsFromHex((string)e.NewValue);
        }

        // RRGGBBAA，不是 WPF 的 AARRGGBB；解析用 CuiColor.TryParse，和生成器、预览一样。
        private void SyncControlsFromHex(string hex)
        {
            if (!CuiColor.TryParse(hex, out CuiColor color))
                return;

            byte r = color.R, g = color.G, b = color.B, a = color.A;
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            SwatchPreview.Background = brush;
            PopupPreview.Background = brush;

            if (!HexBox.IsKeyboardFocused)
                HexBox.Text = hex.ToUpperInvariant();

            // 四个通道逐个赋值时各会触发一次 ChannelSlider_ValueChanged，那时其余通道还是旧值，拼出的颜色是错的；同步期间不往回推。
            _updatingChannelsFromHex = true;
            try
            {
                RBox.Value = r;
                GBox.Value = g;
                BBox.Value = b;
                ABox.Value = a;
            }
            finally
            {
                _updatingChannelsFromHex = false;
            }
        }

        private void SwatchButton_Click(object sender, RoutedEventArgs e) => ChannelsPopup.IsOpen = !ChannelsPopup.IsOpen;

        private void HexBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            foreach (char c in e.Text)
            {
                bool isHex = (c >= '0' && c <= '9') || (c >= 'A' && c <= 'F') || (c >= 'a' && c <= 'f');
                if (!isHex) { e.Handled = true; return; }
            }
        }

        private void HexBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (HexBox.Text.Length == 8 && CuiColor.TryParse(HexBox.Text, out _))
                PushHex(HexBox.Text.ToUpperInvariant());
        }

        private void HexBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => HexBox.Text = HexRgba.ToUpperInvariant();

        // 挂在 Slider.ValueChanged 上：拖滑条经绑定改的是 CuiNumberBox.Value，CuiNumberBox.ValueChanged 不触发；
        // 在数字框里打字也经绑定改到滑条，两种都能收到。
        private void ChannelSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_updatingChannelsFromHex) return;
            byte r = (byte)RBox.Value, g = (byte)GBox.Value, b = (byte)BBox.Value, a = (byte)ABox.Value;
            PushHex(FormatHex(r, g, b, a));
        }

        private void PushHex(string hex)
        {
            _syncingFromHex = true;
            try
            {
                SetCurrentValue(HexRgbaProperty, hex);
                SyncControlsFromHex(hex);
            }
            finally
            {
                _syncingFromHex = false;
            }
        }
    }
}
