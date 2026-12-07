#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using CradleLoader.AI.Authoring;

namespace CradleToolkit.AI.BehaviorEditor;

public abstract class CaiNotifyObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

/// <summary>Drop hint on a node: lands as a child, inserts on the left or right, or is rejected.</summary>
public enum CaiDropMarker
{
    None,
    Child,
    Before,
    After,
    Rejected,
}

/// <summary>State handed to node view models on sync.</summary>
public sealed class CaiNodeState
{
    public CaiNode Model { get; set; } = new CaiNode();
    public string TypeLabel { get; set; } = string.Empty;
    public string TypeDescription { get; set; } = string.Empty;
    public string KindName { get; set; } = "Unknown";
    public int? Index { get; set; }
    public bool IsRoot { get; set; }
    public bool IsDetached { get; set; }
    public bool HasOutput { get; set; }
    public bool IsCollapsed { get; set; }
    public int HiddenCount { get; set; }
    public string? ErrorText { get; set; }
    public string? WarningText { get; set; }
}

public sealed class CaiNodeViewModel : CaiNotifyObject
{
    public const double Width = CaiTreeLayout.NodeWidth;
    public const double Height = CaiTreeLayout.NodeHeight;

    string title = string.Empty;
    string subtitle = string.Empty;
    string? name;
    string? description;
    string typeLabel = string.Empty;
    string typeDescription = string.Empty;
    string portSummary = string.Empty;
    string? indexText;
    string kindName = "Unknown";
    bool hasInput;
    bool hasOutput;
    bool outputFilled;
    bool isRoot;
    bool isDetached;
    bool isCollapsed;
    int hiddenCount;
    bool hasError;
    bool hasWarning;
    string? errorText;
    string? warningText;
    Point location;
    CaiDropMarker dropMarker;

    public CaiNodeViewModel(string id)
    {
        Id = id;
    }

    public string Id { get; }
    public CaiNode Model { get; private set; } = new CaiNode();

    public string Title { get => title; private set => SetField(ref title, value); }
    public string Subtitle { get => subtitle; private set => SetField(ref subtitle, value); }
    public string? Name { get => name; private set => SetField(ref name, value); }
    public string? Description { get => description; private set => SetField(ref description, value); }
    public string TypeLabel { get => typeLabel; private set => SetField(ref typeLabel, value); }
    public string TypeDescription { get => typeDescription; private set => SetField(ref typeDescription, value); }
    public string PortSummary { get => portSummary; private set => SetField(ref portSummary, value); }
    public string? IndexText { get => indexText; private set => SetField(ref indexText, value); }
    public string KindName { get => kindName; private set => SetField(ref kindName, value); }
    public bool HasInput { get => hasInput; private set => SetField(ref hasInput, value); }
    public bool HasOutput { get => hasOutput; private set => SetField(ref hasOutput, value); }
    public bool OutputFilled { get => outputFilled; private set => SetField(ref outputFilled, value); }
    public bool IsRoot { get => isRoot; private set => SetField(ref isRoot, value); }
    public bool IsDetached { get => isDetached; private set => SetField(ref isDetached, value); }
    public bool IsCollapsed { get => isCollapsed; private set => SetField(ref isCollapsed, value); }
    public int HiddenCount { get => hiddenCount; private set => SetField(ref hiddenCount, value); }
    public bool HasError { get => hasError; private set => SetField(ref hasError, value); }
    public bool HasWarning { get => hasWarning; private set => SetField(ref hasWarning, value); }
    public string? ErrorText { get => errorText; private set => SetField(ref errorText, value); }
    public string? WarningText { get => warningText; private set => SetField(ref warningText, value); }

    public Point Location { get => location; set => SetField(ref location, value); }

    public CaiDropMarker DropMarker { get => dropMarker; set => SetField(ref dropMarker, value); }

    /// <summary>Start of the wire: bottom center.</summary>
    public Point OutputPoint => new Point(location.X + Width / 2, location.Y + Height);

