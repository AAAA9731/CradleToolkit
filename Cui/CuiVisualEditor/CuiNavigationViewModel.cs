using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>属性面板 Navigation 段下拉框的一项：写进 NaviUp/Down/Left/Right 的值和显示的文字。</summary>
public sealed class CuiNavigationChoice
{
    public CuiNavigationChoice(string value, string label)
    {
        Value = value;
        Label = label;
    }

    public string Value { get; }
    public string Label { get; }

    public override string ToString() => Label;
}

/// <summary>
/// 导航视图（Nodify）：画布里每个能导航的元素一个节点，摆在元素原位，四边各一个连接点；线是按方向键以后到哪
/// （实线是手动连的，虚线是自动找的）。从连接点拖到另一个元素上连线，右键连接点设"不导航"或退回自动。
/// 只在导航视图打开时跟着元素的改动重算。
/// </summary>
public sealed partial class CuiNavigationViewModel : ObservableObject
{
    private readonly CuiVisualEditorViewModel owner;
    private readonly Dispatcher dispatcher;
    private CuiElement? watchedRoot;
    private bool rebuildQueued;
    private bool syncingSelection;

    internal CuiNavigationViewModel(CuiVisualEditorViewModel owner)
    {
        this.owner = owner;
        dispatcher = Dispatcher.CurrentDispatcher;
        PendingLink = new CuiNavPendingLink(this);
        owner.PropertyChanged += Owner_PropertyChanged;
        Watch(owner.RootElement);
    }

    public ObservableCollection<CuiNavNodeViewModel> Nodes { get; } = new ObservableCollection<CuiNavNodeViewModel>();
    public ObservableCollection<CuiNavLinkViewModel> Links { get; } = new ObservableCollection<CuiNavLinkViewModel>();

    public CuiNavPendingLink PendingLink { get; }

    /// <summary>正在编辑的窗口：画在节点底下（窗口左上角在图的 (0, 0)），视图打开时按它的大小摆视口。</summary>
    public CuiElement? Root => owner.RootElement;

    /// <summary>.cui 的路径：底下的窗口预览按它找项目里的本地化文本。</summary>
    public string? FilePath => owner.FilePath;

    /// <summary>画自动找的线（虚线）。关掉时只看手动连的。</summary>
    [ObservableProperty]
    private bool _showAutomatic = true;

    /// <summary>上一步操作的提示（比如连不上的原因）。</summary>
    [ObservableProperty]
    private string _message = "";

    /// <summary>写错的手动导航（生成代码时会报错），一行一条。</summary>
    [ObservableProperty]
    private string _problems = "";

    /// <summary>窗口里有没有画布（按位置布局，或者放了画布）；没有时导航视图显示说明。</summary>
    [ObservableProperty]
    private bool _hasCanvas;

    [ObservableProperty]
    private CuiNavNodeViewModel? _selectedNode;

    [ObservableProperty]
    private CuiNavLinkViewModel? _selectedLink;

    public bool HasMessage => Message.Length > 0;
    public bool HasProblems => Problems.Length > 0;

    partial void OnMessageChanged(string value) => OnPropertyChanged(nameof(HasMessage));

    partial void OnProblemsChanged(string value) => OnPropertyChanged(nameof(HasProblems));

    partial void OnShowAutomaticChanged(bool value) => Rebuild();

    // 点了导航视图里的节点：属性面板跟着显示那个元素。
    partial void OnSelectedNodeChanged(CuiNavNodeViewModel? value)
    {
        if (!syncingSelection && value != null && owner.SelectedElement != value.Element)
            owner.SelectedElement = value.Element;
    }

    /// <summary>按现在的元素重新算节点和线（导航视图打开时，元素一改就排一次）。</summary>
    public void Rebuild()
    {
        rebuildQueued = false;
        CuiNavigationGraph graph = CuiNavigationGraph.Build(owner.RootElement);
        var nodes = new Dictionary<CuiNavigationGraph.Node, CuiNavNodeViewModel>();
        foreach (CuiNavigationGraph.Node node in graph.Nodes)
            nodes[node] = new CuiNavNodeViewModel(this, graph, node);

        SelectedLink = null;
        Links.Clear();
        Nodes.Clear();
        foreach (CuiNavNodeViewModel node in nodes.Values)
            Nodes.Add(node);
        foreach (CuiNavigationGraph.Link link in graph.Links)
        {
            if (link.Manual || ShowAutomatic)
                Links.Add(new CuiNavLinkViewModel(this, nodes[link.From], link.Direction, nodes[link.To], link.Manual, link.TwoWay));
        }

        HasCanvas = graph.HasCanvas;
        Problems = string.Join(Environment.NewLine, graph.Problems.Distinct());
        SyncSelection();
    }

