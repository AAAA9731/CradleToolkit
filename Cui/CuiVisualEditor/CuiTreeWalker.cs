using CradleToolkit.Cui.Wire;
using System;
using System.Collections.Generic;


namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// Reads the <see cref="CuiElement"/> tree and decides which <see cref="ICuiEmitter"/> calls to emit and how parameters default.
/// What elements mean is decided only here; when adding an element type, change this and <see cref="ICuiEmitter"/>.
/// </summary>
internal static class CuiTreeWalker
{
    /// <param name="className">Generated class name; elements with the same name get no property (C# does not allow members named like their class).</param>
    public static void Walk(CuiElement root, ICuiEmitter emitter, string className = null)
    {
        emitter.CreateWindow(
            root.Name,
            root.PixelX,
            root.PixelY,
            root.Width,
            root.Height,
            root.AppearDir,
            root.AppearLen,
            root.Mask);

        if (!string.IsNullOrWhiteSpace(root.ViewModel))
        {
            string viewModel = root.ViewModel.Trim();
            if (!CSharpLiteral.IsQualifiedName(viewModel))
                throw new InvalidOperationException($"Window: ViewModel \"{viewModel}\" isn't a C# class name (write the full name, e.g. MyMod.SettingsViewModel).");
            emitter.SetViewModel(viewModel);
        }
        if (root.Scroll)
            emitter.SetScroll();

        if (root.FrameType != CuiFrameType.Main)
            emitter.SetFrameType(root.FrameType);
        if (root.Focusable)
            emitter.SetFocusable();

        var names = new NameTable();
        if (!string.IsNullOrEmpty(className))
            names.Reserved.Add(className);

        // List areas, canvases and flow panels can nest in each other (a list in a canvas must go in a panel); the top of the stack is the innermost.
        var regions = new Stack<Region>();
        int listDepth = 0;
        int navSeq = 0;

        // Window with positioned layout: the whole content area is one canvas at the bottom of the stack (IsWindow, not paired with any end marker).
        bool windowCanvas = root.Layout == CuiWindowLayout.Canvas;
        if (windowCanvas)
        {
            System.Windows.Rect content = CuiCanvasGeometry.WindowContent(root);
            emitter.BeginWindowCanvas();
            regions.Push(new Region { Kind = CuiElementType.CanvasBegin, Begin = root, IsWindow = true, Width = content.Width, Height = content.Height });
        }
        foreach (CuiElement child in root.Children)
        {
            Region? innermost = regions.Count == 0 ? null : regions.Peek();
            bool inCanvas = innermost != null && innermost.Kind == CuiElementType.CanvasBegin;
            CuiElementType type = child.ElementType;

            if (type == CuiElementType.ListBegin)
            {
                if (inCanvas)
                    throw new InvalidOperationException("A list area can't sit directly in a canvas (elements there are placed by X and Y); put it in a Panel inside the canvas.");

                CuiBindingSpec itemsSpec = ParseBindings(child)?.Find(b => b.Target == "Items")
                    ?? throw new InvalidOperationException("A list area (ListBegin) needs Items=\"{Binding ...}\" pointing at a collection.");
                emitter.BeginList(new CuiListParams { Items = itemsSpec });
                regions.Push(new Region { Kind = type, Begin = child });
                listDepth++;
                continue;
            }

            if (CuiElement.IsRegionBegin(type))
            {
                string? navId = null;
                if (inCanvas)
                {
                    emitter.PlaceAt(child.X, child.Y, child.Anchor);
                    if (CuiNavigationPlanner.IsNode(child, root.Children))
                    {
                        navId = "n" + navSeq++;
                        innermost!.Nodes.Add(NodeOf(child, navId, child.Width, child.Height, innermost));
                    }
                    else if (HasNavigation(child))
                    {
                        throw new InvalidOperationException($"{Describe(child)}: NaviUp/NaviDown/NaviLeft/NaviRight need a button, slider, input or color cell placed directly in this {type}; buttons inside groups or inner panels don't count.");
                    }
                }
                else
                {
                    RejectNavigation(child);
                }

                var p = new CuiRegionParams
                {
                    Bindings = ParseBindings(child),
                    Field = FieldName(child, listDepth > 0, names),
                    NavId = navId,
                    Name = child.Name,
                    Width = Math.Max(1, child.Width),
                    Height = Math.Max(1, child.Height),
                    Scroll = child.Scroll,
                };
                if (type == CuiElementType.CanvasBegin)
                    emitter.BeginCanvas(p);
                else
                    emitter.BeginPanel(p);

                regions.Push(new Region
                {
                    Kind = type,
                    Begin = child,
                    // The game's scrollable panels reserve 16 pixels for the scroll bar (Designer.fineRow), and anchors use the width after that; narrower than the scroll bar clamps to 0, matching CuiCanvasGeometry.InnerSize.
                    Width = Math.Max(0, p.Width - (p.Scroll ? CuiLineLayout.ScrollBarWidth : 0)),
                    Height = p.Height,
                });
                continue;
            }

            if (type == CuiElementType.ListEnd || CuiElement.IsRegionEnd(type))
            {
                CuiElementType expected = type == CuiElementType.ListEnd ? CuiElementType.ListBegin
                    : type == CuiElementType.CanvasEnd ? CuiElementType.CanvasBegin
                    : CuiElementType.PanelBegin;
                if (innermost == null || innermost.IsWindow || innermost.Kind != expected)
                {
                    string open = innermost == null || innermost.IsWindow ? "nothing is open" : innermost.Kind + " is still open";
                    throw new InvalidOperationException($"{type} has no matching {expected} ({open}).");
                }

                regions.Pop();
                if (type == CuiElementType.ListEnd)
                {
                    emitter.EndList();
                    listDepth--;
                    continue;
                }

                emitter.EndRegion();
                if (type == CuiElementType.CanvasEnd)
                {
                    List<CuiNavStatement> statements = CuiNavigationPlanner.Plan(innermost.Nodes);
                    if (statements.Count != 0)
                        emitter.Navigate(statements);
                }

                continue;
            }

            if (inCanvas)
            {
                if (type == CuiElementType.LineBreak || CuiElement.IsMarker(type))
                    throw new InvalidOperationException($"{type} can't sit directly in a canvas (elements there are placed by X and Y); put rows in a Panel inside the canvas.");

                System.Windows.Size size = CuiCanvasGeometry.SizeIn(child, new System.Windows.Size(innermost!.Width, innermost.Height));
                double w = size.Width, h = size.Height;

                // Sliders (slider + value box) and search bars are several blocks at runtime; the anchor uses only the first block's width, and later blocks follow to the right.
                // The editor positions the whole thing, so convert the whole to its top-left here before registering, so the in-game position matches the preview (the canvas size is fixed, so the conversion loses nothing).
                if ((type == CuiElementType.Slider || type == CuiElementType.SearchBar) && child.Anchor != CuiAnchor.TopLeft)
                {
                    System.Windows.Point topLeft = CuiNavigationPlanner.TopLeft(child.Anchor, child.X, child.Y, w, h, innermost.Width, innermost.Height);
                    emitter.PlaceAt(topLeft.X, topLeft.Y, CuiAnchor.TopLeft);
                }
                else
                {
                    emitter.PlaceAt(child.X, child.Y, child.Anchor);
                }

                string? navId = IsNavigable(type) ? "n" + navSeq++ : null;
                WalkChild(child, emitter, listDepth > 0, names, navId, innermost.Width);
                if (navId != null)
                    innermost.Nodes.Add(NodeOf(child, navId, w, h, innermost));

                continue;
            }

            RejectNavigation(child);
            WalkChild(child, emitter, listDepth > 0, names, null, null);
        }

        if (regions.Count > (windowCanvas ? 1 : 0))
            throw new InvalidOperationException($"{regions.Peek().Kind} has no matching {CuiElement.EndOf(regions.Peek().Kind)}.");

        if (windowCanvas)
        {
            List<CuiNavStatement> statements = CuiNavigationPlanner.Plan(regions.Pop().Nodes);
            if (statements.Count != 0)
                emitter.Navigate(statements);
            emitter.EndWindowCanvas();
        }

        string onBuildCompleted = Callback(root, "OnBuildCompleted", root.OnBuildCompleted);
        if (onBuildCompleted != null)
            emitter.OnBuildCompleted(onBuildCompleted);
    }

