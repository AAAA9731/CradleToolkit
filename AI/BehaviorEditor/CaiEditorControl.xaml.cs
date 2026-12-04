using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CradleLoader.AI.Authoring;

namespace CradleToolkit.AI.BehaviorEditor;

public partial class CaiEditorControl : UserControl
{
    readonly CaiEditorViewModel viewModel = new CaiEditorViewModel();

    public CaiEditorControl()
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.DirtyChanged += (_, __) => DirtyChanged?.Invoke(this, EventArgs.Empty);
        viewModel.SelectionChanged += (_, __) => RefreshJsonEditors();
    }

    public bool IsDirty => viewModel.IsDirty;
    public event EventHandler? DirtyChanged;

    /// <summary>"保存"按钮发出，由 <see cref="CaiEditorPane"/> 交给 VS 保存，和 Ctrl+S 一样。</summary>
    public event EventHandler? SaveRequested;

    public bool CanUndo => viewModel.CanUndo;
    public bool CanRedo => viewModel.CanRedo;
    public void Undo() => viewModel.Undo();
    public void Redo() => viewModel.Redo();

    /// <summary>结构有错误时不能存盘，返回原因；能存时为 null。</summary>
    public string? SaveBlockedReason => viewModel.CanSave ? null : "Fix the .cai structural errors before saving.";

    public void LoadFile(string filePath)
    {
        CaiDocument document;
        if (!File.Exists(filePath) || new FileInfo(filePath).Length == 0)
            document = CaiEditorViewModel.CreateNew(Path.GetFileNameWithoutExtension(filePath));
        else
            document = CaiJson.Load(filePath);
        viewModel.Load(document);
        RefreshJsonEditors();
    }

    public void SaveFile(string filePath)
    {
        CaiJson.Save(filePath, viewModel.Document);
        viewModel.MarkSaved();
    }

    void RefreshJsonEditors()
    {
        PortsText.Text = viewModel.SelectedNode == null ? "{}" :
            JsonConvert.SerializeObject(viewModel.SelectedNode.Model.Ports, Formatting.Indented);
        AttributesText.Text = JsonConvert.SerializeObject(viewModel.Document.BehaviorAttributes, Formatting.Indented, JsonSettings);
    }

    // 端口值和默认值里像日期的字符串保持字符串，与 CaiJson 读文件时一致。
    static readonly JsonSerializerSettings JsonSettings = new JsonSerializerSettings
    {
        DateParseHandling = DateParseHandling.None,
        NullValueHandling = NullValueHandling.Ignore,
    };

    void AddNode_Click(object sender, RoutedEventArgs e) => AddSelectedCatalogNode();
    void CatalogList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => AddSelectedCatalogNode();
    void AddSelectedCatalogNode()
    {
        if (CatalogList.SelectedItem is CaiNodeDescriptor descriptor) viewModel.AddNode(descriptor);
    }
    void DeleteNode_Click(object sender, RoutedEventArgs e) => viewModel.DeleteSelectedBranch();
    void DetachNode_Click(object sender, RoutedEventArgs e) => viewModel.DetachSelected();
    void MoveUp_Click(object sender, RoutedEventArgs e) => viewModel.MoveSelected(-1);
    void MoveDown_Click(object sender, RoutedEventArgs e) => viewModel.MoveSelected(1);
    void AutoLayout_Click(object sender, RoutedEventArgs e) => viewModel.AutoLayout();
    void Undo_Click(object sender, RoutedEventArgs e) => viewModel.Undo();
    void Redo_Click(object sender, RoutedEventArgs e) => viewModel.Redo();
    void Save_Click(object sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    void Node_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement element && element.DataContext is CaiNodeViewModel node) viewModel.SelectedNode = node;
    }

    void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => viewModel.FilterCatalog(SearchBox.Text);

    void ApplyPorts_Click(object sender, RoutedEventArgs e)
    {
        if (viewModel.SelectedNode == null) return;
        try
        {
            using var reader = new JsonTextReader(new StringReader(PortsText.Text)) { DateParseHandling = DateParseHandling.None };
            if (JToken.ReadFrom(reader) is not JObject json) throw new JsonException("Ports must be a JSON object.");
            var ports = new Dictionary<string, JToken>(StringComparer.Ordinal);
            foreach (JProperty property in json.Properties()) ports[property.Name] = property.Value;
            viewModel.SetPorts(viewModel.SelectedNode, ports);
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Invalid ports", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    void ApplyAttributes_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Dictionary<string, CaiBehaviorAttribute>? attributes =
                JsonConvert.DeserializeObject<Dictionary<string, CaiBehaviorAttribute>>(AttributesText.Text, JsonSettings);
            viewModel.SetBehaviorAttributes(attributes ?? new Dictionary<string, CaiBehaviorAttribute>(StringComparer.Ordinal));
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Invalid behavior attributes", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
}

public sealed class CaiEditorViewModel : NotifyObject
{
    readonly CaiNodeCatalog catalog = CaiNodeCatalog.CreateBuiltIn();
    readonly Stack<string> undo = new Stack<string>();
    readonly Stack<string> redo = new Stack<string>();
    bool suppress;
    CaiNodeViewModel? selectedNode;

    public CaiEditorViewModel()
    {
        PendingConnection = new CaiPendingConnection(this);
        FilterCatalog(string.Empty);
    }

    public CaiDocument Document { get; private set; } = CreateNew("behavior");
    public ObservableCollection<CaiNodeDescriptor> Catalog { get; } = new ObservableCollection<CaiNodeDescriptor>();
    public ObservableCollection<CaiNodeViewModel> Nodes { get; } = new ObservableCollection<CaiNodeViewModel>();
    public ObservableCollection<CaiConnectionViewModel> Connections { get; } = new ObservableCollection<CaiConnectionViewModel>();
    public ObservableCollection<string> Diagnostics { get; } = new ObservableCollection<string>();
    public CaiPendingConnection PendingConnection { get; }
    public bool IsDirty { get; private set; }
    public bool CanSave => Diagnostics.All(x => !x.StartsWith("ERROR ", StringComparison.Ordinal));
    public event EventHandler? DirtyChanged;
    public event EventHandler? SelectionChanged;

    public CaiNodeViewModel? SelectedNode
    {
        get => selectedNode;
        set
        {
            if (ReferenceEquals(selectedNode, value)) return;
            selectedNode = value;
            OnPropertyChanged();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public static CaiDocument CreateNew(string id)
    {
        var document = new CaiDocument { Id = string.IsNullOrWhiteSpace(id) ? "behavior" : id, MainTree = "main" };
        var root = new CaiNode { Id = "root", Type = "Sequence", Name = "Root" };
        document.Trees.Add(new CaiTree { Id = "main", Root = root.Id, Nodes = new List<CaiNode> { root } });
        document.Editor.Nodes[root.Id] = new CaiNodeLayout { X = 80, Y = 80 };
        return document;
    }

    public void Load(CaiDocument document)
    {
        Document = document;
        undo.Clear();
        redo.Clear();
        IsDirty = false;
        Rebuild();
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    public void FilterCatalog(string? search)
    {
        string text = search ?? string.Empty;
        Catalog.Clear();
        foreach (CaiNodeDescriptor descriptor in catalog.Descriptors)
            if (descriptor.Type.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                descriptor.DisplayName.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
                Catalog.Add(descriptor);
    }

    public void AddNode(CaiNodeDescriptor descriptor)
    {
        Mutate(() =>
        {
            CaiTree tree = MainTree;
            string stem = descriptor.Type.ToLowerInvariant();
            int suffix = 1;
            string id;
            do id = stem + "_" + suffix++; while (tree.Nodes.Any(x => x.Id == id));
            var node = new CaiNode { Id = id, Type = descriptor.Type, Name = descriptor.DisplayName };
            tree.Nodes.Add(node);
            Document.Editor.Nodes[id] = new CaiNodeLayout { X = 160 + tree.Nodes.Count * 16, Y = 160 + tree.Nodes.Count * 12 };
            selectedNode = null;
        });
        SelectedNode = Nodes.LastOrDefault();
    }

    public void DeleteSelectedBranch()
    {
        if (SelectedNode == null || SelectedNode.Model.Id == MainTree.Root) return;
        string selectedId = SelectedNode.Model.Id;
        Mutate(() =>
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            Collect(selectedId, ids);
            foreach (CaiNode node in MainTree.Nodes) node.Children.RemoveAll(ids.Contains);
            MainTree.Nodes.RemoveAll(x => ids.Contains(x.Id));
            foreach (string id in ids) Document.Editor.Nodes.Remove(id);
            selectedNode = null;
        });
    }

    public void DetachSelected()
    {
        if (SelectedNode == null) return;
        string id = SelectedNode.Model.Id;
        Mutate(() => { foreach (CaiNode node in MainTree.Nodes) node.Children.Remove(id); });
    }

    public void MoveSelected(int delta)
    {
        if (SelectedNode == null) return;
        string id = SelectedNode.Model.Id;
        CaiNode? parent = MainTree.Nodes.FirstOrDefault(x => x.Children.Contains(id));
        if (parent == null) return;
        int oldIndex = parent.Children.IndexOf(id);
        int newIndex = Math.Max(0, Math.Min(parent.Children.Count - 1, oldIndex + delta));
        if (oldIndex == newIndex) return;
        Mutate(() => { parent.Children.RemoveAt(oldIndex); parent.Children.Insert(newIndex, id); });
    }

    public bool TryConnect(CaiConnectorViewModel first, CaiConnectorViewModel second)
    {
        CaiConnectorViewModel? output = first.IsInput ? second : first;
        CaiConnectorViewModel? input = first.IsInput ? first : second;
        if (output.IsInput || !input.IsInput || ReferenceEquals(output.Owner, input.Owner)) return false;
        string parentId = output.Owner.Model.Id;
        string childId = input.Owner.Model.Id;
        CaiNode parent = output.Owner.Model;
        if (MainTree.Nodes.Any(x => x.Children.Contains(childId))) return false;
        if (!catalog.TryGet(parent.Type, out CaiNodeDescriptor descriptor)) return false;
        if (descriptor.Kind != CaiNodeKind.Composite && descriptor.Kind != CaiNodeKind.Decorator) return false;
        if (descriptor.Kind == CaiNodeKind.Decorator && parent.Children.Count != 0) return false;
        var descendants = new HashSet<string>(StringComparer.Ordinal);
        Collect(childId, descendants);
        if (descendants.Contains(parentId)) return false;
        Mutate(() => parent.Children.Add(childId));
        return true;
    }

    public void SetPorts(CaiNodeViewModel node, Dictionary<string, JToken> ports)
        => Mutate(() => node.Model.Ports = ports);

    public void SetBehaviorAttributes(Dictionary<string, CaiBehaviorAttribute> attributes)
        => Mutate(() => Document.BehaviorAttributes = new Dictionary<string, CaiBehaviorAttribute>(attributes, StringComparer.Ordinal));

    internal void Rename(CaiNodeViewModel node, string? name)
        => Mutate(() => node.Model.Name = string.IsNullOrWhiteSpace(name) ? null : name);

    internal void SetLocation(CaiNodeViewModel node, Point location)
    {
        if (suppress) return;
        Document.Editor.Nodes[node.Model.Id] = new CaiNodeLayout
        {
            X = Math.Round(location.X),
            Y = Math.Round(location.Y),
            Collapsed = Document.Editor.Nodes.TryGetValue(node.Model.Id, out CaiNodeLayout layout) && layout.Collapsed,
        };
        MarkDirty();
    }

    public void AutoLayout()
    {
        PushUndo();
        var placed = new HashSet<string>(StringComparer.Ordinal);
        int row = 0;
        void Place(string id, int depth)
        {
            if (!placed.Add(id)) return;
            Document.Editor.Nodes[id] = new CaiNodeLayout { X = 80 + depth * 240, Y = 60 + row++ * 110 };
            CaiNode? node = MainTree.Nodes.FirstOrDefault(x => x.Id == id);
            if (node != null) foreach (string child in node.Children) Place(child, depth + 1);
        }
        Place(MainTree.Root, 0);
        foreach (CaiNode node in MainTree.Nodes) Place(node.Id, 0);
        MarkDirty();
        Rebuild();
    }

    public void Undo()
    {
        if (undo.Count == 0) return;
        redo.Push(CaiJson.Serialize(Document));
        Document = CaiJson.Parse(undo.Pop());
        MarkDirty();
        Rebuild();
    }

    public void Redo()
    {
        if (redo.Count == 0) return;
        undo.Push(CaiJson.Serialize(Document));
        Document = CaiJson.Parse(redo.Pop());
        MarkDirty();
        Rebuild();
    }

    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;

    /// <summary>存盘之后调：只清脏标记，撤销记录留着。</summary>
    public void MarkSaved()
    {
        IsDirty = false;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    CaiTree MainTree => Document.Trees.First(x => x.Id == Document.MainTree);

    void Mutate(Action mutation)
    {
        PushUndo();
        mutation();
        MarkDirty();
        Rebuild();
    }

    void PushUndo()
    {
        undo.Push(CaiJson.Serialize(Document));
        redo.Clear();
    }

    void MarkDirty()
    {
        if (IsDirty) return;
        IsDirty = true;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    void Collect(string id, HashSet<string> result)
    {
        if (!result.Add(id)) return;
        CaiNode? node = MainTree.Nodes.FirstOrDefault(x => x.Id == id);
        if (node != null) foreach (string child in node.Children) Collect(child, result);
    }

    void Rebuild()
    {
        string? selectedId = selectedNode?.Model.Id;
        suppress = true;
        try
        {
            Nodes.Clear();
            Connections.Clear();
            var byId = new Dictionary<string, CaiNodeViewModel>(StringComparer.Ordinal);
            foreach (CaiNode model in MainTree.Nodes)
            {
                catalog.TryGet(model.Type, out CaiNodeDescriptor descriptor);
                bool canParent = descriptor != null && (descriptor.Kind == CaiNodeKind.Composite || descriptor.Kind == CaiNodeKind.Decorator);
                Document.Editor.Nodes.TryGetValue(model.Id, out CaiNodeLayout layout);
                var node = new CaiNodeViewModel(this, model, new Point(layout?.X ?? 80, layout?.Y ?? 80), canParent);
                Nodes.Add(node);
                byId[model.Id] = node;
            }
            foreach (CaiNode model in MainTree.Nodes)
            {
                if (!byId.TryGetValue(model.Id, out CaiNodeViewModel source) || source.Outputs.Count == 0) continue;
                foreach (string child in model.Children)
                {
                    if (!byId.TryGetValue(child, out CaiNodeViewModel target)) continue;
                    source.Outputs[0].IsConnected = true;
                    target.Inputs[0].IsConnected = true;
                    Connections.Add(new CaiConnectionViewModel(source.Outputs[0], target.Inputs[0]));
                }
            }
            selectedNode = selectedId == null ? null : Nodes.FirstOrDefault(x => x.Model.Id == selectedId);
            OnPropertyChanged(nameof(SelectedNode));
            RefreshDiagnostics();
        }
        finally { suppress = false; }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    void RefreshDiagnostics()
    {
        Diagnostics.Clear();
        foreach (CaiDiagnostic diagnostic in CaiValidator.Validate(Document, catalog))
            Diagnostics.Add((diagnostic.Severity == CaiDiagnosticSeverity.Error ? "ERROR " : "WARN  ") + diagnostic);
    }
}

public sealed class CaiNodeViewModel : NotifyObject
{
    readonly CaiEditorViewModel owner;
    Point location;
    public CaiNodeViewModel(CaiEditorViewModel owner, CaiNode model, Point location, bool canParent)
    {
        this.owner = owner;
        Model = model;
        this.location = location;
        Inputs.Add(new CaiConnectorViewModel(this, true));
        if (canParent) Outputs.Add(new CaiConnectorViewModel(this, false));
    }
    public CaiNode Model { get; }
    public string Title => string.IsNullOrWhiteSpace(Model.Name) ? Model.Type : Model.Name + " · " + Model.Type;
    public string? Name { get => Model.Name; set { if (value != Model.Name) owner.Rename(this, value); } }
    public Point Location { get => location; set { if (location == value) return; location = value; OnPropertyChanged(); owner.SetLocation(this, value); } }
    public ObservableCollection<CaiConnectorViewModel> Inputs { get; } = new ObservableCollection<CaiConnectorViewModel>();
    public ObservableCollection<CaiConnectorViewModel> Outputs { get; } = new ObservableCollection<CaiConnectorViewModel>();
}

public sealed class CaiConnectorViewModel : NotifyObject
{
    Point anchor;
    bool connected;
    public CaiConnectorViewModel(CaiNodeViewModel owner, bool input) { Owner = owner; IsInput = input; }
    public CaiNodeViewModel Owner { get; }
    public bool IsInput { get; }
    public Point Anchor { get => anchor; set { anchor = value; OnPropertyChanged(); } }
    public bool IsConnected { get => connected; set { connected = value; OnPropertyChanged(); } }
}

public sealed class CaiConnectionViewModel
{
    public CaiConnectionViewModel(CaiConnectorViewModel source, CaiConnectorViewModel target) { Source = source; Target = target; }
    public CaiConnectorViewModel Source { get; }
    public CaiConnectorViewModel Target { get; }
}

public sealed class CaiPendingConnection
{
    CaiConnectorViewModel? source;
    public CaiPendingConnection(CaiEditorViewModel owner)
    {
        StartCommand = new DelegateCommand(value => source = value as CaiConnectorViewModel);
        FinishCommand = new DelegateCommand(value =>
        {
            if (source != null && value is CaiConnectorViewModel target) owner.TryConnect(source, target);
            source = null;
        });
    }
    public ICommand StartCommand { get; }
    public ICommand FinishCommand { get; }
}

public sealed class DelegateCommand : ICommand
{
    readonly Action<object?> execute;
    public DelegateCommand(Action<object?> execute) { this.execute = execute; }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => execute(parameter);
#pragma warning disable CS0067
    public event EventHandler? CanExecuteChanged;
#pragma warning restore CS0067
}

public abstract class NotifyObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
