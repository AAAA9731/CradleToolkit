using System;
using System.Collections.Generic;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    /// <summary>Moving selected elements with arrow keys in flow layout; see <see cref="CuiVisualEditorViewModel.MoveSelectionInFlow"/>.</summary>
    public enum CuiFlowMove
    {
        /// <summary>Swap places with the previous unit (←).</summary>
        Earlier,

        /// <summary>Swap places with the next unit (→).</summary>
        Later,

        /// <summary>Move to the end of the previous row (↑).</summary>
        LineUp,

        /// <summary>Move to the start of the next row (↓).</summary>
        LineDown,
    }

    /// <summary>Marquee finished in the preview: the elements inside (in document order). When <see cref="Additive"/> is true (Ctrl held), they are added to the current selection; otherwise they replace it.</summary>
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
