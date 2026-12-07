using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CradleLoader.Map.Authoring;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Editor;

/// <summary>Layers panel: row 0 of the list is the top layer. Show / lock live only in the session; the key layer is single-choice.</summary>
public partial class MapLayersPanel : UserControl
{
    private MapEditSession? _session;
    private List<LayerRow> _rows = new List<LayerRow>();

    /// <summary>Set while refreshing the list so SelectionChanged doesn't write the synced selection back to CurrentLayer.</summary>
    private bool _syncing;

    /// <summary>The row being renamed; null when not editing.</summary>
    private LayerRow? _editing;

    public MapLayersPanel()
    {
        InitializeComponent();
    }

    public MapEditSession? Session
    {
        get => _session;
        set
        {
            if (ReferenceEquals(_session, value)) return;
            if (_session != null) _session.Changed -= OnSessionChanged;
            _session = value;
            if (_session != null) _session.Changed += OnSessionChanged;
            _editing = null;
            Refresh();
        }
    }

    private void OnSessionChanged(object? sender, MapChangedEventArgs e) => Refresh();

    /// <summary>Replaces ItemsSource only when the row count changes; otherwise updates properties in place, so a row being renamed isn't rebuilt and lost.</summary>
    private void Refresh()
    {
        MapEditSession? session = _session;
        CmapDocument? document = session?.Document;
        int count = document?.Layers.Count ?? 0;

        _syncing = true;
        try
        {
            if (_rows.Count != count)
            {
                var rows = new List<LayerRow>(count);
                for (int i = 0; i < count; i++) rows.Add(new LayerRow());
                _rows = rows;
                LayerList.ItemsSource = rows;
            }

            for (int i = 0; i < count; i++)
            {
                CmapLayer layer = document!.Layers[i];
                _rows[i].Update(i, layer.Name, layer.Elements.Count,
                    session!.IsLayerVisible(i), session.IsLayerLocked(i), layer.IsKeyLayer);
            }

            int current = count == 0 ? -1 : Math.Min(Math.Max(session!.CurrentLayer, 0), count - 1);
            if (LayerList.SelectedIndex != current) LayerList.SelectedIndex = current;

            UpdateCommands(session, count, current);
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>Availability shared by buttons and the context menu. current = -1 means there are no layers.</summary>
    private void UpdateCommands(MapEditSession? session, int count, int current)
    {
        bool hasSession = session != null;
        bool hasCurrent = session != null && current >= 0;
        bool isKey = hasCurrent && session!.Document.Layers[current].IsKeyLayer;
        bool locked = hasCurrent && session!.IsLayerLocked(current);

        NewLayerButton.IsEnabled = hasSession;
        DeleteLayerButton.IsEnabled = count > 1;
        UpLayerButton.IsEnabled = current > 0;
        DownLayerButton.IsEnabled = current >= 0 && current < count - 1;

        SetMenuEnabled("above", hasSession);
        SetMenuEnabled("below", hasSession);
        SetMenuEnabled("duplicate", hasCurrent);
        SetMenuEnabled("rename", hasCurrent);
        SetMenuEnabled("delete", count > 1);
        SetMenuEnabled("up", current > 0);
        SetMenuEnabled("down", current >= 0 && current < count - 1);
        SetMenuEnabled("key", hasCurrent && !isKey);
        SetMenuEnabled("only", hasCurrent);
        SetMenuEnabled("lock", hasCurrent);

        MenuItem? lockItem = MenuItemFor("lock");
        if (lockItem != null) lockItem.Header = locked ? Strings.Map_UnlockLayer : Strings.Map_LockLayer;
    }

    private MenuItem? MenuItemFor(string tag)
        => (LayerList.ContextMenu as ContextMenu)?.Items.OfType<MenuItem>().FirstOrDefault(m => (string?)m.Tag == tag);

    private void SetMenuEnabled(string tag, bool enabled)
    {
        MenuItem? item = MenuItemFor(tag);
        if (item != null) item.IsEnabled = enabled;
    }

    private void OnLayerSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _session == null) return;
        int index = LayerList.SelectedIndex;
        if (index >= 0 && index < _session.Document.Layers.Count && index != _session.CurrentLayer)
            _session.CurrentLayer = index;
    }

