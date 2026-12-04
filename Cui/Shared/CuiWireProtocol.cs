// DTO 字段由 CuiTreeWalker 逐个填充，不做 nullable 标注。
#nullable disable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace CradleToolkit.Cui.Wire
{
    // .cui 元素的已解析参数：CuiTreeWalker 从 CuiElement 读出、补好默认值，交给 ICuiEmitter 生成代码。
    // 这里的枚举也是 CuiElement 公开属性的类型，所以都是 public。

    /// <summary>对应 <c>nel.UiBoxDesignerFamily.MASKTYPE</c>。</summary>
    public enum CuiMaskType { NoMask, Box, Scroll }

    /// <summary>对应 <c>nel.UiBox.FRAMETYPE</c>；NoOverride 表示不改动，用建好时的默认值。</summary>
    public enum CuiFrameType { None, Main, OneLine, Dark, DarkSimple, NoOverride }

    public enum CuiTextAlign { Left, Center, Right, Auto }

    public enum CuiLineAlign { Left, Center, Right }

    /// <summary>解析后的 RGBA 颜色。</summary>
    public readonly struct CuiColor
    {
        public readonly byte R, G, B, A;

        public CuiColor(byte r, byte g, byte b, byte a)
        {
            R = r; G = g; B = b; A = a;
        }

        /// <summary>把 "RRGGBBAA" 解析成颜色；格式不对时回退到 fallbackHex（同样失败则纯黑不透明）。</summary>
        public static CuiColor Parse(string hex, string fallbackHex)
        {
            if (TryParse(hex, out CuiColor color) || TryParse(fallbackHex, out color))
            {
                return color;
            }

            return new CuiColor(0, 0, 0, 255);
        }

        /// <summary>解析 "RRGGBBAA"（不是 WPF 惯用的 AARRGGBB）。</summary>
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

    // 尺寸类字段多用 double，生成代码时按 nel 字段的实际类型输出；nel 里是 int 的字段在这里已取整，见字段注释。

    /// <summary>
    /// .cui 里的一个绑定：控件的哪一项（<see cref="Target"/>）接到数据的哪个属性（<see cref="Path"/>）。
    /// XML 里写成 <c>Target="{Binding Path, Mode=OneWay, Source=ViewModel}"</c>，后两项可省略。
    /// </summary>
    public sealed class CuiBindingSpec
    {
        static readonly Regex Markup = new Regex(@"^\s*\{\s*Binding(?:\s+(?<body>[^{}]*))?\s*\}\s*$", RegexOptions.CultureInvariant);
        static readonly Regex PathPattern = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*(\.[A-Za-z_][A-Za-z0-9_]*)*$", RegexOptions.CultureInvariant);

        /// <summary>控件的哪一项：Text、Checked、Enabled、Visible、Value、Selected、Command、CommandParameter、Items。</summary>
        public string Target;

        /// <summary>属性路径，点号分隔；空串表示数据本身（列表里就是这一行的数据项）。</summary>
        public string Path;

        /// <summary>Mode=OneWay：只从数据到控件，不写回。</summary>
        public bool OneWay;

        /// <summary>Source=ViewModel：从界面的视图模型取，列表行里也一样；默认从当前数据取（列表行里是数据项）。</summary>
        public bool FromViewModel;

        /// <summary>是不是 <c>{Binding ...}</c> 形式的值。</summary>
        public static bool IsMarkup(string value) => value != null && Markup.IsMatch(value);

        /// <summary>解析 <c>{Binding ...}</c>；格式不对时返回 null，<paramref name="error"/> 是原因。</summary>
        public static CuiBindingSpec Parse(string target, string markup, out string error)
        {
            error = null;
            Match match = Markup.Match(markup ?? "");
            if (!match.Success)
            {
                error = $"{target}=\"{markup}\" is not a {{Binding ...}} expression.";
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
                        error = $"{target}: the path must come first in \"{markup}\".";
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
                    error = $"{target}: unknown option \"{part}\" in \"{markup}\" (supported: Mode=OneWay|TwoWay, Source=ViewModel|Item).";
                    return null;
                }
            }

            if (spec.Path.Length != 0 && !PathPattern.IsMatch(spec.Path))
            {
                error = $"{target}: \"{spec.Path}\" is not a property path (names separated by dots).";
                return null;
            }

            return spec;
        }
    }

    /// <summary>元素参数的公共部分：绑定和生成到 code-behind 的字段。</summary>
    public abstract class CuiElementParams
    {
        /// <summary>这个元素的绑定；没有时为 null。</summary>
        public List<CuiBindingSpec> Bindings;

        /// <summary>生成成 code-behind 能直接用的属性，名字是元素的 Name；null 表示不生成。</summary>
        public string Field;

        /// <summary>画布里参与方向键导航的元素的编号（导航语句用它找这个元素的句柄）；不参与时为 null。</summary>
        public string NavId;
    }

    /// <summary>画布里控件按哪个角或边对齐（同运行时 CradleLoader.UI.CuiAnchor）：X、Y 是离这个锚点的距离，右、下锚点时往里算。</summary>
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

    /// <summary>窗口的布局方式：流式（原版从左往右、一行一行排）或按位置（整个窗口是一块画布，元素按 X、Y、Anchor 放）。</summary>
    public enum CuiWindowLayout
    {
        Flow,
        Canvas,
    }

    /// <summary>画布（CanvasBegin）或流式面板（PanelBegin）。</summary>
    public sealed class CuiRegionParams : CuiElementParams
    {
        public string Name;
        public double Width;
        public double Height;
        public bool Scroll;
    }

    /// <summary>导航语句：Set 单向（自动导航），Link 双向（手动连线），Block 不导航。From、To 是元素的 NavId。</summary>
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

    /// <summary>SearchBar：一行搜索栏。</summary>
    public sealed class CuiSearchBarParams : CuiElementParams
    {
        public string Name;

        /// <summary>右边说明文字的初始内容；空表示用默认提示。</summary>
        public string Hint;

        /// <summary>输入框宽度；不大于 0 时占满标签和说明之间的宽度。</summary>
        public double Width;
    }

    /// <summary>列表区的开头：<see cref="Items"/> 里每一项把列表区里的元素建一遍。</summary>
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

        /// <summary>宽度占满这一行剩下的宽度（w = designer.use_w），Width 不起作用。</summary>
        public bool FullWidth;
    }

    public sealed class CuiSeparatorParams
    {
        /// <summary>竖线取元素 Height；横线固定为 0（独占一整行，宽度由剩余可用空间决定）。</summary>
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
        /// <summary>已取整（Checks 的 margin_w/h 是 int 字段）。</summary>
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
        /// <summary>已取整（Radio 的 margin_w/h 是 int 字段）。</summary>
        public int MarginW;
        public int MarginH;
        /// <summary>已取整（Radio.def 是索引）。</summary>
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
        /// <summary>Slider.def 是数值，不取整。</summary>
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
        /// <summary>输入框默认文本（对应元素的 Text，不是 Def）。</summary>
        public string Def;
        public string Label;
        public string Skin;
        public double Width;
        public double BoundsWidth;
        public int FontSize;
        public double Height;
        public int MaxLen;
        /// <summary>Input.min/max 是 double 字段（不带 f 后缀）。</summary>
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
        /// <summary>已取整（NumCounter.def 是整数）。</summary>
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

        /// <summary>CradleLoader.Res 挂载相对路径；空表示不走这条路径。见 <see cref="ImageResource"/>。</summary>
        public string ImageSource;

        /// <summary><c>[CLResource]</c> static 字段引用（如 <c>MyMod.Res.testImage</c>），非空时优先于 <see cref="ImageSource"/>。两者皆空则不设置图片。</summary>
        public string ImageResource;
    }

    /// <summary>
    /// 自定义控件（Custom）：占位尺寸走 Width/Height（同 Image），绘制交给 <see cref="BackendType"/> 指名的类。
    /// 生成代码直接 <c>new</c> 这个类型，所以它必须实现 <c>CradleLoader.UI.ICuiCustomControl</c>、有公共无参构造函数，不能留空。
    /// </summary>
    public sealed class CuiCustomParams : CuiElementParams
    {
        public string Name;
        public double Width;
        public double Height;

        /// <summary>实现 <c>CradleLoader.UI.ICuiCustomControl</c> 的后端类型全名（如 <c>MyMod.Controls.MyGraphControl</c>）。</summary>
        public string BackendType;
    }
}