    /// <summary>End of the wire: top center.</summary>
    public Point InputPoint => new Point(location.X + Width / 2, location.Y);

    public void Update(CaiNodeState state)
    {
        Model = state.Model;
        Name = state.Model.Name;
        Description = state.Model.Description;
        TypeLabel = state.TypeLabel;
        TypeDescription = state.TypeDescription;
        Title = string.IsNullOrWhiteSpace(state.Model.Name) ? state.TypeLabel : state.Model.Name!;
        Subtitle = string.IsNullOrWhiteSpace(state.Model.Name) ? string.Empty : state.TypeLabel;
        PortSummary = SummarizePorts(state.Model);
        IndexText = state.Index?.ToString(CultureInfo.InvariantCulture);
        KindName = state.KindName;
        HasInput = !state.IsRoot;
        HasOutput = state.HasOutput;
        OutputFilled = state.Model.Children.Count > 0;
        IsRoot = state.IsRoot;
        IsDetached = state.IsDetached;
        IsCollapsed = state.IsCollapsed;
        HiddenCount = state.HiddenCount;
        HasError = state.ErrorText != null;
        HasWarning = state.WarningText != null;
        ErrorText = state.ErrorText;
        WarningText = state.WarningText;
    }

    static string SummarizePorts(CaiNode node)
    {
        var parts = new List<string>();
        foreach (var pair in node.Ports.Take(3))
        {
            JToken? token = pair.Value;
            string value = token == null ? string.Empty
                : token.Type == JTokenType.String ? ((string?)token ?? string.Empty)
                : token.ToString(Formatting.None);
            parts.Add(pair.Key + "=" + value);
        }
        if (node.Ports.Count > 3) parts.Add("...");
        return string.Join("  ", parts);
    }
}

public sealed class CaiConnectionViewModel : CaiNotifyObject
{
    Point source;
    Point target;

    public CaiConnectionViewModel(string parentId, string childId)
    {
        ParentId = parentId;
        ChildId = childId;
    }

    public string ParentId { get; }
    public string ChildId { get; }
    public string Key => ParentId + ">" + ChildId;
    public Point Source { get => source; private set => SetField(ref source, value); }
    public Point Target { get => target; private set => SetField(ref target, value); }

    public void SetEnds(Point from, Point to)
    {
        Source = from;
        Target = to;
    }
}

public sealed class CaiPaletteItem
{
    public CaiPaletteItem(CaiNodeDescriptor descriptor)
    {
        Descriptor = descriptor;
    }

    public CaiNodeDescriptor Descriptor { get; }
    public string Type => Descriptor.Type;
    public string DisplayName => Descriptor.DisplayName;
    // Group heading in the node palette: the kind shown in Chinese (groups are told apart by it, one name per kind).
    public string Group => KindGroupLabel(Descriptor.Kind);

    internal static string KindGroupLabel(CaiNodeKind kind) => kind switch
    {
        CaiNodeKind.Composite => "组合",
        CaiNodeKind.Decorator => "装饰",
        CaiNodeKind.Action => "动作",
        CaiNodeKind.Condition => "条件",
        CaiNodeKind.SubTree => "子树",
        _ => kind.ToString(),
    };
    public int GroupOrder => (int)Descriptor.Kind;
    public string Description => Descriptor.Description;
    public string Tooltip => string.IsNullOrWhiteSpace(Descriptor.Notes) ? Description : Description + "\n\n" + Descriptor.Notes;
    public string SecondLine => Type + (Descriptor.Origin == CaiNodeOrigin.Core ? string.Empty : "  [" + Descriptor.Origin + "]");
}

public sealed class CaiDiagnosticItem
{
    public CaiDiagnosticItem(string text, bool isError, string? nodeId)
    {
        Text = text;
        IsError = isError;
        NodeId = nodeId;
    }

    public string Text { get; }
    public bool IsError { get; }
    public string? NodeId { get; }
    public override string ToString() => Text;
}

