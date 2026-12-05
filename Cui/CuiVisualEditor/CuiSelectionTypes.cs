using System;
using System.Collections.Generic;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    /// <summary>流式里用方向键挪选中的元素，见 <see cref="CuiVisualEditorViewModel.MoveSelectionInFlow"/>。</summary>
    public enum CuiFlowMove
    {
        /// <summary>和前一个单位换位置（←）。</summary>
        Earlier,

        /// <summary>和后一个单位换位置（→）。</summary>
        Later,

        /// <summary>挪到上一行末尾（↑）。</summary>
        LineUp,

        /// <summary>挪到下一行开头（↓）。</summary>
        LineDown,
    }

    /// <summary>预览里框选完：框到的元素（按文档顺序）。<see cref="Additive"/> 为 true（按住 Ctrl 框）时加进现有选择，否则换掉现有选择。</summary>
    public sealed class CuiSelectionRequestEventArgs : EventArgs
    {
        public CuiSelectionRequestEventArgs(IReadOnlyList<CuiElement> elements, bool additive)
        {
            Elements = elements;
            Additive = additive;
        }

        public IReadOnlyList<CuiElement> Elements { get; }

        public bool Additive { get; }
    }
}