    internal void Link(CuiNavConnectorViewModel from, object? target)
    {
        CuiNavNodeViewModel? to = target switch
        {
            CuiNavConnectorViewModel connector => connector.Node,
            CuiNavNodeViewModel node => node,
            _ => null,
        };
        if (to == null || to == from.Node)
            return;

        if (to.Canvas != from.Node.Canvas)
        {
            Message = "Links only connect controls in the same canvas.";
            return;
        }

        string back = CuiNavigationPlanner.Opposite(from.Direction);
        Message = owner.LinkNavigation(from.Node.Element, from.Direction, to.Element)
            ? $"{from.Node.Label} {from.Direction} ↔ {to.Label} {back}"
            : "";
    }

    internal void SetDirection(CuiNavConnectorViewModel connector, string value)
    {
        Message = "";
        owner.SetNavigation(connector.Node.Element, connector.Direction, value);
    }

    internal void Remove(CuiNavLinkViewModel link)
    {
        Message = "";
        if (link.IsManual)
            owner.RemoveNavigationLink(link.From.Element, link.Direction, link.To.Element);
    }

    /// <summary>选中的线是手动连的就去掉（导航视图里按 Delete）。</summary>
    public void RemoveSelectedLink()
    {
        if (SelectedLink != null)
            Remove(SelectedLink);
    }

    private void SyncSelection()
    {
        syncingSelection = true;
        try
        {
            SelectedNode = Nodes.FirstOrDefault(n => n.Element == owner.SelectedElement);
        }
        finally
        {
            syncingSelection = false;
        }
    }

    private void Owner_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CuiVisualEditorViewModel.RootElement):
                Watch(owner.RootElement);
                OnPropertyChanged(nameof(Root));
                QueueRebuild();
                break;
            case nameof(CuiVisualEditorViewModel.FilePath):
                OnPropertyChanged(nameof(FilePath));
                break;
            case nameof(CuiVisualEditorViewModel.SelectedElement):
                SyncSelection();
                break;
            case nameof(CuiVisualEditorViewModel.IsNavigationMode):
                Message = "";
                break;
        }
    }

    // 跟着元素的改动重算：盯住窗口和它下面的每个元素（元素是平铺在窗口下的）。
    private void Watch(CuiElement? root)
    {
        if (watchedRoot != null)
        {
            watchedRoot.Children.CollectionChanged -= Children_CollectionChanged;
            watchedRoot.PropertyChanged -= Element_PropertyChanged;
            foreach (CuiElement child in watchedRoot.Children)
                child.PropertyChanged -= Element_PropertyChanged;
        }

        watchedRoot = root;
        if (root != null)
        {
            root.Children.CollectionChanged += Children_CollectionChanged;
            root.PropertyChanged += Element_PropertyChanged;
            foreach (CuiElement child in root.Children)
                child.PropertyChanged += Element_PropertyChanged;
        }
    }

    private void Children_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (CuiElement item in e.OldItems)
                item.PropertyChanged -= Element_PropertyChanged;
        }

        if (e.NewItems != null)
        {
            foreach (CuiElement item in e.NewItems)
                item.PropertyChanged += Element_PropertyChanged;
        }

        if (e.Action == NotifyCollectionChangedAction.Reset && watchedRoot != null)
        {
            // 清空时拿不到旧的元素：整个重新盯一遍。
            Watch(watchedRoot);
        }

        QueueRebuild();
    }

    private void Element_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 选中状态不影响导航；其余（位置、大小、名字、导航……）都可能影响。
        if (e.PropertyName == nameof(CuiElement.IsSelected) || e.PropertyName == nameof(CuiElement.IsLineSelected))
            return;
        QueueRebuild();
    }

    private void QueueRebuild()
    {
        if (!owner.IsNavigationMode || rebuildQueued)
            return;
        rebuildQueued = true;
        dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (rebuildQueued)
                Rebuild();
        }));
    }
}

/// <summary>导航视图里的一个节点：盖在一个能导航的元素上，大小、位置和预览里一样。</summary>
public sealed class CuiNavNodeViewModel
{
    internal CuiNavNodeViewModel(CuiNavigationViewModel owner, CuiNavigationGraph graph, CuiNavigationGraph.Node node)
    {
        Element = node.Element;
        Canvas = node.Canvas;
        Label = node.Label;
        Location = node.Rect.TopLeft;
        Width = Math.Max(1, node.Rect.Width);
        Height = Math.Max(1, node.Rect.Height);
        Connectors = CuiNavigationPlanner.Directions
            .Select(d => new CuiNavConnectorViewModel(owner, this, d, graph.TargetOf(node, d)))
            .ToList();
    }

    public CuiElement Element { get; }

    /// <summary>直接放着它的画布（画布开头，或按位置布局的窗口）：只能和同一块画布里的连。</summary>
    public CuiElement Canvas { get; }

    public string Label { get; }

    /// <summary>左上角在预览里的位置（窗口左上角为原点）。</summary>
    public Point Location { get; }

    public double Width { get; }
    public double Height { get; }

    /// <summary>四个连接点，顺序同 <see cref="CuiNavigationPlanner.Directions"/>（左、上、右、下）。</summary>
    public IReadOnlyList<CuiNavConnectorViewModel> Connectors { get; }