/// <summary>How a port is edited. Raw is for ports not in the catalog, written as JSON directly.</summary>
public enum CaiPortEditKind
{
    Number,
    Integer,
    Boolean,
    String,
    Enum,
    Raw,
}

/// <summary>A port in the inspector. Commits go through <see cref="CaiEditorViewModel"/>; one commit is one undo step.</summary>
public sealed class CaiPortRowViewModel : CaiNotifyObject
{
    readonly CaiEditorViewModel owner;
    string text = string.Empty;
    bool flag;
    string bindChoice = CaiEditorViewModel.LiteralChoice;
    string enumValue = string.Empty;
    string? error;

    public CaiPortRowViewModel(CaiEditorViewModel owner, string nodeId, string name, string typeName,
        bool required, bool known, JToken? value, IEnumerable<string>? enumOptions,
        string description, double? minimum, double? maximum, bool behaviorRef = false)
    {
        this.owner = owner;
        IsBehaviorRef = behaviorRef;
        NodeId = nodeId;
        Name = name;
        TypeName = typeName;
        IsRequired = required;
        IsKnown = known;
        Description = description;
        Minimum = minimum;
        Maximum = maximum;
        Kind = KindOf(typeName, enumOptions != null);
        if (enumOptions != null)
            foreach (string option in enumOptions) EnumOptions.Add(option);

        string? binding = BindingKeyOf(value);
        bindChoice = binding ?? CaiEditorViewModel.LiteralChoice;
        if (value != null && Kind == CaiPortEditKind.Boolean) flag = value.Type == JTokenType.Boolean && (bool)value;
        if (value != null && Kind == CaiPortEditKind.Enum && value.Type == JTokenType.String) enumValue = (string?)value ?? string.Empty;
        text = value == null ? string.Empty : TextOf(value, Kind);

        BindOptions.Add(CaiEditorViewModel.LiteralChoice);
        foreach (string key in owner.BindingKeys) BindOptions.Add(key);
    }

    public string NodeId { get; }
    public string Name { get; }
    public string TypeName { get; }
    public bool IsRequired { get; }
    public bool IsKnown { get; }
    public CaiPortEditKind Kind { get; }
    /// <summary>SubTree.behavior: typed in the text box, or chosen from <see cref="BehaviorOptions"/> in the combo box next to it.</summary>
    public bool IsBehaviorRef { get; }
    public bool IsText => Kind == CaiPortEditKind.Number || Kind == CaiPortEditKind.Integer ||
                          Kind == CaiPortEditKind.String || Kind == CaiPortEditKind.Raw;
    public bool IsBoolean => Kind == CaiPortEditKind.Boolean;
    public bool IsEnum => Kind == CaiPortEditKind.Enum;
    public string Description { get; }
    public double? Minimum { get; }
    public double? Maximum { get; }
    public bool IsBindable => IsKnown && !IsEnum && Kind != CaiPortEditKind.Raw;
    public string RangeHint
    {
        get
        {
            var parts = new List<string>();
            if (Minimum.HasValue) parts.Add("min " + Minimum.Value.ToString(CultureInfo.InvariantCulture));
            if (Maximum.HasValue) parts.Add("max " + Maximum.Value.ToString(CultureInfo.InvariantCulture));
            if (IsEnum) parts.Add("可选值之一：" + string.Join(", ", EnumOptions));
            return string.Join("; ", parts);
        }
    }
    public ObservableCollection<string> EnumOptions { get; } = new ObservableCollection<string>();
    public ObservableCollection<string> BindOptions { get; } = new ObservableCollection<string>();
    public ObservableCollection<CaiBehaviorOption> BehaviorOptions { get; } = new ObservableCollection<CaiBehaviorOption>();

