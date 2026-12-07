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

/// <summary>One item in the dropdowns of the property panel's Navigation section: the value written to NaviUp/Down/Left/Right and the text shown.</summary>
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
/// Navigation view (Nodify): one node per navigable element in a canvas, placed where the element is, with a connector on each side; lines show where each arrow key leads
/// (solid lines are manual links, dashed lines are automatic). Drag from a connector onto another element to link; right-click a connector to set "Stop here" or go back to automatic.
/// Recomputed on element changes only while the navigation view is open.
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

    /// <summary>The window being edited: drawn under the nodes (window top-left at (0, 0) in the graph); the viewport is fitted to its size when the view opens.</summary>
    public CuiElement? Root => owner.RootElement;

    /// <summary>Path of the .cui: the window preview underneath uses it to find localized text in the project.</summary>
    public string? FilePath => owner.FilePath;

    /// <summary>Draw automatic links (dashed). When off, only manual links are shown.</summary>
    [ObservableProperty]
    private bool _showAutomatic = true;

    /// <summary>Hint from the last action (for example why a link failed).</summary>
    [ObservableProperty]
    private string _message = "";

    /// <summary>Invalid manual navigation (a generation error), one per line.</summary>
    [ObservableProperty]
    private string _problems = "";

    /// <summary>Whether the window has a canvas (positioned layout, or a canvas placed in it); when not, the navigation view shows an explanation.</summary>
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

    // A node clicked in the navigation view: the property panel shows that element.
    partial void OnSelectedNodeChanged(CuiNavNodeViewModel? value)
    {
        if (!syncingSelection && value != null && owner.SelectedElement != value.Element)
            owner.SelectedElement = value.Element;
    }

    /// <summary>Recomputes nodes and lines from the current elements (while the navigation view is open, runs whenever an element changes).</summary>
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

    /// <summary>Removes the selected line if it is a manual link (Delete in the navigation view).</summary>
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

    // Recompute on element changes: watch the window and every element under it (elements are flat under the window).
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
            // Old elements are not available on clear: watch everything again.
            Watch(watchedRoot);
        }

        QueueRebuild();
    }

    private void Element_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Selection does not affect navigation; everything else (position, size, name, navigation...) may.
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

/// <summary>A node in the navigation view: laid over a navigable element, with the same size and position as in the preview.</summary>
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

    /// <summary>The canvas that directly holds it (a canvas start, or a window with positioned layout): it can only link within the same canvas.</summary>
    public CuiElement Canvas { get; }

    public string Label { get; }

    /// <summary>Top-left position in the preview (origin at the window's top-left).</summary>
    public Point Location { get; }

    public double Width { get; }
    public double Height { get; }

    /// <summary>The four connectors, in the order of <see cref="CuiNavigationPlanner.Directions"/> (left, up, right, down).</summary>
    public IReadOnlyList<CuiNavConnectorViewModel> Connectors { get; }

    public CuiNavConnectorViewModel Left => Connectors[0];
    public CuiNavConnectorViewModel Up => Connectors[1];
    public CuiNavConnectorViewModel Right => Connectors[2];
    public CuiNavConnectorViewModel Down => Connectors[3];

    /// <summary>Midpoint of one side (connector, line end), in preview coordinates.</summary>
    internal Point SidePoint(string direction) => direction switch
    {
        "Left" => new Point(Location.X, Location.Y + Height / 2),
        "Right" => new Point(Location.X + Width, Location.Y + Height / 2),
        "Up" => new Point(Location.X + Width / 2, Location.Y),
        _ => new Point(Location.X + Width / 2, Location.Y + Height),
    };
}

/// <summary>Connector on one side of a node: where this arrow key leads (manual, automatic, stop here, none); changed via the context menu.</summary>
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

    /// <summary>Left, Up, Right, Down.</summary>
    public string Direction { get; }

    /// <summary>Manual, Auto, Blocked, Empty (<see cref="CuiNavigationGraph.TargetKind"/>); the connector is colored by it.</summary>
    public string State { get; }

    // Nodify responds to Alt+click (disconnect) only on connectors with IsConnected; "Stop here" counts too, so Alt+click can return it to automatic.
    public bool IsConnected => State != nameof(CuiNavigationGraph.TargetKind.Empty);

    public string ToolTip { get; }

    public ICommand StopHereCommand { get; }
    public ICommand AutomaticCommand { get; }
}

/// <summary>A line: <see cref="From"/> leads to <see cref="To"/> by <see cref="Direction"/>; two-way lines have arrows at both ends.</summary>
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

    /// <summary>Removes this manual link (automatic ones cannot be removed; to change one, set "Stop here" on the connector or link it elsewhere).</summary>
    public ICommand RemoveCommand { get; }
}

/// <summary>The wire being dragged: starts at one connector and links when dropped on another element (its connector or the element itself).</summary>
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
