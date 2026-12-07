#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using CradleLoader.AI.Authoring;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>
/// Node picker, placed in a Popup of <see cref="CaiEditorControl"/>. Lists nodes by category; typing in the search box filters (matching type name and display name).
/// Enter or double-click confirms, Esc cancels. On confirm <see cref="Picked"/> is set and <see cref="Chosen"/> is raised; on cancel <see cref="Cancelled"/> is raised.
/// </summary>
public partial class CaiNodePicker : UserControl
{
    string filter = string.Empty;
    ListCollectionView? view;

    public CaiNodePicker()
    {
        InitializeComponent();
    }

    /// <summary>The node the user confirmed; valid only until <see cref="Chosen"/> is raised.</summary>
    public CaiPaletteItem? Picked { get; private set; }

    public event EventHandler? Chosen;
    public event EventHandler? Cancelled;

    /// <summary>Clears the search, lists all nodes and selects the first.</summary>
    public void Open(IEnumerable<CaiPaletteItem> items)
    {
        view = new ListCollectionView(items.ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CaiPaletteItem.Group)));
        view.SortDescriptions.Add(new SortDescription(nameof(CaiPaletteItem.GroupOrder), ListSortDirection.Ascending));
        view.SortDescriptions.Add(new SortDescription(nameof(CaiPaletteItem.DisplayName), ListSortDirection.Ascending));
        view.Filter = Matches;
        List.ItemsSource = view;
        Picked = null;
        filter = string.Empty;
        SearchBox.Text = string.Empty;
        ApplyFilter();
    }

    /// <summary>Gives keyboard focus to the search box. A freshly opened Popup must finish layout first, so this is queued.</summary>
    public void FocusSearch()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SearchBox.Focus();
            Keyboard.Focus(SearchBox);
        }), DispatcherPriority.Input);
    }

    /// <summary>Currently visible nodes (in grouped display order).</summary>
    public IReadOnlyList<CaiPaletteItem> VisibleItems
        => List.Items.Cast<CaiPaletteItem>().ToList();

    /// <summary>Confirms the selected node. Does nothing when nothing is selected.</summary>
    public void Choose()
    {
        if (List.SelectedItem is not CaiPaletteItem item) return;
        Picked = item;
        Chosen?.Invoke(this, EventArgs.Empty);
    }

    public void Cancel() => Cancelled?.Invoke(this, EventArgs.Empty);

    bool Matches(object o)
    {
        if (filter.Length == 0) return true;
        return o is CaiPaletteItem item &&
            (item.Type.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
             item.DisplayName.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    void ApplyFilter()
    {
        if (view == null) return;
        view.Refresh();
        int count = List.Items.Count;
        List.SelectedIndex = count > 0 ? 0 : -1;
        if (count > 0) List.ScrollIntoView(List.SelectedItem);
        EmptyText.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void MoveSelection(int delta)
    {
        int count = List.Items.Count;
        if (count == 0) return;
        int index = Math.Max(0, Math.Min(count - 1, List.SelectedIndex + delta));
        List.SelectedIndex = index;
        List.ScrollIntoView(List.SelectedItem);
    }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        filter = SearchBox.Text.Trim();
        ApplyFilter();
    }

    void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                MoveSelection(1);
                break;
            case Key.Up:
                MoveSelection(-1);
                break;
            case Key.Enter:
                Choose();
                break;
            case Key.Escape:
                Cancel();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    void List_MouseDoubleClick(object sender, MouseButtonEventArgs e) => Choose();
}
