#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using CradleLoader.AI.Authoring;
using CradleToolkit.Localization;

namespace CradleToolkit.AI.BehaviorEditor;

public enum CaiDropPosition
{
    /// <summary>As the last child of the target node.</summary>
    Child,

    /// <summary>Inserted to the left of the target node, under the same parent.</summary>
    Before,

    /// <summary>Inserted to the right of the target node, under the same parent.</summary>
    After,
}

/// <summary>Result of a structural operation check. <see cref="Index"/> is the insertion position in the parent's Children, not counting the moved node itself.</summary>
public sealed class CaiDropPlan
{
    public CaiDropPlan(bool isValid, string message, string? parentId, int index)
    {
        IsValid = isValid;
        Message = message;
        ParentId = parentId;
        Index = index;
    }

    public bool IsValid { get; }
    public string Message { get; }
    public string? ParentId { get; }
    public int Index { get; }
}

/// <summary>
/// Document state and structural operations. Call <see cref="Sync"/> after changing the model: recomputes the layout, reuses existing node view models, and adds/removes only what changed.
/// Undo uses whole-JSON snapshots.
/// </summary>
public sealed partial class CaiEditorViewModel : CaiNotifyObject
{
    public const string LiteralChoice = "(literal)";

    readonly CaiNodeCatalog catalog = CaiNodeCatalog.CreateBuiltIn();
    readonly CaiProjectBehaviors behaviors = new CaiProjectBehaviors();
    readonly Stack<string> undo = new Stack<string>();
    readonly Stack<string> redo = new Stack<string>();
    readonly ObservableCollection<CaiPaletteItem> paletteItems = new ObservableCollection<CaiPaletteItem>();
    readonly Dictionary<string, CaiConnectionViewModel> connectionsByKey = new Dictionary<string, CaiConnectionViewModel>(StringComparer.Ordinal);
    CaiNodeViewModel? selectedNode;
    bool syncing;
    bool manualLayout;
    bool isDirty;
    int errorCount;
    int warningCount;
    string? firstError;
    string status = string.Empty;