    /// <summary>A list area, canvas or flow panel that is still open.</summary>
    private sealed class Region
    {
        public CuiElementType Kind;
        public CuiElement? Begin;

        /// <summary>The window itself with positioned layout (the canvas at the bottom of the stack).</summary>
        public bool IsWindow;

        /// <summary>Usable width and height of the canvas or panel (anchors use it; scrollable ones exclude the scroll bar).</summary>
        public double Width;
        public double Height;

        /// <summary>Elements in the canvas that take part in navigation (only those placed directly in the canvas).</summary>
        public readonly List<CuiNavigationPlanner.Node> Nodes = new List<CuiNavigationPlanner.Node>();
    }

    /// <summary>Elements selectable by arrow keys: button-like controls, sliders, input boxes, radio groups, multi-check groups, button groups and search bars. Canvas and panel starts are handled separately (nodes only when they directly hold buttons).</summary>
    private static bool IsNavigable(CuiElementType type) => !CuiElement.IsRegionBegin(type) && CuiNavigationPlanner.IsNodeType(type);

    private static CuiNavigationPlanner.Node NodeOf(CuiElement e, string navId, double width, double height, Region canvas)
    {
        System.Windows.Point topLeft = CuiNavigationPlanner.TopLeft(e.Anchor, e.X, e.Y, width, height, canvas.Width, canvas.Height);
        return CuiNavigationPlanner.NodeFor(e, navId, new System.Windows.Rect(topLeft.X, topLeft.Y, Math.Max(0, width), Math.Max(0, height)));
    }

