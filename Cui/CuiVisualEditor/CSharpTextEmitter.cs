using CradleLoader.Localization;
using CradleToolkit.Cui.Wire;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>Implementation of <see cref="ICuiEmitter"/>: writes the calls walked by <see cref="CuiTreeWalker"/> as the GetUIWindow and BuildUI method bodies in .cui.g.cs.</summary>
internal sealed class CSharpTextEmitter : ICuiEmitter
{
    private const string Conv = "global::CradleLoader.UI.CuiConvert";

    private readonly List<string> lines = new List<string>();
    private readonly List<string> windowLines = new List<string>();
    private readonly List<string> members = new List<string>();
    private readonly Stack<string> items = new Stack<string>();
    private string indent = "";
    private string createWindowExpr = "";
    private string windowName = "";
    private string viewModelType;
    private bool usesBinder;
    private int buildCompletedLine = -1;
    private int seq;
    private int blockSeq;
    private int listSeq;
    private int regionSeq;

    // Canvas navigation: NavId → handle expression (local variable of a button, container or panel; for a search bar, its input box).
    private readonly Dictionary<string, string> navHandles = new Dictionary<string, string>(StringComparer.Ordinal);

    // Canvases and panels in a list area are built once per entry, and the game tracks subpanels by name, so same-named ones cannot be cleared; a counter is appended to the name.
    private bool usesRegionCounter;

    /// <summary>Method body of GetUIWindow.</summary>
    public string GetUIWindowBody
    {
        get
        {
            if (windowLines.Count == 0)
                return "        return " + createWindowExpr + ";";

            var sb = new StringBuilder();
            sb.Append("        var __window = ").Append(createWindowExpr).Append(";\n");
            foreach (string line in windowLines)
                sb.Append("        ").Append(line).Append('\n');
            sb.Append("        return __window;");
            return sb.ToString();
        }
    }

    /// <summary>Class members other than Name/GetUIWindow/BuildUI: view model property and named controls. Each line is already indented; an empty string when there are none.</summary>
    public string ClassMembers
    {
        get
        {
            var all = new List<string>();
            if (viewModelType != null)
            {
                all.Add($"    private {viewModelType} __viewModel = new {viewModelType}();");
                all.Add("");
                all.Add("    /// <summary>View model the UI binds to. When set to another object, the built UI is rebuilt for the new object (immediately if shown).</summary>");
                all.Add($"    public {viewModelType} ViewModel");
                all.Add("    {");
                all.Add("        get => __viewModel;");
                all.Add("        set");
                all.Add("        {");
                all.Add("            __viewModel = value;");
                // Hand off to the runtime: windows managed by CUIRuntime rebuild as usual, and content attached to an ESC menu category also switches to the new view model.
                all.Add("            global::CradleLoader.UI.CuiBinder.RebuildFor(this);");
                all.Add("        }");
                all.Add("    }");
            }

            if (members.Count != 0)
            {
                if (all.Count != 0) all.Add("");
                all.AddRange(members);
            }

            return all.Count == 0 ? "" : "\n" + string.Join("\n", all) + "\n";
        }
    }

    public void CreateWindow(string name, double pixelX, double pixelY, double width, double height, int appearDir, double appearLen, CuiMaskType mask)
    {
        windowName = name;
        string maskEnum = "UiBoxDesignerFamily.MASKTYPE." + MaskToEnum(mask);
        createWindowExpr = "source.Create(" +
            $"\"{Esc(name)}\", {F(pixelX)}, {F(pixelY)}, {F(width)}, {F(height)}, " +
            $"{appearDir}, {F(appearLen)}, {maskEnum})";
    }

    public void SetViewModel(string typeName)
    {
        viewModelType = typeName;
        usesBinder = true;
    }

    // use_scroll must be set before the first init (placing the first block).
    public void SetScroll() => windowLines.Add("__window.use_scroll = true;");

    public void BeginList(CuiListParams p)
    {
        usesBinder = true;
        (string source, string property, string value) = Resolve(p.Items, "list Items");
        string id = (listSeq++).ToString(CultureInfo.InvariantCulture);
        string itemsVar = "__items" + id;
        string itemVar = "__item" + id;

        // When the collection is replaced or items are added or removed, the whole UI is rebuilt on the next frame; see CuiBinder.Items.
        Line($"__bind.Items({source}, {property}, () => {value});");
        Line($"if ({value} is {{ }} {itemsVar})");
        Line("{");
        indent += "    ";
        Line($"foreach (var {itemVar} in {itemsVar})");
        Line("{");
        indent += "    ";
        items.Push(itemVar);
    }

