// DTO 字段由 CuiTreeWalker 逐个填充，不做 nullable 标注。
#nullable disable

using System.Globalization;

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

    /// <summary>CreateWindow 的载荷。</summary>
    public sealed class CuiCreateWindowParams
    {
        public string Name;
        public double PixelX;
        public double PixelY;
        public double Width;
        public double Height;
        public int AppearDir;
        public double AppearLen;
        public CuiMaskType Mask;
    }

    public sealed class CuiFrameTypeParams
    {
        public CuiFrameType FrameType;
    }

    public sealed class CuiLineAlignParams
    {
        public CuiLineAlign Align;
    }

    /// <summary>OnBuildCompleted 的载荷：只有一个方法名。</summary>
    public sealed class CuiMethodNameParams
    {
        public string MethodName;
    }

    public sealed class CuiTextParams
    {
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

    public sealed class CuiButtonParams
    {
        public string Name;
        public string Title;
        public string Skin;
        public double Width;
        public double Height;
        public string OnClick;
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

    public sealed class CuiButtonMultiParams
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

    public sealed class CuiChecksParams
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

    public sealed class CuiRadioParams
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

    public sealed class CuiSliderParams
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

    public sealed class CuiInputParams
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

    public sealed class CuiNumCounterParams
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

    public sealed class CuiColorCellParams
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

    public sealed class CuiImageParams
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
    public sealed class CuiCustomParams
    {
        public string Name;
        public double Width;
        public double Height;

        /// <summary>实现 <c>CradleLoader.UI.ICuiCustomControl</c> 的后端类型全名（如 <c>MyMod.Controls.MyGraphControl</c>）。</summary>
        public string BackendType;
    }
}