    public CaiEditorViewModel()
    {
        Document = CreateNew("behavior");
        Palette = new ListCollectionView(paletteItems);
        Palette.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CaiPaletteItem.Group)));
        Palette.SortDescriptions.Add(new SortDescription(nameof(CaiPaletteItem.GroupOrder), ListSortDirection.Ascending));
        Palette.SortDescriptions.Add(new SortDescription(nameof(CaiPaletteItem.DisplayName), ListSortDirection.Ascending));
        foreach (CaiNodeDescriptor descriptor in catalog.Descriptors) paletteItems.Add(new CaiPaletteItem(descriptor));
        SelectedNodes.CollectionChanged += (_, _) => OnSelectionChanged();
        Sync();
    }

    /// <summary>Raised when the editor's IsDirty changes.</summary>
    public event EventHandler? DirtyChanged;

    public CaiDocument Document { get; private set; }
    public ObservableCollection<CaiNodeViewModel> Nodes { get; } = new ObservableCollection<CaiNodeViewModel>();
    public ObservableCollection<CaiConnectionViewModel> Connections { get; } = new ObservableCollection<CaiConnectionViewModel>();

    /// <summary>Bound to NodifyEditor.SelectedItems. The canvas selection is this collection.</summary>
    public ObservableCollection<object> SelectedNodes { get; } = new ObservableCollection<object>();
    public ObservableCollection<CaiDiagnosticItem> Diagnostics { get; } = new ObservableCollection<CaiDiagnosticItem>();
    public ObservableCollection<CaiPortRowViewModel> PortRows { get; } = new ObservableCollection<CaiPortRowViewModel>();
    public ObservableCollection<CaiParameterRowViewModel> ParameterRows { get; } = new ObservableCollection<CaiParameterRowViewModel>();
    public ListCollectionView Palette { get; }
    public IEnumerable<CaiNodeDescriptor> Descriptors => catalog.Descriptors;

    /// <summary>The last node in the selection, shown by the inspector.</summary>
    public CaiNodeViewModel? SelectedNode => selectedNode;

    public bool IsDirty { get => isDirty; private set => SetField(ref isDirty, value); }
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public bool CanSave => errorCount == 0;
    public int ErrorCount => errorCount;
    public int WarningCount => warningCount;
    public string Status { get => status; set => SetField(ref status, value); }

    /// <summary>Returns why saving is blocked when the structure has errors; null when saving is possible.</summary>
    public string? SaveBlockedReason => errorCount == 0 ? null : string.Format(Strings.AI_CannotSaveErrorSFirst, errorCount, firstError);

    public IReadOnlyList<string> BindingKeys => Document.BehaviorParameters.Keys.ToList();

    public static CaiDocument CreateNew(string id)
    {
        var document = new CaiDocument { Id = string.IsNullOrWhiteSpace(id) ? "behavior" : id, MainTree = "main" };
        var root = new CaiNode { Id = "root", Type = "Sequence", Name = "Root" };
        document.Trees.Add(new CaiTree { Id = "main", Root = root.Id, Nodes = new List<CaiNode> { root } });
        return document;
    }

    /// <summary>Full path of the current file; null for a new unsaved file.</summary>
    public string? SourcePath => behaviors.SelfPath;

    /// <summary>Sets the current file, which determines the project folder and behavior table. Call before <see cref="Load"/>.</summary>
    public void SetSourcePath(string? path) => behaviors.Locate(path);

    /// <summary>Rereads the project's behavior table and revalidates. Call after saving.</summary>
    public void Revalidate() => Sync();

    /// <summary>Returns true when the node is a SubTree, with <paramref name="target"/> the behavior id it references (null when the port has no string).</summary>
    public bool TryGetSubTreeTarget(string nodeId, out string? target)
    {
        CaiNode? node = FindModel(nodeId);
        target = node == null ? null : CaiValidator.SubTreeTarget(node);
        return node != null && node.Type == "SubTree";
    }

    /// <summary>File path of a behavior id in the project; null for built-in or not found.</summary>
    public string? PathOfBehavior(string id) => behaviors.PathOf(id);

    public void Load(CaiDocument document)
    {
        Document = document;
        undo.Clear();
        redo.Clear();
        RecomputeManualLayout();
        NormalizeEditorState();
        RebuildParameterRows();
        SelectOnly(null);
        Sync();
        IsDirty = false;
        OnHistoryChanged();
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Called before saving: tidies editor state and returns the document to save.</summary>
    public CaiDocument PrepareForSave()
    {
        NormalizeEditorState();
        return Document;
    }

    public void MarkSaved()
    {
        IsDirty = false;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    public void FilterPalette(string? text)
    {
        string search = (text ?? string.Empty).Trim();
        if (search.Length == 0)
        {
            Palette.Filter = null;
        }
        else
        {
            Palette.Filter = o => o is CaiPaletteItem item &&
                (item.Type.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 item.DisplayName.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0);
        }
        Palette.Refresh();
    }

    public void SetStatus(string text) => Status = text;

    // ---------- Selection ----------

    public void SelectOnly(string? id)
    {
        CaiNodeViewModel? node = id == null ? null : FindNode(id);
        SelectedNodes.Clear();
        if (node != null) SelectedNodes.Add(node);
    }

    public CaiNodeViewModel? FindNode(string id) => Nodes.FirstOrDefault(n => n.Id == id);

    void OnSelectionChanged()
    {
        if (!syncing) UpdateSelection();
    }

    void UpdateSelection()
    {
        selectedNode = SelectedNodes.OfType<CaiNodeViewModel>().LastOrDefault();
        OnPropertyChanged(nameof(SelectedNode));
        RebuildInspector();
    }

    // ---------- Queries ----------

    public bool IsRoot(string nodeId) => MainTree?.Root == nodeId;

    public bool HasParent(string nodeId) => MainTree is CaiTree tree && ParentOf(tree, nodeId) != null;

    public bool IsCollapsed(string nodeId)
        => Document.Editor.Nodes.TryGetValue(nodeId, out CaiNodeLayout? layout) && layout != null && layout.Collapsed;

    /// <summary>Position among siblings (from 0) and the sibling count; (0, 1) when there is no parent.</summary>
    public (int Index, int Count) SiblingPosition(string nodeId)
    {
        CaiNode? owner = MainTree is CaiTree tree ? ParentOf(tree, nodeId) : null;
        if (owner == null) return (0, 1);
        return (owner.Children.IndexOf(nodeId), owner.Children.Count);
    }

    /// <summary>Number of nodes in the subtree, including itself.</summary>
    public int SubtreeSize(string nodeId)
    {
        CaiTree? tree = MainTree;
        if (tree == null || FindIn(tree, nodeId) == null) return 0;
        return Collect(IndexNodes(tree), nodeId).Count;
    }

    public int DescendantCount(string nodeId) => Math.Max(0, SubtreeSize(nodeId) - 1);

    public string NodeLabel(string nodeId)
    {
        CaiNode? node = FindModel(nodeId);
        if (node == null) return nodeId;
        return string.IsNullOrWhiteSpace(node.Name) ? node.Type : node.Name!;
    }

    // ---------- Placement checks ----------

    /// <summary>
    /// Checks placing <paramref name="movingId"/> (a new node when null) at <paramref name="position"/> of
    /// <paramref name="targetId"/>. Rules: the root cannot move; leaves cannot have children; a decorator that already has a child refuses; a node cannot go into its own subtree.
    /// </summary>
    public CaiDropPlan PlanDrop(string? movingId, string targetId, CaiDropPosition position)
    {
        CaiTree? tree = MainTree;
        if (tree == null) return Invalid(Strings.AI_TheDocumentHasNoMainTree);
        Dictionary<string, CaiNode> nodes = IndexNodes(tree);
        if (!nodes.ContainsKey(targetId)) return Invalid(Strings.AI_TheDropTargetDoesNotExist);
        if (movingId != null)
        {
            if (!nodes.ContainsKey(movingId)) return Invalid(Strings.AI_TheNodeToMoveDoesNot);
            if (movingId == tree.Root) return Invalid(Strings.AI_TheRootCannotBeMovedOr);
            if (movingId == targetId) return Invalid(Strings.AI_ANodeCannotBeDroppedOnto);
        }

        string parentId;
        if (position == CaiDropPosition.Child)
        {
            parentId = targetId;
        }
        else
        {
            CaiNode? owner = ParentOf(tree, targetId);
            if (owner == null)
            {
                return Invalid(targetId == tree.Root
                    ? Strings.AI_TheRootHasNoParentTo
                    : Strings.AI_ADetachedNodeHasNoParent);
            }
            parentId = owner.Id;
        }

        CaiNode parent = nodes[parentId];
        CaiNodeDescriptor? parentDescriptor = Describe(parent.Type);
        if (parentDescriptor == null) return Invalid(string.Format(Strings.AI_UnknownNodeType, parent.Type));
        if (parentDescriptor.Kind == CaiNodeKind.Action || parentDescriptor.Kind == CaiNodeKind.Condition ||
            parentDescriptor.Kind == CaiNodeKind.SubTree)
            return Invalid(string.Format(Strings.AI_IsALeafAndCannotHave, NodeLabelOf(parent)));
        if (parentDescriptor.Kind == CaiNodeKind.Decorator && parent.Children.Count > 0)
            return Invalid(string.Format(Strings.AI_AlreadyHasAChildDeleteThat, NodeLabelOf(parent)));
        if (movingId != null && Collect(nodes, movingId).Contains(parentId))
            return Invalid(Strings.AI_ANodeCannotBeDroppedInto);

        List<string> rest = parent.Children.Where(c => c != movingId).ToList();
        int index;
        if (position == CaiDropPosition.Child)
        {
            index = rest.Count;
        }
        else
        {
            int at = rest.IndexOf(targetId);
            if (at < 0) return Invalid(Strings.AI_TheDropTargetIsNotA);
            index = position == CaiDropPosition.Before ? at : at + 1;
        }

        string where = position == CaiDropPosition.Child
            ? string.Format(Strings.AI_AsLastChildOfNode, NodeLabelOf(parent))
            : string.Format(position == CaiDropPosition.Before ? Strings.AI_BeforeNodeUnder : Strings.AI_AfterNodeUnder, NodeLabelOf(nodes[targetId]), NodeLabelOf(parent));
        return new CaiDropPlan(true, Strings.AI_Drop + where, parentId, index);
    }

    // ---------- Structural operations ----------

    /// <summary>Moves an existing node (movingId set) or places a new one (descriptor set). Selects the node on success.</summary>
    public bool TryDrop(string? movingId, CaiNodeDescriptor? descriptor, string targetId, CaiDropPosition position, out string message)
    {
        CaiDropPlan plan = PlanDrop(movingId, targetId, position);
        message = plan.Message;
        if (!plan.IsValid) return false;
        CaiTree tree = MainTree!;
        string parentId = plan.ParentId!;
        int index = plan.Index;
        string nodeId = movingId ?? string.Empty;
        ApplyWithLayout(tree, () =>
        {
            if (descriptor != null)
            {
                nodeId = NewNodeId(descriptor.Type, null);
                var created = new CaiNode { Id = nodeId, Type = descriptor.Type, Name = descriptor.DisplayName };
                foreach (CaiPortDescriptor port in descriptor.Ports)
                    if (port.DefaultValue != null) created.Ports[port.Name] = JToken.FromObject(port.DefaultValue);
                tree.Nodes.Add(created);
            }
            else
            {
                RemoveFromParents(tree, nodeId);
            }
            CaiNode parent = FindIn(tree, parentId)!;
            parent.Children.Insert(Math.Min(index, parent.Children.Count), nodeId);
        }, pos => PlaceDropped(tree, pos, nodeId, descriptor != null, parentId, position));
        SelectOnly(nodeId);
        return true;
    }

    public bool TryAddChild(string parentId, CaiNodeDescriptor descriptor, out string message)
        => TryDrop(null, descriptor, parentId, CaiDropPosition.Child, out message);

    /// <summary>Inserts a decorator or composite between a node and its parent, wrapping the node. When the root is wrapped, the new node becomes the root.</summary>
    public bool TryInsertParent(string nodeId, CaiNodeDescriptor descriptor, out string message)
    {
        CaiTree? tree = MainTree;
        if (tree == null || FindIn(tree, nodeId) == null) return Fail(out message, Strings.AI_TheNodeDoesNotExist);
        if (descriptor.Kind != CaiNodeKind.Composite && descriptor.Kind != CaiNodeKind.Decorator)
            return Fail(out message, Strings.AI_OnlyCompositeOrDecoratorNodesCan);

        CaiTree target = tree;
        CaiNode? owner = ParentOf(tree, nodeId);
        string wrapperId = NewNodeId(descriptor.Type, null);
        ApplyWithLayout(target, () =>
        {
            var wrapper = new CaiNode { Id = wrapperId, Type = descriptor.Type, Name = descriptor.DisplayName };
            wrapper.Children.Add(nodeId);
            target.Nodes.Add(wrapper);
            if (owner != null)
            {
                owner.Children[owner.Children.IndexOf(nodeId)] = wrapperId;
            }
            else if (target.Root == nodeId)
            {
                target.Root = wrapperId;
            }
        }, pos => PlaceWrapper(target, pos, nodeId, wrapperId));
        SelectOnly(wrapperId);
        message = string.Format(Strings.AI_WrappedIn, NodeLabel(nodeId), descriptor.DisplayName);
        return true;
    }

    /// <summary>Disconnects from the parent; the subtree becomes detached. The root cannot be disconnected.</summary>
    public bool TryDetach(string nodeId, out string message)
    {
        CaiTree? tree = MainTree;
        if (tree == null || FindIn(tree, nodeId) == null) return Fail(out message, Strings.AI_TheNodeDoesNotExist);
        if (nodeId == tree.Root) return Fail(out message, Strings.AI_TheRootCannotBeDetached);
        if (ParentOf(tree, nodeId) == null) return Fail(out message, Strings.AI_TheNodeIsAlreadyDetached);

        CaiTree target = tree;
        Apply(() => RemoveFromParents(target, nodeId));
        SelectOnly(nodeId);
        message = Strings.AI_DetachedAttachItAgainOrDelete;
        return true;
    }

    /// <summary>Deletes these nodes and their subtrees. The root cannot be deleted. The caller handles confirmation.</summary>
    public bool TryDelete(IReadOnlyCollection<string> nodeIds, out string message)
    {
        CaiTree? tree = MainTree;
        if (tree == null) return Fail(out message, Strings.AI_TheDocumentHasNoMainTree);
        if (nodeIds.Contains(tree.Root)) return Fail(out message, Strings.AI_TheRootCannotBeDeleted);

        Dictionary<string, CaiNode> nodes = IndexNodes(tree);
        var doomed = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in nodeIds)
            if (nodes.ContainsKey(id)) doomed.UnionWith(Collect(nodes, id));
        if (doomed.Count == 0) return Fail(out message, Strings.AI_NothingToDelete);

        Apply(() =>
        {
            foreach (CaiNode node in tree.Nodes) node.Children.RemoveAll(doomed.Contains);
            tree.Nodes.RemoveAll(n => doomed.Contains(n.Id));
            foreach (string id in doomed) Document.Editor.Nodes.Remove(id);
        });
        message = string.Format(Strings.AI_DeletedNodeS, doomed.Count);
        return true;
    }

    public bool TryMoveSibling(string nodeId, int delta, out string message)
    {
        CaiTree? tree = MainTree;
        CaiNode? owner = tree == null ? null : ParentOf(tree, nodeId);
        if (tree == null || owner == null) return Fail(out message, Strings.AI_OnlyChildrenCanMoveAmongSiblings);

        CaiTree target = tree;
        CaiNode parent = owner;
        int from = parent.Children.IndexOf(nodeId);
        int to = Math.Max(0, Math.Min(parent.Children.Count - 1, from + delta));
        if (to == from) return Fail(out message, Strings.AI_AlreadyAtTheEdge);

        List<string> oldOrder = parent.Children.ToList();
        ApplyWithLayout(target, () =>
        {
            parent.Children.RemoveAt(from);
            parent.Children.Insert(to, nodeId);
        }, pos => ReflowSiblings(target, pos, oldOrder, parent.Children));
        SelectOnly(nodeId);
        message = string.Format(Strings.AI_MovedToPositionOf, to + 1, parent.Children.Count);
        return true;
    }

    public void SetCollapsed(string nodeId, bool collapsed)
    {
        CaiTree? tree = MainTree;
        CaiNode? node = tree == null ? null : FindIn(tree, nodeId);
        if (tree == null || node == null || node.Children.Count == 0 || IsCollapsed(nodeId) == collapsed) return;
        ApplyWithLayout(tree, () => SetCollapsedFlag(nodeId, collapsed));
    }

    public void SetCollapsedAll(bool collapsed)
    {
        CaiTree? tree = MainTree;
        if (tree == null) return;
        List<string> targets = tree.Nodes
            .Where(n => n.Children.Count > 0 && IsCollapsed(n.Id) != collapsed)
            .Select(n => n.Id)
            .ToList();
        if (targets.Count == 0) return;
        ApplyWithLayout(tree, () =>
        {
            foreach (string id in targets) SetCollapsedFlag(id, collapsed);
        });
    }

    public bool TrySetNodeText(string nodeId, string? name, string? description, out string message)
    {
        CaiNode? node = FindModel(nodeId);
        if (node == null) return Fail(out message, Strings.AI_TheNodeDoesNotExist);
        CaiNode target = node;
        string? newName = Blank(name);
        string? newDescription = Blank(description);
        message = string.Empty;
        if (target.Name == newName && target.Description == newDescription) return true;
        Apply(() =>
        {
            target.Name = newName;
            target.Description = newDescription;
        });
        return true;
    }

    /// <summary>Parses the text by port type and writes it. Empty text removes the port.</summary>
    public bool TrySetPortFromText(string nodeId, string portName, CaiPortEditKind kind, string text,
        double? minimum, double? maximum, out string message)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0) return TrySetPortValue(nodeId, portName, null, out message);

        JToken? value;
        if (IsBindingText(trimmed))
        {
            value = new JValue(trimmed);
        }
        else
        {
            switch (kind)
            {
                case CaiPortEditKind.Number:
                    if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ||
                        double.IsNaN(number) || double.IsInfinity(number))
                        return Fail(out message, Strings.AI_EnterANumberOrABehavior);
                    if ((minimum.HasValue && number < minimum.Value) || (maximum.HasValue && number > maximum.Value))
                        return Fail(out message, RangeText(minimum, maximum));
                    value = new JValue(number);
                    break;
                case CaiPortEditKind.Integer:
                    if (!long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer))
                        return Fail(out message, Strings.AI_EnterAnIntegerOrABehavior);
                    if ((minimum.HasValue && integer < minimum.Value) || (maximum.HasValue && integer > maximum.Value))
                        return Fail(out message, RangeText(minimum, maximum));
                    value = new JValue(integer);
                    break;
                case CaiPortEditKind.String:
                case CaiPortEditKind.Enum:
                    value = new JValue(trimmed);
                    break;
                case CaiPortEditKind.Raw:
                    try
                    {
                        value = JToken.Parse(trimmed);
                    }
                    catch (JsonException ex)
                    {
                        return Fail(out message, ex.Message);
                    }
                    break;
                default:
                    return Fail(out message, Strings.AI_ThisPortCannotBeEditedAs);
            }
        }
        return TrySetPortValue(nodeId, portName, value, out message);
    }

    /// <summary>Writes a port value directly; removes the port when <paramref name="value"/> is null. No undo step when the value is unchanged.</summary>
    public bool TrySetPortValue(string nodeId, string portName, JToken? value, out string message)
    {
        CaiNode? node = FindModel(nodeId);
        if (node == null) return Fail(out message, Strings.AI_TheNodeDoesNotExist);
        CaiNode target = node;
        bool same = target.Ports.TryGetValue(portName, out JToken? current)
            ? value != null && JToken.DeepEquals(current!, value)
            : value == null;
        message = string.Empty;
        if (same) return true;
        Apply(() =>
        {
            if (value == null) target.Ports.Remove(portName);
            else target.Ports[portName] = value;
        });
        return true;
    }

    /// <summary>Binds the port to behavior parameter <paramref name="choice"/>, or clears the binding with <see cref="LiteralChoice"/>.</summary>
    public bool TrySetPortBinding(string nodeId, string portName, string choice, out string message)
    {
        if (choice == LiteralChoice) return TrySetPortValue(nodeId, portName, null, out message);
        if (!Document.BehaviorParameters.ContainsKey(choice))
            return Fail(out message, string.Format(Strings.AI_UnknownBehaviorParameter, choice));
        return TrySetPortValue(nodeId, portName, new JValue("{behavior." + choice + "}"), out message);
    }

    public void AddParameterRow()
        => ParameterRows.Add(new CaiParameterRowViewModel(string.Empty, "number", string.Empty, string.Empty));

    public void RemoveParameterRow(CaiParameterRowViewModel row) => ParameterRows.Remove(row);

    /// <summary>Writes the behavior parameter table back to the document. Does not write when a key is empty or duplicated, and returns the reason.</summary>
    public bool TrySetBehaviorParameters(out string message)
    {
        var result = new Dictionary<string, CaiBehaviorParameter>(StringComparer.Ordinal);
        foreach (CaiParameterRowViewModel row in ParameterRows)
        {
            string key = (row.Key ?? string.Empty).Trim();
            if (key.Length == 0) return Fail(out message, Strings.AI_EveryBehaviorParameterNeedsAKey);
            if (result.ContainsKey(key)) return Fail(out message, string.Format(Strings.AI_DuplicateBehaviorParameter, key));
            result.Add(key, new CaiBehaviorParameter
            {
                Type = row.TypeName,
                Default = ParseDefault(row.TypeName, row.DefaultText),
                Description = Blank(row.Description),
            });
        }

        message = string.Empty;
        if (JsonConvert.SerializeObject(result) == JsonConvert.SerializeObject(Document.BehaviorParameters)) return true;
        Apply(() => Document.BehaviorParameters = result);
        return true;
    }

    // ---------- Clipboard ----------

    /// <summary>Clipboard text of a subtree; null when the node does not exist.</summary>
    public string? CopySubtree(string nodeId)
    {
        CaiTree? tree = MainTree;
        if (tree == null || FindIn(tree, nodeId) == null) return null;
        return CaiSubtreeFragment.Create(nodeId, tree.Nodes, Collect(IndexNodes(tree), nodeId));
    }

    /// <summary>
    /// Pastes as the last child of <paramref name="parentId"/>; as a detached subtree when null.
    /// New nodes get new ids that do not clash with existing nodes.
    /// </summary>
    public bool TryPaste(string? parentId, string? json, out string message)
    {
        CaiTree? tree = MainTree;
        if (tree == null) return Fail(out message, Strings.AI_TheDocumentHasNoMainTree);
        if (!CaiSubtreeFragment.TryParse(json, out CaiSubtreeFragment? fragment, out string error))
            return Fail(out message, error);
        if (parentId != null)
        {
            CaiDropPlan plan = PlanDrop(null, parentId, CaiDropPosition.Child);
            if (!plan.IsValid) return Fail(out message, plan.Message);
        }

        CaiSubtreeFragment source = fragment!;
        var reserved = new HashSet<string>(StringComparer.Ordinal);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (CaiNode node in source.Nodes)
        {
            string id = NewNodeId(node.Type, reserved);
            reserved.Add(id);
            map.Add(node.Id, id);
        }

        var pasted = new List<CaiNode>();
        foreach (CaiNode node in source.Nodes)
        {
            var copy = new CaiNode { Id = map[node.Id], Type = node.Type, Name = node.Name, Description = node.Description };
            foreach (KeyValuePair<string, JToken> port in node.Ports) copy.Ports[port.Key] = port.Value.DeepClone();
            foreach (string child in node.Children)
                if (map.TryGetValue(child, out string mapped)) copy.Children.Add(mapped);
            pasted.Add(copy);
        }

        string rootId = map[source.Root];
        CaiTree target = tree;
        CaiNode? parent = parentId == null ? null : FindIn(tree, parentId);
        ApplyWithLayout(target, () =>
        {
            target.Nodes.AddRange(pasted);
            if (parent != null) parent.Children.Add(rootId);
        }, pos =>
        {
            if (parent != null) PlaceDropped(target, pos, rootId, true, parent.Id, CaiDropPosition.Child);
            else PlaceDetached(target, pos, rootId);
        });
        SelectOnly(rootId);
        message = string.Format(Strings.AI_PastedNodeS, pasted.Count);
        return true;
    }

    // ---------- Undo ----------

    public void Undo()
    {
        if (undo.Count == 0) return;
        redo.Push(CaiJson.Serialize(Document));
        RestoreSnapshot(undo.Pop());
    }

    public void Redo()
    {
        if (redo.Count == 0) return;
        undo.Push(CaiJson.Serialize(Document));
        RestoreSnapshot(redo.Pop());
    }

    void RestoreSnapshot(string json)
    {
        Document = CaiJson.Parse(json);
        RecomputeManualLayout();
        NormalizeEditorState();
        RebuildParameterRows();
        MarkDirty();
        Sync();
        OnHistoryChanged();
    }

    // ---------- Internal ----------

    CaiTree? MainTree => Document.Trees.FirstOrDefault(t => t.Id == Document.MainTree);

    CaiNode? FindModel(string id) => MainTree is CaiTree tree ? FindIn(tree, id) : null;

    /// <summary>Every change goes through here: snapshot first, then change, then sync.</summary>
    void Apply(Action change)
    {
        undo.Push(CaiJson.Serialize(Document));
        redo.Clear();
        change();
        MarkDirty();
        Sync();
        OnHistoryChanged();
    }

    void OnHistoryChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
    }

    void MarkDirty()
    {
        if (IsDirty) return;
        IsDirty = true;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    void SetCollapsedFlag(string id, bool collapsed)
    {
        if (!collapsed && !manualLayout)
        {
            Document.Editor.Nodes.Remove(id);
            return;
        }
        if (!Document.Editor.Nodes.TryGetValue(id, out CaiNodeLayout? layout) || layout == null)
        {
            layout = new CaiNodeLayout();
            Document.Editor.Nodes[id] = layout;
        }
        layout.Collapsed = collapsed;
    }

    /// <summary>
    /// Keeps editor state only for nodes that still exist. Manual layout keeps all coordinates; auto layout keeps only collapse marks, with coordinates 0.
    /// </summary>
    void NormalizeEditorState()
    {
        HashSet<string> known = KnownIds();
        var kept = new Dictionary<string, CaiNodeLayout>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, CaiNodeLayout> pair in Document.Editor.Nodes)
        {
            CaiNodeLayout? layout = pair.Value;
            if (layout == null || !known.Contains(pair.Key)) continue;
            if (!manualLayout && !layout.Collapsed) continue;
            kept[pair.Key] = new CaiNodeLayout
            {
                X = manualLayout ? layout.X : 0,
                Y = manualLayout ? layout.Y : 0,
                Collapsed = layout.Collapsed,
            };
        }
        Document.Editor.Nodes = kept;
    }

    /// <summary>Manual layout when any known node has an entry with nonzero coordinates. Old and new files have all coordinates 0 and use auto layout.</summary>
    void RecomputeManualLayout()
    {
        HashSet<string> known = KnownIds();
        manualLayout = Document.Editor.Nodes.Any(pair => pair.Value != null && known.Contains(pair.Key) &&
                                                          (pair.Value.X != 0 || pair.Value.Y != 0));
    }

    HashSet<string> KnownIds()
        => new HashSet<string>(Document.Trees.SelectMany(t => t.Nodes).Select(n => n.Id), StringComparer.Ordinal);

    void RebuildParameterRows()
    {
        ParameterRows.Clear();
        foreach (KeyValuePair<string, CaiBehaviorParameter> pair in Document.BehaviorParameters)
            ParameterRows.Add(new CaiParameterRowViewModel(pair.Key, pair.Value.Type,
                DefaultTextOf(pair.Value.Default), pair.Value.Description ?? string.Empty));
    }

    void RebuildInspector()
    {
        PortRows.Clear();
        if (selectedNode == null) return;
        CaiNode? model = FindModel(selectedNode.Id);
        if (model == null) return;

        CaiNodeDescriptor? descriptor = Describe(model.Type);
        if (descriptor != null)
        {
            foreach (CaiPortDescriptor port in descriptor.Ports)
            {
                model.Ports.TryGetValue(port.Name, out JToken? value);
                bool isBehaviorRef = model.Type == "SubTree" && port.Name == CaiValidator.SubTreeBehaviorPort;
                var options = port.EnumValues.Count > 0 ? port.EnumValues.ToList() : null;
                var row = new CaiPortRowViewModel(this, model.Id, port.Name, port.Type, port.Required, true, value,
                    options, port.Description, port.Minimum, port.Maximum, isBehaviorRef);
                if (isBehaviorRef) row.SetBehaviorOptions(behaviors.Options(Document.Id));
                PortRows.Add(row);
            }
        }
        foreach (KeyValuePair<string, JToken> pair in model.Ports)
            if (descriptor == null || !descriptor.Ports.Any(p => p.Name == pair.Key))
                PortRows.Add(new CaiPortRowViewModel(this, model.Id, pair.Key, "raw", false, false, pair.Value, null,
                    string.Empty, null, null));
    }

    /// <summary>
    /// Recomputes layout and diagnostics from the document and syncs node and wire view models. Existing node view models are reused by id;
    /// only what changed is added or removed, and the selection is kept.
    /// </summary>
    void Sync()
    {
        syncing = true;
        try
        {
            CaiTree? tree = MainTree;
            List<CaiNode> models = tree?.Nodes ?? new List<CaiNode>();
            var positions = new CaiPositions(models, tree?.Root, IsCollapsed, manualLayout, Document.Editor.Nodes);
            Dictionary<string, Point> shown = positions.Visible.Positions;

            var firstById = new Dictionary<string, CaiNode>(StringComparer.Ordinal);
            foreach (CaiNode node in models)
                if (!string.IsNullOrEmpty(node.Id) && !firstById.ContainsKey(node.Id)) firstById.Add(node.Id, node);

            var parentIdOf = new Dictionary<string, string>(StringComparer.Ordinal);
            var indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, CaiNode> pair in firstById)
            {
                for (int i = 0; i < pair.Value.Children.Count; i++)
                {
                    string child = pair.Value.Children[i];
                    if (parentIdOf.ContainsKey(child)) continue;
                    parentIdOf.Add(child, pair.Key);
                    indexOf.Add(child, i);
                }
            }

            RefreshDiagnostics(out Dictionary<string, List<string>> errorsByNode, out Dictionary<string, List<string>> warningsByNode);

            for (int i = Nodes.Count - 1; i >= 0; i--)
            {
                if (shown.ContainsKey(Nodes[i].Id)) continue;
                SelectedNodes.Remove(Nodes[i]);
                Nodes.RemoveAt(i);
            }

            var vms = new Dictionary<string, CaiNodeViewModel>(StringComparer.Ordinal);
            foreach (CaiNodeViewModel vm in Nodes) vms[vm.Id] = vm;
            foreach (KeyValuePair<string, Point> pair in shown)
            {
                CaiNode model = firstById[pair.Key];
                if (!vms.ContainsKey(pair.Key))
                {
                    var created = new CaiNodeViewModel(pair.Key);
                    vms.Add(pair.Key, created);
                    Nodes.Add(created);
                }

                CaiNodeDescriptor? descriptor = Describe(model.Type);
                bool hasOutput = descriptor != null &&
                                 (descriptor.Kind == CaiNodeKind.Composite || descriptor.Kind == CaiNodeKind.Decorator);
                bool collapsed = IsCollapsed(model.Id);
                vms[pair.Key].Update(new CaiNodeState
                {
                    Model = model,
                    TypeLabel = descriptor?.DisplayName ?? model.Type,
                    TypeDescription = descriptor?.Description ?? string.Empty,
                    KindName = KindNameOf(descriptor),
                    Index = indexOf.TryGetValue(model.Id, out int at) ? (int?)(at + 1) : null,
                    IsRoot = tree != null && model.Id == tree.Root,
                    IsDetached = !positions.Visible.Reachable.Contains(model.Id),
                    HasOutput = hasOutput,
                    IsCollapsed = collapsed,
                    HiddenCount = collapsed ? DescendantCount(model.Id) : 0,
                    ErrorText = JoinOrNull(errorsByNode, model.Id),
                    WarningText = JoinOrNull(warningsByNode, model.Id),
                });
                vms[pair.Key].Location = positions.Of(pair.Key);
            }

            SyncConnections(shown, firstById, parentIdOf);
        }
        finally
        {
            syncing = false;
        }
        UpdateSelection();
    }

    void RefreshDiagnostics(out Dictionary<string, List<string>> errorsByNode, out Dictionary<string, List<string>> warningsByNode)
    {
        errorsByNode = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        warningsByNode = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        Diagnostics.Clear();
        int errors = 0;
        int warnings = 0;
        string? first = null;
        behaviors.Refresh();
        foreach (CaiDiagnostic diagnostic in CheckDocument())
        {
            bool isError = diagnostic.Severity == CaiDiagnosticSeverity.Error;
            if (isError)
            {
                errors++;
                first ??= diagnostic.ToString();
            }
            else
            {
                warnings++;
            }
            Diagnostics.Add(new CaiDiagnosticItem((isError ? Strings.AI_ERROR : Strings.AI_WARN) + diagnostic, isError, diagnostic.NodeId));
            if (diagnostic.NodeId == null) continue;
            Dictionary<string, List<string>> map = isError ? errorsByNode : warningsByNode;
            if (!map.TryGetValue(diagnostic.NodeId, out List<string>? list))
            {
                list = new List<string>();
                map.Add(diagnostic.NodeId, list);
            }
            list.Add(diagnostic.ToString());
        }

        errorCount = errors;
        warningCount = warnings;
        firstError = first;
        OnPropertyChanged(nameof(ErrorCount));
        OnPropertyChanged(nameof(WarningCount));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(SaveBlockedReason));
    }

    /// <summary>Validation plus the editor's own project-level warnings: other files in the project with the same id, and project files that failed to parse.</summary>
    List<CaiDiagnostic> CheckDocument()
    {
        var result = CaiValidator.Validate(Document, catalog, behaviors.Resolve).ToList();
        foreach (string file in behaviors.FilesWithId(Document.Id))
            result.Add(new CaiDiagnostic("CED001", CaiDiagnosticSeverity.Warning,
                string.Format(Strings.AI_BehaviorIdIsAlsoUsedBy, Document.Id, file)));
        foreach (string text in behaviors.Unreadable)
            result.Add(new CaiDiagnostic("CED002", CaiDiagnosticSeverity.Warning,
                string.Format(Strings.AI_ProjectFileIsNotAReadable, text)));
        return result;
    }

    void SyncConnections(Dictionary<string, Point> shown, Dictionary<string, CaiNode> firstById, Dictionary<string, string> parentIdOf)
    {
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, Point> pair in shown)
        {
            CaiNode parent = firstById[pair.Key];
            foreach (string child in parent.Children)
            {
                if (!shown.ContainsKey(child)) continue;
                if (!parentIdOf.TryGetValue(child, out string? owner) || owner != parent.Id) continue;
                string key = parent.Id + ">" + child;
                wanted.Add(key);
                if (connectionsByKey.ContainsKey(key)) continue;
                var connection = new CaiConnectionViewModel(parent.Id, child);
                connectionsByKey.Add(key, connection);
                Connections.Add(connection);
            }
        }

        foreach (string key in connectionsByKey.Keys.ToList())
        {
            if (wanted.Contains(key)) continue;
            Connections.Remove(connectionsByKey[key]);
            connectionsByKey.Remove(key);
        }

        UpdateConnectionEnds();
    }

    /// <summary>Recomputes wire endpoints from the node view models' current Location (parent bottom center to child top center).</summary>
    void UpdateConnectionEnds()
    {
        var byId = new Dictionary<string, CaiNodeViewModel>(StringComparer.Ordinal);
        foreach (CaiNodeViewModel node in Nodes) byId[node.Id] = node;
        foreach (CaiConnectionViewModel connection in connectionsByKey.Values)
        {
            if (!byId.TryGetValue(connection.ParentId, out CaiNodeViewModel? parent) ||
                !byId.TryGetValue(connection.ChildId, out CaiNodeViewModel? child)) continue;
            connection.SetEnds(parent!.OutputPoint, child!.InputPoint);
        }
    }

    // ---------- Position dragging ----------

    /// <summary>
    /// Starts a position drag (no structural change). Subtrees of <paramref name="nodeIds"/> (including collapsed hidden descendants) move together.
    /// Returns null when there is nothing movable.
    /// </summary>
    public CaiMoveSession? BeginMove(IReadOnlyCollection<string> nodeIds)
    {
        CaiTree? tree = MainTree;
        if (tree == null) return null;
        Dictionary<string, CaiNode> nodes = IndexNodes(tree);
        List<string> roots = nodeIds.Where(nodes.ContainsKey).Distinct().ToList();
        if (roots.Count == 0) return null;
        var moved = new HashSet<string>(StringComparer.Ordinal);
        foreach (string root in roots) moved.UnionWith(Collect(nodes, root));
        return new CaiMoveSession(roots, moved, CurrentPositions(tree));
    }

    /// <summary>
    /// Called during a drag. Changes only view model Locations and wire endpoints; nothing goes on the undo stack.
    /// <paramref name="delta"/> is the canvas offset from the position at <see cref="BeginMove"/>.
    /// </summary>
    public void UpdateMove(CaiMoveSession session, Vector delta)
    {
        var byId = Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        foreach (string id in session.Moved)
        {
            if (!session.Start.TryGetValue(id, out Point start) || !byId.TryGetValue(id, out CaiNodeViewModel? node)) continue;
            node!.Location = new Point(start.X + delta.X, start.Y + delta.Y);
        }
        UpdateConnectionEnds();
    }

    /// <summary>
    /// Ends the drag. With zero offset, restores the display and makes no undo step. Otherwise one undo step writes the positions of the moved nodes (including hidden descendants)
    /// and stably sorts the children of affected parents by x, so execution order matches position.
    /// </summary>
    public bool EndMove(CaiMoveSession session, Vector delta)
    {
        CaiTree? tree = MainTree;
        if (tree == null || (delta.X == 0 && delta.Y == 0))
        {
            Sync();
            return false;
        }
        CaiTree target = tree;
        Apply(() =>
        {
            manualLayout = true;
            var pos = new Dictionary<string, Point>(session.Start, StringComparer.Ordinal);
            foreach (string id in session.Moved)
                if (pos.TryGetValue(id, out Point p)) pos[id] = new Point(p.X + delta.X, p.Y + delta.Y);
            foreach (string root in session.Roots)
            {
                CaiNode? parent = ParentOf(target, root);
                if (parent != null) SortChildrenByX(parent, pos);
            }
            StorePositions(pos);
        });
        return true;
    }

    /// <summary>Cancels the drag: redisplays at the positions in the document.</summary>
    public void CancelMove() => Sync();

    /// <summary>Clears all positions and returns to auto layout. Collapse is kept. One undo step. Returns false when already auto layout.</summary>
    public bool AutoArrange(out string message)
    {
        if (!manualLayout) return Fail(out message, Strings.AI_TheLayoutIsAlreadyAutomatic);
        Apply(() =>
        {
            manualLayout = false;
            NormalizeEditorState();
        });
        message = Strings.AI_ArrangedAutomatically;
        return true;
    }

    // ---------- Positions in manual layout ----------
    // In manual layout, structural operations must place new and moved nodes and keep "x order = execution order".
    // In auto layout none of these methods are called and positions are not written to the document.

    /// <summary>Current positions of all nodes in manual layout; null otherwise.</summary>
    Dictionary<string, Point>? ManualPositions(CaiTree tree) => manualLayout ? CurrentPositions(tree) : null;

    Dictionary<string, Point> CurrentPositions(CaiTree tree)
    {
        var positions = new CaiPositions(tree.Nodes, tree.Root, IsCollapsed, manualLayout, Document.Editor.Nodes);
        var result = new Dictionary<string, Point>(StringComparer.Ordinal);
        foreach (CaiNode node in tree.Nodes)
            if (!string.IsNullOrEmpty(node.Id) && !result.ContainsKey(node.Id)) result.Add(node.Id, positions.Of(node.Id));
        return result;
    }

    /// <summary>
    /// A structural or collapse change. In manual layout, records all node positions first; after the change <paramref name="place"/> positions the changed nodes, then writes back to the document.
    /// In auto layout only the structure changes.
    /// </summary>
    void ApplyWithLayout(CaiTree tree, Action change, Action<Dictionary<string, Point>>? place = null)
    {
        Dictionary<string, Point>? pos = ManualPositions(tree);
        Apply(() =>
        {
            change();
            if (pos == null) return;
            place?.Invoke(pos);
            StorePositions(pos);
        });
    }

    /// <summary>Writes positions into the editor state, keeping existing collapse marks.</summary>
    void StorePositions(Dictionary<string, Point> pos)
    {
        foreach (KeyValuePair<string, Point> pair in pos)
        {
            if (!Document.Editor.Nodes.TryGetValue(pair.Key, out CaiNodeLayout? layout) || layout == null)
            {
                layout = new CaiNodeLayout();
                Document.Editor.Nodes[pair.Key] = layout;
            }
            layout.X = pair.Value.X;
            layout.Y = pair.Value.Y;
        }
    }

    /// <summary>
    /// Places a node (or subtree) under <paramref name="parentId"/>. As the last child it goes right of its siblings;
    /// inserted in the middle, the sibling subtrees to its right shift right as a whole. New nodes take the auto-layout shape; existing nodes keep their shape and only move.
    /// </summary>
    void PlaceDropped(CaiTree tree, Dictionary<string, Point> pos, string nodeId, bool isNew, string parentId, CaiDropPosition position)
    {
        CaiNode parent = FindIn(tree, parentId)!;
        Dictionary<string, Point> shape = SubtreeShape(tree, nodeId, isNew ? null : pos);
        double width = RightEdge(shape) - LeftEdge(shape);
        List<string> siblings = parent.Children.Where(c => c != nodeId).ToList();
        List<string> later = parent.Children.Skip(parent.Children.IndexOf(nodeId) + 1).ToList();

        double left;
        if (later.Count > 0)
        {
            left = LeftOf(tree, later[0], pos);
            double shift = width + CaiTreeLayout.SiblingGap;
            foreach (string id in later.SelectMany(c => SubtreeOf(tree, c)))
                if (pos.TryGetValue(id, out Point p)) pos[id] = new Point(p.X + shift, p.Y);
        }
        else if (siblings.Count > 0)
        {
            left = siblings.Max(s => RightOf(tree, s, pos)) + CaiTreeLayout.SiblingGap;
        }
        else
        {
            left = pos.TryGetValue(parentId, out Point parentAt) ? parentAt.X + CaiTreeLayout.NodeWidth / 2 - width / 2 : 0;
        }
        double top = pos.TryGetValue(parentId, out Point parentPos) ? parentPos.Y + CaiTreeLayout.RowPitch : 0;
        PlaceSubtree(pos, shape, nodeId, left, top);
    }

    /// <summary>Detached subtrees go to the right of existing nodes, top-aligned with them.</summary>
    void PlaceDetached(CaiTree tree, Dictionary<string, Point> pos, string rootId)
    {
        Dictionary<string, Point> shape = SubtreeShape(tree, rootId, null);
        double left = pos.Count == 0 ? 0 : pos.Values.Max(p => p.X) + CaiTreeLayout.NodeWidth + CaiTreeLayout.ForestGap;
        double top = pos.Count == 0 ? 0 : pos.Values.Min(p => p.Y);
        PlaceSubtree(pos, shape, rootId, left, top);
    }

    /// <summary>The new parent wrapping a node takes the original node's position; the original node and its subtree move down one row.</summary>
    static void PlaceWrapper(CaiTree tree, Dictionary<string, Point> pos, string nodeId, string wrapperId)
    {
        if (pos.TryGetValue(nodeId, out Point at)) pos[wrapperId] = at;
        foreach (string id in SubtreeOf(tree, nodeId))
            if (pos.TryGetValue(id, out Point p)) pos[id] = new Point(p.X, p.Y + CaiTreeLayout.RowPitch);
    }

    /// <summary>
    /// After siblings are rearranged, lays them out left to right with the original gaps between blocks. Each subtree keeps its shape and only moves as a whole.
    /// </summary>
    static void ReflowSiblings(CaiTree tree, Dictionary<string, Point> pos, List<string> oldOrder, List<string> newOrder)
    {
        if (oldOrder.Count == 0) return;
        var lefts = oldOrder.Select(c => LeftOf(tree, c, pos)).ToList();
        var rights = oldOrder.Select(c => RightOf(tree, c, pos)).ToList();
        double cursor = lefts[0];
        for (int slot = 0; slot < newOrder.Count; slot++)
        {
            string child = newOrder[slot];
            int from = oldOrder.IndexOf(child);
            double dx = cursor - lefts[from];
            foreach (string id in SubtreeOf(tree, child))
                if (pos.TryGetValue(id, out Point p)) pos[id] = new Point(p.X + dx, p.Y);
            double gap = slot + 1 < lefts.Count ? lefts[slot + 1] - rights[slot] : 0;
            cursor += rights[from] - lefts[from] + gap;
        }
    }

    /// <summary>Stable sort of children by x; equal x keeps the original order.</summary>
    static void SortChildrenByX(CaiNode parent, Dictionary<string, Point> pos)
    {
        double X(string id) => pos.TryGetValue(id, out Point p) ? p.X : 0;
        List<string> sorted = parent.Children.OrderBy(X).ToList();
        parent.Children.Clear();
        parent.Children.AddRange(sorted);
    }

    /// <summary>
    /// Shape of a subtree, i.e. the relative node positions. Computed by auto layout when <paramref name="pos"/> is null or lacks the root's position; otherwise uses existing positions.
    /// </summary>
    static Dictionary<string, Point> SubtreeShape(CaiTree tree, string rootId, Dictionary<string, Point>? pos)
    {
        HashSet<string> ids = SubtreeOf(tree, rootId);
        if (pos != null && pos.ContainsKey(rootId))
        {
            var kept = new Dictionary<string, Point>(StringComparer.Ordinal);
            foreach (string id in ids)
                if (pos.TryGetValue(id, out Point p)) kept[id] = p;
            return kept;
        }
        List<CaiNode> models = tree.Nodes.Where(n => ids.Contains(n.Id)).ToList();
        return CaiTreeLayout.Compute(models, rootId, _ => false).Positions;
    }

    /// <summary>Moves the shape so its left edge is <paramref name="left"/> and the root's top edge is <paramref name="top"/>, writing the result into pos.</summary>
    static void PlaceSubtree(Dictionary<string, Point> pos, Dictionary<string, Point> shape, string rootId, double left, double top)
    {
        double dx = left - shape.Values.Min(p => p.X);
        double dy = top - shape[rootId].Y;
        foreach (KeyValuePair<string, Point> pair in shape)
            pos[pair.Key] = new Point(pair.Value.X + dx, pair.Value.Y + dy);
    }

    static double LeftEdge(Dictionary<string, Point> shape) => shape.Values.Min(p => p.X);

    static double RightEdge(Dictionary<string, Point> shape) => shape.Values.Max(p => p.X) + CaiTreeLayout.NodeWidth;

    /// <summary>x of the leftmost node in pos within the subtree (including itself); 0 when there are no positions.</summary>
    static double LeftOf(CaiTree tree, string id, Dictionary<string, Point> pos)
    {
        List<double> xs = SubtreeOf(tree, id).Where(pos.ContainsKey).Select(d => pos[d].X).ToList();
        return xs.Count == 0 ? 0 : xs.Min();
    }

    /// <summary>Right edge of the rightmost node in pos within the subtree (including itself); 0 when there are no positions.</summary>
    static double RightOf(CaiTree tree, string id, Dictionary<string, Point> pos)
    {
        List<double> xs = SubtreeOf(tree, id).Where(pos.ContainsKey).Select(d => pos[d].X).ToList();
        return xs.Count == 0 ? 0 : xs.Max() + CaiTreeLayout.NodeWidth;
    }

    static HashSet<string> SubtreeOf(CaiTree tree, string id) => Collect(IndexNodes(tree), id);

    // ---------- Static helpers ----------

    static Dictionary<string, CaiNode> IndexNodes(CaiTree tree)
    {
        var result = new Dictionary<string, CaiNode>(StringComparer.Ordinal);
        foreach (CaiNode node in tree.Nodes)
            if (!string.IsNullOrEmpty(node.Id) && !result.ContainsKey(node.Id)) result.Add(node.Id, node);
        return result;
    }

    static CaiNode? FindIn(CaiTree tree, string id) => tree.Nodes.FirstOrDefault(n => n.Id == id);

    static CaiNode? ParentOf(CaiTree tree, string id) => tree.Nodes.FirstOrDefault(n => n.Children.Contains(id));

    /// <summary>An id and all its descendants (walks Children only; cycles and duplicates are not counted twice).</summary>
    static HashSet<string> Collect(Dictionary<string, CaiNode> nodes, string id)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        stack.Push(id);
        while (stack.Count > 0)
        {
            string current = stack.Pop();
            if (!result.Add(current) || !nodes.TryGetValue(current, out CaiNode? node)) continue;
            foreach (string child in node!.Children) stack.Push(child);
        }
        return result;
    }

    static void RemoveFromParents(CaiTree tree, string id)
    {
        foreach (CaiNode node in tree.Nodes) node.Children.RemoveAll(c => c == id);
    }

    CaiNodeDescriptor? Describe(string type) => catalog.TryGet(type, out CaiNodeDescriptor descriptor) ? descriptor : null;

    static string KindNameOf(CaiNodeDescriptor? descriptor) => descriptor == null ? "Unknown" : descriptor.Kind.ToString();

    static string NodeLabelOf(CaiNode node) => string.IsNullOrWhiteSpace(node.Name) ? node.Type : node.Name!;

    static string? JoinOrNull(Dictionary<string, List<string>> map, string id)
        => map.TryGetValue(id, out List<string>? list) ? string.Join("\n", list!) : null;

    string NewNodeId(string type, ISet<string>? reserved)
    {
        var used = new HashSet<string>(Document.Trees.SelectMany(t => t.Nodes).Select(n => n.Id), StringComparer.Ordinal);
        if (reserved != null) used.UnionWith(reserved);
        string stem = type.ToLowerInvariant();
        int suffix = 1;
        string id;
        do id = stem + "_" + suffix++.ToString(CultureInfo.InvariantCulture);
        while (used.Contains(id));
        return id;
    }

    static CaiDropPlan Invalid(string message) => new CaiDropPlan(false, message, null, 0);

    static bool Fail(out string message, string text)
    {
        message = text;
        return false;
    }

    static string RangeText(double? minimum, double? maximum)
        => minimum.HasValue && maximum.HasValue ? Strings.AI_MustBeBetween + minimum.Value + Strings.AI_And + maximum.Value + Strings.AI_Symbol
           : minimum.HasValue ? Strings.AI_MustBeAtLeast + minimum.Value + "."
           : Strings.AI_MustBeAtMost + maximum!.Value + ".";

    static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text!.Trim();

    static bool IsBindingText(string text)
        => text.StartsWith("{behavior.", StringComparison.Ordinal) && text.EndsWith("}", StringComparison.Ordinal) &&
           text.Length > "{behavior.}".Length;

    static string DefaultTextOf(JToken? token)
    {
        if (token == null) return string.Empty;
        return token.Type == JTokenType.String ? ((string?)token ?? string.Empty) : token.ToString(Formatting.None);
    }

    static JToken? ParseDefault(string typeName, string? text)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0) return null;
        switch (typeName)
        {
            case "boolean":
                return bool.TryParse(trimmed, out bool flag) ? new JValue(flag) : new JValue(trimmed);
            case "integer":
                return long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer)
                    ? new JValue(integer) : new JValue(trimmed);
            case "number":
                return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                    ? new JValue(number) : new JValue(trimmed);
            default:
                return new JValue(trimmed);
        }
    }
}