    public void EndList()
    {
        items.Pop();
        indent = indent.Substring(4);
        Line("}");
        indent = indent.Substring(4);
        Line("}");
    }

    // Frame and focusability are settings of the window itself, written in GetUIWindow: GetUIWindow is not called when attached to the ESC menu, so the content area shared by game menus is not changed.
    public void SetFrameType(CuiFrameType frameType)
        => windowLines.Add($"__window.getBox().frametype = UiBox.FRAMETYPE.{FrameTypeToEnum(frameType)};");

    public void SetFocusable() => windowLines.Add("__window.Focusable();");

    public void AddText(CuiTextParams p)
    {
        string varName = NextVar();
        // FullWidth: fills the rest of this row, same as swidth = designer.use_w in the game's pages.
        string swidth = p.FullWidth ? "designer.use_w" : F(p.Width);
        string extras = (p.Radius != 0 ? $"radius = {F(p.Radius)}, " : "") + (p.MarginX != 5 ? $"text_margin_x = {F(p.MarginX)}, " : "");
        // A block with bound text gets a space first: the game's FillBlock skips the text renderer when the text is empty, and text set later would never show.
        string text = HasBinding(p, "Text") ? "\" \"" : StrExpr(p.Text);
        Line($"var {varName} = new DsnDataP {{ name = {NameLit(p.Name)}, text = {text}, " +
            $"alignx = ALIGN.{TextAlignToEnum(p.Align)}, swidth = {swidth}, sheight = {F(p.Height)}, html = {B(p.Html)}, {extras}" +
            $"size = {F(p.Size)}, lineSpacing = {F(p.LineSpacing)}, letterSpacing = {F(p.LetterSpacing)}, " +
            $"TxCol = {ColorLiteral(p.TextColor)}, Col = {ColorLiteral(p.BackgroundColor)}, " +
            $"TxBorderCol = {ColorLiteral(p.BorderColor)} }};");
        Place($"designer.addP({varName})", p, "FillBlock", Control.Text);
    }

    public void AddButton(CuiButtonParams p)
    {
        string varName = NextVar();
        var props = new List<string>();
        if (!string.IsNullOrEmpty(p.Name)) props.Add($"name = {NameLit(p.Name)}");
        if (!string.IsNullOrEmpty(p.Title)) props.Add($"title = {StrExpr(p.Title)}");
        if (!string.IsNullOrEmpty(p.Skin)) props.Add($"skin = \"{Esc(p.Skin)}\"");
        // FullWidth: fills the rest of this row (usual for list rows, followed by a line break).
        props.Add($"w = {(p.FullWidth ? "designer.use_w" : F(p.Width))}");
        props.Add($"h = {F(p.Height)}");
        // A check box or toggle row without a Checked binding toggles itself on click (the game's fnAutoCheck; not when locked); with a binding, the binding handles it.
        if (IsToggleSkin(p.Skin) && !HasBinding(p, "Checked")) props.Add("auto_checking = true");
        if (!string.IsNullOrEmpty(p.OnClick)) props.Add($"fnClick = {p.OnClick}");
        Line($"var {varName} = new DsnDataButton {{ {string.Join(", ", props)} }};");
        Place($"designer.addButton({varName})", p, "aBtn", Control.Button);
    }

    // Elements in a list area are built once per entry, so names repeat: the game tracks blocks by name and only keeps the last of duplicates, so earlier ones cannot be cleared on rebuild (their text stays in the window).
    // So list elements get no name, and the game names them by index.
    private string NameLit(string name) =>
        items.Count != 0 || string.IsNullOrEmpty(name) ? "\"\"" : "\"" + Esc(name) + "\"";

    private static bool IsToggleSkin(string skin) =>
        skin != null && (skin.StartsWith("checkbox", StringComparison.Ordinal) || skin == "row_toggle");

    private static bool HasBinding(CuiElementParams p, string target)
    {
        if (p.Bindings == null) return false;
        foreach (CuiBindingSpec b in p.Bindings)
            if (b.Target == target) return true;
        return false;
    }

