using CradleToolkit.Cui.Wire;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// 读 <see cref="CuiElement"/> 树，决定发出哪个 <see cref="ICuiEmitter"/> 调用、参数怎么取默认值。
/// 元素的含义只在这里判断；新增元素类型时改这里和 <see cref="ICuiEmitter"/>。
/// </summary>
internal static class CuiTreeWalker
{
    private static readonly Regex Identifier = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$");

    // C# 关键字不能直接当属性名。
    private static readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.Ordinal)
    {
        "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue",
        "decimal", "default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally",
        "fixed", "float", "for", "foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock",
        "long", "namespace", "new", "null", "object", "operator", "out", "override", "params", "private", "protected",
        "public", "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static", "string",
        "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked", "unsafe", "ushort",
        "using", "virtual", "void", "volatile", "while",
    };

    /// <param name="className">生成的类名；和它同名的元素不生成属性（C# 不允许成员与类同名）。</param>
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
            emitter.SetViewModel(root.ViewModel.Trim());
        if (root.Scroll)
            emitter.SetScroll();

        if (root.FrameType != CuiFrameType.Main)
            emitter.SetFrameType(root.FrameType);
        if (root.Focusable)
            emitter.SetFocusable();

        var reserved = new HashSet<string>(StringComparer.Ordinal) { "Name", "ViewModel", "GetUIWindow", "BuildUI" };
        if (!string.IsNullOrEmpty(className))
            reserved.Add(className);

        int listDepth = 0;
        foreach (CuiElement child in root.Children)
        {
            if (child.ElementType == CuiElementType.ListBegin)
            {
                CuiBindingSpec itemsSpec = ParseBindings(child)?.Find(b => b.Target == "Items")
                    ?? throw new InvalidOperationException("A list area (ListBegin) needs Items=\"{Binding ...}\" pointing at a collection.");
                emitter.BeginList(new CuiListParams { Items = itemsSpec });
                listDepth++;
                continue;
            }

            if (child.ElementType == CuiElementType.ListEnd)
            {
                if (listDepth == 0)
                    throw new InvalidOperationException("ListEnd has no matching ListBegin.");
                emitter.EndList();
                listDepth--;
                continue;
            }

            WalkChild(child, emitter, listDepth > 0, reserved);
        }

        if (listDepth != 0)
            throw new InvalidOperationException("ListBegin has no matching ListEnd.");

        if (!string.IsNullOrEmpty(root.OnBuildCompleted))
            emitter.OnBuildCompleted(root.OnBuildCompleted);
    }

    /// <summary>元素上写的绑定；没有时为 null。格式不对时抛异常，消息里带元素名。</summary>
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

    // 有名字、不在列表区里的元素生成成 code-behind 能直接用的属性；名字得是合法的 C# 标识符，且不和生成的成员撞名。
    private static string FieldName(CuiElement e, bool inList, HashSet<string> reserved)
    {
        string name = e.Name?.Trim();
        if (inList || string.IsNullOrEmpty(name) || !Identifier.IsMatch(name) || reserved.Contains(name) || Keywords.Contains(name))
            return null;
        return name;
    }

    private static void WalkChild(CuiElement e, ICuiEmitter emitter, bool inList, HashSet<string> reserved)
    {
        List<CuiBindingSpec> bindings = ParseBindings(e);
        string field = FieldName(e, inList, reserved);
        switch (e.ElementType)
        {
            case CuiElementType.Text:
                emitter.AddText(new CuiTextParams
                {
                    Bindings = bindings,
                    Field = field,
                    Name = e.Name,
                    Text = e.Text,
                    Align = e.Align,
                    Width = e.Width,
                    Height = e.Height,
                    Html = e.Html,
                    Size = e.Size,
                    LineSpacing = e.LineSpacing,
                    LetterSpacing = e.LetterSpacing,
                    Radius = e.Radius,
                    MarginX = e.MarginX,
                    FullWidth = e.FullWidth,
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
                    Name = e.Name,
                    Title = e.Text,
                    Skin = e.Skin,
                    Width = e.Width,
                    Height = e.Height,
                    OnClick = e.OnClick,
                });
                break;

            case CuiElementType.Separator:
            {
                // 反编译真机 nel.UiBoxDesigner.Hr() / XX.Designer.addHr 确认：swidth<=0 时，真机会先自动
                // Br() 换到新的一行，再用 Designer.use_w（当前行剩余可用宽度）当占位宽度；"比例"参数在原版里
                // 从来都只喂给 draw_width_rate（绘制覆盖率），跟占多少布局宽度无关。这里不再自己拿
                // containerWidth * Ratio 猜一个像素值——那是之前对 Hr() 参数名的误读，且这个误读同时污染了
                // 生成的运行时代码。直接把 0 传给真机，让它按自己的规则决定宽度；编辑器预览
                // （CuiLineLayout.Compute）用同一套"整行独占"语义模拟，两边不会再各算一套。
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
                    OnClick = e.OnClick,
                });
                break;

            case CuiElementType.Checks:
                emitter.AddChecks(new CuiChecksParams
                {
                    Bindings = bindings,
                    Field = field,
                    Name = e.Name,
                    Keys = SplitList(e.Keys),
                    Descs = SplitList(e.Descs),
                    Skin = e.Skin,
                    Width = e.Width,
                    Height = e.Height,
                    Scale = e.Scale,
                    Columns = e.Columns,
                    MarginW = RoundToInt(e.MarginW),
                    MarginH = RoundToInt(e.MarginH),
                    NaviLoop = e.NaviLoop,
                    DefMask = e.DefMask,
                    OnClick = e.OnClick,
                });
                break;

            case CuiElementType.Radio:
                emitter.AddRadio(new CuiRadioParams
                {
                    Bindings = bindings,
                    Field = field,
                    Name = e.Name,
                    Keys = SplitList(e.Keys),
                    Descs = SplitList(e.Descs),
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
                    OnClick = e.OnClick,
                    OnChanged = e.OnChanged,
                });
                break;

            case CuiElementType.Slider:
                emitter.AddSlider(new CuiSliderParams
                {
                    Bindings = bindings,
                    Field = field,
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
                    OnClick = e.OnClick,
                    OnChanged = e.OnChanged,
                });
                break;

            case CuiElementType.Input:
                emitter.AddInput(new CuiInputParams
                {
                    Bindings = bindings,
                    Field = field,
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
                    OnChanged = e.OnChanged,
                    OnChangedDelay = e.OnChangedDelay,
                });
                break;

            case CuiElementType.NumCounter:
                emitter.AddNumCounter(new CuiNumCounterParams
                {
                    Bindings = bindings,
                    Field = field,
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
                    OnClick = e.OnClick,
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
                    OnColorPromptDone = e.OnColorPromptDone,
                });
                break;

            case CuiElementType.Image:
                emitter.AddImage(new CuiImageParams
                {
                    Bindings = bindings,
                    Field = field,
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
                    Name = e.Name,
                    Width = e.Width,
                    Height = e.Height,
                    BackendType = e.BackendType,
                });
                break;
        }
    }

    /// <summary>把 ';' 分隔的字符串拆成数组；空输入返回 null（对应生成器里 SplitListLiteral 的 "null" 分支）。</summary>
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

    // 只在 CuiElement 上是 double、而目标 nel 字段是 int 的少数几处使用（Checks/Radio 的
    // margin_w/h、Radio.def 索引、NumCounter.def）；其余字段两边都是 int，直接原样传递。
    private static int RoundToInt(double value) => (int)Math.Round(value);
}
