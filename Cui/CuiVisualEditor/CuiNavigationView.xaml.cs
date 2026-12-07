using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace CradleToolkit.Cui.CuiVisualEditor;

/// <summary>Navigation view: see <see cref="CuiNavigationViewModel"/>. The data context is the editor view model's Navigation.</summary>
public partial class CuiNavigationView : UserControl
{
    // Padding around the layout preview: 44 left and right, 20 top and bottom.
    private const double MarginX = 44, MarginY = 20;

    public CuiNavigationView()
    {
        InitializeComponent();
        // When switching here, place the window as in the layout preview: centered if it fits, otherwise at the top-left padding. Layout has not run when first shown, so place it afterwards.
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

    // Select a manual link and press Delete to remove it.
    private void Editor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if ((e.Key == Key.Delete || e.Key == Key.Back) && DataContext is CuiNavigationViewModel navigation && navigation.SelectedLink != null)
        {
            navigation.RemoveSelectedLink();
            e.Handled = true;
        }
    }
}
