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
/// 节点选择框，放在 <see cref="CaiEditorControl"/> 的 Popup 里。按分类列出节点，搜索框打字过滤（匹配类型名和显示名）。
/// 回车或双击确认，Esc 取消。确认后 <see cref="Picked"/> 有值并发出 <see cref="Chosen"/>；取消发出 <see cref="Cancelled"/>。
/// </summary>
public partial class CaiNodePicker : UserControl
{
    string filter = string.Empty;
    ListCollectionView? view;

    public CaiNodePicker()
    {
        InitializeComponent();
    }

    /// <summary>用户确认的节点，只在 <see cref="Chosen"/> 发出前有效。</summary>
    public CaiPaletteItem? Picked { get; private set; }

    public event EventHandler? Chosen;
    public event EventHandler? Cancelled;

    /// <summary>清空搜索，列出全部节点，选中第一项。</summary>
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

    /// <summary>把键盘焦点给搜索框。Popup 刚打开时要等它布局完，所以排到之后执行。</summary>
    public void FocusSearch()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            SearchBox.Focus();
            Keyboard.Focus(SearchBox);
        }), DispatcherPriority.Input);
    }

    /// <summary>当前可见的节点（按分组后的显示顺序）。</summary>
    public IReadOnlyList<CaiPaletteItem> VisibleItems
        => List.Items.Cast<CaiPaletteItem>().ToList();

    /// <summary>确认当前选中的节点。没有选中项时什么也不做。</summary>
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
