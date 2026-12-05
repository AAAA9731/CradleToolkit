#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using CradleLoader.AI.Authoring;
using Newtonsoft.Json.Linq;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>一次拉线。<see cref="Start"/> 是源节点输出点，<see cref="End"/> 是鼠标位置，都是画布坐标。</summary>
public sealed class CaiWireSession
{
    internal CaiWireSession(string sourceId, Point start)
    {
        SourceId = sourceId;
        Start = start;
        End = start;
    }

    public string SourceId { get; }
    public Point Start { get; }
    public Point End { get; internal set; }
}

/// <summary>拖线建节点、双击/右键/面板拖放建节点、拖线挂已有节点。结构改动都走 <see cref="Apply"/>，一次一个撤销步。</summary>
public partial class CaiEditorViewModel
{
    /// <summary>开始从节点的输出点拉线。不改文档；节点不存在时返回 null。</summary>
    public CaiWireSession? BeginWire(string sourceId)
    {
        CaiNodeViewModel? node = FindNode(sourceId);
        return node == null ? null : new CaiWireSession(sourceId, node.OutputPoint);
    }

    public void UpdateWire(CaiWireSession session, Point canvasPoint) => session.End = canvasPoint;

    /// <summary>所有可建的节点，供选择框用。</summary>
    public IReadOnlyList<CaiPaletteItem> PaletteEntries => paletteItems;

    /// <summary>
    /// 把已有节点（连同子树）挂成 <paramref name="sourceId"/> 的最后一个子节点。位置不变，子节点按 x 重排。
    /// 不合法（成环、挂根、源节点是叶子或装饰节点已满）时返回 false。
    /// </summary>
    public bool AttachAt(string sourceId, string nodeId, out string message)
    {
        CaiDropPlan plan = PlanDrop(nodeId, sourceId, CaiDropPosition.Child);
        message = plan.Message;
        if (!plan.IsValid) return false;
        CaiTree tree = MainTree!;
        ApplyPlaced(tree, () =>
        {
            RemoveFromParents(tree, nodeId);
            FindIn(tree, sourceId)!.Children.Add(nodeId);
        }, pos => SortChildrenByX(FindIn(tree, sourceId)!, pos));
        SelectOnly(nodeId);
        message = $"Attached {NodeLabel(nodeId)} under {NodeLabel(sourceId)}.";
        return true;
    }

    /// <summary>
    /// 在画布坐标 <paramref name="at"/> 建新节点（节点左上角在 at）。
    /// <paramref name="parentId"/> 非空时挂成它的最后一个子节点，子节点按 x 重排；为 null 时建游离节点。
    /// </summary>
    public bool CreateNodeAt(string? parentId, CaiNodeDescriptor descriptor, Point at, out string message)
    {
        CaiTree? tree = MainTree;
        if (tree == null)
        {
            message = "The document has no main tree.";
            return false;
        }
        if (parentId != null)
        {
            CaiDropPlan plan = PlanDrop(null, parentId, CaiDropPosition.Child);
            if (!plan.IsValid)
            {
                message = plan.Message;
                return false;
            }
        }

        string nodeId = NewNodeId(descriptor.Type, null);
        ApplyPlaced(tree, () =>
        {
            var created = new CaiNode { Id = nodeId, Type = descriptor.Type, Name = descriptor.DisplayName };
            foreach (CaiPortDescriptor port in descriptor.Ports)
                if (port.DefaultValue != null) created.Ports[port.Name] = JToken.FromObject(port.DefaultValue);
            tree.Nodes.Add(created);
            if (parentId != null) FindIn(tree, parentId)!.Children.Add(nodeId);
        }, pos =>
        {
            pos[nodeId] = at;
            if (parentId != null) SortChildrenByX(FindIn(tree, parentId)!, pos);
        });
        SelectOnly(nodeId);
        message = parentId == null
            ? $"Added {descriptor.DisplayName} at the pointer. It is detached until you drag a parent's output point onto it."
            : $"Added {descriptor.DisplayName} as a child of {NodeLabel(parentId)}.";
        return true;
    }

    /// <summary>
    /// 结构改动并放置位置。自动排版的文档在这里物化：先把全部节点的当前位置写进文档（之后为手动排版），
    /// 再执行改动和 <paramref name="place"/>。
    /// </summary>
    void ApplyPlaced(CaiTree tree, Action change, Action<Dictionary<string, Point>> place)
    {
        Dictionary<string, Point> pos = CurrentPositions(tree);
        Apply(() =>
        {
            manualLayout = true;
            change();
            place(pos);
            StorePositions(pos);
        });
    }
}
