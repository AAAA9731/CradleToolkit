using CradleLoader.Localization;
using CradleToolkit.Cui.Wire;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// <see cref="ICuiEmitter"/> 的实现：把 <see cref="CuiTreeWalker"/> 遍历出来的调用
/// 拼成 .g.cs 里 GetUIWindow/BuildUI 方法体的 C# 源码文本。
/// </summary>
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

    /// <summary>GetUIWindow 的方法体。</summary>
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

    /// <summary>类里除 Name/GetUIWindow/BuildUI 之外的成员：视图模型属性、有名字的控件。每行已带缩进，没有时为空串。</summary>
    public string ClassMembers
    {
        get
        {
            var all = new List<string>();
            if (viewModelType != null)
            {
                all.Add($"    private {viewModelType} __viewModel = new {viewModelType}();");
                all.Add("");
                all.Add("    /// <summary>界面绑定的视图模型。换成另一个对象时，已经建好的界面按新对象重建（显示中的立即刷新）。</summary>");
                all.Add($"    public {viewModelType} ViewModel");
                all.Add("    {");
                all.Add("        get => __viewModel;");
                all.Add("        set");
                all.Add("        {");
                all.Add("            __viewModel = value;");
                all.Add("            if (global::CradleLoader.UI.CUIRuntime.Of(this) is { State: global::CradleLoader.UI.CUIState.Shown or global::CradleLoader.UI.CUIState.Hidden } __runtime)");
                all.Add("                __runtime.Rebuild();");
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

    // use_scroll 要在第一次 init（放第一个块）之前设好。
    public void SetScroll() => windowLines.Add("__window.use_scroll = true;");

    public void BeginList(CuiListParams p)
    {
        usesBinder = true;
        (string source, string property, string value) = Resolve(p.Items, "list Items");
        string id = (listSeq++).ToString(CultureInfo.InvariantCulture);
        string itemsVar = "__items" + id;
        string itemVar = "__item" + id;

        // 集合换了或增删时下一帧整个界面重建，见 CuiBinder.Items。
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

    public void SetFrameType(CuiFrameType frameType)
        => Line($"designer.getBox().frametype = UiBox.FRAMETYPE.{FrameTypeToEnum(frameType)};");

    public void SetFocusable() => Line("designer.Focusable();");

    public void AddText(CuiTextParams p)
    {
        string varName = NextVar();
        // FullWidth：占满这一行剩下的宽度，和原版页面里 swidth = designer.use_w 的写法一样。
        string swidth = p.FullWidth ? "designer.use_w" : F(p.Width);
        string extras = (p.Radius != 0 ? $"radius = {F(p.Radius)}, " : "") + (p.MarginX != 5 ? $"text_margin_x = {F(p.MarginX)}, " : "");
        // 文字绑定了的块先放一个空格：原版 FillBlock 建的时候文字为空就不建文字渲染器，之后再改文字也显示不出来。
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
        props.Add($"w = {F(p.Width)}");
        props.Add($"h = {F(p.Height)}");
        // 勾选框、开关行没绑 Checked 时点一下自己切换（原版 fnAutoCheck，锁住时不切）；绑了由绑定负责。
        if (IsToggleSkin(p.Skin) && !HasBinding(p, "Checked")) props.Add("auto_checking = true");
        if (!string.IsNullOrEmpty(p.OnClick)) props.Add($"fnClick = {p.OnClick}");
        Line($"var {varName} = new DsnDataButton {{ {string.Join(", ", props)} }};");
        Place($"designer.addButton({varName})", p, "aBtn", Control.Button);
    }

    // 列表区里的元素每一项都建一遍，同一个名字会重复：原版按名字记块，重名的只记最后一个，
    // 重建时清不掉前面的（文字块会残留在窗口里）。列表里一律不给名字，让原版按序号自动起名。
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

    // 原生成器的 AppendStatement 在 switch 之前就无条件 varName = $"__d{seq++}"，
    // 即使 LineBreak/LineStyle/DefaultLineStyle 用不到这个变量名也照样把序号消耗掉；
    // 这里同样无条件调用 NextVar() 并丢弃结果，保证后续元素的 __dN 编号跟重构前一致。
    public void Br()
    {
        NextVar();
        Line("designer.Br();");
    }

    public void SetLineAlign(CuiLineAlign align)
    {
        NextVar();
        Line($"designer.alignx = ALIGN.{LineAlignToEnum(align)};");
    }

    public void SetDefaultLineAlign()
    {
        NextVar();
        Line("designer.alignx = ALIGN.LEFT;");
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
            // descs 是显示给玩家的说明文字，走 ListExpr；同一行的 keys 是回调返回值用的
            // 标识符，保持 ListLiteral 不解析。
            (p.Descs == null ? "" : $"descs = {ListExpr(p.Descs)}, ") +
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
            // descs 是显示给玩家的说明文字，走 ListExpr；同一行的 keys 是回调返回值用的
            // 标识符，保持 ListLiteral 不解析。
            (p.Descs == null ? "" : $"descs = {ListExpr(p.Descs)}, ") +
            $"skin = \"{Esc(p.Skin)}\", w = {F(p.Width)}, h = {F(p.Height)}, clms = {p.Columns}, scale = {F(p.Scale)}, " +
            $"margin_w = {p.MarginW}, margin_h = {p.MarginH}, def = {p.Def}, " +
            $"value_return_name = {B(p.ValueReturnName)}, all_function_same = {B(p.AllFunctionSame)}, navi_loop = {p.NaviLoop}" +
            (string.IsNullOrEmpty(p.OnClick) ? "" : $", fnClick = {p.OnClick}") +
            (string.IsNullOrEmpty(p.OnChanged) ? "" : $", fnChanged = {p.OnChanged}") + " }";
        if (p.RowMode)
            radioInit += $".RowMode(\"{Esc(p.Skin)}\")";
        Line($"var {varName} = {radioInit};");
        // addRadio 内部就是 addRadioT<aBtn>，只是不返回容器；要绑定或生成属性时直接调后者。
        if (NeedsHandle(p))
            Place($"designer.addRadioT<aBtn>({varName})", p, "BtnContainerRadio<aBtn>", Control.Radio);
        else
            Line($"designer.addRadio({varName});");
    }

    public void AddSlider(CuiSliderParams p)
    {
        string varName = NextVar();
        // title 是滑条标题（显示用）；同方法下面的 Adesc_keys 名字即 keys，不在本地化范围内。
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
        // def 是输入框初始值（数据，不是标签），保持字面量；label 才是显示给玩家的那行字。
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
        // addColorCell 返回 Designer，拿不到控件，不生成属性也不支持绑定。
        Line($"designer.addColorCell({varName});");
    }

    public void AddImage(CuiImageParams p)
    {
        string varName = NextVar();
        Line($"var {varName} = new DsnDataImg {{ name = {NameLit(p.Name)}, swidth = {F(p.Width)}, sheight = {F(p.Height)}, " +
            $"stencil_lessequal = {B(p.StencilLessEqual)} }};");

        // MI 之外的 UvRect/scale 不直接填：DsnDataImg 的 UvRect 其实是"纹理像素矩形"、绘制尺寸
        // 只由 UvRect 尺寸 × scale 决定（跟 swidth/sheight 无关），照字面填只会画出一个 1px 的点。
        // 换算交给运行时的 CradleLoader.UI.CuiImage.Assign。
        string imageExpr = null;
        if (!string.IsNullOrEmpty(p.ImageResource))
        {
            // 资源字段引用（属性面板里选的那个 [CLResource] MImage static 字段）：直接读字段。
            // CradleLoader.Res 启动时（AutoBindScanner）已经按 [CLResourceFolder] 挂好目录、把 MImage
            // 填进这个字段。加 global:: 前缀，免得跟 .cui.cs 所在命名空间里的同名类型撞车。
            imageExpr = $"global::{p.ImageResource}";
        }
        else if (!string.IsNullOrEmpty(p.ImageSource))
        {
            // 早期写法（手写 XML 才可能有）：ImageSource 是 CradleLoader.Res 挂载相对路径；modId 用当前
            // 程序集名——和 AutoBindScanner 用 assembly.GetName().Name 当 modId 的约定保持一致。
            // 注意它查的是 modId 那张共享挂载表，需要模组自己 Mount/MountDefault 过；自动绑定用的
            // 是按类分开的表，两者不通。Own.Image 按路径去重缓存，重复 BuildUI 不会重复解码。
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
        if (p.Field != null)
        {
            members.Add($"    public global::CradleLoader.UI.CuiSearchBar {p.Field} {{ get; private set; }}");
            Line($"{p.Field} = {block};");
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
        }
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

    private static bool NeedsHandle(CuiElementParams p) => p.Field != null || (p.Bindings != null && p.Bindings.Count != 0);

    // 放下一个块：要绑定或要生成属性时把返回值存进局部变量，再接绑定。
    private void Place(string addExpr, CuiElementParams p, string fieldType, Control control)
    {
        if (!NeedsHandle(p))
        {
            Line(addExpr + ";");
            return;
        }

        string block = $"__b{blockSeq++}";
        Line($"var {block} = {addExpr};");
        Bind(block, p, fieldType, control);
    }

    private void Bind(string block, CuiElementParams p, string fieldType, Control control)
    {
        if (p.Field != null)
        {
            members.Add($"    public {fieldType} {p.Field} {{ get; private set; }}");
            Line($"{p.Field} = {block};");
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
                case "Value":
                    Line($"__bind.Value({What("ToFloat")}{(twoWay ? $", __v => {value} = {Conv}.To({value}, __v)" : "")});");
                    break;
                case "Selected":
                    Line($"__bind.Selected({What("ToInt")}{(twoWay ? $", __v => {value} = {Conv}.To({value}, __v)" : "")});");
                    break;
                case "Command":
                    string argument = parameter == null ? "null" : Resolve(parameter, "CommandParameter").Value;
                    Line($"__bind.Command({block}, {value}, {argument});");
                    break;
            }
        }
    }

    /// <summary>
    /// 绑定路径换成代码：数据源（发通知的那个对象）、属性名字面量、取值表达式。路径 A.B.C 的数据源是 A.B、属性名是 "C"；
    /// 空路径就是数据本身，没有可监听的属性。列表行里默认从数据项取，Source=ViewModel 时从视图模型取。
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

    // Designer 里的坐标/尺寸参数大多是 float，double 字面量必须带 f 后缀才能隐式传进去。
    private static string F(double value) => value.ToString(CultureInfo.InvariantCulture) + "f";

    // 少数字段是 double（比如 DsnDataInput.min/max），不能带 f 后缀。
    private static string D(double value) => value.ToString(CultureInfo.InvariantCulture);

    private static string B(bool value) => value ? "true" : "false";

    private static string Esc(string value) => CSharpLiteral.Escape(value);

    /// <summary>
    /// 显示用字符串 → C# 表达式。<c>&amp;&amp;key</c> 生成 <c>global::CradleLoader.CLAPI.Localization.Text("&amp;&amp;key")</c>：
    /// 先查原版文本表，再查 .clang 注册的文案，都没有时显示 key。调用点在 BuildUI 里，每次重建窗口重新取值，切换语言后下次开窗生效。
    /// 其余字符串（包括单个 <c>&amp;</c> 开头的）原样生成字面量。判定用 CradleLoader 的 <see cref="LocalizedString"/>，和运行时同一套规则。
    /// </summary>
    private static string StrExpr(string value)
        => LocalizedString.TryGetKey(value, out _)
            ? $"global::CradleLoader.CLAPI.Localization.Text(\"{Esc(value)}\")"
            : $"\"{Esc(value)}\"";

    private static string ColorLiteral(CuiColor c) =>
        $"new UnityEngine.Color32({c.R}, {c.G}, {c.B}, {c.A})";

    /// <summary>把字符串数组转成 C# string[] 字面量；null/空数组生成 null。</summary>
    private static string ListLiteral(string[] items)
    {
        if (items == null || items.Length == 0)
            return "null";

        var quoted = new List<string>(items.Length);
        foreach (string item in items)
            quoted.Add($"\"{Esc(item)}\"");

        return "new string[] { " + string.Join(", ", quoted) + " }";
    }

    /// <summary>
    /// <see cref="ListLiteral"/> 的显示用版本：逐项走 <see cref="StrExpr"/>，所以同一个数组
    /// 里可以键和字面量混着来（<c>new string[] { global::XX.TX.Get("a"), "B" }</c>）。
    /// null/空数组同样生成 null，跟 <see cref="ListLiteral"/> 保持一致。
    /// </summary>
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
