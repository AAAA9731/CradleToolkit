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

namespace CradleToolkit.AI.BehaviorEditor;

public enum CaiDropPosition
{
    /// <summary>作为目标节点的最后一个子节点。</summary>
    Child,

    /// <summary>插到目标节点的左边，同一个父节点下。</summary>
    Before,

    /// <summary>插到目标节点的右边，同一个父节点下。</summary>
    After,
}

/// <summary>结构操作的判定结果。<see cref="Index"/> 是插入父节点 Children 的位置，不含被移动的节点自己。</summary>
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
/// 文档状态和结构操作。改模型后调 <see cref="Sync"/>：重算布局，复用已有的节点视图模型，只增删变化的部分。
/// 撤销用整份 JSON 快照。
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

    /// <summary>编辑器的 IsDirty 变化时发出。</summary>
    public event EventHandler? DirtyChanged;

    public CaiDocument Document { get; private set; }
    public ObservableCollection<CaiNodeViewModel> Nodes { get; } = new ObservableCollection<CaiNodeViewModel>();
    public ObservableCollection<CaiConnectionViewModel> Connections { get; } = new ObservableCollection<CaiConnectionViewModel>();

    /// <summary>与 NodifyEditor.SelectedItems 绑定。画布的选择就是这个集合。</summary>
    public ObservableCollection<object> SelectedNodes { get; } = new ObservableCollection<object>();
    public ObservableCollection<CaiDiagnosticItem> Diagnostics { get; } = new ObservableCollection<CaiDiagnosticItem>();
    public ObservableCollection<CaiPortRowViewModel> PortRows { get; } = new ObservableCollection<CaiPortRowViewModel>();
    public ObservableCollection<CaiParameterRowViewModel> ParameterRows { get; } = new ObservableCollection<CaiParameterRowViewModel>();
    public ListCollectionView Palette { get; }
    public IEnumerable<CaiNodeDescriptor> Descriptors => catalog.Descriptors;

    /// <summary>选择中的最后一个节点，检查器显示它。</summary>
    public CaiNodeViewModel? SelectedNode => selectedNode;

    public bool IsDirty { get => isDirty; private set => SetField(ref isDirty, value); }
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public bool CanSave => errorCount == 0;
    public int ErrorCount => errorCount;
    public int WarningCount => warningCount;
    public string Status { get => status; set => SetField(ref status, value); }

    /// <summary>结构有错误时不能存盘，返回原因；能存时为 null。</summary>
    public string? SaveBlockedReason => errorCount == 0 ? null : $"Cannot save: {errorCount} error(s). First: {firstError}";

    public IReadOnlyList<string> BindingKeys => Document.BehaviorParameters.Keys.ToList();

    public static CaiDocument CreateNew(string id)
    {
        var document = new CaiDocument { Id = string.IsNullOrWhiteSpace(id) ? "behavior" : id, MainTree = "main" };
        var root = new CaiNode { Id = "root", Type = "Sequence", Name = "Root" };
        document.Trees.Add(new CaiTree { Id = "main", Root = root.Id, Nodes = new List<CaiNode> { root } });
        return document;
    }

    /// <summary>当前文件的完整路径；新文件未保存时为 null。</summary>
    public string? SourcePath => behaviors.SelfPath;

    /// <summary>设定当前文件，决定项目目录和行为表。在 <see cref="Load"/> 之前调用。</summary>
    public void SetSourcePath(string? path) => behaviors.Locate(path);

    /// <summary>重读项目里的行为表并重新校验。存盘后调用。</summary>
    public void Revalidate() => Sync();

    /// <summary>节点是 SubTree 时返回 true，<paramref name="target"/> 为它引用的行为 id（端口没写字符串时为 null）。</summary>
    public bool TryGetSubTreeTarget(string nodeId, out string? target)
    {
        CaiNode? node = FindModel(nodeId);
        target = node == null ? null : CaiValidator.SubTreeTarget(node);
        return node != null && node.Type == "SubTree";
    }

    /// <summary>行为 id 在项目里的文件路径；内置或找不到时为 null。</summary>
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

    /// <summary>存盘前调：整理编辑器状态，返回要存的文档。</summary>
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

    // ---------- 选择 ----------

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

    // ---------- 查询 ----------

    public bool IsRoot(string nodeId) => MainTree?.Root == nodeId;

    public bool HasParent(string nodeId) => MainTree is CaiTree tree && ParentOf(tree, nodeId) != null;

    public bool IsCollapsed(string nodeId)
        => Document.Editor.Nodes.TryGetValue(nodeId, out CaiNodeLayout? layout) && layout != null && layout.Collapsed;

    /// <summary>兄弟里的位置（从 0 起）和兄弟总数；没有父节点时为 (0, 1)。</summary>
    public (int Index, int Count) SiblingPosition(string nodeId)
    {
        CaiNode? owner = MainTree is CaiTree tree ? ParentOf(tree, nodeId) : null;
        if (owner == null) return (0, 1);
        return (owner.Children.IndexOf(nodeId), owner.Children.Count);
    }

    /// <summary>子树节点数，含自己。</summary>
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

    // ---------- 放置判定 ----------

    /// <summary>
    /// 判定把 <paramref name="movingId"/>（为 null 时是新节点）放到 <paramref name="targetId"/> 的
    /// <paramref name="position"/>。规则：根不能动；叶节点不能有子；装饰节点已有子节点时拒绝；不能放进自己的子树。
    /// </summary>
    public CaiDropPlan PlanDrop(string? movingId, string targetId, CaiDropPosition position)
    {
        CaiTree? tree = MainTree;
        if (tree == null) return Invalid("The document has no main tree.");
        Dictionary<string, CaiNode> nodes = IndexNodes(tree);
        if (!nodes.ContainsKey(targetId)) return Invalid("The drop target does not exist.");
        if (movingId != null)
        {
            if (!nodes.ContainsKey(movingId)) return Invalid("The node to move does not exist.");
            if (movingId == tree.Root) return Invalid("The root cannot be moved or detached.");
            if (movingId == targetId) return Invalid("A node cannot be dropped onto itself.");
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
                    ? "The root has no parent to insert beside."
                    : "A detached node has no parent. Drop onto a node to attach it.");
            }
            parentId = owner.Id;
        }

        CaiNode parent = nodes[parentId];
        CaiNodeDescriptor? parentDescriptor = Describe(parent.Type);
        if (parentDescriptor == null) return Invalid($"Unknown node type '{parent.Type}'.");
        if (parentDescriptor.Kind == CaiNodeKind.Action || parentDescriptor.Kind == CaiNodeKind.Condition ||
            parentDescriptor.Kind == CaiNodeKind.SubTree)
            return Invalid($"{NodeLabelOf(parent)} is a leaf and cannot have children.");
        if (parentDescriptor.Kind == CaiNodeKind.Decorator && parent.Children.Count > 0)
            return Invalid($"{NodeLabelOf(parent)} already has a child. Delete that connection first.");
        if (movingId != null && Collect(nodes, movingId).Contains(parentId))
            return Invalid("A node cannot be dropped into its own subtree.");

        List<string> rest = parent.Children.Where(c => c != movingId).ToList();
        int index;
        if (position == CaiDropPosition.Child)
        {
            index = rest.Count;
        }
        else
        {
            int at = rest.IndexOf(targetId);
            if (at < 0) return Invalid("The drop target is not a child of its parent.");
            index = position == CaiDropPosition.Before ? at : at + 1;
        }

        string where = position == CaiDropPosition.Child
            ? $"as last child of {NodeLabelOf(parent)}"
            : $"{(position == CaiDropPosition.Before ? "before" : "after")} {NodeLabelOf(nodes[targetId])} under {NodeLabelOf(parent)}";
        return new CaiDropPlan(true, "Drop " + where, parentId, index);
    }

    // ---------- 结构操作 ----------

    /// <summary>移动已有节点（movingId 非空）或放入新节点（descriptor 非空）。成功后选中该节点。</summary>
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

    /// <summary>在节点和它的父节点之间插入一个装饰或组合节点，把节点包进去。根被包住时新节点成为根。</summary>
    public bool TryInsertParent(string nodeId, CaiNodeDescriptor descriptor, out string message)
    {
        CaiTree? tree = MainTree;
        if (tree == null || FindIn(tree, nodeId) == null) return Fail(out message, "The node does not exist.");
        if (descriptor.Kind != CaiNodeKind.Composite && descriptor.Kind != CaiNodeKind.Decorator)
            return Fail(out message, "Only composite or decorator nodes can wrap a node.");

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
        message = $"Wrapped {NodeLabel(nodeId)} in {descriptor.DisplayName}.";
        return true;
    }

    /// <summary>断开和父节点的连接，子树变成游离的。根不能断开。</summary>
    public bool TryDetach(string nodeId, out string message)
    {
        CaiTree? tree = MainTree;
        if (tree == null || FindIn(tree, nodeId) == null) return Fail(out message, "The node does not exist.");
        if (nodeId == tree.Root) return Fail(out message, "The root cannot be detached.");
        if (ParentOf(tree, nodeId) == null) return Fail(out message, "The node is already detached.");

        CaiTree target = tree;
        Apply(() => RemoveFromParents(target, nodeId));
        SelectOnly(nodeId);
        message = "Detached. Attach it again or delete it before saving.";
        return true;
    }

    /// <summary>删除这些节点及其子树。根不能删。确认由调用方做。</summary>
    public bool TryDelete(IReadOnlyCollection<string> nodeIds, out string message)
    {
        CaiTree? tree = MainTree;
        if (tree == null) return Fail(out message, "The document has no main tree.");
        if (nodeIds.Contains(tree.Root)) return Fail(out message, "The root cannot be deleted.");

        Dictionary<string, CaiNode> nodes = IndexNodes(tree);
        var doomed = new HashSet<string>(StringComparer.Ordinal);
        foreach (string id in nodeIds)
            if (nodes.ContainsKey(id)) doomed.UnionWith(Collect(nodes, id));
        if (doomed.Count == 0) return Fail(out message, "Nothing to delete.");

        Apply(() =>
        {
            foreach (CaiNode node in tree.Nodes) node.Children.RemoveAll(doomed.Contains);
            tree.Nodes.RemoveAll(n => doomed.Contains(n.Id));
            foreach (string id in doomed) Document.Editor.Nodes.Remove(id);
        });
        message = $"Deleted {doomed.Count} node(s).";
        return true;
    }

    public bool TryMoveSibling(string nodeId, int delta, out string message)
    {
        CaiTree? tree = MainTree;
        CaiNode? owner = tree == null ? null : ParentOf(tree, nodeId);
        if (tree == null || owner == null) return Fail(out message, "Only children can move among siblings.");

        CaiTree target = tree;
        CaiNode parent = owner;
        int from = parent.Children.IndexOf(nodeId);
        int to = Math.Max(0, Math.Min(parent.Children.Count - 1, from + delta));
        if (to == from) return Fail(out message, "Already at the edge.");

        List<string> oldOrder = parent.Children.ToList();
        ApplyWithLayout(target, () =>
        {
            parent.Children.RemoveAt(from);
            parent.Children.Insert(to, nodeId);
        }, pos => ReflowSiblings(target, pos, oldOrder, parent.Children));
        SelectOnly(nodeId);
        message = $"Moved to position {to + 1} of {parent.Children.Count}.";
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
        if (node == null) return Fail(out message, "The node does not exist.");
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

    /// <summary>按端口类型解析文本后写入。空文本删除端口。</summary>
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
                        return Fail(out message, "Enter a number or a {behavior.key} binding.");
                    if ((minimum.HasValue && number < minimum.Value) || (maximum.HasValue && number > maximum.Value))
                        return Fail(out message, RangeText(minimum, maximum));
                    value = new JValue(number);
                    break;
                case CaiPortEditKind.Integer:
                    if (!long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer))
                        return Fail(out message, "Enter an integer or a {behavior.key} binding.");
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
                    return Fail(out message, "This port cannot be edited as text.");
            }
        }
        return TrySetPortValue(nodeId, portName, value, out message);
    }

    /// <summary>直接写端口值；<paramref name="value"/> 为 null 时删除端口。值没变时不产生撤销步。</summary>
    public bool TrySetPortValue(string nodeId, string portName, JToken? value, out string message)
    {
        CaiNode? node = FindModel(nodeId);
        if (node == null) return Fail(out message, "The node does not exist.");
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

    /// <summary>把端口绑到行为参数 <paramref name="choice"/>，或选 <see cref="LiteralChoice"/> 清除绑定。</summary>
    public bool TrySetPortBinding(string nodeId, string portName, string choice, out string message)
    {
        if (choice == LiteralChoice) return TrySetPortValue(nodeId, portName, null, out message);
        if (!Document.BehaviorParameters.ContainsKey(choice))
            return Fail(out message, $"Unknown behavior parameter '{choice}'.");
        return TrySetPortValue(nodeId, portName, new JValue("{behavior." + choice + "}"), out message);
    }

    public void AddParameterRow()
        => ParameterRows.Add(new CaiParameterRowViewModel(string.Empty, "number", string.Empty, string.Empty));

    public void RemoveParameterRow(CaiParameterRowViewModel row) => ParameterRows.Remove(row);

    /// <summary>把行为参数表写回文档。key 为空或重复时不写，返回原因。</summary>
    public bool TrySetBehaviorParameters(out string message)
    {
        var result = new Dictionary<string, CaiBehaviorParameter>(StringComparer.Ordinal);
        foreach (CaiParameterRowViewModel row in ParameterRows)
        {
            string key = (row.Key ?? string.Empty).Trim();
            if (key.Length == 0) return Fail(out message, "Every behavior parameter needs a key.");
            if (result.ContainsKey(key)) return Fail(out message, $"Duplicate behavior parameter '{key}'.");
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

    // ---------- 剪贴板 ----------

    /// <summary>子树的剪贴板文本；节点不存在时为 null。</summary>
    public string? CopySubtree(string nodeId)
    {
        CaiTree? tree = MainTree;
        if (tree == null || FindIn(tree, nodeId) == null) return null;
        return CaiSubtreeFragment.Create(nodeId, tree.Nodes, Collect(IndexNodes(tree), nodeId));
    }

    /// <summary>
    /// 粘贴为 <paramref name="parentId"/> 的最后一个子节点；为 null 时粘成游离子树。
    /// 新节点的 id 重新分配，不和现有节点冲突。
    /// </summary>
    public bool TryPaste(string? parentId, string? json, out string message)
    {
        CaiTree? tree = MainTree;
        if (tree == null) return Fail(out message, "The document has no main tree.");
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
        message = $"Pasted {pasted.Count} node(s).";
        return true;
    }

    // ---------- 撤销 ----------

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

    // ---------- 内部 ----------

    CaiTree? MainTree => Document.Trees.FirstOrDefault(t => t.Id == Document.MainTree);

    CaiNode? FindModel(string id) => MainTree is CaiTree tree ? FindIn(tree, id) : null;

    /// <summary>所有改动都走这里：先存快照，再改，再同步。</summary>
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
    /// 只保留仍存在的节点的编辑器状态。手动排版时保留全部坐标；自动排版时只保留折叠标记，坐标为 0。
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

    /// <summary>已知节点中有非零坐标的条目时视为手动排版。旧文件和新文件的坐标都是 0，按自动排版。</summary>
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
    /// 按文档重算布局和诊断，并同步节点、连线的视图模型。已有的节点视图模型按 id 复用，
    /// 只增删变化的部分，选择状态保留。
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
            Diagnostics.Add(new CaiDiagnosticItem((isError ? "ERROR " : "WARN  ") + diagnostic, isError, diagnostic.NodeId));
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

    /// <summary>校验，再加编辑器自己的项目级警告：项目里同 id 的其它文件，解析失败的项目文件。</summary>
    List<CaiDiagnostic> CheckDocument()
    {
        var result = CaiValidator.Validate(Document, catalog, behaviors.Resolve).ToList();
        foreach (string file in behaviors.FilesWithId(Document.Id))
            result.Add(new CaiDiagnostic("CED001", CaiDiagnosticSeverity.Warning,
                $"Behavior id '{Document.Id}' is also used by {file} in this project. SubTree references to it are ambiguous."));
        foreach (string text in behaviors.Unreadable)
            result.Add(new CaiDiagnostic("CED002", CaiDiagnosticSeverity.Warning,
                $"Project file is not a readable behavior and is skipped: {text}."));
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

    /// <summary>按节点视图模型当前的 Location 重算连线端点（父底边中心到子顶边中心）。</summary>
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

    // ---------- 拖动位置 ----------

    /// <summary>
    /// 开始拖动位置（不改结构）。<paramref name="nodeIds"/> 的子树（含折叠隐藏的子孙）一起平移。
    /// 没有可移动的节点时返回 null。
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
    /// 拖动中调用。只改视图模型的 Location 和连线端点，不进撤销栈。
    /// <paramref name="delta"/> 是画布坐标上相对 <see cref="BeginMove"/> 时的位移。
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
    /// 结束拖动。位移为 0 时恢复显示、不产生撤销步。否则一个撤销步写入被移动节点（含隐藏子孙）的位置，
    /// 并把受影响父节点的子节点按 x 稳定排序，使执行顺序和位置一致。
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

    /// <summary>取消拖动：按文档里的位置重新显示。</summary>
    public void CancelMove() => Sync();

    /// <summary>清掉所有位置，回到自动排版。折叠保留。一个撤销步。已是自动排版时返回 false。</summary>
    public bool AutoArrange(out string message)
    {
        if (!manualLayout) return Fail(out message, "The layout is already automatic.");
        Apply(() =>
        {
            manualLayout = false;
            NormalizeEditorState();
        });
        message = "Arranged automatically.";
        return true;
    }

    // ---------- 手动排版的位置 ----------
    // 手动排版时，结构操作要给新节点和被挪动的节点放位置，并保持"x 顺序 = 执行顺序"。
    // 自动排版时这些方法都不会被调用，位置不写进文档。

    /// <summary>手动排版时取全部节点的当前位置，否则为 null。</summary>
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
    /// 结构或折叠改动。手动排版时先记下全部节点的位置，改完后由 <paramref name="place"/> 放置变动的节点，再写回文档。
    /// 自动排版时只改结构。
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

    /// <summary>把位置写进编辑器状态，已有的折叠标记保留。</summary>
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
    /// 放到 <paramref name="parentId"/> 下的节点（或子树）。作为最后一个子节点时放在兄弟右边；
    /// 插在中间时，右边的兄弟子树整棵右移。新节点按自动排版形状，已有节点保持原形状只平移。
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

    /// <summary>游离子树放在现有节点的右边，顶端和现有节点对齐。</summary>
    void PlaceDetached(CaiTree tree, Dictionary<string, Point> pos, string rootId)
    {
        Dictionary<string, Point> shape = SubtreeShape(tree, rootId, null);
        double left = pos.Count == 0 ? 0 : pos.Values.Max(p => p.X) + CaiTreeLayout.NodeWidth + CaiTreeLayout.ForestGap;
        double top = pos.Count == 0 ? 0 : pos.Values.Min(p => p.Y);
        PlaceSubtree(pos, shape, rootId, left, top);
    }

    /// <summary>包裹节点的新父节点占原节点的位置，原节点和它的子树下移一行。</summary>
    static void PlaceWrapper(CaiTree tree, Dictionary<string, Point> pos, string nodeId, string wrapperId)
    {
        if (pos.TryGetValue(nodeId, out Point at)) pos[wrapperId] = at;
        foreach (string id in SubtreeOf(tree, nodeId))
            if (pos.TryGetValue(id, out Point p)) pos[id] = new Point(p.X, p.Y + CaiTreeLayout.RowPitch);
    }

    /// <summary>
    /// 兄弟重新排列后，按原来的块之间的间隔从左到右排。每个子树的形状不变，只整棵平移。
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

    /// <summary>子节点按 x 稳定排序，x 相同保持原顺序。</summary>
    static void SortChildrenByX(CaiNode parent, Dictionary<string, Point> pos)
    {
        double X(string id) => pos.TryGetValue(id, out Point p) ? p.X : 0;
        List<string> sorted = parent.Children.OrderBy(X).ToList();
        parent.Children.Clear();
        parent.Children.AddRange(sorted);
    }

    /// <summary>
    /// 子树的形状，即节点的相对位置。<paramref name="pos"/> 为 null 或没有根的位置时按自动排版算，否则沿用现有位置。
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

    /// <summary>把形状平移到左边为 <paramref name="left"/>、根的顶边为 <paramref name="top"/>，结果写进 pos。</summary>
    static void PlaceSubtree(Dictionary<string, Point> pos, Dictionary<string, Point> shape, string rootId, double left, double top)
    {
        double dx = left - shape.Values.Min(p => p.X);
        double dy = top - shape[rootId].Y;
        foreach (KeyValuePair<string, Point> pair in shape)
            pos[pair.Key] = new Point(pair.Value.X + dx, pair.Value.Y + dy);
    }

    static double LeftEdge(Dictionary<string, Point> shape) => shape.Values.Min(p => p.X);

    static double RightEdge(Dictionary<string, Point> shape) => shape.Values.Max(p => p.X) + CaiTreeLayout.NodeWidth;

    /// <summary>子树（含自己）里 pos 中最左节点的 x；没有位置时为 0。</summary>
    static double LeftOf(CaiTree tree, string id, Dictionary<string, Point> pos)
    {
        List<double> xs = SubtreeOf(tree, id).Where(pos.ContainsKey).Select(d => pos[d].X).ToList();
        return xs.Count == 0 ? 0 : xs.Min();
    }

    /// <summary>子树（含自己）里 pos 中最右节点的右边缘；没有位置时为 0。</summary>
    static double RightOf(CaiTree tree, string id, Dictionary<string, Point> pos)
    {
        List<double> xs = SubtreeOf(tree, id).Where(pos.ContainsKey).Select(d => pos[d].X).ToList();
        return xs.Count == 0 ? 0 : xs.Max() + CaiTreeLayout.NodeWidth;
    }

    static HashSet<string> SubtreeOf(CaiTree tree, string id) => Collect(IndexNodes(tree), id);

    // ---------- 静态辅助 ----------

    static Dictionary<string, CaiNode> IndexNodes(CaiTree tree)
    {
        var result = new Dictionary<string, CaiNode>(StringComparer.Ordinal);
        foreach (CaiNode node in tree.Nodes)
            if (!string.IsNullOrEmpty(node.Id) && !result.ContainsKey(node.Id)) result.Add(node.Id, node);
        return result;
    }

    static CaiNode? FindIn(CaiTree tree, string id) => tree.Nodes.FirstOrDefault(n => n.Id == id);

    static CaiNode? ParentOf(CaiTree tree, string id) => tree.Nodes.FirstOrDefault(n => n.Children.Contains(id));

    /// <summary>id 和它的全部子孙（只沿 Children 走，遇到环或重复时不重复计入）。</summary>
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
        => minimum.HasValue && maximum.HasValue ? "Must be between " + minimum.Value + " and " + maximum.Value + "."
           : minimum.HasValue ? "Must be at least " + minimum.Value + "."
           : "Must be at most " + maximum!.Value + ".";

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