    public void AddSeparator(CuiSeparatorParams p)
    {
        string varName = NextVar();
        Line($"var {varName} = new DsnDataHr {{ swidth = {F(p.Width)}, vertical = {B(p.Vertical)}, " +
            $"line_height = {F(p.LineHeight)}, margin_t = {F(p.MarginBefore)}, margin_b = {F(p.MarginAfter)}, " +
            $"dashed_oneline_lgt = {F(p.DashedLength)}, draw_width_rate = {F(p.DrawWidthRate)}, " +
            $"Col = {ColorLiteral(p.Color)} }};");
        Line($"designer.addHr({varName});");
    }

    // Line breaks and row styles need no variable but still take a __dN number: dropping them would change all later numbers in existing .cui.g.cs files.
    public void Br()
    {
        NextVar();
        Line("designer.Br();");
    }

    public void SetLineAlign(CuiLineAlign align)
    {
        NextVar();
        // Written to the innermost open panel (the game's Designer.alignx only changes its own row and does not forward to CurTab).
        Line($"designer.CurrentAttachTarget.alignx = ALIGN.{LineAlignToEnum(align)};");
    }

    public void SetDefaultLineAlign()
    {
        NextVar();
        Line("designer.CurrentAttachTarget.alignx = ALIGN.LEFT;");
    }

    public void AddButtonMulti(CuiButtonMultiParams p)
    {
        string varName = NextVar();
        Line($"var {varName} = new DsnDataButtonMulti {{ name = {NameLit(p.Name)}, titles = {ListExpr(p.Titles)}, " +
            $"skin = \"{Esc(p.Skin)}\", w = {F(p.Width)}, h = {F(p.Height)}, clms = {p.Columns}, " +
            $"margin_w = {F(p.MarginW)}, margin_h = {F(p.MarginH)}, navi_loop = {p.NaviLoop}, " +
            $"def = {p.DefMask}, locked = {p.LockedMask}" +
            (string.IsNullOrEmpty(p.OnClick) ? "" : $", fnClick = {p.OnClick}") + " };");
        Place($"designer.addButtonMulti({varName})", p, "BtnContainer<aBtn>", Control.Container);
    }

    public void AddChecks(CuiChecksParams p)
    {
        string varName = NextVar();
        Line($"var {varName} = new DsnDataChecks {{ name = {NameLit(p.Name)}, keys = {ListLiteral(p.Keys)}, " +
            // descs are shown to the player and can be localized; keys are identifiers passed to the callback, written as is.
            (p.Descs == null || p.Descs.Length == 0 ? "" : $"descs = {ListExpr(p.Descs)}, ") +
            $"skin = \"{Esc(p.Skin)}\", w = {F(p.Width)}, h = {F(p.Height)}, scale = {F(p.Scale)}, " +
            $"clms = {p.Columns}, margin_w = {p.MarginW}, margin_h = {p.MarginH}, navi_loop = {p.NaviLoop}, " +
            $"def = {p.DefMask}" +
            (string.IsNullOrEmpty(p.OnClick) ? "" : $", fnClick = {p.OnClick}") + " };");
        Place($"designer.addChecks({varName})", p, "BtnContainer<aBtn>", Control.Container);
    }

    public void AddRadio(CuiRadioParams p)
    {
        string varName = NextVar();
        string radioInit = $"new DsnDataRadio {{ name = {NameLit(p.Name)}, keys = {ListLiteral(p.Keys)}, " +
            // descs are shown to the player and can be localized; keys are identifiers passed to the callback, written as is.
            (p.Descs == null || p.Descs.Length == 0 ? "" : $"descs = {ListExpr(p.Descs)}, ") +
            $"skin = \"{Esc(p.Skin)}\", w = {F(p.Width)}, h = {F(p.Height)}, clms = {p.Columns}, scale = {F(p.Scale)}, " +
            $"margin_w = {p.MarginW}, margin_h = {p.MarginH}, def = {p.Def}, " +
            $"value_return_name = {B(p.ValueReturnName)}, all_function_same = {B(p.AllFunctionSame)}, navi_loop = {p.NaviLoop}" +
            (string.IsNullOrEmpty(p.OnClick) ? "" : $", fnClick = {p.OnClick}") +
            (string.IsNullOrEmpty(p.OnChanged) ? "" : $", fnChanged = {p.OnChanged}") + " }";
        if (p.RowMode)
            radioInit += $".RowMode(\"{Esc(p.Skin)}\")";
        Line($"var {varName} = {radioInit};");
        // RowMode resets def to -1 (behavior of the game's DsnDataRadio.RowMode); write the author's default selection back here.
        if (p.RowMode)
            Line($"{varName}.def = {p.Def};");
        // addRadio is just addRadioT<aBtn> internally without returning the container; call the latter directly when binding or generating a property.
        if (NeedsHandle(p))
            Place($"designer.addRadioT<aBtn>({varName})", p, "BtnContainerRadio<aBtn>", Control.Radio);
        else
            Line($"designer.addRadio({varName});");
    }

