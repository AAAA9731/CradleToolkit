#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using CradleLoader.Map.Authoring;
using Nodify;

namespace CradleToolkit.Map.Connections;

/// <summary>Base class for property change notification.</summary>
public abstract class CmapcObservable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>A map node in the graph. Its content is the matching .cmap in the project; a map mentioned in connections but not in the project is <see cref="IsMissing"/>.</summary>
public sealed class CmapcNodeViewModel : CmapcObservable
{
    private Point location;
    private bool hasError;

    public CmapcNodeViewModel(string mapKey, string? filePath, Point location)
    {
        MapKey = mapKey;
        FilePath = filePath;
        this.location = location;
    }

    public string MapKey { get; }

    /// <summary>Full path of the matching .cmap; null when the map is not in the project.</summary>
    public string? FilePath { get; }

    public string? FileName => FilePath == null ? null : System.IO.Path.GetFileName(FilePath);

    public bool IsMissing => FileName == null;

    public string Subtitle => FileName ?? "not in this project";

    /// <summary>Ports: exits first (edges, doors), then landing points.</summary>
    public List<CmapcPortViewModel> Ports { get; } = new List<CmapcPortViewModel>();

    /// <summary>Graph coordinates, written back by Nodify while dragging.</summary>
    public Point Location { get => location; set => Set(ref location, value); }

    /// <summary>True when a connection is drawn red; the node border turns red too.</summary>
    public bool HasError { get => hasError; set => Set(ref hasError, value); }
}

/// <summary>A marker, which is one port on the node. Exits have the connector on the right (left-edge exits on the left), landing points on the left.</summary>
public sealed class CmapcPortViewModel : CmapcObservable
{
    private Point anchor;

    public CmapcPortViewModel(CmapcNodeViewModel node, string lp, CmapcEndpointKind kind, bool isMissing)
    {
        Node = node;
        Lp = lp;
        Kind = kind;
        IsMissing = isMissing;
    }

    public CmapcNodeViewModel Node { get; }

    public string MapKey => Node.MapKey;

    public string Lp { get; }

    public CmapcEndpointKind Kind { get; }

    public bool IsExit => Kind != CmapcEndpointKind.Other;

    /// <summary>The connector is on the node's left: landing points and left-edge exits (ExitL_). Other exits are on the right.</summary>
    public bool OnLeft => Kind == CmapcEndpointKind.Other
                          || (Kind == CmapcEndpointKind.Edge && CmapcEndpoints.TryParseEdge(Lp, out char side, out _) && side == 'L');

    /// <summary>Used in connections, but the map has no such marker.</summary>
    public bool IsMissing { get; }

    public string Label
    {
        get
        {
            string text = Kind switch
            {
                CmapcEndpointKind.Edge => "→ " + Lp,
                CmapcEndpointKind.Door => "Door " + Lp,
                _ => "Landing " + Lp,
            };
            return IsMissing ? text + " (missing)" : text;
        }
    }

    public string ToolTipText
    {
        get
        {
            string kind = Kind switch
            {
                CmapcEndpointKind.Edge => "Edge exit: lands on the opposite edge exit of the other map.",
                CmapcEndpointKind.Door => "Door: lands on the chosen landing point (goto / jump_at).",
                _ => "Landing point: can only be the end of a one-way link.",
            };
            return IsMissing ? kind + " The map has no label point with this key." : kind;
        }
    }

    /// <summary>Center of the connector (graph coordinates). Written by Nodify through OneWayToSource.</summary>
    public Point Anchor
    {
        get => anchor;
        set
        {
            if (anchor == value) return;
            anchor = value;
            AnchorChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public event EventHandler? AnchorChanged;
}

/// <summary>A connection, matching one <see cref="CmapcLink"/> in <see cref="CmapcDocument.Links"/>. Drawn as a curve from <see cref="Source"/> to <see cref="Target"/>.</summary>
public sealed class CmapcLinkViewModel : CmapcObservable
{
    private static readonly Brush LinkBrush = Frozen(Color.FromRgb(0x4F, 0xA3, 0xD1));
    private static readonly Brush ErrorBrush = Frozen(Color.FromRgb(0xE5, 0x53, 0x4B));
    private bool hasError;

    public CmapcLinkViewModel(CmapcLink model, CmapcPortViewModel source, CmapcPortViewModel target, bool hasError)
    {
        Model = model;
        Source = source;
        Target = target;
        this.hasError = hasError;
        source.AnchorChanged += (_, _) => Raise(nameof(SourcePoint));
        target.AnchorChanged += (_, _) => Raise(nameof(TargetPoint));
    }

    public CmapcLink Model { get; }

    /// <summary>The starting port (<see cref="CmapcLink.Map"/>, <see cref="CmapcLink.Lp"/>).</summary>
    public CmapcPortViewModel Source { get; }

    /// <summary>The landing point (<see cref="CmapcLink.ToMap"/>, <see cref="CmapcLink.ToLp"/>).</summary>
    public CmapcPortViewModel Target { get; }

    public Point SourcePoint => Source.Anchor;

    public Point TargetPoint => Target.Anchor;

    /// <summary>True when there is an Error diagnostic; the line is drawn red.</summary>
    public bool HasError { get => hasError; set => Set(ref hasError, value); }

    public bool IsOneWay => Model.OneWay;

    public ArrowHeadEnds ArrowEnds => Model.OneWay ? ArrowHeadEnds.End : ArrowHeadEnds.Both;

    public Brush StrokeBrush => HasError ? ErrorBrush : LinkBrush;

    public string Description => Model.Describe();

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}

/// <summary>One row of the diagnostics list. When <see cref="Link"/> is null, the problem is not about any connection (such as a .cmap failing to parse).</summary>
public sealed class CmapcDiagnosticItem
{
    public CmapcDiagnosticItem(string severity, string message, CmapcLinkViewModel? link)
    {
        Severity = severity;
        Message = message;
        Link = link;
    }

    public string Severity { get; }

    public string Message { get; }

    public CmapcLinkViewModel? Link { get; }

    public override string ToString() => Severity + ": " + Message;
}

/// <summary>The simplest <see cref="System.Windows.Input.ICommand"/>; the parameter goes to the callback.</summary>
internal sealed class CmapcCommand : System.Windows.Input.ICommand
{
    private readonly Action<object?> execute;

    public CmapcCommand(Action<object?> execute) => this.execute = execute;

    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => execute(parameter);
}