    public string Text { get => text; set => SetField(ref text, value); }
    public bool BoolValue { get => flag; set { if (SetField(ref flag, value)) CommitBool(value); } }
    public string EnumValue { get => enumValue; set { if (SetField(ref enumValue, value)) CommitEnum(value); } }
    public string BindChoice { get => bindChoice; set { if (SetField(ref bindChoice, value)) CommitBind(value); } }
    public string? Error { get => error; private set => SetField(ref error, value); }

    public void CommitText()
    {
        if (IsBehaviorRef)
        {
            CommitBehavior();
            return;
        }
        if (!IsText) return;
        Error = owner.TrySetPortFromText(NodeId, Name, Kind, Text, Minimum, Maximum, out string message) ? null : message;
    }

    public void CommitBool(bool value)
    {
        Error = owner.TrySetPortValue(NodeId, Name, new JValue(value), out string message) ? null : message;
    }

    public void CommitEnum(string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        Error = owner.TrySetPortValue(NodeId, Name, new JValue(value), out string message) ? null : message;
    }

    /// <summary>Writes <see cref="Text"/> to SubTree.behavior. Ids not in the list are allowed; validation warns when they are not found.</summary>
    public void CommitBehavior()
    {
        Error = owner.TrySetPortValue(NodeId, Name, new JValue(Text.Trim()), out string message) ? null : message;
    }

    public void SetBehaviorOptions(IEnumerable<CaiBehaviorOption> options)
    {
        BehaviorOptions.Clear();
        foreach (CaiBehaviorOption option in options) BehaviorOptions.Add(option);
    }

    public void CommitBind(string choice)
    {
        Error = owner.TrySetPortBinding(NodeId, Name, choice, out string message) ? null : message;
    }

    public void Remove()
    {
        owner.TrySetPortValue(NodeId, Name, null, out string message);
        Error = null;
        if (message.Length > 0) Error = message;
    }

    static CaiPortEditKind KindOf(string typeName, bool isEnum)
    {
        if (isEnum) return CaiPortEditKind.Enum;
        switch (typeName)
        {
            case "number": return CaiPortEditKind.Number;
            case "integer": return CaiPortEditKind.Integer;
            case "boolean": return CaiPortEditKind.Boolean;
            case "string": return CaiPortEditKind.String;
            default: return CaiPortEditKind.Raw;
        }
    }

    static string? BindingKeyOf(JToken? value)
    {
        if (value == null || value.Type != JTokenType.String) return null;
        string text = (string?)value ?? string.Empty;
        const string prefix = "{behavior.";
        if (!text.StartsWith(prefix, StringComparison.Ordinal) || !text.EndsWith("}", StringComparison.Ordinal)) return null;
        return text.Substring(prefix.Length, text.Length - prefix.Length - 1);
    }

    internal static string TextOf(JToken value, CaiPortEditKind kind)
    {
        if (kind == CaiPortEditKind.Raw) return value.ToString(Formatting.Indented);
        if (value.Type == JTokenType.String) return (string?)value ?? string.Empty;
        if (value.Type == JTokenType.Float)
            return ((double)value).ToString("R", CultureInfo.InvariantCulture);
        return value.ToString(Formatting.None);
    }
}

/// <summary>A row of the behavior parameter table. Default is parsed by TypeName; unparsable text is left for validation to report CAI0403.</summary>
public sealed class CaiParameterRowViewModel : CaiNotifyObject
{
    public static readonly string[] TypeNames = { "string", "boolean", "integer", "number" };

    string key;
    string typeName;
    string defaultText;
    string description;
    string? error;

    public CaiParameterRowViewModel(string key, string typeName, string defaultText, string description)
    {
        this.key = key;
        this.typeName = typeName;
        this.defaultText = defaultText;
        this.description = description;
    }

    public string Key { get => key; set => SetField(ref key, value); }
    public string TypeName { get => typeName; set => SetField(ref typeName, value); }
    public string DefaultText { get => defaultText; set => SetField(ref defaultText, value); }
    public string Description { get => description; set => SetField(ref description, value); }
    public string? Error { get => error; set => SetField(ref error, value); }
}
