using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace CradleToolkit.Cui.CuiVisualEditor.Controls
{
    /// <summary>
    /// 属性面板的数值框。TextBox 直接逐字双向绑数值时，刚打的小数点会被格式化回去吃掉；
    /// 这里打字时只要能解析（"12." 这种打到一半的也行）就推 Value，实时预览，但只在没有焦点时才按 Value 重写文本。
    /// </summary>
    public partial class CuiNumberBox : UserControl
    {
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
            nameof(Value), typeof(double), typeof(CuiNumberBox),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnValueChanged, CoerceValue));

        public static readonly DependencyProperty MinProperty = DependencyProperty.Register(
            nameof(Min), typeof(double), typeof(CuiNumberBox), new PropertyMetadata(double.MinValue, OnRangeChanged));

        public static readonly DependencyProperty MaxProperty = DependencyProperty.Register(
            nameof(Max), typeof(double), typeof(CuiNumberBox), new PropertyMetadata(double.MaxValue, OnRangeChanged));

        public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
            nameof(Step), typeof(double), typeof(CuiNumberBox), new PropertyMetadata(1.0));

        public static readonly DependencyProperty IsIntegerProperty = DependencyProperty.Register(
            nameof(IsInteger), typeof(bool), typeof(CuiNumberBox), new PropertyMetadata(false, OnRangeChanged));

        public double Value
        {
            get => (double)GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        public double Min
        {
            get => (double)GetValue(MinProperty);
            set => SetValue(MinProperty, value);
        }

        public double Max
        {
            get => (double)GetValue(MaxProperty);
            set => SetValue(MaxProperty, value);
        }

        public double Step
        {
            get => (double)GetValue(StepProperty);
            set => SetValue(StepProperty, value);
        }

        public bool IsInteger
        {
            get => (bool)GetValue(IsIntegerProperty);
            set => SetValue(IsIntegerProperty, value);
        }

        /// <summary>用户编辑时（打字、回车、上下键、滚轮、增减按钮）触发；绑定改 Value（换选元素）时不触发，免得文档被标成已修改。</summary>
        public event EventHandler ValueChanged;

        private bool _isUserEdit;

        public CuiNumberBox()
        {
            InitializeComponent();
            Loaded += (s, e) => EditBox.Text = FormatValue(Value);
        }

        private static object CoerceValue(DependencyObject d, object baseValue)
        {
            var box = (CuiNumberBox)d;
            double v = (double)baseValue;
            if (box.IsInteger)
                v = Math.Round(v, MidpointRounding.AwayFromZero);
            if (v < box.Min) v = box.Min;
            if (v > box.Max) v = box.Max;
            return v;
        }

        private static void OnRangeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
            => d.CoerceValue(ValueProperty);

        private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var box = (CuiNumberBox)d;
            if (box.EditBox != null && !box.EditBox.IsKeyboardFocused)
                box.EditBox.Text = box.FormatValue((double)e.NewValue);
            if (box._isUserEdit)
                box.ValueChanged?.Invoke(box, EventArgs.Empty);
        }

        // 用户编辑的入口（EditBox_TextChanged、Nudge、CommitAndReformat）都从这里推 Value，OnValueChanged 据此决定发不发 ValueChanged。
        private void SetUserValue(double v)
        {
            _isUserEdit = true;
            try
            {
                SetCurrentValue(ValueProperty, v);
            }
            finally
            {
                _isUserEdit = false;
            }
        }

        private string FormatValue(double v)
        {
            return IsInteger
                ? ((long)v).ToString(CultureInfo.InvariantCulture)
                : v.ToString("0.####", CultureInfo.InvariantCulture);
        }

        // "12."、"-"、"-." 这类打到一半的留在框里，先不推 Value；再打一位数字、离开或回车时再推。
        private static bool TryParseLenient(string text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim();
            if (t == "-" || t == "." || t == "-.") return false;
            if (t.EndsWith(".", StringComparison.Ordinal))
                t = t.Substring(0, t.Length - 1);
            return double.TryParse(t, NumberStyles.Float | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }

        private void EditBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (TryParseLenient(EditBox.Text, out double v))
                SetUserValue(v);
        }

        private void EditBox_PreviewTextInput(object sender, TextCompositionEventArgs e)
        {
            string proposed = EditBox.Text.Remove(EditBox.SelectionStart, EditBox.SelectionLength)
                                           .Insert(EditBox.SelectionStart, e.Text);
            if (!IsValidPartialNumber(proposed))
                e.Handled = true;
        }

        private bool IsValidPartialNumber(string text)
        {
            if (text.Length == 0) return true;
            int i = 0;
            if (text[0] == '-')
            {
                if (Min >= 0) return false;
                i = 1;
            }
            bool seenDot = false;
            for (; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '.')
                {
                    if (IsInteger || seenDot) return false;
                    seenDot = true;
                }
                else if (!char.IsDigit(c))
                {
                    return false;
                }
            }
            return true;
        }

        private void EditBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Up) { Nudge(Step); e.Handled = true; }
            else if (e.Key == Key.Down) { Nudge(-Step); e.Handled = true; }
            else if (e.Key == Key.Enter) { CommitAndReformat(); e.Handled = true; }
        }

        private void EditBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => EditBox.SelectAll();

        // 离开时按 Value 重写文本：去掉末尾的小数点，显示夹到 Min、Max 之内的值。
        private void EditBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => EditBox.Text = FormatValue(Value);

        private void UpButton_Click(object sender, RoutedEventArgs e) => Nudge(Step);

        private void DownButton_Click(object sender, RoutedEventArgs e) => Nudge(-Step);

        private void Nudge(double delta)
        {
            SetUserValue(Value + delta);
            EditBox.Text = FormatValue(Value);
            EditBox.CaretIndex = EditBox.Text.Length;
        }

        private void CommitAndReformat()
        {
            if (TryParseLenient(EditBox.Text, out double v))
                SetUserValue(v);
            EditBox.Text = FormatValue(Value);
            EditBox.SelectAll();
        }

        private void UserControl_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (!EditBox.IsKeyboardFocused) return;
            Nudge(e.Delta > 0 ? Step : -Step);
            e.Handled = true;
        }
    }
}