    private static bool HasNavigation(CuiElement e)
        => !string.IsNullOrWhiteSpace(e.NaviUp) || !string.IsNullOrWhiteSpace(e.NaviDown)
            || !string.IsNullOrWhiteSpace(e.NaviLeft) || !string.IsNullOrWhiteSpace(e.NaviRight);

    // Manual navigation only means something in a canvas (flow layout uses the game's automatic row-by-row navigation); written elsewhere it is an error, so nobody thinks it took effect.
    private static void RejectNavigation(CuiElement e)
    {
        if (HasNavigation(e))
        {
            string who = Describe(e);
            throw new InvalidOperationException($"{who}: NaviUp/NaviDown/NaviLeft/NaviRight only work for elements placed directly in a canvas.");
        }
    }

    /// <summary>The binding written on the element; null when none. Throws on a bad format, with the element name in the message.</summary>
    internal static List<CuiBindingSpec> ParseBindings(CuiElement e)
    {
        if (e.Bindings.Count == 0)
            return null;

        var specs = new List<CuiBindingSpec>();
        foreach (KeyValuePair<string, string> pair in e.Bindings)
        {
            CuiBindingSpec spec = CuiBindingSpec.Parse(pair.Key, pair.Value, out string error);
            if (spec == null)
                throw new InvalidOperationException(string.IsNullOrEmpty(e.Name) ? error : $"{e.Name}: {error}");
            specs.Add(spec);
        }

        return specs;
    }

    /// <summary>Element names: names generated properties must avoid (generated members, the class name) and names already used.</summary>
    private sealed class NameTable
    {
        public readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.Ordinal) { "Name", "ViewModel", "GetUIWindow", "BuildUI" };
        public readonly HashSet<string> Used = new HashSet<string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Named elements outside list areas become properties the code-behind can use directly: the name must be a C# identifier (Chinese works too), must not clash with generated members,
    /// and must not start with two underscores (reserved for generated code). Names outside list areas must be unique in the window (the game finds controls by name).
    /// </summary>
    private static string FieldName(CuiElement e, bool inList, NameTable names)
    {
        string? name = e.Name?.Trim();
        if (inList || name == null || name.Length == 0)
            return null;
        if (!names.Used.Add(name))
            throw new InvalidOperationException($"Two elements are named \"{name}\"; names must be unique in a window.");
        if (!CSharpLiteral.IsIdentifier(name) || names.Reserved.Contains(name) || name.StartsWith("__", StringComparison.Ordinal))
            return null;
        return name;
    }

    /// <summary>Callback method name: null when empty; an error when not a valid method name.</summary>
    private static string Callback(CuiElement e, string property, string method)
    {
        string? name = method?.Trim();
        if (name == null || name.Length == 0)
            return null;
        if (!CSharpLiteral.IsIdentifier(name))
            throw new InvalidOperationException($"{Describe(e)}: {property} \"{name}\" isn't a C# method name.");
        return name;
    }

