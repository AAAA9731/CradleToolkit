using CradleToolkit.Cui.Wire;
using System.Collections.Generic;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// <see cref="CuiTreeWalker"/> 遍历 .cui 元素树时按元素逐个调用，参数已经解析好。
/// 实现是 <see cref="CSharpTextEmitter"/>，落到 .cui.g.cs 的源码文本；新增元素类型时在这里加方法。
/// </summary>
internal interface ICuiEmitter
{
    /// <summary>对应 GetUIWindow：source.Create(...)。</summary>
    void CreateWindow(string name, double pixelX, double pixelY, double width, double height, int appearDir, double appearLen, CuiMaskType mask);

    void SetFrameType(CuiFrameType frameType);
    void SetFocusable();

    /// <summary>Window.ViewModel：界面绑定的视图模型类型。</summary>
    void SetViewModel(string typeName);

    /// <summary>Window.Scroll：内容超出窗口时滚动。</summary>
    void SetScroll();

    /// <summary>ListBegin：之后到 <see cref="EndList"/> 之间的元素按集合逐项各建一遍。</summary>
    void BeginList(CuiListParams p);

    void EndList();

    /// <summary>CanvasBegin：之后到 <see cref="EndRegion"/> 之间的元素按坐标放（运行时 CuiCanvas.Begin）。</summary>
    void BeginCanvas(CuiRegionParams p);

    /// <summary>PanelBegin：一块流式面板（运行时 CuiCanvas.BeginPanel）。</summary>
    void BeginPanel(CuiRegionParams p);

    /// <summary>Window.Layout=Canvas：整个窗口按位置放（运行时 CuiCanvas.BeginWindow），在所有元素之前。</summary>
    void BeginWindowCanvas();

    /// <summary>按位置布局的窗口放完了（运行时 CuiCanvas.EndWindow，按重叠分层），在导航语句之后。</summary>
    void EndWindowCanvas();

    /// <summary>CanvasEnd、PanelEnd：结束最里层的画布或面板。</summary>
    void EndRegion();

    /// <summary>画布里下一个元素的位置（运行时 CuiCanvas.At），紧接着就是那个元素的语句。</summary>
    void PlaceAt(double x, double y, CuiAnchor anchor);

    /// <summary>一块画布的方向键导航，在画布结束之后发出；语句里的元素用 NavId 指。</summary>
    void Navigate(IReadOnlyList<CuiNavStatement> statements);

    void AddText(CuiTextParams p);
    void AddButton(CuiButtonParams p);
    void AddSeparator(CuiSeparatorParams p);
    void Br();
    void SetLineAlign(CuiLineAlign align);
    void SetDefaultLineAlign();
    void AddButtonMulti(CuiButtonMultiParams p);
    void AddChecks(CuiChecksParams p);
    void AddRadio(CuiRadioParams p);
    void AddSlider(CuiSliderParams p);
    void AddInput(CuiInputParams p);
    void AddNumCounter(CuiNumCounterParams p);
    void AddColorCell(CuiColorCellParams p);
    void AddImage(CuiImageParams p);
    void AddCustom(CuiCustomParams p);
    void AddSearchBar(CuiSearchBarParams p);

    /// <summary>Window.OnBuildCompleted：在所有子元素语句之后触发。</summary>
    void OnBuildCompleted(string methodName);
}
