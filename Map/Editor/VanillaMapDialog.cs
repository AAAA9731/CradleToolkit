using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.VisualStudio.PlatformUI;

namespace CradleToolkit.Map.Editor;

/// <summary>选一张原版地图并确定新 key 的对话框。界面全用代码搭，样式取共享主题。</summary>
internal sealed class VanillaMapDialog : DialogWindow
{
    private readonly IReadOnlyList<VanillaMaps.Entry> _maps;
    private readonly HashSet<string> _vanillaKeys;
    private readonly string? _documentPath;
    private readonly TextBox _search = new TextBox();
    private readonly ListBox _list = new ListBox();
    private readonly TextBox _key = new TextBox();
    private readonly TextBlock _error = new TextBlock();
    private readonly Button _ok = new Button { Content = "Open", IsDefault = true, MinWidth = 80 };
    private string _lastSuggestion = "";

    public VanillaMapDialog(IReadOnlyList<VanillaMaps.Entry> maps, string? documentPath)
    {
        _maps = maps;
        _vanillaKeys = new HashSet<string>(maps.Select(m => m.Key), StringComparer.OrdinalIgnoreCase);
        _documentPath = documentPath;

        Title = "New from vanilla map";
        Width = 460;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/CradleToolkit;component/Lang/ClangEditorTheme.xaml"),
        });
        SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
        SetResourceReference(ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);

        var root = new DockPanel { Margin = new Thickness(12) };

        var note = new TextBlock
        {
            Text = "Pick a vanilla map. Its content replaces this document (one undo step).",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        DockPanel.SetDock(note, Dock.Top);
        root.Children.Add(note);

        _search.Margin = new Thickness(0, 0, 0, 6);
        _search.ToolTip = "Filter by map key";
        _search.TextChanged += (_, _) => Refilter();
        DockPanel.SetDock(_search, Dock.Top);
        root.Children.Add(_search);

        var bottom = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        bottom.Children.Add(new TextBlock { Text = "Map key for this document" });
        _key.Margin = new Thickness(0, 4, 0, 0);
        _key.TextChanged += (_, _) => Validate();
        bottom.Children.Add(_key);
        _error.Foreground = Brushes.IndianRed;
        _error.TextWrapping = TextWrapping.Wrap;
        _error.Margin = new Thickness(0, 4, 0, 0);
        bottom.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        _ok.Click += (_, _) => { DialogResult = true; };
        var cancel = new Button { Content = "Cancel", IsCancel = true, MinWidth = 80, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);
        bottom.Children.Add(buttons);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        _list.ItemTemplate = BuildItemTemplate();
        _list.SelectionChanged += (_, _) => OnSelectionChanged();
        _list.MouseDoubleClick += (_, _) => { if (_ok.IsEnabled) DialogResult = true; };
        root.Children.Add(_list);

        Content = root;
        Refilter();
        Loaded += (_, _) => Keyboard.Focus(_search);
    }

    /// <summary>选中的原版地图；OK 之前为 null。</summary>
    public VanillaMaps.Entry? SelectedMap => _list.SelectedItem as VanillaMaps.Entry;

    /// <summary>用户确认的新 key。</summary>
    public string MapKey => _key.Text.Trim();

    private void Refilter()
    {
        string text = _search.Text.Trim();
        object? selected = _list.SelectedItem;
        _list.ItemsSource = text.Length == 0
            ? _maps
            : _maps.Where(m => m.Key.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        if (selected != null) _list.SelectedItem = selected;
        Validate();
    }

    private void OnSelectionChanged()
    {
        if (SelectedMap is VanillaMaps.Entry map)
        {
            // 用户没改过建议值时才跟着换。
            if (_key.Text.Length == 0 || _key.Text == _lastSuggestion)
            {
                _lastSuggestion = VanillaMaps.SuggestKey(_documentPath, map.Key, _vanillaKeys);
                _key.Text = _lastSuggestion;
            }
        }
        Validate();
    }

    private void Validate()
    {
        string? error = SelectedMap == null ? "Select a map." : VanillaMaps.CheckKey(MapKey, _vanillaKeys);
        _error.Text = error ?? "";
        _ok.IsEnabled = error == null;
    }

    private static DataTemplate BuildItemTemplate()
    {
        var panel = new FrameworkElementFactory(typeof(DockPanel));
        var size = new FrameworkElementFactory(typeof(TextBlock));
        size.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(VanillaMaps.Entry.Size)) { Converter = new SizeConverter() });
        size.SetValue(DockPanel.DockProperty, Dock.Right);
        size.SetValue(UIElement.OpacityProperty, 0.6);
        panel.AppendChild(size);
        var key = new FrameworkElementFactory(typeof(TextBlock));
        key.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(VanillaMaps.Entry.Key)));
        panel.AppendChild(key);
        return new DataTemplate { VisualTree = panel };
    }

    private sealed class SizeConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is long bytes ? (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB" : "";

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