    public void AddSlider(CuiSliderParams p)
    {
        string varName = NextVar();
        // title is shown to the player and can be localized; Adesc_keys are keys, written as is.
        Line($"var {varName} = new DsnDataSlider {{ name = {NameLit(p.Name)}, title = {StrExpr(p.Title)}, " +
            $"skin = \"{Esc(p.Skin)}\", skin_title = \"{Esc(p.SkinTitle)}\", mn = {F(p.Min)}, mx = {F(p.Max)}, " +
            $"valintv = {F(p.Step)}, w = {F(p.Width)}, h = {F(p.Height)}, def = {F(p.Def)}, " +
            $"submit_holding = {B(p.SubmitHolding)}, checkbox_mode = {p.CheckboxMode}, " +
            $"Adesc_keys = {ListLiteral(p.DescKeys)}" +
            (string.IsNullOrEmpty(p.OnClick) ? "" : $", fnClick = {p.OnClick}") +
            (string.IsNullOrEmpty(p.OnChanged) ? "" : $", fnChanged = {p.OnChanged}") + " };");
        Place($"designer.addSliderCT({varName}, {F(p.SetterWidth)})", p, "aBtnMeterNel", Control.Slider);
    }

    public void AddInput(CuiInputParams p)
    {
        string varName = NextVar();
        // def is the input box's initial value, written as is; label is shown to the player and can be localized.
        Line($"var {varName} = new DsnDataInput {{ name = {NameLit(p.Name)}, def = \"{Esc(p.Def)}\", " +
            $"label = {StrExpr(p.Label)}, skin = \"{Esc(p.Skin)}\", w = {F(p.Width)}, bounds_w = {F(p.BoundsWidth)}, " +
            $"size = {p.FontSize}, h = {F(p.Height)}, max_len = {p.MaxLen}, min = {D(p.Min)}, max = {D(p.Max)}, " +
            $"integer = {B(p.Integer)}, hex_integer = {B(p.HexInteger)}, number = {B(p.Number)}, " +
            $"multi_line = {p.MultiLine}, label_top = {B(p.LabelTop)}, return_blur = {B(p.ReturnBlur)}, " +
            $"editable = {B(p.Editable)}, alloc_empty = {B(p.AllocEmpty)}, changed_delay_maxt = {p.ChangedDelayMaxT}" +
            (string.IsNullOrEmpty(p.OnChanged) ? "" : $", fnChanged = {p.OnChanged}") +
            (string.IsNullOrEmpty(p.OnChangedDelay) ? "" : $", fnChangedDelay = {p.OnChangedDelay}") + " };");
        Place($"designer.addInput({varName})", p, "LabeledInputField", Control.Input);
    }

    public void AddNumCounter(CuiNumCounterParams p)
    {
        string varName = NextVar();
        Line($"var {varName} = new DsnDataNumCounter {{ name = {NameLit(p.Name)}, def = {p.Def}, " +
            $"locked = {B(p.Locked)}, skin = \"{Esc(p.Skin)}\", w = {F(p.Width)}, h = {F(p.Height)}, " +
            $"navi_loop = {p.NaviLoop}, minval = {p.MinVal}, maxval = {p.MaxVal}, digit = {p.Digit}, " +
            $"slide_cur_digit_only = {B(p.SlideCurDigitOnly)}" +
            (string.IsNullOrEmpty(p.OnClick) ? "" : $", fnClick = {p.OnClick}") + " };");
        Place($"designer.addNumCounterT<XX.aBtnNumCounter>({varName})", p, "BtnContainerNumCounter<aBtnNumCounter>", Control.Container);
    }

