using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.PlatformUI;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Editor;

/// <summary>Dialog for picking a vanilla map and confirming the new key. The UI is built in code, with styles from the shared theme.</summary>
internal sealed class VanillaMapDialog : DialogWindow
{
    private readonly IReadOnlyList<VanillaMaps.Entry> _maps;
    private readonly HashSet<string> _vanillaKeys;
    private readonly string? _documentPath;
    private readonly TextBox _search = new TextBox();
    private readonly ListBox _list = new ListBox();
    private readonly TextBox _key = new TextBox();
    private readonly TextBlock _error = new TextBlock();
    private readonly Button _ok = new Button { Content = Strings.Map_Open, IsDefault = true };
    private string _lastSuggestion = "";

    public VanillaMapDialog(IReadOnlyList<VanillaMaps.Entry> maps, string? documentPath)
    {
        _maps = maps;
        _vanillaKeys = new HashSet<string>(maps.Select(m => m.Key), StringComparer.OrdinalIgnoreCase);
        _documentPath = documentPath;

        Title = Strings.Map_NewFromVanillaMap2;
        Width = 460;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        CradleTheme.Apply(this);
        SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);
        SetResourceReference(ForegroundProperty, EnvironmentColors.ToolWindowTextBrushKey);

        // Same look as the other dialogs: title, gray description, content, buttons at the bottom right.
        var root = new DockPanel { Margin = new Thickness(20, 16, 20, 16) };

        var title = new TextBlock { Text = Strings.Map_NewFromVanillaMap2, Style = CradleTheme.Style("CradleDialogTitleStyle") };
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);
        var note = new TextBlock
        {
            Text = Strings.Map_PickAVanillaMapItsContent,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 12),
            Style = CradleTheme.Style("CradleCaptionStyle"),
        };
        DockPanel.SetDock(note, Dock.Top);
        root.Children.Add(note);

        // Search box: magnifier on the left, placeholder text when empty (same as the .clang search box).
        var searchBox = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        _search.Style = CradleTheme.Style("CradleTextBoxStyle");
        _search.Padding = new Thickness(26, 4, 6, 4);
        _search.ToolTip = Strings.Map_FilterByMapKey;
        searchBox.Children.Add(_search);
        searchBox.Children.Add(new System.Windows.Shapes.Path
        {
            Style = CradleTheme.Style("CradleSmallIconStyle"),
            Data = CradleIcons.Search,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(9, 0, 0, 0),
            Opacity = 0.6,
            IsHitTestVisible = false,
        });
        var watermark = new TextBlock { Text = Strings.Map_SearchMaps, Style = CradleTheme.Style("CradleWatermarkStyle"), Margin = new Thickness(27, 0, 0, 0) };
        searchBox.Children.Add(watermark);
        _search.TextChanged += (_, _) =>
        {
            watermark.Visibility = _search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Refilter();
        };
        DockPanel.SetDock(searchBox, Dock.Top);
        root.Children.Add(searchBox);

        var bottom = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        bottom.Children.Add(new TextBlock { Text = Strings.Map_MapKeyForThisDocument, Style = CradleTheme.Style("CradleFieldLabelStyle") });
        _key.Style = CradleTheme.Style("CradleKeyTextBoxStyle");
        _key.TextChanged += (_, _) => Validate();
        bottom.Children.Add(_key);
        _error.Style = CradleTheme.Style("CradleErrorTextStyle");
        bottom.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        _ok.Style = CradleTheme.Style("CradleDialogButtonStyle");
        _ok.Click += (_, _) => { DialogResult = true; };
        var cancel = new Button { Content = Strings.Map_Cancel, IsCancel = true, Margin = new Thickness(8, 0, 0, 0), Style = CradleTheme.Style("CradleDialogButtonStyle") };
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

    /// <summary>The selected vanilla map; null before OK.</summary>
    public VanillaMaps.Entry? SelectedMap => _list.SelectedItem as VanillaMaps.Entry;

    /// <summary>The new key the user confirmed.</summary>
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
            // Follow along only when the user hasn't changed the suggested value.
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
        string? error = SelectedMap == null ? Strings.Map_SelectAMap : VanillaMaps.CheckKey(MapKey, _vanillaKeys);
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