    public CuiNavConnectorViewModel Left => Connectors[0];
    public CuiNavConnectorViewModel Up => Connectors[1];
    public CuiNavConnectorViewModel Right => Connectors[2];
    public CuiNavConnectorViewModel Down => Connectors[3];

    /// <summary>某一边的中点（连接点、线的端点），预览坐标。</summary>
    internal Point SidePoint(string direction) => direction switch
    {
        "Left" => new Point(Location.X, Location.Y + Height / 2),
        "Right" => new Point(Location.X + Width, Location.Y + Height / 2),
        "Up" => new Point(Location.X + Width / 2, Location.Y),
        _ => new Point(Location.X + Width / 2, Location.Y + Height),
    };
}

/// <summary>节点一边的连接点：这个方向按键以后到哪（手动、自动、不导航、没有），右键菜单改它。</summary>
public sealed class CuiNavConnectorViewModel
{
    internal CuiNavConnectorViewModel(CuiNavigationViewModel owner, CuiNavNodeViewModel node, string direction, CuiNavigationGraph.Target target)
    {
        Node = node;
        Direction = direction;
        State = target.Kind.ToString();
        string to = target.To?.Label ?? "";
        ToolTip = target.Kind switch
        {
            CuiNavigationGraph.TargetKind.Manual => $"{direction} → {to} (linked; {to} comes back with {CuiNavigationPlanner.Opposite(direction)}). Drag to link elsewhere, right-click to reset.",
            CuiNavigationGraph.TargetKind.Auto => $"{direction} → {to} (automatic: nearest control in that direction). Drag to another control to link.",
            CuiNavigationGraph.TargetKind.Blocked => $"{direction}: stops here (None). Right-click to make it automatic again.",
            _ => $"{direction}: nothing in this canvas that way; the game links it to controls outside the canvas, if any.",
        };
        StopHereCommand = new RelayCommand(() => owner.SetDirection(this, CuiNavigationPlanner.None));
        AutomaticCommand = new RelayCommand(() => owner.SetDirection(this, ""));
    }

    public CuiNavNodeViewModel Node { get; }

    /// <summary>Left、Up、Right、Down。</summary>
    public string Direction { get; }

    /// <summary>Manual、Auto、Blocked、Empty（<see cref="CuiNavigationGraph.TargetKind"/>），连接点按它上色。</summary>
    public string State { get; }

    // Nodify 只对 IsConnected 的连接点响应 Alt+点击（断开），不导航的也算，Alt+点击才能退回自动。
    public bool IsConnected => State != nameof(CuiNavigationGraph.TargetKind.Empty);

    public string ToolTip { get; }

    public ICommand StopHereCommand { get; }
    public ICommand AutomaticCommand { get; }
}

/// <summary>一条线：<see cref="From"/> 按 <see cref="Direction"/> 到 <see cref="To"/>；双向时两头都有箭头。</summary>
public sealed class CuiNavLinkViewModel
{
    internal CuiNavLinkViewModel(CuiNavigationViewModel owner, CuiNavNodeViewModel from, string direction, CuiNavNodeViewModel to, bool manual, bool twoWay)
    {
        From = from;
        Direction = direction;
        To = to;
        IsManual = manual;
        TwoWay = twoWay;
        Source = from.SidePoint(direction);
        Target = to.SidePoint(CuiNavigationPlanner.Opposite(direction));
        string back = CuiNavigationPlanner.Opposite(direction);
        string how = manual ? "linked" : "automatic";
        ToolTip = twoWay
            ? $"{from.Label} {direction} ↔ {to.Label} {back} ({how})"
            : $"{from.Label} {direction} → {to.Label} ({how})";
        RemoveCommand = new RelayCommand(() => owner.Remove(this), () => IsManual);
    }

    public CuiNavNodeViewModel From { get; }
    public string Direction { get; }
    public CuiNavNodeViewModel To { get; }
    public bool IsManual { get; }
    public bool TwoWay { get; }
    public Point Source { get; }
    public Point Target { get; }
    public string ToolTip { get; }

    /// <summary>去掉这条手动连线（自动的去不掉，要改就在连接点上设"不导航"或连到别处）。</summary>
    public ICommand RemoveCommand { get; }
}

/// <summary>正在拖的线：从一个连接点开始，放到另一个元素（它的连接点或者它本身）上时连起来。</summary>
public sealed class CuiNavPendingLink : ObservableObject
{
    private CuiNavConnectorViewModel? source;

    internal CuiNavPendingLink(CuiNavigationViewModel owner)
    {
        StartCommand = new RelayCommand<object>(p => source = p as CuiNavConnectorViewModel);
        FinishCommand = new RelayCommand<object>(target =>
        {
            CuiNavConnectorViewModel? from = source;
            source = null;
            if (from != null)
                owner.Link(from, target);
        });
    }

    public ICommand StartCommand { get; }
    public ICommand FinishCommand { get; }
}
