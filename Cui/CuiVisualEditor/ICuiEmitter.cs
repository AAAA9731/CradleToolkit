using CradleToolkit.Cui.Wire;
using System.Collections.Generic;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>
/// Called element by element by <see cref="CuiTreeWalker"/> while walking the .cui element tree, with parameters already resolved.
/// The implementation is <see cref="CSharpTextEmitter"/>, which produces the source text of .cui.g.cs; add methods here when adding element types.
/// </summary>
internal interface ICuiEmitter
{
    /// <summary>Matches GetUIWindow: source.Create(...).</summary>
    void CreateWindow(string name, double pixelX, double pixelY, double width, double height, int appearDir, double appearLen, CuiMaskType mask);

    void SetFrameType(CuiFrameType frameType);
    void SetFocusable();

    /// <summary>Window.ViewModel: type of the view model the UI binds to.</summary>
    void SetViewModel(string typeName);

    /// <summary>Window.Scroll: scroll when content overflows the window.</summary>
    void SetScroll();

    /// <summary>ListBegin: elements from here to <see cref="EndList"/> are built once per collection entry.</summary>
    void BeginList(CuiListParams p);

    void EndList();

    /// <summary>CanvasBegin: elements from here to <see cref="EndRegion"/> are placed by coordinates (runtime CuiCanvas.Begin).</summary>
    void BeginCanvas(CuiRegionParams p);

    /// <summary>PanelBegin: a flow panel (runtime CuiCanvas.BeginPanel).</summary>
    void BeginPanel(CuiRegionParams p);

    /// <summary>Window.Layout=Canvas: the whole window is positioned (runtime CuiCanvas.BeginWindow), before all elements.</summary>
    void BeginWindowCanvas();

    /// <summary>The window with positioned layout is done (runtime CuiCanvas.EndWindow, layering by overlap), after the navigation statements.</summary>
    void EndWindowCanvas();

    /// <summary>CanvasEnd, PanelEnd: ends the innermost canvas or panel.</summary>
    void EndRegion();

    /// <summary>Position of the next element in a canvas (runtime CuiCanvas.At), immediately followed by that element's statement.</summary>
    void PlaceAt(double x, double y, CuiAnchor anchor);

    /// <summary>Arrow-key navigation of one canvas, emitted after the canvas ends; elements in the statements are referred to by NavId.</summary>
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

    /// <summary>Window.OnBuildCompleted: fired after all child element statements.</summary>
    void OnBuildCompleted(string methodName);
}
