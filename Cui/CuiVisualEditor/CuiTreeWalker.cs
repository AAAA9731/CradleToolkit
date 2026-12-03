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
    public static void Walk(CuiElement root, ICuiEmitter emitter)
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

        if (root.FrameType != CuiFrameType.Main)
            emitter.SetFrameType(root.FrameType);
        if (root.Focusable)
            emitter.SetFocusable();

        foreach (CuiElement child in root.Children)
            WalkChild(child, emitter);

        if (!string.IsNullOrEmpty(root.OnBuildCompleted))
            emitter.OnBuildCompleted(root.OnBuildCompleted);
    }

    private static void WalkChild(CuiElement e, ICuiEmitter emitter)
    {
        switch (e.ElementType)
        {
            case CuiElementType.Text:
                emitter.AddText(new CuiTextParams
                {
                    Name = e.Name,
                    Text = e.Text,
                    Align = e.Align,
                    Width = e.Width,
                    Height = e.Height,
                    Html = e.Html,
                    Size = e.Size,
                    LineSpacing = e.LineSpacing,
                    LetterSpacing = e.LetterSpacing,
                    TextColor = CuiColor.Parse(e.Color, "FFFFFFFF"),
                    BackgroundColor = CuiColor.Parse(e.BackgroundColor, "00000000"),
                    BorderColor = CuiColor.Parse(e.BorderColor, "00000000"),
                });
                break;

            case CuiElementType.Button:
                emitter.AddButton(new CuiButtonParams
                {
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

            case CuiElementType.Custom:
                emitter.AddCustom(new CuiCustomParams
                {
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
