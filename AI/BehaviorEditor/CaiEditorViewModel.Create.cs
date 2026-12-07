#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using CradleLoader.AI.Authoring;
using Newtonsoft.Json.Linq;
using CradleToolkit.Localization;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>One wire drag. <see cref="Start"/> is the source node's output point, <see cref="End"/> the mouse position, both in canvas coordinates.</summary>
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

/// <summary>Creating nodes by wire drag, by double-click/right-click/palette drop, and attaching existing nodes by wire drag. Structural changes all go through <see cref="Apply"/>, one undo step each.</summary>
public partial class CaiEditorViewModel
{
    /// <summary>Starts a wire from a node's output point. Does not change the document; returns null when the node does not exist.</summary>
    public CaiWireSession? BeginWire(string sourceId)
    {
        CaiNodeViewModel? node = FindNode(sourceId);
        return node == null ? null : new CaiWireSession(sourceId, node.OutputPoint);
    }

    public void UpdateWire(CaiWireSession session, Point canvasPoint) => session.End = canvasPoint;

    /// <summary>All creatable nodes, for the picker.</summary>
    public IReadOnlyList<CaiPaletteItem> PaletteEntries => paletteItems;

    /// <summary>
    /// Attaches an existing node (with its subtree) as the last child of <paramref name="sourceId"/>. Position unchanged; children reordered by x.
    /// Returns false when invalid (cycle, attaching the root, source is a leaf, or a decorator already has its child).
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
        message = string.Format(Strings.AI_AttachedUnder, NodeLabel(nodeId), NodeLabel(sourceId));
        return true;
    }

    /// <summary>
    /// Creates a new node at canvas coordinates <paramref name="at"/> (node top-left at at).
    /// When <paramref name="parentId"/> is set, attaches it as that node's last child and reorders children by x; when null, creates a detached node.
    /// </summary>
    public bool CreateNodeAt(string? parentId, CaiNodeDescriptor descriptor, Point at, out string message)
    {
        CaiTree? tree = MainTree;
        if (tree == null)
        {
            message = Strings.AI_TheDocumentHasNoMainTree;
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
            ? string.Format(Strings.AI_AddedAtThePointerItIs, descriptor.DisplayName)
            : string.Format(Strings.AI_AddedAsAChildOf, descriptor.DisplayName, NodeLabel(parentId));
        return true;
    }

    /// <summary>
    /// Applies a structural change and placement. Auto-layout documents are materialized here: current positions of all nodes are written to the document first (manual layout from then on),
    /// then the change and <paramref name="place"/> run.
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
