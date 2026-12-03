using GongSolutions.Wpf.DragDrop;
using System.Windows;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    public class CuiLineDropHandler : DefaultDropHandler
    {
        private readonly CuiVisualEditorViewModel _viewModel;

        public CuiLineDropHandler(CuiVisualEditorViewModel viewModel)
        {
            _viewModel = viewModel;
        }

        public override void DragOver(IDropInfo dropInfo)
        {
            if (dropInfo.DragInfo?.SourceItem is CuiLineInfo && dropInfo.TargetItem is CuiLineInfo)
            {
                dropInfo.Effects = DragDropEffects.Move;
                dropInfo.DropTargetAdorner = DropTargetAdorners.Insert;
            }
        }

        public override void Drop(IDropInfo dropInfo)
        {
            if (dropInfo.DragInfo?.SourceItem is CuiLineInfo source)
                _viewModel.MoveLine(source, dropInfo.InsertIndex);
        }
    }
}