    /// <summary>Right-click selects the clicked row first; the menu acts on the current layer.</summary>
    private void OnLayerListRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        ListBoxItem? item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (item != null) SelectForMenu(LayerList.ItemContainerGenerator.IndexFromContainer(item));
    }

    /// <summary>Makes the menu's target row the current row (no change when index is out of range).</summary>
    private void SelectForMenu(int index)
    {
        if (index >= 0 && index < LayerList.Items.Count && index != LayerList.SelectedIndex) LayerList.SelectedIndex = index;
    }

    private void OnVisibleClick(object sender, RoutedEventArgs e)
    {
        if (_session == null || !TryRow(sender, out LayerRow row)) return;
        _session.SetLayerVisible(row.Index, ((CheckBox)sender).IsChecked == true);
    }

    private void OnLockedClick(object sender, RoutedEventArgs e)
    {
        if (_session == null || !TryRow(sender, out LayerRow row)) return;
        _session.SetLayerLocked(row.Index, ((CheckBox)sender).IsChecked == true);
    }

    private void OnKeyClick(object sender, RoutedEventArgs e)
    {
        if (_session == null || !TryRow(sender, out LayerRow row)) return;
        _session.SetKeyLayer(row.Index);
    }

    private void OnNameMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || _session == null) return;
        if (sender is not Grid grid || grid.DataContext is not LayerRow row) return;

        StartEdit(grid, row);
        e.Handled = true;
    }

    private void StartEdit(Grid grid, LayerRow row)
    {
        TextBlock label = grid.Children.OfType<TextBlock>().First();
        TextBox box = grid.Children.OfType<TextBox>().First();
        _editing = row;
        row.Error = null;
        label.Visibility = Visibility.Collapsed;
        box.Text = row.Name;
        box.Visibility = Visibility.Visible;
        box.Focus();
        box.SelectAll();
    }

    /// <summary>Menu "Rename": same path as renaming by double-click.</summary>
    private void BeginRename(int index)
    {
        if (_session == null || index < 0 || index >= _rows.Count) return;

        LayerList.ScrollIntoView(_rows[index]);
        if (LayerList.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem item) return;
        TextBox? box = FindDescendant<TextBox>(item);
        if (box?.Parent is Grid grid) StartEdit(grid, _rows[index]);
    }

    private void OnNameEditKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            CommitName((TextBox)sender);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CancelName((TextBox)sender);
            e.Handled = true;
        }
    }

    private void OnNameEditLostFocus(object sender, RoutedEventArgs e)
    {
        if (_editing != null) CommitName((TextBox)sender);
    }

    /// <summary>On validation failure, stays in edit mode with the error under the row and doesn't commit.</summary>
    private void CommitName(TextBox box)
    {
        LayerRow? row = _editing;
        if (row == null || _session == null) return;

        string name = box.Text;
        string? error = MapText.ValidateName(name);
        row.Error = error;
        if (error != null) return;

        _editing = null;
        EndEdit(box);
        _session.UpdateLayer(row.Index, layer => layer.Name = name);
    }

    private void CancelName(TextBox box)
    {
        LayerRow? row = _editing;
        _editing = null;
        if (row != null) row.Error = null;
        EndEdit(box);
    }

    private static void EndEdit(TextBox box)
    {
        box.Visibility = Visibility.Collapsed;
        if (box.Parent is Grid grid)
        {
            foreach (TextBlock label in grid.Children.OfType<TextBlock>()) label.Visibility = Visibility.Visible;
        }
    }

    private void OnNewLayer(object sender, RoutedEventArgs e) => AddLayerAt(_session?.CurrentLayer ?? 0);

    private void OnMenuAddAbove(object sender, RoutedEventArgs e) => AddLayerAt(_session?.CurrentLayer ?? 0);

    private void OnMenuAddBelow(object sender, RoutedEventArgs e) => AddLayerAt((_session?.CurrentLayer ?? -1) + 1);

    /// <summary>Copies the current layer above itself and selects the copy (the copy's index is the original's index).</summary>
    private void OnMenuDuplicate(object sender, RoutedEventArgs e)
    {
        MapEditSession? session = _session;
        if (session == null || session.CurrentLayer < 0) return;
        session.CurrentLayer = session.DuplicateLayer(session.CurrentLayer);
    }

    /// <summary>Inserts a new layer at index (the layer previously at index moves below it) and selects it.</summary>
    private void AddLayerAt(int index)
    {
        MapEditSession? session = _session;
        if (session == null) return;

        int at = Math.Min(Math.Max(index, 0), session.Document.Layers.Count);
        session.AddLayer(at, NextLayerName(session.Document));
        session.CurrentLayer = at;
    }

    private void OnMenuRename(object sender, RoutedEventArgs e)
    {
        if (_session != null) BeginRename(_session.CurrentLayer);
    }

    private void OnMenuSetKey(object sender, RoutedEventArgs e)
    {
        MapEditSession? session = _session;
        if (session == null || session.CurrentLayer < 0) return;
        if (!session.Document.Layers[session.CurrentLayer].IsKeyLayer) session.SetKeyLayer(session.CurrentLayer);
    }

    private void OnMenuShowOnly(object sender, RoutedEventArgs e)
    {
        MapEditSession? session = _session;
        if (session == null) return;

        int current = session.CurrentLayer;
        for (int i = 0; i < session.Document.Layers.Count; i++)
            session.SetLayerVisible(i, i == current);
    }

    private void OnMenuToggleLock(object sender, RoutedEventArgs e)
    {
        MapEditSession? session = _session;
        if (session == null || session.CurrentLayer < 0) return;

        int current = session.CurrentLayer;
        session.SetLayerLocked(current, !session.IsLayerLocked(current));
    }

    private void OnDeleteLayer(object sender, RoutedEventArgs e)
    {
        MapEditSession? session = _session;
        if (session == null || session.Document.Layers.Count <= 1) return;
        session.RemoveLayer(session.CurrentLayer);
    }

    private void OnUpLayer(object sender, RoutedEventArgs e)
    {
        MapEditSession? session = _session;
        if (session == null || session.CurrentLayer <= 0) return;

        int from = session.CurrentLayer;
        session.MoveLayer(from, from - 1);
        session.CurrentLayer = from - 1;
    }

    private void OnDownLayer(object sender, RoutedEventArgs e)
    {
        MapEditSession? session = _session;
        if (session == null || session.CurrentLayer >= session.Document.Layers.Count - 1) return;

        int from = session.CurrentLayer;
        session.MoveLayer(from, from + 1);
        session.CurrentLayer = from + 1;
    }

    private static string NextLayerName(CmapDocument document)
    {
        for (int n = document.Layers.Count + 1; ; n++)
        {
            string name = "layer_" + n;
            if (document.Layers.All(layer => layer.Name != name)) return name;
        }
    }

    private static bool TryRow(object sender, out LayerRow row)
    {
        row = null!;
        if (((FrameworkElement)sender).DataContext is not LayerRow found) return false;
        row = found;
        return true;
    }

    private static T? FindAncestor<T>(DependencyObject? start) where T : DependencyObject
    {
        DependencyObject? current = start;
        while (current != null && current is not T)
        {
            if (current is not Visual) return null;
            current = VisualTreeHelper.GetParent(current);
        }
        return current as T;
    }

    private static T? FindDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root == null) return null;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed) return typed;
            T? found = FindDescendant<T>(child);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>Display data of one layer row. Property changes notify bindings; the row object itself stays the same while the row count doesn't change.</summary>
    private sealed class LayerRow : INotifyPropertyChanged
    {
        private int _index;
        private string _name = "";
        private int _elementCount;
        private bool _visible = true;
        private bool _locked;
        private bool _isKey;
        private string? _error;

        public event PropertyChangedEventHandler? PropertyChanged;

        public int Index
        {
            get => _index;
            private set => SetField(ref _index, value, nameof(Index));
        }

        public string Name
        {
            get => _name;
            private set => SetField(ref _name, value, nameof(Name));
        }

        public int ElementCount
        {
            get => _elementCount;
            private set => SetField(ref _elementCount, value, nameof(ElementCount));
        }

        public bool Visible
        {
            get => _visible;
            private set => SetField(ref _visible, value, nameof(Visible));
        }

        public bool Locked
        {
            get => _locked;
            private set => SetField(ref _locked, value, nameof(Locked));
        }

        public bool IsKey
        {
            get => _isKey;
            private set => SetField(ref _isKey, value, nameof(IsKey));
        }

        /// <summary>Message when renaming fails; null means no error.</summary>
        public string? Error
        {
            get => _error;
            set => SetField(ref _error, value, nameof(Error));
        }

        public void Update(int index, string name, int elementCount, bool visible, bool locked, bool isKey)
        {
            Index = index;
            Name = name;
            ElementCount = elementCount;
            Visible = visible;
            Locked = locked;
            IsKey = isKey;
        }

        private void SetField<T>(ref T field, T value, string name)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}
