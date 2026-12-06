using CradleToolkit.Cui.Wire;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Xml.Linq;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    public enum CuiElementType
    {
        Window,
        Button,
        Text,
        LineBreak,
        Separator,
        LineStyle,
        DefaultLineStyle,
        ButtonMulti,
        Checks,
        Radio,
        Slider,
        Input,
        NumCounter,
        ColorCell,
        Image,
        Custom,

        /// <summary>列表区开头：它和 <see cref="ListEnd"/> 之间的元素按 Items 绑定的集合逐项各建一遍。</summary>
        ListBegin,

        /// <summary>列表区结尾。</summary>
        ListEnd,

        /// <summary>一行搜索栏（运行时 CradleLoader.UI.CuiSearchBar）：标签、输入框、右边的说明文字。</summary>
        SearchBar,

        /// <summary>画布开头：它和 <see cref="CanvasEnd"/> 之间的元素按 X、Y、Anchor 摆放（运行时 CradleLoader.UI.CuiCanvas）。</summary>
        CanvasBegin,

        /// <summary>画布结尾。</summary>
        CanvasEnd,

        /// <summary>流式面板开头：画布里按 X、Y 放的一块区域，里面照原版按行排（列表区放在这里面）。</summary>
        PanelBegin,

        /// <summary>流式面板结尾。</summary>
        PanelEnd
    }





    /// <summary>
    /// 元素上的一个回调（OnClick、OnChanged……），给属性面板的回调页用：读写对应字段的方法名，跟着元素的 PropertyChanged 刷新。
    /// </summary>
    public sealed class CuiCallbackHook : ObservableObject
    {
        private readonly CuiElement _owner;
        private readonly string _backingPropertyName;
        private readonly Func<CuiElement, string> _getter;
        private readonly Action<CuiElement, string> _setter;

        public string HookKind { get; }
        public string DisplayLabel { get; }

        internal CuiCallbackHook(CuiElement owner, string hookKind, string displayLabel, string backingPropertyName,
            Func<CuiElement, string> getter, Action<CuiElement, string> setter)
        {
            _owner = owner;
            HookKind = hookKind;
            DisplayLabel = displayLabel;
            _backingPropertyName = backingPropertyName;
            _getter = getter;
            _setter = setter;
            owner.PropertyChanged += OnOwnerPropertyChanged;
        }

        private void OnOwnerPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != _backingPropertyName) return;
            OnPropertyChanged(nameof(MethodName));
            OnPropertyChanged(nameof(IsBound));
        }

        public string MethodName
        {
            get => _getter(_owner) ?? "";
            set => _setter(_owner, value ?? "");
        }

        public bool IsBound => !string.IsNullOrEmpty(MethodName);
    }

    /// <summary>
    /// 属性面板 Bindings 页里的一项：元素的某一项（<see cref="Target"/>）绑到数据的哪个属性。
    /// <see cref="Expression"/> 是 <c>{Binding ...}</c> 花括号里 Binding 后面的部分，空表示不绑定。
    /// </summary>
    public sealed class CuiBindingSlot : ObservableObject
    {
        private readonly CuiElement _owner;

        public string Target { get; }
        public string DisplayLabel { get; }

        internal CuiBindingSlot(CuiElement owner, string target, string displayLabel)
        {
            _owner = owner;
            Target = target;
            DisplayLabel = displayLabel;
            owner.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(CuiElement.Bindings)) OnPropertyChanged(nameof(Expression));
            };
        }

        public string Expression
        {
            get => _owner.GetBindingBody(Target);
            set => _owner.SetBindingBody(Target, value);
        }
    }

    public partial class CuiElement : ObservableObject
    {
        [ObservableProperty]
        private string _name = "";

        [ObservableProperty]
        private double _width = 100;

        [ObservableProperty]
        private double _height = 30;

        [ObservableProperty]
        private string _text = "";

        [ObservableProperty]
        private bool _isSelected;

        [ObservableProperty]
        private bool _isLineSelected;

        [ObservableProperty]
        private CuiLineAlign _lineAlign = CuiLineAlign.Left;

        [ObservableProperty]
        private CuiElement _parent;

        // Window：对应 UiBoxDesignerFamily.Create(...) + UiBoxDesigner 的面板级配置。
        [ObservableProperty]
        private double _pixelX;

        [ObservableProperty]
        private double _pixelY;

        [ObservableProperty]
        private int _appearDir = -1;

        [ObservableProperty]
        private double _appearLen = 30;

        [ObservableProperty]
        private CuiMaskType _mask = CuiMaskType.Box;

        [ObservableProperty]
        private CuiFrameType _frameType = CuiFrameType.Main;

        [ObservableProperty]
        private bool _focusable;

        // Window：绑定的数据源类型（视图模型类的全名），空表示这个界面不用绑定。
        [ObservableProperty]
        private string _viewModel = "";

        // Window：内容超出窗口时滚动（UiBoxDesigner.use_scroll）。CanvasBegin、PanelBegin 也用它：内容超出区域时滚动。
        [ObservableProperty]
        private bool _scroll;

        // 画布里的元素：离锚点的距离（像素，右、下锚点时往里算）和锚点。不在画布里时不起作用。
        [ObservableProperty]
        private double _x;

        [ObservableProperty]
        private double _y;

        [ObservableProperty]
        private CuiAnchor _anchor = CuiAnchor.TopLeft;

        // 画布里的元素：手动指定的方向键导航，填同一块画布里另一个元素的名字（双向），"None" 表示这个方向不导航；空表示自动。
        [ObservableProperty]
        private string _naviUp = "";

        [ObservableProperty]
        private string _naviDown = "";

        [ObservableProperty]
        private string _naviLeft = "";

        [ObservableProperty]
        private string _naviRight = "";

        // ListBegin：编辑器预览时列表区按几项画（第一项是可以编辑的元素，其余是淡色的示例）。运行时按集合实际的项数，这个不影响生成代码。
        [ObservableProperty]
        private int _designCount = 3;

        // Window：布局方式。Canvas 时整个窗口按位置放（运行时 CuiCanvas.BeginWindow），直接放在窗口里的元素都用 X、Y、Anchor。
        [ObservableProperty]
        private CuiWindowLayout _layout = CuiWindowLayout.Flow;

        // Window：生成的类是 internal（视图模型是 internal 时要勾上，否则 ViewModel 属性的可访问性对不上）。
        [ObservableProperty]
        private bool _internal;

        // Window：启动时按名字自动注册（[CUIAutoRegistration]）；自己 new CUIRuntime 管理的界面可以关掉。
        [ObservableProperty]
        private bool _autoRegister = true;

        // Text：对应 DsnDataP（P/addP）。
        [ObservableProperty]
        private CuiTextAlign _align = CuiTextAlign.Left;

        [ObservableProperty]
        private bool _html;

        [ObservableProperty]
        private string _color = ""; // TxCol（文字颜色）/ Col（分割线颜色），十六进制 RRGGBBAA，按 ElementType 给不同默认值

        [ObservableProperty]
        private string _backgroundColor = ""; // DsnDataP.Col（Text 背景色）

        [ObservableProperty]
        private string _borderColor = ""; // DsnDataP.TxBorderCol（Text 描边色）

        [ObservableProperty]
        private double _size; // DsnDataP.size（字号，0=自动）

        [ObservableProperty]
        private double _lineSpacing = -1; // DsnDataP.lineSpacing（-1=不覆盖）

        [ObservableProperty]
        private double _letterSpacing = -1; // DsnDataP.letterSpacing（-1=不覆盖）

        [ObservableProperty]
        private double _radius; // DsnDataP.radius：背景圆角（分区标题、说明文字的底色条用）

        [ObservableProperty]
        private double _marginX = 5; // DsnDataP.text_margin_x：文字离左右边的距离，原版默认 5

        [ObservableProperty]
        private bool _fullWidth; // 宽度占满这一行剩下的宽度（swidth = designer.use_w），Width 不起作用

        // Button / ButtonMulti / Checks / Radio / Slider / Input / NumCounter / ColorCell 共用：皮肤名。
        [ObservableProperty]
        private string _skin = "";

        [ObservableProperty]
        private string _skinTitle = ""; // Slider.skin_title / ColorCell.skin_title

        // Separator：对应 DsnDataHr（addHr）。
        [ObservableProperty]
        private bool _vertical;

        [ObservableProperty]
        private double _marginBefore = 18; // margin_t / margin_l

        [ObservableProperty]
        private double _marginAfter = 26; // margin_b / margin_r

        [ObservableProperty]
        private double _lineHeight = 1;

        [ObservableProperty]
        private double _dashedLength; // DsnDataHr.dashed_oneline_lgt

        [ObservableProperty]
        private double _drawWidthRate = 0.75; // DsnDataHr.draw_width_rate

        // 回调：方法名空着时不生成；.cui.cs 里缺的方法存盘时补上桩。
        [ObservableProperty]
        private string _onClick = ""; // FnBtnBindings：bool (aBtn)

        [ObservableProperty]
        private string _onChanged = ""; // Radio.fnChanged / Slider.fnChanged / Input.fnChanged，签名按类型不同

        [ObservableProperty]
        private string _onChangedDelay = ""; // Input.fnChangedDelay

        // 不能叫 OnColorChanged：CommunityToolkit.Mvvm 给 Color 属性生成的 OnColorChanged 会重名（CS0102）。
        [ObservableProperty]
        private string _onColorPromptDone = ""; // ColorCell.fnPromptDone

        [ObservableProperty]
        private string _onBuildCompleted = ""; // Window：BuildUI 放完所有元素、绑定也接好之后调，签名 void Method(UiBoxDesigner designer)

        // ButtonMulti：对应 DsnDataButtonMulti（addButtonMultiT）。
        [ObservableProperty]
        private string _titles = ""; // ';' 分隔

        [ObservableProperty]
        private int _defMask; // ButtonMulti.def / Checks.def 位掩码

        [ObservableProperty]
        private int _lockedMask; // ButtonMulti.locked 位掩码

        // Checks / Radio：对应 DsnDataChecks / DsnDataRadio（addChecksT / addRadioT）。
        [ObservableProperty]
        private string _keys = ""; // ';' 分隔

        [ObservableProperty]
        private string _descs = ""; // ';' 分隔，可选

        [ObservableProperty]
        private double _scale = 1; // Checks.scale / Radio.scale / Image.scale

        [ObservableProperty]
        private int _columns; // ButtonMulti.clms / Checks.clms / Radio.clms

        [ObservableProperty]
        private double _marginW = 30; // ButtonMulti/Checks/Radio 的 margin_w

        [ObservableProperty]
        private double _marginH = 18; // ButtonMulti/Checks/Radio 的 margin_h

        [ObservableProperty]
        private int _naviLoop; // ButtonMulti/Checks/Radio/NumCounter 的 navi_loop

        // Radio 专属。
        [ObservableProperty]
        private double _def; // Radio.def（索引）/ Slider.def（数值）/ NumCounter.def（整数），按类型转换

        [ObservableProperty]
        private bool _valueReturnName;

        [ObservableProperty]
        private bool _allFunctionSame;

        [ObservableProperty]
        private bool _rowMode; // 为真时链式调用 .RowMode(skin)

        // Slider：对应 DsnDataSlider（UiBoxDesigner.addSliderCT）。
        [ObservableProperty]
        private double _min; // Slider.mn / Input.min，按类型转换

        [ObservableProperty]
        private double _max = 1; // Slider.mx / Input.max，按类型转换（Input 默认另设，见构造函数）

        [ObservableProperty]
        private double _step = 1; // Slider.valintv

        [ObservableProperty]
        private bool _submitHolding;

        [ObservableProperty]
        private int _checkboxMode; // 0/1/2

        [ObservableProperty]
        private string _descKeys = ""; // Slider.Adesc_keys，';' 分隔

        [ObservableProperty]
        private double _setterWidth = 114; // 仅传给 addSliderCT

        // Input：对应 DsnDataInput（addInput）。
        [ObservableProperty]
        private string _label = "";

        [ObservableProperty]
        private double _boundsWidth;

        [ObservableProperty]
        private int _fontSize; // Input.size（0=用 Designer.default_input_size）

        [ObservableProperty]
        private int _maxLen = -1;

        [ObservableProperty]
        private bool _integer;

        [ObservableProperty]
        private bool _hexInteger;

        [ObservableProperty]
        private bool _number;

        [ObservableProperty]
        private int _multiLine = 1;

        [ObservableProperty]
        private bool _labelTop;

        [ObservableProperty]
        private bool _returnBlur = true;

        [ObservableProperty]
        private bool _editable = true;

        [ObservableProperty]
        private bool _allocEmpty = true;

        [ObservableProperty]
        private int _changedDelayMaxT = 60;

        // NumCounter：对应 DsnDataNumCounter（addNumCounterT）。
        [ObservableProperty]
        private bool _locked;

        [ObservableProperty]
        private int _minVal;

        [ObservableProperty]
        private int _maxVal = 999;

        [ObservableProperty]
        private int _digit;

        [ObservableProperty]
        private bool _slideCurDigitOnly;

        // ColorCell：对应 DsnDataColorCell（addColorCell）。
        [ObservableProperty]
        private string _defColor = "FFFFFFFF";

        [ObservableProperty]
        private bool _openPrompt = true;

        [ObservableProperty]
        private bool _useText = true;

        [ObservableProperty]
        private bool _useAlpha = true;

        // Image：对应 DsnDataImg（addImg）。只支持 CradleLoader.Res 的图片（MI），不支持 PXLS 角色帧（PF）。两种写法，ImageResource 优先：
        //   ImageResource：属性面板里选的字段引用（如 MyMod.Res.testImage），指向打了 [CLResource] 的 static MImage 字段，
        //     AutoBindScanner 启动时已经填好。编辑器顺着它找到图片文件画预览（见 CradleResourceCatalog）。
        //   ImageSource：挂载相对路径，运行时用 CLAPI.Res.For(当前程序集名).Own.Image(...) 取，要模组自己 Mount/MountDefault 过那个目录
        //     （自动绑定用的是按类分开的挂载表）。属性面板不显示，只能手写。
        [ObservableProperty]
        private string _imageResource = "";

        [ObservableProperty]
        private string _imageSource = "";

        [ObservableProperty]
        private bool _stencilLessEqual = true;

        [ObservableProperty]
        private double _uvX;

        [ObservableProperty]
        private double _uvY;

        [ObservableProperty]
        private double _uvW = 1;

        [ObservableProperty]
        private double _uvH = 1;

        // Custom：运行时 CradleLoader.UI.CuiCustomControl（占位的 DsnDataImg，内容由 ICuiCustomControl 用 CradleLoader.Drawing 画）。
        // 填实现类的全名，空着时生成报错。
        [ObservableProperty]
        private string _backendType = "";

        public static bool IsMarker(CuiElementType type) =>
            type == CuiElementType.LineStyle || type == CuiElementType.DefaultLineStyle;

        public static bool IsListMarker(CuiElementType type) =>
            type == CuiElementType.ListBegin || type == CuiElementType.ListEnd;

        /// <summary>某个方向（Up、Down、Left、Right）手动指定的导航：目标元素名、"None" 或空（自动）。</summary>
        public string GetNavigation(string direction) => direction switch
        {
            "Up" => NaviUp,
            "Down" => NaviDown,
            "Left" => NaviLeft,
            "Right" => NaviRight,
            _ => throw new ArgumentOutOfRangeException(nameof(direction)),
        };

        /// <summary>改某个方向手动指定的导航（不做别的检查，连线的规则在 CuiVisualEditorViewModel.SetNavigation）。</summary>
        public void SetNavigation(string direction, string value)
        {
            value ??= "";
            switch (direction)
            {
                case "Up": NaviUp = value; break;
                case "Down": NaviDown = value; break;
                case "Left": NaviLeft = value; break;
                case "Right": NaviRight = value; break;
                default: throw new ArgumentOutOfRangeException(nameof(direction));
            }
        }

        /// <summary>画布、流式面板的开头。</summary>
        public static bool IsRegionBegin(CuiElementType type) =>
            type == CuiElementType.CanvasBegin || type == CuiElementType.PanelBegin;

        /// <summary>画布、流式面板的结尾。</summary>
        public static bool IsRegionEnd(CuiElementType type) =>
            type == CuiElementType.CanvasEnd || type == CuiElementType.PanelEnd;

        /// <summary>和 <paramref name="begin"/> 配对的结尾类型（列表、画布、面板）。</summary>
        public static CuiElementType EndOf(CuiElementType begin) => begin switch
        {
            CuiElementType.ListBegin => CuiElementType.ListEnd,
            CuiElementType.CanvasBegin => CuiElementType.CanvasEnd,
            CuiElementType.PanelBegin => CuiElementType.PanelEnd,
            _ => throw new ArgumentOutOfRangeException(nameof(begin)),
        };

        /// <summary>各元素类型可以绑定的项（XML 属性名、面板里显示的说明）。和 CuiTreeWalker/CSharpTextEmitter 生成绑定代码的范围一致。</summary>
        public static IReadOnlyList<(string Target, string Label)> BindingTargetsOf(CuiElementType type) => type switch
        {
            CuiElementType.Text => new[] { ("Text", "Text"), ("Visible", "Visible") },
            CuiElementType.Button => new[]
            {
                ("Text", "Title"), ("Checked", "Checked (two-way)"), ("Enabled", "Enabled"),
                ("Command", "Command (click)"), ("CommandParameter", "Command parameter"),
                ("Description", "Description (shown beside the window on hover)"),
                ("DescriptionColor", "Description text color (RRGGBBAA, or a Color32)"), ("Visible", "Visible"),
            },
            CuiElementType.SearchBar => new[] { ("Text", "Query (two-way)"), ("Status", "Status text (right side)"), ("Visible", "Visible") },
            CuiElementType.Slider => new[] { ("Value", "Value (two-way)"), ("Text", "Title"), ("Enabled", "Enabled"), ("Visible", "Visible") },
            CuiElementType.Input => new[] { ("Text", "Text (two-way)"), ("Enabled", "Enabled"), ("Visible", "Visible") },
            CuiElementType.Radio => new[] { ("Selected", "Selected index (two-way)") },
            CuiElementType.Image => new[] { ("Visible", "Visible") },
            CuiElementType.Custom => new[] { ("Visible", "Visible") },
            CuiElementType.ListBegin => new[] { ("Items", "Items (one copy of the list area per item)") },
            CuiElementType.CanvasBegin => new[] { ("Visible", "Visible (the whole canvas)") },
            CuiElementType.PanelBegin => new[] { ("Visible", "Visible (the whole panel)") },
            _ => Array.Empty<(string, string)>(),
        };

        private readonly Dictionary<string, string> _bindings = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>绑定：XML 属性名（Text、Checked、Visible……）→ 原样的 <c>{Binding ...}</c>。</summary>
        public IReadOnlyDictionary<string, string> Bindings => _bindings;

        /// <summary>属性面板 Bindings 页的各项；这个类型不能绑定时为空。</summary>
        public IReadOnlyList<CuiBindingSlot> BindingSlots { get; }

        internal string GetBindingBody(string target)
        {
            if (!_bindings.TryGetValue(target, out string markup))
                return "";
            string body = markup.Trim();
            body = body.Substring(1, body.Length - 2).Trim(); // 去掉花括号
            return body.Length > "Binding".Length ? body.Substring("Binding".Length).Trim() : "";
        }

        internal void SetBindingBody(string target, string body)
        {
            body = (body ?? "").Trim();
            if (body.Length == 0)
            {
                if (!_bindings.Remove(target)) return;
            }
            else
            {
                string markup = "{Binding " + body + "}";
                if (_bindings.TryGetValue(target, out string old) && old == markup) return;
                _bindings[target] = markup;
            }
            OnPropertyChanged(nameof(Bindings));
        }

        /// <summary>预览里显示的文字：Text 绑定了就显示绑定的路径。</summary>
        public string PreviewText => _bindings.ContainsKey("Text") ? "{" + GetBindingBody("Text") + "}" : Text;

        /// <summary>设在窗口上：把 &amp;&amp;key 换成预览里显示的文案（编辑器按项目里的 .clang 设）。不存盘；为 null 时原样显示。</summary>
        public Func<string, string>? Localize { get; set; }

        /// <summary><paramref name="raw"/> 在预览里显示成什么：按所在窗口的 <see cref="Localize"/> 换，没有时原样。</summary>
        public string Localized(string raw)
        {
            CuiElement root = this;
            while (root.Parent != null)
                root = root.Parent;
            return root.Localize != null && raw != null ? root.Localize(raw) : raw;
        }

        public CuiElementType ElementType { get; }
        public ObservableCollection<CuiElement> Children { get; } = new ObservableCollection<CuiElement>();

        // 这种元素有哪些回调。回调种类的字符串和 CradleCuiGenerator.GetHandlerSignature、CollectRequiredHandlers 一样，改的时候一起改。
        public IReadOnlyList<CuiCallbackHook> CallbackHooks { get; }

        public CuiElement(CuiElementType type)
        {
            ElementType = type;
            switch (type)
            {
                case CuiElementType.Window:
                    Width = 400;
                    Height = 300;
                    Name = "Window1";
                    break;
                case CuiElementType.Button:
                    Width = 100;
                    Height = 30;
                    Text = "Button";
                    Name = "Button1";
                    break;
                case CuiElementType.Text:
                    Width = 200;
                    Height = 24;
                    Text = "Text";
                    Name = "Text1";
                    Color = "FFFFFFFF";
                    BackgroundColor = "00000000";
                    BorderColor = "00000000";
                    break;
                case CuiElementType.LineBreak:
                    Width = 24;
                    Height = 24;
                    Name = "";
                    break;
                case CuiElementType.Separator:
                    Width = 0;
                    Height = 16;
                    Name = "";
                    Color = "000000BE"; // (0,0,0,190)
                    break;
                // 行样式标记不占地方，不用名字。
                case CuiElementType.LineStyle:
                case CuiElementType.DefaultLineStyle:
                    Width = 0;
                    Height = 0;
                    Name = "";
                    break;
                case CuiElementType.ButtonMulti:
                    Width = 200;
                    Height = 32;
                    Name = "ButtonMulti1";
                    Skin = "normal";
                    Titles = "Option1;Option2";
                    break;
                case CuiElementType.Checks:
                    Width = 140;
                    Height = 24;
                    Name = "Checks1";
                    Skin = "checkbox_string";
                    Keys = "a;b";
                    Columns = 1;
                    break;
                case CuiElementType.Radio:
                    Width = 140;
                    Height = 24;
                    Name = "Radio1";
                    Skin = "radio_string";
                    Keys = "a;b";
                    break;
                case CuiElementType.Slider:
                    Width = 160;
                    Height = 28;
                    Name = "Slider1";
                    Skin = "normal";
                    Text = "Slider";
                    break;
                case CuiElementType.Input:
                    Width = 160;
                    Height = 28;
                    Name = "Input1";
                    Min = -2147483648;
                    Max = 2147483647;
                    break;
                case CuiElementType.NumCounter:
                    Width = 120;
                    Height = 32;
                    Name = "NumCounter1";
                    Skin = "normal";
                    break;
                case CuiElementType.ColorCell:
                    Width = 70;
                    Height = 20;
                    Name = "ColorCell1";
                    Skin = "colorcell";
                    break;
                case CuiElementType.Image:
                    Width = 64;
                    Height = 64;
                    Name = "Image1";
                    break;
                case CuiElementType.Custom:
                    Width = 128;
                    Height = 128;
                    Name = "Custom1";
                    break;
                case CuiElementType.ListBegin:
                case CuiElementType.ListEnd:
                    Width = 0;
                    Height = 0;
                    Name = "";
                    break;
                case CuiElementType.SearchBar:
                    Width = 0;
                    Height = 24;
                    Name = "Search1";
                    break;
                case CuiElementType.CanvasBegin:
                    Width = 300;
                    Height = 200;
                    Name = "Canvas1";
                    break;
                case CuiElementType.PanelBegin:
                    Width = 200;
                    Height = 120;
                    Name = "Panel1";
                    break;
                case CuiElementType.CanvasEnd:
                case CuiElementType.PanelEnd:
                    Width = 0;
                    Height = 0;
                    Name = "";
                    break;
            }

            CallbackHooks = BuildCallbackHooks();
            var slots = new List<CuiBindingSlot>();
            foreach ((string target, string label) in BindingTargetsOf(type))
                slots.Add(new CuiBindingSlot(this, target, label));
            BindingSlots = slots;
        }

        partial void OnTextChanged(string value) => OnPropertyChanged(nameof(PreviewText));

        private List<CuiCallbackHook> BuildCallbackHooks()
        {
            var hooks = new List<CuiCallbackHook>();
            void Add(string kind, string label, string backingProperty, Func<CuiElement, string> get, Action<CuiElement, string> set)
                => hooks.Add(new CuiCallbackHook(this, kind, label, backingProperty, get, set));

            switch (ElementType)
            {
                case CuiElementType.Window:
                    Add("OnBuildCompleted", "OnBuildCompleted (build finished)", nameof(OnBuildCompleted),
                        e => e.OnBuildCompleted, (e, v) => e.OnBuildCompleted = v);
                    break;

                case CuiElementType.Button:
                case CuiElementType.ButtonMulti:
                case CuiElementType.Checks:
                case CuiElementType.NumCounter:
                    Add("OnClick", "OnClick (click)", nameof(OnClick), e => e.OnClick, (e, v) => e.OnClick = v);
                    break;

                case CuiElementType.Radio:
                case CuiElementType.Slider:
                    Add("OnClick", "OnClick (click)", nameof(OnClick), e => e.OnClick, (e, v) => e.OnClick = v);
                    Add("OnChanged", "OnChanged (changed)", nameof(OnChanged), e => e.OnChanged, (e, v) => e.OnChanged = v);
                    break;

                case CuiElementType.Input:
                    Add("OnChanged", "OnChanged (content changed)", nameof(OnChanged), e => e.OnChanged, (e, v) => e.OnChanged = v);
                    Add("OnChangedDelay", "OnChangedDelay (delayed change)", nameof(OnChangedDelay), e => e.OnChangedDelay, (e, v) => e.OnChangedDelay = v);
                    break;

                case CuiElementType.ColorCell:
                    Add("OnColorChanged", "OnColorChanged (color changed)", nameof(OnColorPromptDone), e => e.OnColorPromptDone, (e, v) => e.OnColorPromptDone = v);
                    break;
            }

            return hooks;
        }

        public XElement ToXml()
        {
            var elem = new XElement(ElementType.ToString());
            if (ElementType == CuiElementType.LineStyle)
            {
                elem.SetAttributeValue("Align", LineAlign.ToString());
                return elem;
            }
            if (IsListMarker(ElementType))
            {
                WriteBindings(elem);
                if (ElementType == CuiElementType.ListBegin && DesignCount != 3)
                    elem.SetAttributeValue("DesignCount", DesignCount);
                return elem;
            }
            if (ElementType == CuiElementType.DefaultLineStyle || IsRegionEnd(ElementType))
                return elem;

            // Window 的 Name 不写：生成时用 .cui 文件名（见 CradleCuiGenerator.GenerateCSharp）。
            if (!string.IsNullOrWhiteSpace(Name) && ElementType != CuiElementType.Window) elem.SetAttributeValue("Name", Name.Trim());
            if (ElementType != CuiElementType.LineBreak && ElementType != CuiElementType.Separator)
            {
                elem.SetAttributeValue("Width", Width);
                elem.SetAttributeValue("Height", Height);
            }
            if (!string.IsNullOrEmpty(Text) && ElementType != CuiElementType.Window)
                elem.SetAttributeValue("Text", Text);

            switch (ElementType)
            {
                case CuiElementType.Window:
                    if (PixelX != 0) elem.SetAttributeValue("PixelX", PixelX);
                    if (PixelY != 0) elem.SetAttributeValue("PixelY", PixelY);
                    if (AppearDir != -1) elem.SetAttributeValue("AppearDir", AppearDir);
                    if (AppearLen != 30) elem.SetAttributeValue("AppearLen", AppearLen);
                    if (Mask != CuiMaskType.Box) elem.SetAttributeValue("Mask", Mask.ToString());
                    if (FrameType != CuiFrameType.Main) elem.SetAttributeValue("FrameType", FrameType.ToString());
                    if (Focusable) elem.SetAttributeValue("Focusable", Focusable);
                    if (!string.IsNullOrEmpty(OnBuildCompleted)) elem.SetAttributeValue("OnBuildCompleted", OnBuildCompleted);
                    if (!string.IsNullOrWhiteSpace(ViewModel)) elem.SetAttributeValue("ViewModel", ViewModel.Trim());
                    if (Scroll) elem.SetAttributeValue("Scroll", Scroll);
                    if (Layout != CuiWindowLayout.Flow) elem.SetAttributeValue("Layout", Layout.ToString());
                    if (Internal) elem.SetAttributeValue("Internal", Internal);
                    if (!AutoRegister) elem.SetAttributeValue("AutoRegister", AutoRegister);
                    break;
                case CuiElementType.Text:
                    if (Align != CuiTextAlign.Left) elem.SetAttributeValue("Align", Align.ToString());
                    if (Html) elem.SetAttributeValue("Html", Html);
                    if (!string.IsNullOrEmpty(Color) && Color != "FFFFFFFF") elem.SetAttributeValue("Color", Color);
                    if (!string.IsNullOrEmpty(BackgroundColor) && BackgroundColor != "00000000") elem.SetAttributeValue("BackgroundColor", BackgroundColor);
                    if (!string.IsNullOrEmpty(BorderColor) && BorderColor != "00000000") elem.SetAttributeValue("BorderColor", BorderColor);
                    if (Size != 0) elem.SetAttributeValue("Size", Size);
                    if (LineSpacing != -1) elem.SetAttributeValue("LineSpacing", LineSpacing);
                    if (LetterSpacing != -1) elem.SetAttributeValue("LetterSpacing", LetterSpacing);
                    if (Radius != 0) elem.SetAttributeValue("Radius", Radius);
                    if (MarginX != 5) elem.SetAttributeValue("MarginX", MarginX);
                    if (FullWidth) elem.SetAttributeValue("FullWidth", FullWidth);
                    break;
                case CuiElementType.Button:
                    if (!string.IsNullOrEmpty(Skin)) elem.SetAttributeValue("Skin", Skin);
                    if (!string.IsNullOrEmpty(OnClick)) elem.SetAttributeValue("OnClick", OnClick);
                    if (FullWidth) elem.SetAttributeValue("FullWidth", FullWidth);
                    break;
                case CuiElementType.Separator:
                    if (Vertical) elem.SetAttributeValue("Vertical", Vertical);
                    // 竖线的"长度"在属性面板里绑定的是 Height，不写出去保存后会变回默认的 16。
                    if (Vertical) elem.SetAttributeValue("Height", Height);
                    if (MarginBefore != 18) elem.SetAttributeValue("MarginBefore", MarginBefore);
                    if (MarginAfter != 26) elem.SetAttributeValue("MarginAfter", MarginAfter);
                    if (LineHeight != 1) elem.SetAttributeValue("LineHeight", LineHeight);
                    if (!string.IsNullOrEmpty(Color) && Color != "000000BE") elem.SetAttributeValue("Color", Color);
                    if (DashedLength != 0) elem.SetAttributeValue("DashedLength", DashedLength);
                    if (DrawWidthRate != 0.75) elem.SetAttributeValue("DrawWidthRate", DrawWidthRate);
                    break;
                // 构造时默认不为空的 Skin、Keys 清空了也写出来（写成 ""），不然读回来又是默认值。
                case CuiElementType.ButtonMulti:
                    if (!string.IsNullOrEmpty(Titles)) elem.SetAttributeValue("Titles", Titles);
                    elem.SetAttributeValue("Skin", Skin ?? "");
                    if (Columns != 0) elem.SetAttributeValue("Columns", Columns);
                    if (MarginW != 30) elem.SetAttributeValue("MarginW", MarginW);
                    if (MarginH != 18) elem.SetAttributeValue("MarginH", MarginH);
                    if (NaviLoop != 0) elem.SetAttributeValue("NaviLoop", NaviLoop);
                    if (DefMask != 0) elem.SetAttributeValue("DefMask", DefMask);
                    if (LockedMask != 0) elem.SetAttributeValue("LockedMask", LockedMask);
                    if (!string.IsNullOrEmpty(OnClick)) elem.SetAttributeValue("OnClick", OnClick);
                    break;
                case CuiElementType.Checks:
                    elem.SetAttributeValue("Keys", Keys ?? "");
                    if (!string.IsNullOrEmpty(Descs)) elem.SetAttributeValue("Descs", Descs);
                    elem.SetAttributeValue("Skin", Skin ?? "");
                    if (Scale != 1) elem.SetAttributeValue("Scale", Scale);
                    if (Columns != 1) elem.SetAttributeValue("Columns", Columns);
                    if (MarginW != 30) elem.SetAttributeValue("MarginW", MarginW);
                    if (MarginH != 18) elem.SetAttributeValue("MarginH", MarginH);
                    if (NaviLoop != 0) elem.SetAttributeValue("NaviLoop", NaviLoop);
                    if (DefMask != 0) elem.SetAttributeValue("DefMask", DefMask);
                    if (!string.IsNullOrEmpty(OnClick)) elem.SetAttributeValue("OnClick", OnClick);
                    break;
                case CuiElementType.Radio:
                    elem.SetAttributeValue("Keys", Keys ?? "");
                    if (!string.IsNullOrEmpty(Descs)) elem.SetAttributeValue("Descs", Descs);
                    elem.SetAttributeValue("Skin", Skin ?? "");
                    if (Columns != 0) elem.SetAttributeValue("Columns", Columns);
                    if (Scale != 1) elem.SetAttributeValue("Scale", Scale);
                    if (MarginW != 30) elem.SetAttributeValue("MarginW", MarginW);
                    if (MarginH != 18) elem.SetAttributeValue("MarginH", MarginH);
                    if (Def != 0) elem.SetAttributeValue("Def", Def);
                    if (ValueReturnName) elem.SetAttributeValue("ValueReturnName", ValueReturnName);
                    if (AllFunctionSame) elem.SetAttributeValue("AllFunctionSame", AllFunctionSame);
                    if (NaviLoop != 0) elem.SetAttributeValue("NaviLoop", NaviLoop);
                    if (RowMode) elem.SetAttributeValue("RowMode", RowMode);
                    if (!string.IsNullOrEmpty(OnClick)) elem.SetAttributeValue("OnClick", OnClick);
                    if (!string.IsNullOrEmpty(OnChanged)) elem.SetAttributeValue("OnChanged", OnChanged);
                    break;
                case CuiElementType.Slider:
                    elem.SetAttributeValue("Skin", Skin ?? "");
                    if (!string.IsNullOrEmpty(SkinTitle)) elem.SetAttributeValue("SkinTitle", SkinTitle);
                    if (Min != 0) elem.SetAttributeValue("Min", Min);
                    if (Max != 1) elem.SetAttributeValue("Max", Max);
                    if (Step != 1) elem.SetAttributeValue("Step", Step);
                    if (Def != 0) elem.SetAttributeValue("Def", Def);
                    if (SubmitHolding) elem.SetAttributeValue("SubmitHolding", SubmitHolding);
                    if (CheckboxMode != 0) elem.SetAttributeValue("CheckboxMode", CheckboxMode);
                    if (!string.IsNullOrEmpty(DescKeys)) elem.SetAttributeValue("DescKeys", DescKeys);
                    if (SetterWidth != 114) elem.SetAttributeValue("SetterWidth", SetterWidth);
                    if (!string.IsNullOrEmpty(OnClick)) elem.SetAttributeValue("OnClick", OnClick);
                    if (!string.IsNullOrEmpty(OnChanged)) elem.SetAttributeValue("OnChanged", OnChanged);
                    break;
                case CuiElementType.Input:
                    if (!string.IsNullOrEmpty(Label)) elem.SetAttributeValue("Label", Label);
                    if (!string.IsNullOrEmpty(Skin)) elem.SetAttributeValue("Skin", Skin);
                    if (BoundsWidth != 0) elem.SetAttributeValue("BoundsWidth", BoundsWidth);
                    if (FontSize != 0) elem.SetAttributeValue("FontSize", FontSize);
                    if (MaxLen != -1) elem.SetAttributeValue("MaxLen", MaxLen);
                    if (Min != -2147483648) elem.SetAttributeValue("Min", Min);
                    if (Max != 2147483647) elem.SetAttributeValue("Max", Max);
                    if (Integer) elem.SetAttributeValue("Integer", Integer);
                    if (HexInteger) elem.SetAttributeValue("HexInteger", HexInteger);
                    if (Number) elem.SetAttributeValue("Number", Number);
                    if (MultiLine != 1) elem.SetAttributeValue("MultiLine", MultiLine);
                    if (LabelTop) elem.SetAttributeValue("LabelTop", LabelTop);
                    if (!ReturnBlur) elem.SetAttributeValue("ReturnBlur", ReturnBlur);
                    if (!Editable) elem.SetAttributeValue("Editable", Editable);
                    if (!AllocEmpty) elem.SetAttributeValue("AllocEmpty", AllocEmpty);
                    if (ChangedDelayMaxT != 60) elem.SetAttributeValue("ChangedDelayMaxT", ChangedDelayMaxT);
                    if (!string.IsNullOrEmpty(OnChanged)) elem.SetAttributeValue("OnChanged", OnChanged);
                    if (!string.IsNullOrEmpty(OnChangedDelay)) elem.SetAttributeValue("OnChangedDelay", OnChangedDelay);
                    break;
                case CuiElementType.NumCounter:
                    elem.SetAttributeValue("Skin", Skin ?? "");
                    if (Def != 0) elem.SetAttributeValue("Def", Def);
                    if (Locked) elem.SetAttributeValue("Locked", Locked);
                    if (MinVal != 0) elem.SetAttributeValue("MinVal", MinVal);
                    if (MaxVal != 999) elem.SetAttributeValue("MaxVal", MaxVal);
                    if (Digit != 0) elem.SetAttributeValue("Digit", Digit);
                    if (SlideCurDigitOnly) elem.SetAttributeValue("SlideCurDigitOnly", SlideCurDigitOnly);
                    if (NaviLoop != 0) elem.SetAttributeValue("NaviLoop", NaviLoop);
                    if (!string.IsNullOrEmpty(OnClick)) elem.SetAttributeValue("OnClick", OnClick);
                    break;
                case CuiElementType.ColorCell:
                    if (!string.IsNullOrEmpty(DefColor) && DefColor != "FFFFFFFF") elem.SetAttributeValue("DefColor", DefColor);
                    if (!OpenPrompt) elem.SetAttributeValue("OpenPrompt", OpenPrompt);
                    if (!UseText) elem.SetAttributeValue("UseText", UseText);
                    if (!UseAlpha) elem.SetAttributeValue("UseAlpha", UseAlpha);
                    elem.SetAttributeValue("Skin", Skin ?? "");
                    if (!string.IsNullOrEmpty(SkinTitle)) elem.SetAttributeValue("SkinTitle", SkinTitle);
                    if (!string.IsNullOrEmpty(OnColorPromptDone)) elem.SetAttributeValue("OnColorChanged", OnColorPromptDone);
                    break;
                case CuiElementType.Image:
                    if (!string.IsNullOrEmpty(ImageResource)) elem.SetAttributeValue("ImageResource", ImageResource);
                    if (!string.IsNullOrEmpty(ImageSource)) elem.SetAttributeValue("ImageSource", ImageSource);
                    if (Scale != 1) elem.SetAttributeValue("Scale", Scale);
                    if (!StencilLessEqual) elem.SetAttributeValue("StencilLessEqual", StencilLessEqual);
                    if (UvX != 0) elem.SetAttributeValue("UvX", UvX);
                    if (UvY != 0) elem.SetAttributeValue("UvY", UvY);
                    if (UvW != 1) elem.SetAttributeValue("UvW", UvW);
                    if (UvH != 1) elem.SetAttributeValue("UvH", UvH);
                    break;
                case CuiElementType.Custom:
                    if (!string.IsNullOrEmpty(BackendType)) elem.SetAttributeValue("BackendType", BackendType);
                    break;
                case CuiElementType.SearchBar:
                    if (!string.IsNullOrEmpty(Label)) elem.SetAttributeValue("Hint", Label);
                    break;
                case CuiElementType.CanvasBegin:
                case CuiElementType.PanelBegin:
                    if (Scroll) elem.SetAttributeValue("Scroll", Scroll);
                    break;
            }

            // 画布里的位置和手动导航；不在画布里的元素这些都是默认值，不落盘。
            if (ElementType != CuiElementType.Window)
            {
                if (X != 0) elem.SetAttributeValue("X", X);
                if (Y != 0) elem.SetAttributeValue("Y", Y);
                if (Anchor != CuiAnchor.TopLeft) elem.SetAttributeValue("Anchor", Anchor.ToString());
                if (!string.IsNullOrWhiteSpace(NaviUp)) elem.SetAttributeValue("NaviUp", NaviUp.Trim());
                if (!string.IsNullOrWhiteSpace(NaviDown)) elem.SetAttributeValue("NaviDown", NaviDown.Trim());
                if (!string.IsNullOrWhiteSpace(NaviLeft)) elem.SetAttributeValue("NaviLeft", NaviLeft.Trim());
                if (!string.IsNullOrWhiteSpace(NaviRight)) elem.SetAttributeValue("NaviRight", NaviRight.Trim());
            }

            WriteBindings(elem);

            foreach (var child in Children)
                elem.Add(child.ToXml());
            return elem;
        }

        // 绑定写在同名属性上；Text 绑定了就覆盖掉上面写的字面文字。
        private void WriteBindings(XElement elem)
        {
            foreach ((string target, _) in BindingTargetsOf(ElementType))
            {
                if (_bindings.TryGetValue(target, out string markup))
                    elem.SetAttributeValue(target, markup);
            }
        }

        private void ReadBindings(XElement elem)
        {
            foreach ((string target, _) in BindingTargetsOf(ElementType))
            {
                string value = (string)elem.Attribute(target);
                if (!CradleToolkit.Cui.Wire.CuiBindingSpec.IsMarkup(value)) continue;
                _bindings[target] = value.Trim();
                if (target == "Text") Text = "";
            }
        }

        public static CuiElement FromXml(XElement elem, CuiElement parent = null)
        {
            if (!Enum.TryParse<CuiElementType>(elem.Name.LocalName, out var type))
                return null;
            var e = new CuiElement(type) { Parent = parent };
            if (type == CuiElementType.LineStyle)
            {
                e.LineAlign = Enum.TryParse<CuiLineAlign>((string)elem.Attribute("Align"), out var align)
                    ? align
                    : CuiLineAlign.Left;
                return e;
            }
            if (type == CuiElementType.DefaultLineStyle || IsRegionEnd(type))
                return e;
            if (IsListMarker(type))
            {
                e.ReadBindings(elem);
                if (type == CuiElementType.ListBegin)
                    e.DesignCount = Math.Max(1, Math.Min(20, (int?)elem.Attribute("DesignCount") ?? 3));
                return e;
            }

            // 名字前后的空格去掉：生成属性、按名字连导航、查重名都按去掉空格的名字。
            e.Name = ((string)elem.Attribute("Name") ?? "").Trim();
            e.Width = (double?)elem.Attribute("Width") ?? e.Width;
            e.Height = (double?)elem.Attribute("Height") ?? e.Height;
            e.Text = (string)elem.Attribute("Text") ?? "";

            switch (type)
            {
                case CuiElementType.Window:
                    e.PixelX = (double?)elem.Attribute("PixelX") ?? e.PixelX;
                    e.PixelY = (double?)elem.Attribute("PixelY") ?? e.PixelY;
                    e.AppearDir = (int?)elem.Attribute("AppearDir") ?? e.AppearDir;
                    e.AppearLen = (double?)elem.Attribute("AppearLen") ?? e.AppearLen;
                    e.Mask = Enum.TryParse<CuiMaskType>((string)elem.Attribute("Mask"), out var mask) ? mask : e.Mask;
                    e.FrameType = Enum.TryParse<CuiFrameType>((string)elem.Attribute("FrameType"), out var frameType) ? frameType : e.FrameType;
                    e.Focusable = (bool?)elem.Attribute("Focusable") ?? e.Focusable;
                    e.OnBuildCompleted = (string)elem.Attribute("OnBuildCompleted") ?? "";
                    e.ViewModel = (string)elem.Attribute("ViewModel") ?? "";
                    e.Scroll = (bool?)elem.Attribute("Scroll") ?? e.Scroll;
                    e.Layout = Enum.TryParse<CuiWindowLayout>((string)elem.Attribute("Layout"), out var layout) ? layout : CuiWindowLayout.Flow;
                    e.Internal = (bool?)elem.Attribute("Internal") ?? e.Internal;
                    e.AutoRegister = (bool?)elem.Attribute("AutoRegister") ?? e.AutoRegister;
                    break;
                case CuiElementType.Text:
                    e.Align = Enum.TryParse<CuiTextAlign>((string)elem.Attribute("Align"), out var align2) ? align2 : e.Align;
                    e.Html = (bool?)elem.Attribute("Html") ?? e.Html;
                    e.Color = (string)elem.Attribute("Color") ?? e.Color;
                    e.BackgroundColor = (string)elem.Attribute("BackgroundColor") ?? e.BackgroundColor;
                    e.BorderColor = (string)elem.Attribute("BorderColor") ?? e.BorderColor;
                    e.Size = (double?)elem.Attribute("Size") ?? e.Size;
                    e.LineSpacing = (double?)elem.Attribute("LineSpacing") ?? e.LineSpacing;
                    e.LetterSpacing = (double?)elem.Attribute("LetterSpacing") ?? e.LetterSpacing;
                    e.Radius = (double?)elem.Attribute("Radius") ?? e.Radius;
                    e.MarginX = (double?)elem.Attribute("MarginX") ?? e.MarginX;
                    e.FullWidth = (bool?)elem.Attribute("FullWidth") ?? e.FullWidth;
                    break;
                case CuiElementType.Button:
                    e.Skin = (string)elem.Attribute("Skin") ?? "";
                    e.OnClick = (string)elem.Attribute("OnClick") ?? "";
                    e.FullWidth = (bool?)elem.Attribute("FullWidth") ?? e.FullWidth;
                    break;
                case CuiElementType.Separator:
                    e.Vertical = (bool?)elem.Attribute("Vertical") ?? e.Vertical;
                    // 旧文件里的 Ratio 不读：原版只用 DrawWidthRate（画多长），Ratio 从来没生效过。
                    e.MarginBefore = (double?)elem.Attribute("MarginBefore") ?? e.MarginBefore;
                    e.MarginAfter = (double?)elem.Attribute("MarginAfter") ?? e.MarginAfter;
                    e.LineHeight = (double?)elem.Attribute("LineHeight") ?? e.LineHeight;
                    e.Color = (string)elem.Attribute("Color") ?? e.Color;
                    e.DashedLength = (double?)elem.Attribute("DashedLength") ?? e.DashedLength;
                    e.DrawWidthRate = (double?)elem.Attribute("DrawWidthRate") ?? e.DrawWidthRate;
                    break;
                case CuiElementType.ButtonMulti:
                    e.Titles = (string)elem.Attribute("Titles") ?? "";
                    e.Skin = (string)elem.Attribute("Skin") ?? e.Skin;
                    e.Columns = (int?)elem.Attribute("Columns") ?? e.Columns;
                    e.MarginW = (double?)elem.Attribute("MarginW") ?? e.MarginW;
                    e.MarginH = (double?)elem.Attribute("MarginH") ?? e.MarginH;
                    e.NaviLoop = (int?)elem.Attribute("NaviLoop") ?? e.NaviLoop;
                    e.DefMask = (int?)elem.Attribute("DefMask") ?? e.DefMask;
                    e.LockedMask = (int?)elem.Attribute("LockedMask") ?? e.LockedMask;
                    e.OnClick = (string)elem.Attribute("OnClick") ?? "";
                    break;
                case CuiElementType.Checks:
                    e.Keys = (string)elem.Attribute("Keys") ?? e.Keys;
                    e.Descs = (string)elem.Attribute("Descs") ?? "";
                    e.Skin = (string)elem.Attribute("Skin") ?? e.Skin;
                    e.Scale = (double?)elem.Attribute("Scale") ?? e.Scale;
                    e.Columns = (int?)elem.Attribute("Columns") ?? e.Columns;
                    e.MarginW = (double?)elem.Attribute("MarginW") ?? e.MarginW;
                    e.MarginH = (double?)elem.Attribute("MarginH") ?? e.MarginH;
                    e.NaviLoop = (int?)elem.Attribute("NaviLoop") ?? e.NaviLoop;
                    e.DefMask = (int?)elem.Attribute("DefMask") ?? e.DefMask;
                    e.OnClick = (string)elem.Attribute("OnClick") ?? "";
                    break;
                case CuiElementType.Radio:
                    e.Keys = (string)elem.Attribute("Keys") ?? e.Keys;
                    e.Descs = (string)elem.Attribute("Descs") ?? "";
                    e.Skin = (string)elem.Attribute("Skin") ?? e.Skin;
                    e.Columns = (int?)elem.Attribute("Columns") ?? e.Columns;
                    e.Scale = (double?)elem.Attribute("Scale") ?? e.Scale;
                    e.MarginW = (double?)elem.Attribute("MarginW") ?? e.MarginW;
                    e.MarginH = (double?)elem.Attribute("MarginH") ?? e.MarginH;
                    e.Def = (double?)elem.Attribute("Def") ?? e.Def;
                    e.ValueReturnName = (bool?)elem.Attribute("ValueReturnName") ?? e.ValueReturnName;
                    e.AllFunctionSame = (bool?)elem.Attribute("AllFunctionSame") ?? e.AllFunctionSame;
                    e.NaviLoop = (int?)elem.Attribute("NaviLoop") ?? e.NaviLoop;
                    e.RowMode = (bool?)elem.Attribute("RowMode") ?? e.RowMode;
                    e.OnClick = (string)elem.Attribute("OnClick") ?? "";
                    e.OnChanged = (string)elem.Attribute("OnChanged") ?? "";
                    break;
                case CuiElementType.Slider:
                    e.Skin = (string)elem.Attribute("Skin") ?? e.Skin;
                    e.SkinTitle = (string)elem.Attribute("SkinTitle") ?? "";
                    e.Min = (double?)elem.Attribute("Min") ?? e.Min;
                    e.Max = (double?)elem.Attribute("Max") ?? e.Max;
                    e.Step = (double?)elem.Attribute("Step") ?? e.Step;
                    e.Def = (double?)elem.Attribute("Def") ?? e.Def;
                    e.SubmitHolding = (bool?)elem.Attribute("SubmitHolding") ?? e.SubmitHolding;
                    e.CheckboxMode = (int?)elem.Attribute("CheckboxMode") ?? e.CheckboxMode;
                    e.DescKeys = (string)elem.Attribute("DescKeys") ?? "";
                    e.SetterWidth = (double?)elem.Attribute("SetterWidth") ?? e.SetterWidth;
                    e.OnClick = (string)elem.Attribute("OnClick") ?? "";
                    e.OnChanged = (string)elem.Attribute("OnChanged") ?? "";
                    break;
                case CuiElementType.Input:
                    e.Label = (string)elem.Attribute("Label") ?? "";
                    e.Skin = (string)elem.Attribute("Skin") ?? e.Skin;
                    e.BoundsWidth = (double?)elem.Attribute("BoundsWidth") ?? e.BoundsWidth;
                    e.FontSize = (int?)elem.Attribute("FontSize") ?? e.FontSize;
                    e.MaxLen = (int?)elem.Attribute("MaxLen") ?? e.MaxLen;
                    e.Min = (double?)elem.Attribute("Min") ?? e.Min;
                    e.Max = (double?)elem.Attribute("Max") ?? e.Max;
                    e.Integer = (bool?)elem.Attribute("Integer") ?? e.Integer;
                    e.HexInteger = (bool?)elem.Attribute("HexInteger") ?? e.HexInteger;
                    e.Number = (bool?)elem.Attribute("Number") ?? e.Number;
                    e.MultiLine = (int?)elem.Attribute("MultiLine") ?? e.MultiLine;
                    e.LabelTop = (bool?)elem.Attribute("LabelTop") ?? e.LabelTop;
                    e.ReturnBlur = (bool?)elem.Attribute("ReturnBlur") ?? e.ReturnBlur;
                    e.Editable = (bool?)elem.Attribute("Editable") ?? e.Editable;
                    e.AllocEmpty = (bool?)elem.Attribute("AllocEmpty") ?? e.AllocEmpty;
                    e.ChangedDelayMaxT = (int?)elem.Attribute("ChangedDelayMaxT") ?? e.ChangedDelayMaxT;
                    e.OnChanged = (string)elem.Attribute("OnChanged") ?? "";
                    e.OnChangedDelay = (string)elem.Attribute("OnChangedDelay") ?? "";
                    break;
                case CuiElementType.NumCounter:
                    e.Skin = (string)elem.Attribute("Skin") ?? e.Skin;
                    e.Def = (double?)elem.Attribute("Def") ?? e.Def;
                    e.Locked = (bool?)elem.Attribute("Locked") ?? e.Locked;
                    e.MinVal = (int?)elem.Attribute("MinVal") ?? e.MinVal;
                    e.MaxVal = (int?)elem.Attribute("MaxVal") ?? e.MaxVal;
                    e.Digit = (int?)elem.Attribute("Digit") ?? e.Digit;
                    e.SlideCurDigitOnly = (bool?)elem.Attribute("SlideCurDigitOnly") ?? e.SlideCurDigitOnly;
                    e.NaviLoop = (int?)elem.Attribute("NaviLoop") ?? e.NaviLoop;
                    e.OnClick = (string)elem.Attribute("OnClick") ?? "";
                    break;
                case CuiElementType.ColorCell:
                    e.DefColor = (string)elem.Attribute("DefColor") ?? e.DefColor;
                    e.OpenPrompt = (bool?)elem.Attribute("OpenPrompt") ?? e.OpenPrompt;
                    e.UseText = (bool?)elem.Attribute("UseText") ?? e.UseText;
                    e.UseAlpha = (bool?)elem.Attribute("UseAlpha") ?? e.UseAlpha;
                    e.Skin = (string)elem.Attribute("Skin") ?? e.Skin;
                    e.SkinTitle = (string)elem.Attribute("SkinTitle") ?? "";
                    e.OnColorPromptDone = (string)elem.Attribute("OnColorChanged") ?? "";
                    break;
                case CuiElementType.Image:
                    e.ImageResource = (string)elem.Attribute("ImageResource") ?? "";
                    e.ImageSource = (string)elem.Attribute("ImageSource") ?? "";
                    e.Scale = (double?)elem.Attribute("Scale") ?? e.Scale;
                    e.StencilLessEqual = (bool?)elem.Attribute("StencilLessEqual") ?? e.StencilLessEqual;
                    e.UvX = (double?)elem.Attribute("UvX") ?? e.UvX;
                    e.UvY = (double?)elem.Attribute("UvY") ?? e.UvY;
                    e.UvW = (double?)elem.Attribute("UvW") ?? e.UvW;
                    e.UvH = (double?)elem.Attribute("UvH") ?? e.UvH;
                    break;
                case CuiElementType.Custom:
                    e.BackendType = (string)elem.Attribute("BackendType") ?? "";
                    break;
                case CuiElementType.SearchBar:
                    e.Label = (string)elem.Attribute("Hint") ?? "";
                    break;
                case CuiElementType.CanvasBegin:
                case CuiElementType.PanelBegin:
                    e.Scroll = (bool?)elem.Attribute("Scroll") ?? e.Scroll;
                    break;
            }

            if (type != CuiElementType.Window)
            {
                e.X = (double?)elem.Attribute("X") ?? 0;
                e.Y = (double?)elem.Attribute("Y") ?? 0;
                e.Anchor = Enum.TryParse<CuiAnchor>((string)elem.Attribute("Anchor"), out var anchor) ? anchor : CuiAnchor.TopLeft;
                e.NaviUp = ((string)elem.Attribute("NaviUp") ?? "").Trim();
                e.NaviDown = ((string)elem.Attribute("NaviDown") ?? "").Trim();
                e.NaviLeft = ((string)elem.Attribute("NaviLeft") ?? "").Trim();
                e.NaviRight = ((string)elem.Attribute("NaviRight") ?? "").Trim();
            }

            e.ReadBindings(elem);

            foreach (var childElem in elem.Elements())
            {
                // 不认识的元素（拼错、大小写不对）报错：悄悄跳过的话，存盘时它就没了。
                var child = FromXml(childElem, e)
                    ?? throw new System.IO.InvalidDataException($"Unknown element <{childElem.Name.LocalName}> (line {((System.Xml.IXmlLineInfo)childElem).LineNumber}).");
                e.Children.Add(child);
            }
            return e;
        }
    }
}