    public void AddColorCell(CuiColorCellParams p)
    {
        string varName = NextVar();
        Line($"var {varName} = new DsnDataColorCell {{ name = {NameLit(p.Name)}, def = {ColorLiteral(p.DefColor)}, " +
            $"open_prompt = {B(p.OpenPrompt)}, use_text = {B(p.UseText)}, use_alpha = {B(p.UseAlpha)}, " +
            $"title = {StrExpr(p.Title)}, skin = \"{Esc(p.Skin)}\", skin_title = \"{Esc(p.SkinTitle)}\", " +
            $"w = {F(p.Width)}, h = {F(p.Height)}" +
            (string.IsNullOrEmpty(p.OnColorPromptDone) ? "" : $", fnPromptDone = {p.OnColorPromptDone}") + " };");
        // addColorCell returns the Designer, so the control is not available: no property is generated and binding is not supported.
        Line($"designer.addColorCell({varName});");
    }

    public void AddImage(CuiImageParams p)
    {
        string varName = NextVar();
        Line($"var {varName} = new DsnDataImg {{ name = {NameLit(p.Name)}, swidth = {F(p.Width)}, sheight = {F(p.Height)}, " +
            $"stencil_lessequal = {B(p.StencilLessEqual)} }};");

        // UvRect and scale are not filled directly: DsnDataImg's UvRect is a texture pixel rectangle, and the drawn size depends only on UvRect × scale (not swidth or sheight);
        // filling a 0..1 Uv directly draws only 1 pixel. The conversion is in CradleLoader.UI.CuiImage.Assign at runtime.
        string imageExpr = null;
        if (!string.IsNullOrEmpty(p.ImageResource))
        {
            // Resource field (already filled by AutoBindScanner at startup): read directly. global:: is added to avoid clashing with a same-named type in the .cui.cs namespace.
            imageExpr = $"global::{p.ImageResource}";
        }
        else if (!string.IsNullOrEmpty(p.ImageSource))
        {
            // Hand-written ImageSource: relative mount path, with the current assembly name as modId (same as AutoBindScanner). It looks up modId's mount table,
            // so the mod must have called Mount/MountDefault; auto-binding uses per-class tables. Own.Image caches by path, so rebuilding the UI does not decode again.
            imageExpr = $"global::CradleLoader.CLAPI.Res.For(System.Reflection.Assembly.GetExecutingAssembly().GetName().Name).Own.Image(\"{Esc(p.ImageSource)}\")";
        }

        if (imageExpr != null)
        {
            Line($"global::CradleLoader.UI.CuiImage.Assign({varName}, {imageExpr}, " +
                $"{F(p.UvX)}, {F(p.UvY)}, {F(p.UvW)}, {F(p.UvH)}, {F(p.Width)}, {F(p.Height)}, {F(p.Scale)});");
        }

        Place($"designer.addImg({varName})", p, "FillImageBlock", Control.Image);
    }

    public void AddCustom(CuiCustomParams p)
    {
        if (string.IsNullOrEmpty(p.BackendType))
        {
            throw new InvalidOperationException($"Custom element \"{p.Name}\" has no BackendType set; pick a type implementing CradleLoader.UI.ICuiCustomControl in the property panel.");
        }

        string varName = NextVar();
        Line($"var {varName} = new DsnDataImg {{ name = {NameLit(p.Name)}, swidth = {F(p.Width)}, sheight = {F(p.Height)} }};");
        string blockVar = NextVar();
        Line($"var {blockVar} = designer.addImg({varName});");
        Line($"global::CradleLoader.UI.CuiCustomControl.Attach({varName}, {blockVar}, new global::{p.BackendType}(), {F(p.Width)}, {F(p.Height)});");
        Bind(blockVar, p, "FillImageBlock", Control.Image);
    }

    public void AddSearchBar(CuiSearchBarParams p)
    {
        string hint = string.IsNullOrEmpty(p.Hint) ? "null" : StrExpr(p.Hint);
        string block = $"__b{blockSeq++}";
        Line($"var {block} = global::CradleLoader.UI.CuiSearchBar.Add(designer, {NameLit(p.Name)}, {hint}, {F(p.Width)});");
        if (p.NavId != null)
            navHandles[p.NavId] = block + ".Field";
        if (p.Field != null)
        {
            members.Add($"    public global::CradleLoader.UI.CuiSearchBar {p.Field} {{ get; private set; }}");
            Line($"this.{p.Field} = {block};");
        }

        if (p.Bindings == null)
            return;

        usesBinder = true;
        foreach (CuiBindingSpec b in p.Bindings)
        {
            (string source, string property, string value) = Resolve(b, b.Target);
            bool twoWay = !b.OneWay && b.Path.Length != 0;
            if (b.Target == "Text")
                Line($"__bind.Text({block}.Field, {source}, {property}, () => {Conv}.ToText({value}){(twoWay ? $", __v => {value} = {Conv}.FromText({value}, __v)" : "")});");
            else if (b.Target == "Status")
                Line($"__bind.Text({block}.Status, {source}, {property}, () => {Conv}.ToText({value}));");
            else if (b.Target == "Visible")
                Line($"__bind.Visible({block}, {source}, {property}, () => {Conv}.ToBool({value}));");
        }
    }

