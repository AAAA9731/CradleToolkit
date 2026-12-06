using CradleToolkit.Cui.Wire;
using System;
using System.Collections.Generic;


namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// 读 <see cref="CuiElement"/> 树，决定发出哪个 <see cref="ICuiEmitter"/> 调用、参数怎么取默认值。
/// 元素的含义只在这里判断；新增元素类型时改这里和 <see cref="ICuiEmitter"/>。
/// </summary>
internal static class CuiTreeWalker
{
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

        // 列表区、画布、流式面板可以互相嵌套（画布里的列表要放在面板里）；栈顶是最里层。
        var regions = new Stack<Region>();
        int listDepth = 0;
        int navSeq = 0;

        // 按位置布局的窗口：整个内容区是一块画布，压在栈底（IsWindow，不和任何结尾标记配对）。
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
                    // 原版可滚动的面板给滚动条留 16 像素（Designer.fineRow），锚点按扣掉之后的宽度算；比滚动条还窄时夹到 0，和 CuiCanvasGeometry.InnerSize 一致。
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

                // 滑条（滑条 + 数值框）、搜索栏在运行时是几块，锚点只按第一块的宽度算，后面的块往右接。
                // 编辑器按整体算位置，这里按整体换算成左上角再登记，游戏里的位置才和预览一致（画布大小固定，换算不丢信息）。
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

    /// <summary>还开着的列表区、画布或流式面板。</summary>
    private sealed class Region
    {
        public CuiElementType Kind;
        public CuiElement? Begin;

        /// <summary>按位置布局的窗口本身（压在栈底的那块画布）。</summary>
        public bool IsWindow;

        /// <summary>画布、面板里能放东西的宽高（锚点按它算；可滚动的扣掉滚动条）。</summary>
        public double Width;
        public double Height;

        /// <summary>画布里参与导航的元素（只算直接放在画布里的）。</summary>
        public readonly List<CuiNavigationPlanner.Node> Nodes = new List<CuiNavigationPlanner.Node>();
    }

    /// <summary>能被方向键选中的元素：按钮类、滑条、输入框、单选、多选、按钮组、搜索栏。画布、面板的开头另外处理（直接放着按钮时才是节点）。</summary>
    private static bool IsNavigable(CuiElementType type) => !CuiElement.IsRegionBegin(type) && CuiNavigationPlanner.IsNodeType(type);

    private static CuiNavigationPlanner.Node NodeOf(CuiElement e, string navId, double width, double height, Region canvas)
    {
        System.Windows.Point topLeft = CuiNavigationPlanner.TopLeft(e.Anchor, e.X, e.Y, width, height, canvas.Width, canvas.Height);
        return CuiNavigationPlanner.NodeFor(e, navId, new System.Windows.Rect(topLeft.X, topLeft.Y, Math.Max(0, width), Math.Max(0, height)));
    }

    private static bool HasNavigation(CuiElement e)
        => !string.IsNullOrWhiteSpace(e.NaviUp) || !string.IsNullOrWhiteSpace(e.NaviDown)
            || !string.IsNullOrWhiteSpace(e.NaviLeft) || !string.IsNullOrWhiteSpace(e.NaviRight);

    // 手动导航只在画布里有意义（流式布局用原版按行自动连的导航），写在别处时报错，免得以为生效了。
    private static void RejectNavigation(CuiElement e)
    {
        if (HasNavigation(e))
        {
            string who = Describe(e);
            throw new InvalidOperationException($"{who}: NaviUp/NaviDown/NaviLeft/NaviRight only work for elements placed directly in a canvas.");
        }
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

    /// <summary>元素名：生成属性时要避开的名字（生成的成员、类名），和已经用过的名字。</summary>
    private sealed class NameTable
    {
        public readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.Ordinal) { "Name", "ViewModel", "GetUIWindow", "BuildUI" };
        public readonly HashSet<string> Used = new HashSet<string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// 有名字、不在列表区里的元素生成成 code-behind 能直接用的属性：名字是 C# 标识符（中文也行），不和生成的成员撞名，
    /// 不以两个下划线开头（生成代码自己用）。不在列表区里的名字在窗口里不能重复（原版按名字找控件）。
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

    /// <summary>回调方法名：空时为 null，不是合法的方法名时报错。</summary>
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

    /// <param name="navId">画布里参与导航的元素的编号；不参与时为 null。</param>
    /// <param name="canvasWidth">直接放在画布里时画布的宽度（FullWidth 换算成"到画布右边"的宽度）；不在画布里时为 null。</param>
    private static void WalkChild(CuiElement e, ICuiEmitter emitter, bool inList, NameTable names, string? navId, double? canvasWidth)
    {
        List<CuiBindingSpec> bindings = ParseBindings(e);
        string field = FieldName(e, inList, names);

        // 画布里没有"这一行剩下的宽度"：FullWidth 是从 X 到画布右边。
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
                // 原版 addHr 在 swidth<=0 时先 Br() 换行，再占满这一行的可用宽度（use_w）；画多长由 DrawWidthRate 决定，不影响占的宽度。
                // 横线传 0 让原版自己算；编辑器预览（CuiLineLayout）按同样的"独占一行"排。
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
    /// Keys 和 Descs（都是 ';' 分隔）拆成一一对应的两组。说明按 Keys 的位置对齐：Keys 里空的项丢掉，它的说明也丢掉；
    /// 说明空着的留 ""。不能各自去掉空项再拆，否则一个空说明会让后面的说明错到前一项上（原版按下标取说明）。
    /// 没有内容或说明全空时对应的数组是空数组（生成器把空数组当成没写，和原来的 null 生成的一样）。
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

    /// <summary>把 ';' 分隔的字符串拆成数组；空输入返回 null（生成成 null）。</summary>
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
