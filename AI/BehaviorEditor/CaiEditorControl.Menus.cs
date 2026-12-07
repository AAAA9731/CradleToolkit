#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CradleLoader.AI.Authoring;
using CradleToolkit.Localization;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>Context menus: the node menu is rebuilt from the current state when opened; the empty-canvas menu.</summary>
public partial class CaiEditorControl
{
    static readonly CaiNodeKind[] MenuKindOrder =
    {
        CaiNodeKind.Composite,
        CaiNodeKind.Decorator,
        CaiNodeKind.Action,
        CaiNodeKind.Condition,
        CaiNodeKind.SubTree,
    };

    // ContextMenuOpening bubbles up from the clicked element through the menu's owner only, not the ContextMenu itself, so it is attached to the owner and refills the owner's menu before opening.

    /// <summary>Right-click on a node: refills the menu of the node template Grid for this node.</summary>
    void NodeGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement owner || owner.ContextMenu is not ContextMenu menu) return;
        if (owner.DataContext is not CaiNodeViewModel node)
        {
            e.Handled = true;
            return;
        }
        if (!viewModel.SelectedNodes.Contains(node)) viewModel.SelectOnly(node.Id);
        menu.Items.Clear();
        BuildNodeMenu(menu.Items, node);
    }

    /// <summary>Right-click on empty space. Clicks on nodes also bubble here; the node menu opens then and this does nothing.</summary>
    void Editor_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement owner || owner.ContextMenu is not ContextMenu menu) return;
        if (IsInsideNode(e.OriginalSource as DependencyObject)) return;
        menu.Items.Clear();
        menu.Items.Add(Item(Strings.AI_FitToView, "Ctrl+0", true, FitToView));
        menu.Items.Add(Item(Strings.AI_ExpandAll, null, true, () => viewModel.SetCollapsedAll(false)));
        menu.Items.Add(Item(Strings.AI_CollapseAll, null, true, () => viewModel.SetCollapsedAll(true)));
        menu.Items.Add(Item(Strings.AI_AutoArrange, null, true, AutoArrange));
        menu.Items.Add(AddNodeHereItem());
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Strings.AI_PasteAsDetachedSubtree, "Ctrl+V", GetClipboardText() != null,
            () => PasteFromClipboard(null)));
    }

    void BuildNodeMenu(ItemCollection items, CaiNodeViewModel node)
    {
        string id = node.Id;
        bool isRoot = viewModel.IsRoot(id);
        bool hasParent = viewModel.HasParent(id);
        (int index, int count) = viewModel.SiblingPosition(id);
        CaiDropPlan addPlan = viewModel.PlanDrop(null, id, CaiDropPosition.Child);
        string? addReason = addPlan.IsValid ? null : addPlan.Message;

        var add = new MenuItem { Header = Strings.AI_AddChild };
        foreach (CaiNodeKind kind in MenuKindOrder)
        {
            var group = new MenuItem { Header = CaiPaletteItem.KindGroupLabel(kind) };
            foreach (CaiNodeDescriptor descriptor in viewModel.Descriptors.Where(d => d.Kind == kind))
                group.Items.Add(Item(descriptor.DisplayName, null, addPlan.IsValid,
                    () => AddChild(id, descriptor), addReason));
            add.Items.Add(group);
        }
        items.Add(add);

        var wrap = new MenuItem { Header = Strings.AI_InsertParent };
        foreach (CaiNodeKind kind in new[] { CaiNodeKind.Composite, CaiNodeKind.Decorator })
        {
            var group = new MenuItem { Header = CaiPaletteItem.KindGroupLabel(kind) };
            foreach (CaiNodeDescriptor descriptor in viewModel.Descriptors.Where(d => d.Kind == kind))
                group.Items.Add(Item(descriptor.DisplayName, null, true, () => InsertParent(id, descriptor)));
            wrap.Items.Add(group);
        }
        items.Add(wrap);
        items.Add(new Separator());

        items.Add(Item(Strings.AI_MoveLeft, null, hasParent && index > 0, () => MoveSibling(id, -1)));
        items.Add(Item(Strings.AI_MoveRight, null, hasParent && index < count - 1, () => MoveSibling(id, 1)));
        items.Add(new Separator());

        bool collapsed = node.IsCollapsed;
        items.Add(Item(collapsed ? Strings.AI_ExpandSubtree : Strings.AI_CollapseSubtree, null, node.OutputFilled,
            () => viewModel.SetCollapsed(id, !collapsed)));
        items.Add(new Separator());

        if (viewModel.TryGetSubTreeTarget(id, out string? target))
        {
            string? path = target == null ? null : viewModel.PathOfBehavior(target);
            items.Add(Item(Strings.AI_OpenBehavior, null, path != null, () => OpenBehaviorRequested?.Invoke(path!),
                target == null ? Strings.AI_SetTheBehaviorIdFirst : Strings.AI_BuiltInOrNotInThis));
            items.Add(new Separator());
        }

        items.Add(Item(Strings.AI_Copy, "Ctrl+C", true, () => CopyNode(id)));
        items.Add(Item(Strings.AI_Cut, "Ctrl+X", !isRoot, () => CutNode(id)));
        items.Add(Item(Strings.AI_PasteAsChild, "Ctrl+V", addPlan.IsValid && GetClipboardText() != null,
            () => PasteFromClipboard(id), addReason));
        items.Add(new Separator());

        items.Add(Item(Strings.AI_DetachFromParent, null, hasParent && !isRoot, () => DetachNode(id)));
        items.Add(Item(Strings.AI_Delete, "Delete", !isRoot, () => DeleteNodes(new List<string> { id })));
    }

    void AddChild(string parentId, CaiNodeDescriptor descriptor)
    {
        bool ok = viewModel.TryAddChild(parentId, descriptor, out string message);
        Report(message, !ok);
    }

    void InsertParent(string nodeId, CaiNodeDescriptor descriptor)
    {
        bool ok = viewModel.TryInsertParent(nodeId, descriptor, out string message);
        Report(message, !ok);
    }

    void MoveSibling(string nodeId, int delta)
    {
        bool ok = viewModel.TryMoveSibling(nodeId, delta, out string message);
        Report(message, !ok);
    }

    void AutoArrange()
    {
        bool ok = viewModel.AutoArrange(out string message);
        Report(message, !ok);
    }

    void DetachNode(string nodeId)
    {
        bool ok = viewModel.TryDetach(nodeId, out string message);
        Report(message, !ok);
    }

    /// <summary>Menu item. <paramref name="reason"/> is shown as a hint when disabled.</summary>
    static MenuItem Item(string header, string? gesture, bool enabled, Action action, string? reason = null)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        if (gesture != null) item.InputGestureText = gesture;
        if (!enabled && reason != null) item.ToolTip = reason;
        item.Click += (_, _) => action();
        return item;
    }
}
