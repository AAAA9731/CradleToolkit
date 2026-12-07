// DTO fields are filled one by one by CuiTreeWalker, without nullable annotations.
#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using CradleToolkit.Localization;

namespace CradleToolkit.Cui.Wire
{
    // Resolved parameters of a .cui element: CuiTreeWalker reads them from CuiElement, fills in defaults, and hands them to ICuiEmitter to generate code.
    // The enums here are also the types of CuiElement's public properties, so they are all public.

    /// <summary>Matches <c>nel.UiBoxDesignerFamily.MASKTYPE</c>.</summary>
    public enum CuiMaskType { NoMask, Box, Scroll }

    /// <summary>Matches <c>nel.UiBox.FRAMETYPE</c>; NoOverride means no change, keeping the default from creation.</summary>
    public enum CuiFrameType { None, Main, OneLine, Dark, DarkSimple, NoOverride }

    public enum CuiTextAlign { Left, Center, Right, Auto }

    public enum CuiLineAlign { Left, Center, Right }

    /// <summary>A resolved RGBA color.</summary>
    public readonly struct CuiColor
    {
        public readonly byte R, G, B, A;

        public CuiColor(byte r, byte g, byte b, byte a)
        {
            R = r; G = g; B = b; A = a;
        }

        /// <summary>Parses "RRGGBBAA" into a color; on a bad format falls back to fallbackHex (opaque black if that also fails).</summary>
        public static CuiColor Parse(string hex, string fallbackHex)
        {
            if (TryParse(hex, out CuiColor color) || TryParse(fallbackHex, out color))
            {
                return color;
            }

            return new CuiColor(0, 0, 0, 255);
        }

        /// <summary>Parses "RRGGBBAA" (not AARRGGBB as usual in WPF).</summary>
        public static bool TryParse(string hex, out CuiColor color)
        {
            color = default;
            if (string.IsNullOrWhiteSpace(hex))
            {
                return false;
            }

            string h = hex.Trim();
            if (h.Length != 8)
            {
                return false;
            }

            if (!TryParseByte(h, 0, out byte r) || !TryParseByte(h, 2, out byte g)
                || !TryParseByte(h, 4, out byte b) || !TryParseByte(h, 6, out byte a))
            {
                return false;
            }

            color = new CuiColor(r, g, b, a);
            return true;
        }

        static bool TryParseByte(string hex, int offset, out byte value) =>
            byte.TryParse(hex.Substring(offset, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    // Size fields are mostly double; generated code outputs them with the actual type of the nel field. Fields that are int in nel are already rounded here; see the field comments.

    /// <summary>
    /// A binding in a .cui file: which part of the control (<see cref="Target"/>) connects to which data property (<see cref="Path"/>).
    /// Written in XML as <c>Target="{Binding Path, Mode=OneWay, Source=ViewModel}"</c>; the last two parts are optional.
    /// </summary>
    public sealed class CuiBindingSpec
    {
        static readonly Regex Markup = new Regex(@"^\s*\{\s*Binding(?:\s+(?<body>[^{}]*))?\s*\}\s*$", RegexOptions.CultureInvariant);
        static readonly Regex PathPattern = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$", RegexOptions.CultureInvariant);

        /// <summary>Which part of the control: Text, Checked, Enabled, Visible, Value, Selected, Command, CommandParameter, Items.</summary>
        public string Target;

        /// <summary>Property path, separated by dots; an empty string means the data itself (in a list, the row's data item).</summary>
        public string Path;

        /// <summary>Mode=OneWay: data to control only, no write-back.</summary>
        public bool OneWay;

        /// <summary>Source=ViewModel: taken from the UI's view model, also inside list rows; by default taken from the current data (the data item in a list row).</summary>
        public bool FromViewModel;

        /// <summary>Whether the value has the <c>{Binding ...}</c> form.</summary>
        public static bool IsMarkup(string value) => value != null && Markup.IsMatch(value);

        /// <summary>Parses <c>{Binding ...}</c>; returns null on a bad format, with the reason in <paramref name="error"/>.</summary>
        public static CuiBindingSpec Parse(string target, string markup, out string error)
        {
            error = null;
            Match match = Markup.Match(markup ?? "");
            if (!match.Success)
            {
                error = string.Format(Strings.Cui_IsNotABindingExpression, target, markup);
                return null;
            }

            var spec = new CuiBindingSpec { Target = target, Path = "" };
            string body = match.Groups["body"].Value;
            string[] parts = body.Length == 0 ? new string[0] : body.Split(',');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                int eq = part.IndexOf('=');
                if (eq < 0)
                {
                    if (i != 0)
                    {
                        error = string.Format(Strings.Cui_ThePathMustComeFirstIn, target, markup);
                        return null;
                    }

                    spec.Path = part == "." ? "" : part;
                    continue;
                }

                string key = part.Substring(0, eq).Trim();
                string value = part.Substring(eq + 1).Trim();
                if (string.Equals(key, "Path", StringComparison.Ordinal))
                {
                    spec.Path = value == "." ? "" : value;
                }
                else if (string.Equals(key, "Mode", StringComparison.Ordinal) && (value == "OneWay" || value == "TwoWay"))
                {
                    spec.OneWay = value == "OneWay";
                }
                else if (string.Equals(key, "Source", StringComparison.Ordinal) && (value == "ViewModel" || value == "Item"))
                {
                    spec.FromViewModel = value == "ViewModel";
                }
                else
                {
                    error = string.Format(Strings.Cui_UnknownOptionInSupportedModeOneWay, target, part, markup);
                    return null;
                }
            }

            if (spec.Path.Length != 0 && !PathPattern.IsMatch(spec.Path))
            {
                error = string.Format(Strings.Cui_IsNotAPropertyPathNames, target, spec.Path);
                return null;
            }

            return spec;
        }
    }

    /// <summary>Common part of element parameters: binding and the field generated into the code-behind.</summary>
    public abstract class CuiElementParams
    {
        /// <summary>This element's binding; null when there is none.</summary>
        public List<CuiBindingSpec> Bindings;

        /// <summary>Generated as a property the code-behind can use directly, named after the element's Name; null means not generated.</summary>
        public string Field;

        /// <summary>Number of an element in a canvas that takes part in arrow-key navigation (navigation statements use it to find the element's handle); null when it does not take part.</summary>
        public string NavId;
    }

    /// <summary>Which corner or edge a control in a canvas aligns to (same as the runtime CradleLoader.UI.CuiAnchor): X and Y are the distance from this anchor, measured inward for right and bottom anchors.</summary>
    public enum CuiAnchor
    {
        TopLeft,
        Top,
        TopRight,
        Left,
        Center,
        Right,
        BottomLeft,
        Bottom,
        BottomRight,
    }

    /// <summary>Window layout: flow (the game's left-to-right, row-by-row layout) or positioned (the whole window is a canvas, and elements are placed by X, Y and Anchor).</summary>
    public enum CuiWindowLayout
    {
        Flow,
        Canvas,
    }

    /// <summary>Canvas (CanvasBegin) or flow panel (PanelBegin).</summary>
    public sealed class CuiRegionParams : CuiElementParams
    {
        public string Name;
        public double Width;
        public double Height;
        public bool Scroll;
    }

    /// <summary>Navigation statement: Set is one-way (automatic navigation), Link is two-way (manual link), Block means no navigation. From and To are element NavIds.</summary>
    public sealed class CuiNavStatement
    {
        public CuiNavKind Kind;
        public string From;
        public string Direction;
        public string To;
    }

    public enum CuiNavKind
    {
        Set,
        Link,
        Block,
    }

    /// <summary>SearchBar: a one-line search bar.</summary>
    public sealed class CuiSearchBarParams : CuiElementParams
    {
        public string Name;

        /// <summary>Initial content of the description text on the right; empty means the default hint.</summary>
        public string Hint;

        /// <summary>Input box width; at 0 or below it fills the width between the label and the description.</summary>
        public double Width;
    }

    /// <summary>Start of a list area: the elements in the list area are built once for each entry in <see cref="Items"/>.</summary>
    public sealed class CuiListParams
    {
        public CuiBindingSpec Items;
    }

    public sealed class CuiTextParams : CuiElementParams
    {
        public double Radius;
        public double MarginX;
        public bool FullWidth;
        public string Name;
        public string Text;
        public CuiTextAlign Align;
        public double Width;
        public double Height;
        public bool Html;
        public double Size;
        public double LineSpacing;
        public double LetterSpacing;
        public CuiColor TextColor;
        public CuiColor BackgroundColor;
        public CuiColor BorderColor;
    }

    public sealed class CuiButtonParams : CuiElementParams
    {
        public string Name;
        public string Title;
        public string Skin;
        public double Width;
        public double Height;
        public string OnClick;

        /// <summary>Width fills the rest of this row (w = designer.use_w); Width has no effect.</summary>
        public bool FullWidth;
    }

    public sealed class CuiSeparatorParams
    {
        /// <summary>A vertical line uses the element's Height; a horizontal line is fixed at 0 (takes a whole row, width set by the remaining space).</summary>
        public double Width;
        public bool Vertical;
        public double LineHeight;
        public double MarginBefore;
        public double MarginAfter;
        public double DashedLength;
        public double DrawWidthRate;
        public CuiColor Color;
    }

    public sealed class CuiButtonMultiParams : CuiElementParams
    {
        public string Name;
        public string[] Titles;
        public string Skin;
        public double Width;
        public double Height;
        public int Columns;
        public double MarginW;
        public double MarginH;
        public int NaviLoop;
        public int DefMask;
        public int LockedMask;
        public string OnClick;
    }

    public sealed class CuiChecksParams : CuiElementParams
    {
        public string Name;
        public string[] Keys;
        public string[] Descs;
        public string Skin;
        public double Width;
        public double Height;
        public double Scale;
        public int Columns;
        /// <summary>Already rounded (Checks margin_w/h are int fields).</summary>
        public int MarginW;
        public int MarginH;
        public int NaviLoop;
        public int DefMask;
        public string OnClick;
    }

    public sealed class CuiRadioParams : CuiElementParams
    {
        public string Name;
        public string[] Keys;
        public string[] Descs;
        public string Skin;
        public double Width;
        public double Height;
        public int Columns;
        public double Scale;
        /// <summary>Already rounded (Radio margin_w/h are int fields).</summary>
        public int MarginW;
        public int MarginH;
        /// <summary>Already rounded (Radio.def is an index).</summary>
        public int Def;
        public bool ValueReturnName;
        public bool AllFunctionSame;
        public int NaviLoop;
        public bool RowMode;
        public string OnClick;
        public string OnChanged;
    }

    public sealed class CuiSliderParams : CuiElementParams
    {
        public string Name;
        public string Title;
        public string Skin;
        public string SkinTitle;
        public double Min;
        public double Max;
        public double Step;
        public double Width;
        public double Height;
        /// <summary>Slider.def is a number and is not rounded.</summary>
        public double Def;
        public bool SubmitHolding;
        public int CheckboxMode;
        public string[] DescKeys;
        public double SetterWidth;
        public string OnClick;
        public string OnChanged;
    }

    public sealed class CuiInputParams : CuiElementParams
    {
        public string Name;
        /// <summary>Default text of the input box (the element's Text, not Def).</summary>
        public string Def;
        public string Label;
        public string Skin;
        public double Width;
        public double BoundsWidth;
        public int FontSize;
        public double Height;
        public int MaxLen;
        /// <summary>Input.min/max are double fields (no f suffix).</summary>
        public double Min;
        public double Max;
        public bool Integer;
        public bool HexInteger;
        public bool Number;
        public int MultiLine;
        public bool LabelTop;
        public bool ReturnBlur;
        public bool Editable;
        public bool AllocEmpty;
        public int ChangedDelayMaxT;
        public string OnChanged;
        public string OnChangedDelay;
    }

    public sealed class CuiNumCounterParams : CuiElementParams
    {
        public string Name;
        /// <summary>Already rounded (NumCounter.def is an integer).</summary>
        public int Def;
        public bool Locked;
        public string Skin;
        public double Width;
        public double Height;
        public int NaviLoop;
        public int MinVal;
        public int MaxVal;
        public int Digit;
        public bool SlideCurDigitOnly;
        public string OnClick;
    }

    public sealed class CuiColorCellParams : CuiElementParams
    {
        public string Name;
        public CuiColor DefColor;
        public bool OpenPrompt;
        public bool UseText;
        public bool UseAlpha;
        public string Title;
        public string Skin;
        public string SkinTitle;
        public double Width;
        public double Height;
        public string OnColorPromptDone;
    }

    public sealed class CuiImageParams : CuiElementParams
    {
        public string Name;
        public double Width;
        public double Height;
        public double Scale;
        public bool StencilLessEqual;
        public double UvX;
        public double UvY;
        public double UvW;
        public double UvH;

        /// <summary>CradleLoader.Res relative mount path; empty means this path is not used. See <see cref="ImageResource"/>.</summary>
        public string ImageSource;

        /// <summary><c>[CLResource]</c> static field reference (such as <c>MyMod.Res.testImage</c>); when not empty it takes priority over <see cref="ImageSource"/>. When both are empty, no image is set.</summary>
        public string ImageResource;
    }

    /// <summary>
    /// Custom control (Custom): the placeholder size uses Width/Height (like Image), and drawing is handed to the class named by <see cref="BackendType"/>.
    /// Generated code calls <c>new</c> on this type directly, so it must implement <c>CradleLoader.UI.ICuiCustomControl</c>, have a public parameterless constructor, and cannot be empty.
    /// </summary>
    public sealed class CuiCustomParams : CuiElementParams
    {
        public string Name;
        public double Width;
        public double Height;

        /// <summary>Full name of the backend type that implements <c>CradleLoader.UI.ICuiCustomControl</c> (such as <c>MyMod.Controls.MyGraphControl</c>).</summary>
        public string BackendType;
    }
}
