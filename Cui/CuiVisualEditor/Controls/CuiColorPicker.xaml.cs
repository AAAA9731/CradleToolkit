using CradleToolkit.Cui.Wire;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CradleToolkit.Cui.CuiVisualEditor.Controls
{
    /// <summary>
    /// RRGGBBAA color box (Text's Color, BackgroundColor, BorderColor; ColorCell's DefColor): a swatch plus a hex text box;
    /// clicking the swatch opens four sliders and number boxes for R, G, B and A.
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

        /// <summary>Raised when the user changes the color in the text box or a channel (PushHex); not raised when a binding changes HexRgba (selecting another element).</summary>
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

        // RRGGBBAA, not WPF's AARRGGBB; parsed with CuiColor.TryParse, same as the generator and preview.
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

            // Assigning the four channels one by one fires ChannelSlider_ValueChanged each time while the other channels still hold old values, giving a wrong color; do not push back while syncing.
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

        // Hooked to Slider.ValueChanged: dragging a slider changes CuiNumberBox.Value through the binding without firing CuiNumberBox.ValueChanged;
        // typing in the number box also reaches the slider through the binding, so both are received.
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