    private static string Describe(CuiElement e) => string.IsNullOrWhiteSpace(e.Name) ? e.ElementType.ToString() : e.Name.Trim();

    /// <param name="navId">Number of an element in a canvas that takes part in navigation; null when it does not.</param>
    /// <param name="canvasWidth">Width of the canvas when placed directly in one (FullWidth converts to the width "to the canvas's right edge"); null when not in a canvas.</param>
    private static void WalkChild(CuiElement e, ICuiEmitter emitter, bool inList, NameTable names, string? navId, double? canvasWidth)
    {
        List<CuiBindingSpec> bindings = ParseBindings(e);
        string field = FieldName(e, inList, names);

        // A canvas has no "rest of this row": FullWidth runs from X to the canvas's right edge.
        double width = e.Width;
        bool fullWidth = e.FullWidth;
        if (canvasWidth is double available && fullWidth)
        {
            width = Math.Max(0, available - e.X);
            fullWidth = false;
        }
        switch (e.ElementType)
        {
            case CuiElementType.Text:
                emitter.AddText(new CuiTextParams
                {
                    Bindings = bindings,
                    Field = field,
                    NavId = navId,
                    Name = e.Name,
                    Text = e.Text,
                    Align = e.Align,
                    Width = width,
                    Height = e.Height,
                    Html = e.Html,
                    Size = e.Size,
                    LineSpacing = e.LineSpacing,
                    LetterSpacing = e.LetterSpacing,
                    Radius = e.Radius,
                    MarginX = e.MarginX,
                    FullWidth = fullWidth,
                    TextColor = CuiColor.Parse(e.Color, "FFFFFFFF"),
                    BackgroundColor = CuiColor.Parse(e.BackgroundColor, "00000000"),
                    BorderColor = CuiColor.Parse(e.BorderColor, "00000000"),
                });
                break;

            case CuiElementType.Button:
                emitter.AddButton(new CuiButtonParams
                {
                    Bindings = bindings,
                    Field = field,
                    NavId = navId,
                    Name = e.Name,
                    Title = e.Text,
                    Skin = e.Skin,
                    Width = width,
                    Height = e.Height,
                    OnClick = Callback(e, "OnClick", e.OnClick),
                    FullWidth = fullWidth,
                });
                break;

            case CuiElementType.Separator:
            {
                // The game's addHr, with swidth<=0, calls Br() first, then fills the row's usable width (use_w); DrawWidthRate decides how long it draws, without affecting the width it takes.
                // A horizontal line passes 0 to let the game compute it; the editor preview (CuiLineLayout) lays it out the same way, on a row of its own.
                double pixelWidth = e.Vertical ? e.Height : 0;
                emitter.AddSeparator(new CuiSeparatorParams
                {
                    Width = pixelWidth,
                    Vertical = e.Vertical,
                    LineHeight = e.LineHeight,
                    MarginBefore = e.MarginBefore,
                    MarginAfter = e.MarginAfter,
                    DashedLength = e.DashedLength,
                    DrawWidthRate = e.DrawWidthRate,
                    Color = CuiColor.Parse(e.Color, "000000BE"),
                });
                break;
            }

            case CuiElementType.LineBreak:
                emitter.Br();
                break;

            case CuiElementType.LineStyle:
                emitter.SetLineAlign(e.LineAlign);
                break;

            case CuiElementType.DefaultLineStyle:
                emitter.SetDefaultLineAlign();
                break;

            case CuiElementType.ButtonMulti:
                emitter.AddButtonMulti(new CuiButtonMultiParams
                {
                    Bindings = bindings,
                    Field = field,
                    NavId = navId,
                    Name = e.Name,
                    Titles = SplitList(e.Titles),
                    Skin = e.Skin,
                    Width = e.Width,
                    Height = e.Height,
                    Columns = e.Columns,
                    MarginW = e.MarginW,
                    MarginH = e.MarginH,
                    NaviLoop = e.NaviLoop,
                    DefMask = e.DefMask,
                    LockedMask = e.LockedMask,
                    OnClick = Callback(e, "OnClick", e.OnClick),
                });
                break;

            case CuiElementType.Checks:
                var checkItems = SplitKeyedList(e.Keys, e.Descs);
                emitter.AddChecks(new CuiChecksParams
                {
                    Bindings = bindings,
                    Field = field,
                    NavId = navId,
                    Name = e.Name,
                    Keys = checkItems.Keys,
                    Descs = checkItems.Descs,
                    Skin = e.Skin,
                    Width = e.Width,
                    Height = e.Height,
                    Scale = e.Scale,
                    Columns = e.Columns,
                    MarginW = RoundToInt(e.MarginW),
                    MarginH = RoundToInt(e.MarginH),
                    NaviLoop = e.NaviLoop,
                    DefMask = e.DefMask,
                    OnClick = Callback(e, "OnClick", e.OnClick),
                });
                break;

            case CuiElementType.Radio:
                var radioItems = SplitKeyedList(e.Keys, e.Descs);
                emitter.AddRadio(new CuiRadioParams
                {
                    Bindings = bindings,
                    Field = field,
                    NavId = navId,
                    Name = e.Name,
                    Keys = radioItems.Keys,
                    Descs = radioItems.Descs,
                    Skin = e.Skin,
                    Width = e.Width,
                    Height = e.Height,
                    Columns = e.Columns,
                    Scale = e.Scale,
                    MarginW = RoundToInt(e.MarginW),
                    MarginH = RoundToInt(e.MarginH),
                    Def = RoundToInt(e.Def),
                    ValueReturnName = e.ValueReturnName,
                    AllFunctionSame = e.AllFunctionSame,
                    NaviLoop = e.NaviLoop,
                    RowMode = e.RowMode,
                    OnClick = Callback(e, "OnClick", e.OnClick),
                    OnChanged = Callback(e, "OnChanged", e.OnChanged),
                });
                break;

            case CuiElementType.Slider:
                emitter.AddSlider(new CuiSliderParams
                {
                    Bindings = bindings,
                    Field = field,
                    NavId = navId,
                    Name = e.Name,
                    Title = e.Text,
                    Skin = e.Skin,
                    SkinTitle = e.SkinTitle,
                    Min = e.Min,
                    Max = e.Max,
                    Step = e.Step,
                    Width = e.Width,
                    Height = e.Height,
                    Def = e.Def,
                    SubmitHolding = e.SubmitHolding,
                    CheckboxMode = e.CheckboxMode,
                    DescKeys = SplitList(e.DescKeys),
                    SetterWidth = e.SetterWidth,
                    OnClick = Callback(e, "OnClick", e.OnClick),
                    OnChanged = Callback(e, "OnChanged", e.OnChanged),
                });
                break;

            case CuiElementType.Input:
                emitter.AddInput(new CuiInputParams
                {
                    Bindings = bindings,
                    Field = field,
                    NavId = navId,
                    Name = e.Name,
                    Def = e.Text,
                    Label = e.Label,
                    Skin = e.Skin,
                    Width = e.Width,
                    BoundsWidth = e.BoundsWidth,
                    FontSize = e.FontSize,
                    Height = e.Height,
                    MaxLen = e.MaxLen,
                    Min = e.Min,
                    Max = e.Max,
                    Integer = e.Integer,
                    HexInteger = e.HexInteger,
                    Number = e.Number,
                    MultiLine = e.MultiLine,
                    LabelTop = e.LabelTop,
                    ReturnBlur = e.ReturnBlur,
                    Editable = e.Editable,
                    AllocEmpty = e.AllocEmpty,
                    ChangedDelayMaxT = e.ChangedDelayMaxT,
                    OnChanged = Callback(e, "OnChanged", e.OnChanged),
                    OnChangedDelay = Callback(e, "OnChangedDelay", e.OnChangedDelay),
                });
                break;

            case CuiElementType.NumCounter:
                emitter.AddNumCounter(new CuiNumCounterParams
                {
                    Bindings = bindings,
                    Field = field,
                    NavId = navId,
                    Name = e.Name,
                    Def = RoundToInt(e.Def),
                    Locked = e.Locked,
                    Skin = e.Skin,
                    Width = e.Width,
                    Height = e.Height,
                    NaviLoop = e.NaviLoop,
                    MinVal = e.MinVal,
                    MaxVal = e.MaxVal,
                    Digit = e.Digit,
                    SlideCurDigitOnly = e.SlideCurDigitOnly,
                    OnClick = Callback(e, "OnClick", e.OnClick),
                });
                break;

            case CuiElementType.ColorCell:
                emitter.AddColorCell(new CuiColorCellParams
                {
                    Bindings = bindings,
                    Field = null,
                    Name = e.Name,
                    DefColor = CuiColor.Parse(e.DefColor, "FFFFFFFF"),
                    OpenPrompt = e.OpenPrompt,
                    UseText = e.UseText,
                    UseAlpha = e.UseAlpha,
                    Title = e.Text,
                    Skin = e.Skin,
                    SkinTitle = e.SkinTitle,
                    Width = e.Width,
                    Height = e.Height,
                    OnColorPromptDone = Callback(e, "OnColorChanged", e.OnColorPromptDone),
                });
                break;

            case CuiElementType.Image:
                emitter.AddImage(new CuiImageParams
                {
                    Bindings = bindings,
                    Field = field,
                    NavId = navId,
                    Name = e.Name,
                    Width = e.Width,
                    Height = e.Height,
                    Scale = e.Scale,
                    StencilLessEqual = e.StencilLessEqual,
                    UvX = e.UvX,
                    UvY = e.UvY,
                    UvW = e.UvW,
                    UvH = e.UvH,
                    ImageResource = e.ImageResource,
                    ImageSource = e.ImageSource,
                });
                break;

            case CuiElementType.SearchBar:
                emitter.AddSearchBar(new CuiSearchBarParams
                {
                    Bindings = bindings,
                    Field = field,
                    NavId = navId,
                    Name = e.Name,
                    Hint = e.Label,
                    Width = e.Width,
                });
                break;

            case CuiElementType.Custom:
                emitter.AddCustom(new CuiCustomParams
                {
                    Bindings = bindings,
                    Field = field,
                    NavId = navId,
                    Name = e.Name,
                    Width = e.Width,
                    Height = e.Height,
                    BackendType = string.IsNullOrWhiteSpace(e.BackendType) || CSharpLiteral.IsQualifiedName(e.BackendType.Trim())
                        ? e.BackendType?.Trim()
                        : throw new InvalidOperationException($"{Describe(e)}: BackendType \"{e.BackendType.Trim()}\" isn't a C# class name."),
                });
                break;
        }
    }

