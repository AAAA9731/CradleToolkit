using CradleToolkit.Cui.Wire;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// <see cref="CuiTreeWalker"/> 遍历 .cui 元素树时按元素逐个调用，参数已经解析好。
/// 实现是 <see cref="CSharpTextEmitter"/>，落到 .g.cs 的源码文本；新增元素类型时在这里加方法。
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
