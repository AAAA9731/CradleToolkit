#nullable enable
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CradleToolkit.Map.Connections;

/// <summary>
/// 右键菜单。菜单项在 ContextMenuOpening 里按当前状态重填，事件挂在拥有菜单的元素上（节点的 Grid、连线、NodifyEditor），
/// 不挂在 ContextMenu 自己身上：ContextMenu 不是 UIElement 的子树，事件从被点的元素冒泡时不会经过它。
/// 右键的 MouseUp 不标 Handled，否则 WPF 不弹菜单。
/// </summary>
public partial class CmapcEditorControl
{
    private void NodeGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement owner || owner.ContextMenu is not ContextMenu menu) return;
        if (owner.DataContext is not CmapcNodeViewModel node) return;

        menu.Items.Clear();
        menu.Items.Add(Item("Open map", null, node.FilePath != null,
            () => OpenMapRequested?.Invoke(node.FilePath!), "This map is not in the project."));
        bool hasLinks = graph.Links.Any(l => l.Source.Node == node || l.Target.Node == node);
        menu.Items.Add(Item("Remove links on this map", null, hasLinks,
            () => graph.RemoveLinksOf(node), "No links on this map."));
    }

    private void Link_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement owner || owner.ContextMenu is not ContextMenu menu) return;
        if (owner.DataContext is not CmapcLinkViewModel link) return;

        bool bothExits = link.Source.IsExit && link.Target.IsExit;
        menu.Items.Clear();
        menu.Items.Add(Item("Make one-way", null, !link.IsOneWay, () => graph.SetOneWay(link, true), "The link is already one-way."));
        menu.Items.Add(Item("Make two-way", null, link.IsOneWay && bothExits, () => graph.SetOneWay(link, false),
            "Only a link between two exits can be two-way."));
        menu.Items.Add(Item("Reverse", null, link.IsOneWay && link.Target.IsExit, () => graph.Reverse(link),
            "Only a one-way link whose landing point is an exit can be reversed."));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Delete", "Delete", true, () => graph.DeleteLinks(new[] { link })));
    }

    private void Editor_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement owner || owner.ContextMenu is not ContextMenu menu) return;
        if (IsInsideNodeOrLink(e.OriginalSource as DependencyObject)) return;

        menu.Items.Clear();
        menu.Items.Add(Item("Auto arrange", null, graph.Nodes.Count > 0, () => { graph.AutoArrange(); RequestFit(); }));
        menu.Items.Add(Item("Fit to view", "Ctrl+0", graph.Nodes.Count > 0, FitToView));
        menu.Items.Add(Item("Reload maps", null, true, graph.ReloadMaps));
    }

    /// <summary>点在节点或连线上时，那边的菜单负责，画布的不动。</summary>
    private static bool IsInsideNodeOrLink(DependencyObject? start)
    {
        for (DependencyObject? d = start; d != null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is FrameworkElement element && element.Tag is string tag && (tag == "cmapc-node" || tag == "cmapc-link"))
                return true;
        }

        return false;
    }

    /// <summary>菜单项。<paramref name="reason"/> 在禁用时作为提示。</summary>
    private static MenuItem Item(string header, string? gesture, bool enabled, System.Action action, string? reason = null)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        if (gesture != null) item.InputGestureText = gesture;
        if (!enabled && reason != null) item.ToolTip = reason;
        item.Click += (_, _) => action();
        return item;
    }
}
