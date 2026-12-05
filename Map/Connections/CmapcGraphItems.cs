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

/// <summary>属性变化通知的基类。</summary>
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

/// <summary>图里的一张地图节点。项目里有对应的 .cmap 就是它的内容；连接里提到但项目里没有的图是 <see cref="IsMissing"/>。</summary>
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

    /// <summary>对应的 .cmap 完整路径；图不在项目里时为 null。</summary>
    public string? FilePath { get; }

    public string? FileName => FilePath == null ? null : System.IO.Path.GetFileName(FilePath);

    public bool IsMissing => FileName == null;

    public string Subtitle => FileName ?? "not in this project";

    /// <summary>接口列表：出口在前（边缘、门），落点在后。</summary>
    public List<CmapcPortViewModel> Ports { get; } = new List<CmapcPortViewModel>();

    /// <summary>图坐标，由 Nodify 拖动时写回。</summary>
    public Point Location { get => location; set => Set(ref location, value); }

    /// <summary>有连线画红时为 true，节点边框跟着变红。</summary>
    public bool HasError { get => hasError; set => Set(ref hasError, value); }
}

/// <summary>一个标记点，是节点上的一个接口。出口的连接器在右边（左边缘出口在左边），落点的在左边。</summary>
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

    /// <summary>连接器在节点左边：落点，和左边缘出口（ExitL_）。其它出口在右边。</summary>
    public bool OnLeft => Kind == CmapcEndpointKind.Other
                          || (Kind == CmapcEndpointKind.Edge && CmapcEndpoints.TryParseEdge(Lp, out char side, out _) && side == 'L');

    /// <summary>连接里用到，但地图里没有这个标记点。</summary>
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

    /// <summary>连接器的中心点（图坐标）。由 Nodify 通过 OneWayToSource 写入。</summary>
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

/// <summary>一条连线，对应 <see cref="CmapcDocument.Links"/> 里的一个 <see cref="CmapcLink"/>。画成从 <see cref="Source"/> 到 <see cref="Target"/> 的曲线。</summary>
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

    /// <summary>出发的接口（<see cref="CmapcLink.Map"/>、<see cref="CmapcLink.Lp"/>）。</summary>
    public CmapcPortViewModel Source { get; }

    /// <summary>落点（<see cref="CmapcLink.ToMap"/>、<see cref="CmapcLink.ToLp"/>）。</summary>
    public CmapcPortViewModel Target { get; }

    public Point SourcePoint => Source.Anchor;

    public Point TargetPoint => Target.Anchor;

    /// <summary>有 Error 诊断时为 true，线画红。</summary>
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

/// <summary>诊断列表的一行。<see cref="Link"/> 为 null 时是和某条连线无关的问题（比如 .cmap 解析失败）。</summary>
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

/// <summary>最简单的 <see cref="System.Windows.Input.ICommand"/>，参数交给回调。</summary>
internal sealed class CmapcCommand : System.Windows.Input.ICommand
{
    private readonly Action<object?> execute;

    public CmapcCommand(Action<object?> execute) => this.execute = execute;

    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => execute(parameter);
}