    public void BeginCanvas(CuiRegionParams p) => BeginRegion(p, "Begin");

    public void BeginPanel(CuiRegionParams p) => BeginRegion(p, "BeginPanel");

    private void BeginRegion(CuiRegionParams p, string method)
    {
        string handle = $"__c{regionSeq}";

        // Subpanels are tracked by name in the window: unnamed ones get a name by index; in a list area they are built once per entry with a counter appended, otherwise they cannot be cleared on rebuild.
        string baseName = string.IsNullOrWhiteSpace(p.Name) ? (method == "Begin" ? "canvas" : "panel") + regionSeq : p.Name.Trim();
        string name = "\"" + Esc(baseName) + "\"";
        if (items.Count != 0)
        {
            usesRegionCounter = true;
            name = $"{name} + \"#\" + (__region++)";
        }

        regionSeq++;
        Line($"var {handle} = global::CradleLoader.UI.CuiCanvas.{method}(designer, {name}, {F(p.Width)}, {F(p.Height)}{(p.Scroll ? ", scroll: true" : "")});");
        if (p.NavId != null)
            navHandles[p.NavId] = handle;

        if (p.Field != null)
        {
            members.Add($"    public Designer {p.Field} {{ get; private set; }}");
            Line($"this.{p.Field} = {handle};");
        }

        if (p.Bindings == null)
            return;

        usesBinder = true;
        foreach (CuiBindingSpec b in p.Bindings)
        {
            if (b.Target != "Visible")
                continue;

            (string source, string property, string value) = Resolve(b, b.Target);
            Line($"__bind.Visible({handle}, {source}, {property}, () => {Conv}.ToBool({value}));");
        }
    }

    public void EndRegion() => Line("global::CradleLoader.UI.CuiCanvas.End(designer);");

    public void BeginWindowCanvas() => Line("global::CradleLoader.UI.CuiCanvas.BeginWindow(designer);");

    public void EndWindowCanvas() => Line("global::CradleLoader.UI.CuiCanvas.EndWindow(designer);");

    public void PlaceAt(double x, double y, CuiAnchor anchor)
    {
        string anchorArg = anchor == CuiAnchor.TopLeft ? "" : $", global::CradleLoader.UI.CuiAnchor.{anchor}";
        Line($"global::CradleLoader.UI.CuiCanvas.At(designer, {F(x)}, {F(y)}{anchorArg});");
    }

    public void Navigate(IReadOnlyList<CuiNavStatement> statements)
    {
        foreach (CuiNavStatement s in statements)
        {
            string from = Handle(s.From);
            string direction = "global::CradleLoader.UI.CuiDirection." + s.Direction;
            Line(s.Kind == CuiNavKind.Block
                ? $"global::CradleLoader.UI.CuiNavigation.Block({from}, {direction});"
                : $"global::CradleLoader.UI.CuiNavigation.{s.Kind}({from}, {direction}, {Handle(s.To)});");
        }

        string Handle(string navId) => navHandles.TryGetValue(navId, out string handle)
            ? handle
            : throw new InvalidOperationException($"Internal error: navigation refers to element {navId}, which has no handle.");
    }

    public void OnBuildCompleted(string methodName)
    {
        buildCompletedLine = lines.Count;
        lines.Add($"{methodName}(designer);");
    }

    public string BuildUIBody()
    {
        var body = new List<string>();
        if (viewModelType != null)
        {
            body.Add("var __vm = ViewModel;");
            body.Add($"if (__vm == null) throw new global::System.InvalidOperationException(\"CUI \\\"{Esc(windowName)}\\\": ViewModel is null.\");");
        }

        if (usesBinder)
            body.Add("var __bind = global::CradleLoader.UI.CuiBinder.Begin(this, designer);");

        if (usesRegionCounter)
            body.Add("int __region = 0;");

        for (int i = 0; i < lines.Count; i++)
        {
            if (i == buildCompletedLine && usesBinder)
                body.Add("__bind.Complete();");
            body.Add(lines[i]);
        }

        if (usesBinder && buildCompletedLine < 0)
            body.Add("__bind.Complete();");

        if (body.Count == 0)
            return "";

        var sb = new StringBuilder();
        foreach (string line in body)
            sb.Append("        ").Append(line).Append('\n');
        return sb.ToString().TrimEnd('\n');
    }

