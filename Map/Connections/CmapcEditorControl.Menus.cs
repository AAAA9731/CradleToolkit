#nullable enable
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CradleToolkit.Map.Connections;

/// <summary>
/// Context menus. Menu items are refilled in ContextMenuOpening for the current state, with handlers on the elements that own the menus (the node's Grid, connections, NodifyEditor),
/// not on the ContextMenu itself: ContextMenu is not in the UIElement subtree, so events bubbling from the clicked element don't pass through it.
/// The right-button MouseUp is not marked Handled, otherwise WPF doesn't show the menu.
/// </summary>
public partial class CmapcEditorControl
{
    private void NodeGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement owner || owner.ContextMenu is not ContextMenu menu) return;
        if (owner.DataContext is not CmapcNodeViewModel node) return;

        menu.Items.Clear();
        menu.Items.Add(Item("打开地图", null, node.FilePath != null,
            () => OpenMapRequested?.Invoke(node.FilePath!), "这张地图不在项目里。"));
        bool hasLinks = graph.Links.Any(l => l.Source.Node == node || l.Target.Node == node);
        menu.Items.Add(Item("移除这张地图上的连线", null, hasLinks,
            () => graph.RemoveLinksOf(node), "这张地图上没有连线。"));
    }

    private void Link_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement owner || owner.ContextMenu is not ContextMenu menu) return;
        if (owner.DataContext is not CmapcLinkViewModel link) return;

        bool bothExits = link.Source.IsExit && link.Target.IsExit;
        menu.Items.Clear();
        menu.Items.Add(Item("改为单向", null, !link.IsOneWay, () => graph.SetOneWay(link, true), "这条连线已经是单向的。"));
        menu.Items.Add(Item("改为双向", null, link.IsOneWay && bothExits, () => graph.SetOneWay(link, false),
            "只有两个出口之间的连线可以是双向的。"));
        menu.Items.Add(Item("反向", null, link.IsOneWay && link.Target.IsExit, () => graph.Reverse(link),
            "只有落点是出口的单向连线可以反向。"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("删除", "Delete", true, () => graph.DeleteLinks(new[] { link })));
    }

    private void Editor_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement owner || owner.ContextMenu is not ContextMenu menu) return;
        if (IsInsideNodeOrLink(e.OriginalSource as DependencyObject)) return;

        menu.Items.Clear();
        menu.Items.Add(Item("自动排列", null, graph.Nodes.Count > 0, () => { graph.AutoArrange(); RequestFit(); }));
        menu.Items.Add(Item("适应窗口", "Ctrl+0", graph.Nodes.Count > 0, FitToView));
        menu.Items.Add(Item("重新加载地图", null, true, graph.ReloadMaps));
    }

    /// <summary>When the click is on a node or connection, that menu handles it and the canvas's menu stays out.</summary>
    private static bool IsInsideNodeOrLink(DependencyObject? start)
    {
        for (DependencyObject? d = start; d != null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is FrameworkElement element && element.Tag is string tag && (tag == "cmapc-node" || tag == "cmapc-link"))
                return true;
        }

        return false;
    }

    /// <summary>A menu item. <paramref name="reason"/> is the tooltip when disabled.</summary>
    private static MenuItem Item(string header, string? gesture, bool enabled, System.Action action, string? reason = null)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        if (gesture != null) item.InputGestureText = gesture;
        if (!enabled && reason != null) item.ToolTip = reason;
        item.Click += (_, _) => action();
        return item;
    }
}
