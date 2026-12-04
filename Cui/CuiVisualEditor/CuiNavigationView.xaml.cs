using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>导航视图：见 <see cref="CuiNavigationViewModel"/>。数据上下文是编辑器视图模型的 Navigation。</summary>
public partial class CuiNavigationView : UserControl
{
    // 布局预览四周的留白：左右 44、上下 20。
    private const double MarginX = 44, MarginY = 20;

    public CuiNavigationView()
    {
        InitializeComponent();
        // 切过来时窗口摆得和布局预览一样：放得下就居中，放不下就靠左上留白。刚显示时还没排版，等排完再摆。
        IsVisibleChanged += (_, e) =>
        {
            if ((bool)e.NewValue)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(ResetViewport));
        };
    }

    private void ResetViewport()
    {
        CuiElement? root = (DataContext as CuiNavigationViewModel)?.Root;
        double width = root?.Width ?? 0, height = root?.Height ?? 0;
        double viewWidth = Editor.ActualWidth, viewHeight = Editor.ActualHeight;
        Editor.ViewportZoom = 1;
        Editor.ViewportLocation = new Point(
            viewWidth > width + MarginX * 2 ? -(viewWidth - width) / 2 : -MarginX,
            viewHeight > height + MarginY * 2 ? -(viewHeight - height) / 2 : -MarginY);
    }

    // 选中一条手动连的线按 Delete 去掉它。
    private void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((e.Key == Key.Delete || e.Key == Key.Back) && DataContext is CuiNavigationViewModel navigation && navigation.SelectedLink != null)
        {
            navigation.RemoveSelectedLink();
            e.Handled = true;
        }
    }
}