    private enum Control { Text, Button, Slider, Input, Radio, Container, Image }

    private void Line(string code) => lines.Add(indent + code);

    private static bool NeedsHandle(CuiElementParams p) => p.Field != null || p.NavId != null || (p.Bindings != null && p.Bindings.Count != 0);

    // Place the next block: when binding or generating a property, store the return value in a local variable, then attach the binding.
    private void Place(string addExpr, CuiElementParams p, string fieldType, Control control)
    {
        if (!NeedsHandle(p))
        {
            Line(addExpr + ";");
            return;
        }

        string block = $"__b{blockSeq++}";
        Line($"var {block} = {addExpr};");
        if (p.NavId != null)
            navHandles[p.NavId] = block;
        Bind(block, p, fieldType, control);
    }

    private void Bind(string block, CuiElementParams p, string fieldType, Control control)
    {
        if (p.Field != null)
        {
            members.Add($"    public {fieldType} {p.Field} {{ get; private set; }}");
            // The field name may equal BuildUI's designer parameter; without this. it would assign to the parameter (same for AddSearchBar and BeginRegion).
            Line($"this.{p.Field} = {block};");
        }

        if (p.Bindings == null)
            return;

        usesBinder = true;
        CuiBindingSpec parameter = p.Bindings.Find(b => b.Target == "CommandParameter");
        foreach (CuiBindingSpec b in p.Bindings)
        {
            if (b.Target == "CommandParameter")
                continue;

            (string source, string property, string value) = Resolve(b, b.Target);
            bool twoWay = !b.OneWay && b.Path.Length != 0;
            string What(string conv) => $"{block}, {source}, {property}, () => {Conv}.{conv}({value})";

            switch (b.Target)
            {
                case "Text" when control == Control.Text:
                    Line($"__bind.Text({What("ToText")});");
                    break;
                case "Text" when control == Control.Input:
                    Line($"__bind.Text({What("ToText")}{(twoWay ? $", __v => {value} = {Conv}.FromText({value}, __v)" : "")});");
                    break;
                case "Text":
                    Line($"__bind.Title({What("ToText")});");
                    break;
                case "Checked":
                    Line($"__bind.Checked({What("ToBool")}{(twoWay ? $", __v => {value} = {Conv}.To({value}, __v)" : "")});");
                    break;
                case "Enabled":
                    Line($"__bind.Enabled({What("ToBool")});");
                    break;
                case "Visible":
                    Line($"__bind.Visible({What("ToBool")});");
                    break;
                case "Description":
                    Line($"__bind.Description({What("ToText")});");
                    break;
                case "DescriptionColor":
                    Line($"__bind.DescriptionColor({What("ToColor")});");
                    break;
                case "Value":
                    Line($"__bind.Value({What("ToFloat")}{(twoWay ? $", __v => {value} = {Conv}.To({value}, __v)" : "")});");
                    break;
                case "Selected":
                    Line($"__bind.Selected({What("ToInt")}{(twoWay ? $", __v => {value} = {Conv}.To({value}, __v)" : "")});");
                    break;
                case "Command":
                    // The parameter is written as a getter lambda: it is read again on click and when refreshing the enabled state, not frozen at the value from when the UI was built (matches the Func<object> overload of CuiBinder.Command).
                    // When the parameter is bound to a property (non-empty path), its data source and property name are also passed to the runtime, so CanExecute is rechecked whenever the property changes.
                    if (parameter != null && parameter.Path.Length != 0)
                    {
                        (string parameterSource, string parameterProperty, string parameterValue) = Resolve(parameter, "CommandParameter");
                        Line($"__bind.Command({block}, {source}, {property}, () => {value}, () => {parameterValue}, {parameterSource}, {parameterProperty});");
                    }
                    else
                    {
                        string argument = parameter == null ? "null" : $"() => {Resolve(parameter, "CommandParameter").Value}";
                        Line($"__bind.Command({block}, {source}, {property}, () => {value}, {argument});");
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// Turns a binding path into code: data source (the object that sends notifications), property name literal, and getter expression. For path A.B.C the data source is A.B and the property name is "C";
    /// an empty path is the data itself, with no property to watch. List rows read from the data item by default, or from the view model with Source=ViewModel.
    /// </summary>
    private (string Source, string Property, string Value) Resolve(CuiBindingSpec b, string what)
    {
        string context;
        if (!b.FromViewModel && items.Count != 0)
        {
            context = items.Peek();
        }
        else
        {
            if (viewModelType == null)
                throw new InvalidOperationException($"{what} is bound to \"{b.Path}\", but the Window has no ViewModel. Set the Window's ViewModel to the view model class first.");
            context = "__vm";
        }

        if (b.Path.Length == 0)
            return ("null", "null", context);

        int dot = b.Path.LastIndexOf('.');
        string owner = dot < 0 ? context : context + "." + b.Path.Substring(0, dot);
        string property = dot < 0 ? b.Path : b.Path.Substring(dot + 1);
        return (owner, $"\"{property}\"", context + "." + b.Path);
    }

    private string NextVar() => $"__d{seq++}";

    private static string MaskToEnum(CuiMaskType mask) => mask switch
    {
        CuiMaskType.NoMask => "NO_MASK",
        CuiMaskType.Scroll => "SCROLL",
        _ => "BOX",
    };

    private static string FrameTypeToEnum(CuiFrameType frame) => frame switch
    {
        CuiFrameType.None => "NONE",
        CuiFrameType.OneLine => "ONELINE",
        CuiFrameType.Dark => "DARK",
        CuiFrameType.DarkSimple => "DARK_SIMPLE",
        CuiFrameType.NoOverride => "NO_OVERRIDE",
        _ => "MAIN",
    };

    private static string TextAlignToEnum(CuiTextAlign align) => align switch
    {
        CuiTextAlign.Center => "CENTER",
        CuiTextAlign.Right => "RIGHT",
        CuiTextAlign.Auto => "_AUTO",
        _ => "LEFT",
    };

    private static string LineAlignToEnum(CuiLineAlign align) => align switch
    {
        CuiLineAlign.Center => "CENTER",
        CuiLineAlign.Right => "RIGHT",
        _ => "LEFT",
    };

    // Most of the game's coordinates and sizes are float, so literals get an f.
    private static string F(double value) => value.ToString(CultureInfo.InvariantCulture) + "f";

    // A few fields are double (such as DsnDataInput.min and max), without f.
    private static string D(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static string B(bool value) => value ? "true" : "false";

    private static string Esc(string value) => CSharpLiteral.Escape(value);

    /// <summary>
    /// Display string → C# expression. <c>&amp;&amp;key</c> generates <c>global::CradleLoader.CLAPI.Localization.Text("&amp;&amp;key")</c>:
    /// looks up the game's text table first, then strings registered by .clang, and shows the key if neither has it. Written in BuildUI, so it is read again when the UI rebuilds (CUI rebuilds on language change).
    /// Other strings (including ones starting with a single <c>&amp;</c>) are generated as literals unchanged. The check uses CradleLoader's <see cref="LocalizedString"/>, the same rules as the runtime.
    /// </summary>
    private static string StrExpr(string value)
        => LocalizedString.TryGetKey(value, out _)
            ? $"global::CradleLoader.CLAPI.Localization.Text(\"{Esc(value)}\")"
            : $"\"{Esc(value)}\"";

    private static string ColorLiteral(CuiColor c) =>
        $"new UnityEngine.Color32({c.R}, {c.G}, {c.B}, {c.A})";

    /// <summary>Turns a string array into a C# string[] literal; null or an empty array generates null.</summary>
    private static string ListLiteral(string[] items)
    {
        if (items == null || items.Length == 0)
            return "null";

        var quoted = new List<string>(items.Length);
        foreach (string item in items)
            quoted.Add($"\"{Esc(item)}\"");

        return "new string[] { " + string.Join(", ", quoted) + " }";
    }

    /// <summary>String array shown to the player: each entry goes through <see cref="StrExpr"/>, so keys and plain text can be mixed; null or an empty array generates null.</summary>
    private static string ListExpr(string[] items)
    {
        if (items == null || items.Length == 0)
            return "null";

        var exprs = new List<string>(items.Length);
        foreach (string item in items)
            exprs.Add(StrExpr(item));

        return "new string[] { " + string.Join(", ", exprs) + " }";
    }
}
