#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CradleLoader.AI.Authoring;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>右键菜单：节点菜单在打开时按当前状态重建；空白画布菜单。</summary>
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

    // ContextMenuOpening 从被点的元素往上冒泡，只经过菜单的主人，不经过 ContextMenu 本身，所以挂在主人上，弹出前重填主人的菜单。

    /// <summary>节点上右键：按这个节点重填节点模板 Grid 的菜单。</summary>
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

    /// <summary>空白处右键。点在节点上时事件也冒泡到这里，那时弹的是节点菜单，这里不动。</summary>
    void Editor_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement owner || owner.ContextMenu is not ContextMenu menu) return;
        if (IsInsideNode(e.OriginalSource as DependencyObject)) return;
        menu.Items.Clear();
        menu.Items.Add(Item("适应窗口", "Ctrl+0", true, FitToView));
        menu.Items.Add(Item("全部展开", null, true, () => viewModel.SetCollapsedAll(false)));
        menu.Items.Add(Item("全部折叠", null, true, () => viewModel.SetCollapsedAll(true)));
        menu.Items.Add(Item("自动排列", null, true, AutoArrange));
        menu.Items.Add(AddNodeHereItem());
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("粘贴为独立子树", "Ctrl+V", GetClipboardText() != null,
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

        var add = new MenuItem { Header = "添加子节点" };
        foreach (CaiNodeKind kind in MenuKindOrder)
        {
            var group = new MenuItem { Header = CaiPaletteItem.KindGroupLabel(kind) };
            foreach (CaiNodeDescriptor descriptor in viewModel.Descriptors.Where(d => d.Kind == kind))
                group.Items.Add(Item(descriptor.DisplayName, null, addPlan.IsValid,
                    () => AddChild(id, descriptor), addReason));
            add.Items.Add(group);
        }
        items.Add(add);

        var wrap = new MenuItem { Header = "插入父节点" };
        foreach (CaiNodeKind kind in new[] { CaiNodeKind.Composite, CaiNodeKind.Decorator })
        {
            var group = new MenuItem { Header = CaiPaletteItem.KindGroupLabel(kind) };
            foreach (CaiNodeDescriptor descriptor in viewModel.Descriptors.Where(d => d.Kind == kind))
                group.Items.Add(Item(descriptor.DisplayName, null, true, () => InsertParent(id, descriptor)));
            wrap.Items.Add(group);
        }
        items.Add(wrap);
        items.Add(new Separator());

        items.Add(Item("左移", null, hasParent && index > 0, () => MoveSibling(id, -1)));
        items.Add(Item("右移", null, hasParent && index < count - 1, () => MoveSibling(id, 1)));
        items.Add(new Separator());

        bool collapsed = node.IsCollapsed;
        items.Add(Item(collapsed ? "展开子树" : "折叠子树", null, node.OutputFilled,
            () => viewModel.SetCollapsed(id, !collapsed)));
        items.Add(new Separator());

        if (viewModel.TryGetSubTreeTarget(id, out string? target))
        {
            string? path = target == null ? null : viewModel.PathOfBehavior(target);
            items.Add(Item("打开行为", null, path != null, () => OpenBehaviorRequested?.Invoke(path!),
                target == null ? "请先设置行为 id。" : "是内置的，或不在这个项目里。"));
            items.Add(new Separator());
        }

        items.Add(Item("复制", "Ctrl+C", true, () => CopyNode(id)));
        items.Add(Item("剪切", "Ctrl+X", !isRoot, () => CutNode(id)));
        items.Add(Item("粘贴为子节点", "Ctrl+V", addPlan.IsValid && GetClipboardText() != null,
            () => PasteFromClipboard(id), addReason));
        items.Add(new Separator());

        items.Add(Item("从父节点分离", null, hasParent && !isRoot, () => DetachNode(id)));
        items.Add(Item("删除", "Delete", !isRoot, () => DeleteNodes(new List<string> { id })));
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

    /// <summary>菜单项。<paramref name="reason"/> 在禁用时作为提示。</summary>
    static MenuItem Item(string header, string? gesture, bool enabled, Action action, string? reason = null)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        if (gesture != null) item.InputGestureText = gesture;
        if (!enabled && reason != null) item.ToolTip = reason;
        item.Click += (_, _) => action();
        return item;
    }
}
