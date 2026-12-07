using CradleToolkit.Cui.Wire;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Xml.Linq;
using CradleToolkit.Localization;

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

        /// <summary>Start of a list area: elements between it and <see cref="ListEnd"/> are built once for each entry of the collection bound to Items.</summary>
        ListBegin,

        /// <summary>End of a list area.</summary>
        ListEnd,

        /// <summary>A one-line search bar (runtime CradleLoader.UI.CuiSearchBar): label, input box and description text on the right.</summary>
        SearchBar,

        /// <summary>Start of a canvas: elements between it and <see cref="CanvasEnd"/> are placed by X, Y and Anchor (runtime CradleLoader.UI.CuiCanvas).</summary>
        CanvasBegin,

        /// <summary>End of a canvas.</summary>
        CanvasEnd,

        /// <summary>Start of a flow panel: an area placed in a canvas by X and Y, laid out in rows inside like the game does (list areas go in here).</summary>
        PanelBegin,

        /// <summary>End of a flow panel.</summary>
        PanelEnd
    }





    /// <summary>
    /// A callback on an element (OnClick, OnChanged...), for the callback page of the property panel: reads and writes the method name of the matching field, refreshed by the element's PropertyChanged.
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
    /// One entry on the Bindings page of the property panel: which part of the element (<see cref="Target"/>) binds to which data property.
    /// <see cref="Expression"/> is the part after Binding inside the braces of <c>{Binding ...}</c>; empty means not bound.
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

        // Window: matches UiBoxDesignerFamily.Create(...) plus panel-level settings of UiBoxDesigner.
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

        // Window: type of the bound data source (full name of the view model class); empty means this UI uses no binding.
        [ObservableProperty]
        private string _viewModel = "";

        // Window: scroll when content overflows the window (UiBoxDesigner.use_scroll). CanvasBegin and PanelBegin use it too: scroll when content overflows the area.
        [ObservableProperty]
        private bool _scroll;

        // Elements in a canvas: distance from the anchor (pixels, measured inward for right and bottom anchors) and the anchor. No effect outside a canvas.
        [ObservableProperty]
        private double _x;

        [ObservableProperty]
        private double _y;

        [ObservableProperty]
        private CuiAnchor _anchor = CuiAnchor.TopLeft;

        // Elements in a canvas: manual arrow-key navigation, the name of another element in the same canvas (two-way); "None" means no navigation in this direction; empty means automatic.
        [ObservableProperty]
        private string _naviUp = "";

        [ObservableProperty]
        private string _naviDown = "";

        [ObservableProperty]
        private string _naviLeft = "";

        [ObservableProperty]
        private string _naviRight = "";

        // ListBegin: how many entries the editor preview draws for the list area (the first is the editable element, the rest are faded samples). At runtime the real collection count is used; this does not affect generated code.
        [ObservableProperty]
        private int _designCount = 3;

        // Window: layout. With Canvas the whole window is positioned (runtime CuiCanvas.BeginWindow), and elements placed directly in the window all use X, Y and Anchor.
        [ObservableProperty]
        private CuiWindowLayout _layout = CuiWindowLayout.Flow;

        // Window: the generated class is internal (check it when the view model is internal, otherwise the ViewModel property's accessibility does not match).
        [ObservableProperty]
        private bool _internal;

        // Window: auto-register by name at startup ([CUIAutoRegistration]); can be turned off for UIs managed by your own new CUIRuntime.
        [ObservableProperty]
        private bool _autoRegister = true;

        // Text: matches DsnDataP (P/addP).
        [ObservableProperty]
        private CuiTextAlign _align = CuiTextAlign.Left;

        [ObservableProperty]
        private bool _html;

        [ObservableProperty]
        private string _color = ""; // TxCol (text color) / Col (separator color), hex RRGGBBAA, with different defaults by ElementType

        [ObservableProperty]
        private string _backgroundColor = ""; // DsnDataP.Col (Text background color)

        [ObservableProperty]
        private string _borderColor = ""; // DsnDataP.TxBorderCol (Text outline color)

        [ObservableProperty]
        private double _size; // DsnDataP.size (font size, 0 = auto)

        [ObservableProperty]
        private double _lineSpacing = -1; // DsnDataP.lineSpacing (-1 = no override)

        [ObservableProperty]
        private double _letterSpacing = -1; // DsnDataP.letterSpacing (-1 = no override)

        [ObservableProperty]
        private double _radius; // DsnDataP.radius: background corner radius (used by section title and description background bars)

        [ObservableProperty]
        private double _marginX = 5; // DsnDataP.text_margin_x: distance of the text from the left and right edges, game default 5

        [ObservableProperty]
        private bool _fullWidth; // width fills the rest of this row (swidth = designer.use_w); Width has no effect

        // Shared by Button / ButtonMulti / Checks / Radio / Slider / Input / NumCounter / ColorCell: skin name.
        [ObservableProperty]
        private string _skin = "";

        [ObservableProperty]
        private string _skinTitle = ""; // Slider.skin_title / ColorCell.skin_title

        // Separator: matches DsnDataHr (addHr).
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

        // Callbacks: not generated when the method name is empty; methods missing from .cui.cs get stubs on save.
        [ObservableProperty]
        private string _onClick = ""; // FnBtnBindings: bool (aBtn)

        [ObservableProperty]
        private string _onChanged = ""; // Radio.fnChanged / Slider.fnChanged / Input.fnChanged; signature differs by type

        [ObservableProperty]
        private string _onChangedDelay = ""; // Input.fnChangedDelay

        // Cannot be named OnColorChanged: it would clash with the OnColorChanged that CommunityToolkit.Mvvm generates for the Color property (CS0102).
        [ObservableProperty]
        private string _onColorPromptDone = ""; // ColorCell.fnPromptDone

        [ObservableProperty]
        private string _onBuildCompleted = ""; // Window: called after BuildUI places all elements and connects bindings; signature void Method(UiBoxDesigner designer)

        // ButtonMulti: matches DsnDataButtonMulti (addButtonMultiT).
        [ObservableProperty]
        private string _titles = ""; // ';'-separated

        [ObservableProperty]
        private int _defMask; // ButtonMulti.def / Checks.def bit mask

        [ObservableProperty]
        private int _lockedMask; // ButtonMulti.locked bit mask

        // Checks / Radio: matches DsnDataChecks / DsnDataRadio (addChecksT / addRadioT).
        [ObservableProperty]
        private string _keys = ""; // ';'-separated

        [ObservableProperty]
        private string _descs = ""; // ';'-separated, optional

        [ObservableProperty]
        private double _scale = 1; // Checks.scale / Radio.scale / Image.scale

        [ObservableProperty]
        private int _columns; // ButtonMulti.clms / Checks.clms / Radio.clms

        [ObservableProperty]
        private double _marginW = 30; // margin_w of ButtonMulti/Checks/Radio

        [ObservableProperty]
        private double _marginH = 18; // margin_h of ButtonMulti/Checks/Radio

        [ObservableProperty]
        private int _naviLoop; // navi_loop of ButtonMulti/Checks/Radio/NumCounter

        // Radio only.
        [ObservableProperty]
        private double _def; // Radio.def (index) / Slider.def (number) / NumCounter.def (integer), converted by type

        [ObservableProperty]
        private bool _valueReturnName;

        [ObservableProperty]
        private bool _allFunctionSame;

        [ObservableProperty]
        private bool _rowMode; // when true, chains .RowMode(skin)

        // Slider: matches DsnDataSlider (UiBoxDesigner.addSliderCT).
        [ObservableProperty]
        private double _min; // Slider.mn / Input.min, converted by type

        [ObservableProperty]
        private double _max = 1; // Slider.mx / Input.max, converted by type (Input has its own default, see the constructor)

        [ObservableProperty]
        private double _step = 1; // Slider.valintv

        [ObservableProperty]
        private bool _submitHolding;

        [ObservableProperty]
        private int _checkboxMode; // 0/1/2

        [ObservableProperty]
        private string _descKeys = ""; // Slider.Adesc_keys, ';'-separated

        [ObservableProperty]
        private double _setterWidth = 114; // passed only to addSliderCT

        // Input: matches DsnDataInput (addInput).
        [ObservableProperty]
        private string _label = "";

        [ObservableProperty]
        private double _boundsWidth;

        [ObservableProperty]
        private int _fontSize; // Input.size (0 = use Designer.default_input_size)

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

        // NumCounter: matches DsnDataNumCounter (addNumCounterT).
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

        // ColorCell: matches DsnDataColorCell (addColorCell).
        [ObservableProperty]
        private string _defColor = "FFFFFFFF";

        [ObservableProperty]
        private bool _openPrompt = true;

        [ObservableProperty]
        private bool _useText = true;

        [ObservableProperty]
        private bool _useAlpha = true;

        // Image: matches DsnDataImg (addImg). Only CradleLoader.Res images (MI) are supported, not PXLS character frames (PF). Two forms; ImageResource wins:
        //   ImageResource: field reference picked in the property panel (such as MyMod.Res.testImage), pointing to a static MImage field with [CLResource],
        //     already filled by AutoBindScanner at startup. The editor follows it to the image file to draw the preview (see CradleResourceCatalog).
        //   ImageSource: relative mount path, fetched at runtime with CLAPI.Res.For(current assembly name).Own.Image(...); the mod must have called Mount/MountDefault on that folder
        //     (auto-binding uses per-class mount tables). Not shown in the property panel; hand-written only.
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

        // Custom: runtime CradleLoader.UI.CuiCustomControl (a placeholder DsnDataImg whose content ICuiCustomControl draws with CradleLoader.Drawing).
        // Fill in the full name of the implementing class; empty is a generation error.
        [ObservableProperty]
        private string _backendType = "";

        public static bool IsMarker(CuiElementType type) =>
            type == CuiElementType.LineStyle || type == CuiElementType.DefaultLineStyle;

        public static bool IsListMarker(CuiElementType type) =>
            type == CuiElementType.ListBegin || type == CuiElementType.ListEnd;

        /// <summary>Manual navigation for a direction (Up, Down, Left, Right): target element name, "None", or empty (automatic).</summary>
        public string GetNavigation(string direction) => direction switch
        {
            "Up" => NaviUp,
            "Down" => NaviDown,
            "Left" => NaviLeft,
            "Right" => NaviRight,
            _ => throw new ArgumentOutOfRangeException(nameof(direction)),
        };

        /// <summary>Changes the manual navigation for a direction (no other checks; the linking rules are in CuiVisualEditorViewModel.SetNavigation).</summary>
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

        /// <summary>Start of a canvas or flow panel.</summary>
        public static bool IsRegionBegin(CuiElementType type) =>
            type == CuiElementType.CanvasBegin || type == CuiElementType.PanelBegin;

        /// <summary>End of a canvas or flow panel.</summary>
        public static bool IsRegionEnd(CuiElementType type) =>
            type == CuiElementType.CanvasEnd || type == CuiElementType.PanelEnd;

        /// <summary>End type paired with <paramref name="begin"/> (list, canvas, panel).</summary>
        public static CuiElementType EndOf(CuiElementType begin) => begin switch
        {
            CuiElementType.ListBegin => CuiElementType.ListEnd,
            CuiElementType.CanvasBegin => CuiElementType.CanvasEnd,
            CuiElementType.PanelBegin => CuiElementType.PanelEnd,
            _ => throw new ArgumentOutOfRangeException(nameof(begin)),
        };

        /// <summary>Bindable parts per element type (XML attribute name, description shown in the panel). Matches the range for which CuiTreeWalker/CSharpTextEmitter generate binding code.</summary>
        public static IReadOnlyList<(string Target, string Label)> BindingTargetsOf(CuiElementType type) => type switch
        {
            CuiElementType.Text => new[] { ("Text", Strings.Cui_Text), ("Visible", Strings.Cui_Visible) },
            CuiElementType.Button => new[]
            {
                ("Text", Strings.Cui_Title), ("Checked", Strings.Cui_CheckedTwoWay), ("Enabled", Strings.Cui_Enabled),
                ("Command", Strings.Cui_CommandClick), ("CommandParameter", Strings.Cui_CommandParameter),
                ("Description", Strings.Cui_DescriptionShownBesideTheWindowOn),
                ("DescriptionColor", Strings.Cui_DescriptionTextColorRRGGBBAAOrA), ("Visible", Strings.Cui_Visible),
            },
            CuiElementType.SearchBar => new[] { ("Text", Strings.Cui_QueryTwoWay), ("Status", Strings.Cui_StatusTextRightSide), ("Visible", Strings.Cui_Visible) },
            CuiElementType.Slider => new[] { ("Value", Strings.Cui_ValueTwoWay), ("Text", Strings.Cui_Title), ("Enabled", Strings.Cui_Enabled), ("Visible", Strings.Cui_Visible) },
            CuiElementType.Input => new[] { ("Text", Strings.Cui_TextTwoWay), ("Enabled", Strings.Cui_Enabled), ("Visible", Strings.Cui_Visible) },
            CuiElementType.Radio => new[] { ("Selected", Strings.Cui_SelectedIndexTwoWay) },
            CuiElementType.Image => new[] { ("Visible", Strings.Cui_Visible) },
            CuiElementType.Custom => new[] { ("Visible", Strings.Cui_Visible) },
            CuiElementType.ListBegin => new[] { ("Items", Strings.Cui_ItemsOneCopyOfTheList) },
            CuiElementType.CanvasBegin => new[] { ("Visible", Strings.Cui_VisibleTheWholeCanvas) },
            CuiElementType.PanelBegin => new[] { ("Visible", Strings.Cui_VisibleTheWholePanel) },
            _ => Array.Empty<(string, string)>(),
        };

        private readonly Dictionary<string, string> _bindings = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Bindings: XML attribute name (Text, Checked, Visible...) → the <c>{Binding ...}</c> as written.</summary>
        public IReadOnlyDictionary<string, string> Bindings => _bindings;

        /// <summary>Entries on the Bindings page of the property panel; empty when this type cannot bind.</summary>
        public IReadOnlyList<CuiBindingSlot> BindingSlots { get; }

        internal string GetBindingBody(string target)
        {
            if (!_bindings.TryGetValue(target, out string markup))
                return "";
            string body = markup.Trim();
            body = body.Substring(1, body.Length - 2).Trim(); // strip the braces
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

        /// <summary>Text shown in the preview: when Text is bound, shows the bound path.</summary>
        public string PreviewText => _bindings.ContainsKey("Text") ? "{" + GetBindingBody("Text") + "}" : Text;

        /// <summary>Set on the window: replaces &amp;&amp;key with the text shown in the preview (the editor sets it from the project's .clang files). Not saved; when null, shown as is.</summary>
        public Func<string, string>? Localize { get; set; }

        /// <summary>How <paramref name="raw"/> shows in the preview: replaced via the containing window's <see cref="Localize"/>, or as is when there is none.</summary>
        public string Localized(string raw)
        {
            CuiElement root = this;
            while (root.Parent != null)
                root = root.Parent;
            return root.Localize != null && raw != null ? root.Localize(raw) : raw;
        }

        public CuiElementType ElementType { get; }
        public ObservableCollection<CuiElement> Children { get; } = new ObservableCollection<CuiElement>();

        // Which callbacks this element has. The callback kind strings match CradleCuiGenerator.GetHandlerSignature and CollectRequiredHandlers; change them together.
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
                // Row style markers take no space and need no name.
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
                    Add("OnBuildCompleted", Strings.Cui_OnBuildCompletedBuildFinished, nameof(OnBuildCompleted),
                        e => e.OnBuildCompleted, (e, v) => e.OnBuildCompleted = v);
                    break;

                case CuiElementType.Button:
                case CuiElementType.ButtonMulti:
                case CuiElementType.Checks:
                case CuiElementType.NumCounter:
                    Add("OnClick", Strings.Cui_OnClickClick, nameof(OnClick), e => e.OnClick, (e, v) => e.OnClick = v);
                    break;

                case CuiElementType.Radio:
                case CuiElementType.Slider:
                    Add("OnClick", Strings.Cui_OnClickClick, nameof(OnClick), e => e.OnClick, (e, v) => e.OnClick = v);
                    Add("OnChanged", Strings.Cui_OnChangedChanged, nameof(OnChanged), e => e.OnChanged, (e, v) => e.OnChanged = v);
                    break;

                case CuiElementType.Input:
                    Add("OnChanged", Strings.Cui_OnChangedContentChanged, nameof(OnChanged), e => e.OnChanged, (e, v) => e.OnChanged = v);
                    Add("OnChangedDelay", Strings.Cui_OnChangedDelayDelayedChange, nameof(OnChangedDelay), e => e.OnChangedDelay, (e, v) => e.OnChangedDelay = v);
                    break;

                case CuiElementType.ColorCell:
                    Add("OnColorChanged", Strings.Cui_OnColorChangedColorChanged, nameof(OnColorPromptDone), e => e.OnColorPromptDone, (e, v) => e.OnColorPromptDone = v);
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

            // The Window's Name is not written: generation uses the .cui file name (see CradleCuiGenerator.GenerateCSharp).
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
                    // The "length" of a vertical line is bound to Height in the property panel; if not written out, it reverts to the default 16 after saving.
                    if (Vertical) elem.SetAttributeValue("Height", Height);
                    if (MarginBefore != 18) elem.SetAttributeValue("MarginBefore", MarginBefore);
                    if (MarginAfter != 26) elem.SetAttributeValue("MarginAfter", MarginAfter);
                    if (LineHeight != 1) elem.SetAttributeValue("LineHeight", LineHeight);
                    if (!string.IsNullOrEmpty(Color) && Color != "000000BE") elem.SetAttributeValue("Color", Color);
                    if (DashedLength != 0) elem.SetAttributeValue("DashedLength", DashedLength);
                    if (DrawWidthRate != 0.75) elem.SetAttributeValue("DrawWidthRate", DrawWidthRate);
                    break;
                // Skin and Keys, which are non-empty by default after construction, are written out even when cleared (as ""), otherwise they read back as the default.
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

            // Canvas position and manual navigation; elements outside a canvas have default values here, which are not saved.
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

        // Bindings are written on the attribute of the same name; when Text is bound, it overrides the literal text written above.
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

            // Trim spaces around names: generated properties, navigation links by name and duplicate checks all use the trimmed name.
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
                    // Ratio in old files is not read: the game only uses DrawWidthRate (how long to draw); Ratio never had an effect.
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
                // Unknown elements (misspelled, wrong case) are errors: if skipped silently, they would be lost on save.
                var child = FromXml(childElem, e)
                    ?? throw new System.IO.InvalidDataException(string.Format(Strings.Cui_UnknownElementLine, childElem.Name.LocalName, ((System.Xml.IXmlLineInfo)childElem).LineNumber));
                e.Children.Add(child);
            }
            return e;
        }
    }
}