    /// <summary>
    /// Splits Keys and Descs (both ';'-separated) into two matching arrays. Descriptions align with Keys positions: an empty entry in Keys is dropped along with its description;
    /// empty descriptions stay "". Dropping empty entries from each separately would not work, since one empty description would shift later ones onto the previous key (the game picks descriptions by index).
    /// With no content, or all descriptions empty, the matching array is empty (the generator treats an empty array as not written, same output as the old null).
    /// </summary>
    internal static (string[] Keys, string[] Descs) SplitKeyedList(string keys, string descs)
    {
        string[] keyParts = (keys ?? "").Split(';');
        string[] descParts = (descs ?? "").Split(';');

        var keyItems = new List<string>();
        var descItems = new List<string>();
        for (int i = 0; i < keyParts.Length; i++)
        {
            string key = keyParts[i].Trim();
            if (key.Length == 0) continue;
            keyItems.Add(key);
            descItems.Add(i < descParts.Length ? descParts[i].Trim() : "");
        }

        if (keyItems.Count == 0)
            return (Array.Empty<string>(), Array.Empty<string>());
        bool anyDesc = descItems.Exists(d => d.Length != 0);
        return (keyItems.ToArray(), anyDesc ? descItems.ToArray() : Array.Empty<string>());
    }

    /// <summary>Splits a ';'-separated string into an array; empty input returns null (generated as null).</summary>
    internal static string[] SplitList(string delimited)
    {
        if (string.IsNullOrWhiteSpace(delimited))
            return null;

        var items = new List<string>();
        foreach (string part in delimited.Split(';'))
        {
            string trimmed = part.Trim();
            if (trimmed.Length == 0) continue;
            items.Add(trimmed);
        }

        return items.Count == 0 ? null : items.ToArray();
    }

    // Used only where CuiElement has a double but the target nel field is int (Checks/Radio
    // margin_w/h, the Radio.def index, NumCounter.def); other fields are int on both sides and pass through unchanged.
    private static int RoundToInt(double value) => (int)Math.Round(value);
}
