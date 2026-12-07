using CradleToolkit.Cui.Wire;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Xml;
using System.Xml.Linq;
using CradleToolkit.Localization;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    // Multi-selection, delete, copy and paste, select all, nudge, moving in flow layout.
    // Selection: _selection is in selection order, and the last one is SelectedElement (shown in the property panel).
    public partial class CuiVisualEditorViewModel
    {
        private static readonly string NotCuiClipboard = Strings.Cui_TheClipboardDoesnTHoldCUI;

        // Selected elements, in selection order.
        private readonly List<CuiElement> _selection = new List<CuiElement>();

        // True while the whole selection is being replaced (ReplaceSelection sets SelectedElement): changes to SelectedElement then do not reset the selection.
        private bool _replacingSelection;

        /// <summary>Selected elements, in selection order; the last one is <see cref="SelectedElement"/>. Empty when only the window or nothing is selected.</summary>
        public IReadOnlyList<CuiElement> SelectedElements => _selection;

        public int SelectionCount => _selection.Count;

        public bool HasSelection => _selection.Count > 0;

        public bool HasMultipleSelection => _selection.Count > 1;

        /// <summary>Hint above the property panel when several are selected, such as "3 elements selected. Properties below are for Button2."; empty when one or none is selected.</summary>
        public string SelectionSummary
        {
            get
            {
                int count = _selection.Count;
                if (count <= 1)
                    return "";
                string label = (SelectedElement?.Name ?? "").Trim();
                if (label.Length == 0 && SelectedElement != null)
                    label = SelectedElement.ElementType.ToString();
                return string.Format(Strings.Cui_ElementsSelectedPropertiesBelowAreFor, count, label);
            }
        }

        /// <summary>Replaces the whole selection. When <paramref name="primary"/> is among them it goes last, so the property panel shows it.</summary>
        public void SelectElements(IEnumerable<CuiElement> elements, CuiElement? primary = null)
        {
            var list = new List<CuiElement>();
            foreach (CuiElement e in elements)
            {
                if (IsSelectable(e) && !list.Contains(e))
                    list.Add(e);
            }
            if (primary != null && list.Remove(primary))
                list.Add(primary);
            ReplaceSelection(list);
        }

        /// <summary>Adds to the current selection (Ctrl+marquee). The last one added becomes the primary selection; with nothing to add, the selection is unchanged.</summary>
        public void AddToSelection(IEnumerable<CuiElement> elements)
        {
            var list = new List<CuiElement>(_selection);
            bool changed = false;
            foreach (CuiElement e in elements)
            {
                if (!IsSelectable(e) || list.Contains(e))
                    continue;
                list.Add(e);
                changed = true;
            }
            if (changed)
                ReplaceSelection(list);
        }

        /// <summary>Ctrl+click: deselects a selected one, or adds an unselected one at the end (as the primary selection).</summary>
        public void ToggleSelection(CuiElement element)
        {
            if (!IsSelectable(element))
                return;
            var list = new List<CuiElement>(_selection);
            if (!list.Remove(element))
                list.Add(element);
            ReplaceSelection(list);
        }

        /// <summary>Clears the selection, selecting only the window.</summary>
        public void ClearSelection() => ReplaceSelection(new List<CuiElement>());

        /// <summary>Selects every selectable element (drawn in the preview, in document order; excluding end markers and row style markers). If the primary selection is among them it stays primary.</summary>
        public void SelectAll()
        {
            var list = LaidOutElements();
            if (SelectedElement != null && list.Remove(SelectedElement))
                list.Add(SelectedElement);
            ReplaceSelection(list);
        }

        /// <summary>Tab (step 1) and Shift+Tab (-1): select the next or previous element in document order, wrapping around. With nothing selected, takes the first or last one.</summary>
        public void SelectNext(int step)
        {
            var list = LaidOutElements();
            int n = list.Count;
            if (n == 0)
                return;
            int i = SelectedElement != null ? list.IndexOf(SelectedElement) : -1;
            int next = i < 0 ? (step > 0 ? 0 : n - 1) : ((i + step) % n + n) % n;
            SelectElements(new[] { list[next] });
        }

        /// <summary>Deletes all selected elements. Paired starts and ends are deleted together with the elements inside (for list areas only the start and end are deleted).</summary>
        public void DeleteSelection()
        {
            if (RootElement == null)
                return;
            var children = RootElement.Children;
            var targets = _selection.Where(item => children.Contains(item)).ToList();
            if (targets.Count == 0)
                return;

            SaveUndoState();
            SelectedLine = null;
            var before = children.ToList();
            foreach (CuiElement e in targets)
            {
                if (children.Contains(e))
                    RemoveWithPair(children, e);
            }
            var removed = new HashSet<string>(
                before.Except(children).Select(item => item.Name?.Trim() ?? "").Where(n => n.Length > 0),
                StringComparer.Ordinal);
            ClearNavigationReferences(removed);
            ClearSelection();
            RefreshLines();
            UpdateXmlSource();
            IsDirty = true;
        }

        /// <summary>
        /// Converts the selected elements to clipboard text: a series of elements under <c>CuiClipboard</c>, in document order. A selected start is copied together with its paired end and the elements inside.
        /// Returns null when there is nothing to copy.
        /// </summary>
        public string? CopySelection()
        {
            if (RootElement == null)
                return null;
            var children = RootElement.Children;
            var picked = new SortedSet<int>();
            foreach (CuiElement e in _selection)
            {
                int i = children.IndexOf(e);
                if (i < 0)
                    continue;
                if (IsEndType(children[i].ElementType))
                {
                    int begin = FindPairBegin(children, i);
                    if (begin < 0)
                    {
                        picked.Add(i);
                        continue;
                    }
                    i = begin;
                }
                int end = BlockEnd(children, i);
                for (int k = i; k <= end; k++)
                    picked.Add(k);
            }

            if (picked.Count == 0)
                return null;
            var clipboard = new XElement("CuiClipboard");
            foreach (int k in picked)
                clipboard.Add(children[k].ToXml());
            return clipboard.ToString();
        }

        /// <summary>Whether clipboard text could be CUI elements: starts with "&lt;" after leading whitespace is removed.</summary>
        public static bool LooksLikeCuiClipboard(string? text) =>
            text != null && text.TrimStart().StartsWith("<", StringComparison.Ordinal);

        /// <summary>
        /// Pastes an XML fragment (the result of <see cref="CopySelection"/>, or CUI XML elements): inserted after the selection, and the pasted elements become selected.
        /// Returns null on success; otherwise one English sentence for the user.
        /// </summary>
        public string? PasteXml(string text)
        {
            if (RootElement == null)
                return Strings.Cui_NothingToPasteInto;

            var items = new List<CuiElement>();
            try
            {
                XElement? root = XDocument.Parse(text).Root;
                if (root == null)
                    return NotCuiClipboard;
                IEnumerable<XElement> nodes = root.Name.LocalName == "CuiClipboard" || root.Name.LocalName == "Window"
                    ? root.Elements()
                    : new[] { root };
                foreach (XElement x in nodes)
                {
                    CuiElement? e = CuiElement.FromXml(x, RootElement);
                    if (e == null || e.ElementType == CuiElementType.Window)
                        return NotCuiClipboard;
                    items.Add(e);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The clipboard may hold any text; anything unreadable (bad XML, bad attribute values, unknown elements...) counts as "not CUI".
                return NotCuiClipboard;
            }
            if (items.Count == 0)
                return NotCuiClipboard;

            var children = RootElement.Children;
            // Insert after the last of the selection (starts together with their ends); with nothing selected, insert at the end.
            int insertAt = children.Count;
            int after = -1;
            foreach (CuiElement e in _selection)
            {
                int i = children.IndexOf(e);
                if (i >= 0)
                    after = Math.Max(after, BlockEnd(children, i));
            }
            if (after >= 0)
                insertAt = after + 1;

            CuiElement? canvas = CuiCanvasGeometry.CanvasAt(RootElement, insertAt);
            if (canvas != null)
            {
                items = FitIntoCanvas(items);
                if (items.Count == 0)
                    return Strings.Cui_LineBreaksAndLineStylesDon;
            }

            SaveUndoState();
            SelectedLine = null;
            for (int k = 0; k < items.Count; k++)
                children.Insert(insertAt + k, items[k]);

            // Names clashing with existing elements get _0, _1... Every old name on the clipboard is recorded so navigation pointing to them follows.
            var renamed = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (CuiElement e in items)
            {
                string oldName = (e.Name ?? "").Trim();
                if (oldName.Length == 0)
                    continue;
                EnsureUniqueElementName(e);
                if (!renamed.ContainsKey(oldName))
                    renamed[oldName] = e.Name ?? "";
            }

            foreach (CuiElement e in items)
            {
                CuiElement? own = CuiCanvasGeometry.CanvasOf(RootElement, e);
                if (own == null)
                {
                    // Flow layout does not use positions or manual navigation; generation would report an error.
                    e.X = 0;
                    e.Y = 0;
                    e.Anchor = CuiAnchor.TopLeft;
                    e.NaviUp = e.NaviDown = e.NaviLeft = e.NaviRight = "";
                    continue;
                }
                // Manual navigation only resolves within the same canvas (see CuiNavigationPlanner.Plan). A target name that is neither among the pasted elements nor in the canvas
                // is stale navigation from the copy source and is cleared; None is meaningful (blocks movement) and is kept.
                var namesHere = new HashSet<string>(CuiCanvasGeometry.DirectChildren(RootElement, own).Select(c => (c.Name ?? "").Trim()), StringComparer.Ordinal);
                foreach (string direction in CuiNavigationPlanner.Directions)
                {
                    string target = (e.GetNavigation(direction) ?? "").Trim();
                    if (target.Length == 0 || target == CuiNavigationPlanner.None)
                        continue;
                    if (renamed.TryGetValue(target, out string newName))
                        e.SetNavigation(direction, newName);
                    else if (!namesHere.Contains(target))
                        e.SetNavigation(direction, "");
                }
            }

            if (canvas != null)
            {
                // Elements pasted into a canvas move one grid cell down-right so they do not sit on top of the originals.
                Size size = CuiCanvasGeometry.InnerSize(canvas);
                foreach (CuiElement e in items)
                {
                    if (IsEndType(e.ElementType) || CuiElement.IsMarker(e.ElementType)
                        || CuiCanvasGeometry.CanvasOf(RootElement, e) != canvas)
                        continue;
                    Rect r = CuiCanvasGeometry.RectIn(e, size);
                    r.Offset(CuiCanvasGeometry.Grid, CuiCanvasGeometry.Grid);
                    CuiCanvasGeometry.Apply(e, r, size, resize: false);
                }
            }

            SelectElements(items.Where(item => !IsEndType(item.ElementType) && !CuiElement.IsMarker(item.ElementType)));
            RefreshLines();
            UpdateXmlSource();
            IsDirty = true;
            return null;
        }

        /// <summary>Ctrl+D: duplicates the selection and places it after the selection.</summary>
        public void DuplicateSelection()
        {
            string? xml = CopySelection();
            if (xml != null)
                PasteXml(xml);
        }

        /// <summary>
        /// Nudges the selected elements in a canvas with arrow keys by <paramref name="move"/> pixels. Each element moves together with its group (<see cref="CuiCanvasGeometry.GroupOf"/>);
        /// with <paramref name="single"/>, only itself. Elements outside a canvas do not move. No snapping (same as <see cref="Nudge"/>).
        /// </summary>
        public void NudgeSelection(Vector move, bool single)
        {
            if (RootElement == null)
                return;

            var members = new List<CuiElement>();
            foreach (CuiElement e in _selection)
            {
                if (CuiCanvasGeometry.CanvasOf(RootElement, e) == null)
                    continue;
                var group = single ? new List<CuiElement> { e } : CuiCanvasGeometry.GroupOf(RootElement, e);
                foreach (CuiElement m in group)
                {
                    if (!members.Contains(m))
                        members.Add(m);
                }
            }
            if (members.Count == 0)
                return;

            // Compute every area before moving: computing others after moving one would give mismatched positions.
            var moves = new List<(CuiElement Element, Size CanvasSize, Rect Area)>();
            foreach (CuiElement m in members)
            {
                CuiElement? canvas = CuiCanvasGeometry.CanvasOf(RootElement, m);
                if (canvas == null)
                    continue;
                Size size = CuiCanvasGeometry.InnerSize(canvas);
                moves.Add((m, size, CuiCanvasGeometry.RectIn(m, size)));
            }
            if (moves.Count == 0)
                return;

            SaveUndoState();
            foreach ((CuiElement element, Size canvasSize, Rect area) in moves)
            {
                Rect r = area;
                r.Offset(move);
                CuiCanvasGeometry.Apply(element, r, canvasSize, resize: false);
            }
            MarkDirty();
        }

        /// <summary>
        /// Moves selected elements with arrow keys in flow layout: only within their container (window, flow panel, list area), never into or out of it. Elements placed directly in a canvas do not move (arrow keys nudge in a canvas).
        /// Returns true when something moved.
        /// </summary>
        public bool MoveSelectionInFlow(CuiFlowMove move)
        {
            if (RootElement == null)
                return false;
            var children = RootElement.Children;

            // Start of each unit to move: ends are replaced by their paired starts, row style markers do not move, elements in a canvas do not move, duplicates removed.
            var heads = new List<CuiElement>();
            foreach (CuiElement e in _selection)
            {
                int i = children.IndexOf(e);
                if (i < 0)
                    continue;
                if (IsEndType(children[i].ElementType))
                {
                    i = FindPairBegin(children, i);
                    if (i < 0)
                        continue;
                }
                CuiElement head = children[i];
                if (CuiElement.IsMarker(head.ElementType) || CuiCanvasGeometry.CanvasOf(RootElement, head) != null)
                    continue;
                if (!heads.Contains(head))
                    heads.Add(head);
            }
            if (heads.Count == 0)
                return false;

            // When moving later (Later, LineDown), start from the last one; when moving earlier, from the first one, so they do not block each other.
            var ordered = heads.OrderBy(h => children.IndexOf(h)).ToList();
            if (move == CuiFlowMove.Later || move == CuiFlowMove.LineDown)
                ordered.Reverse();

            var headSet = new HashSet<CuiElement>(heads);
            bool saved = false;
            bool moved = false;
            foreach (CuiElement head in ordered)
            {
                if (!FindFlowMove(children, head, move, headSet, out CuiElement? container, out int from, out int to, out int target))
                    continue;
                if (!saved)
                {
                    SaveUndoState();
                    saved = true;
                }
                MoveBlock(children, from, to, target);
                RemoveIneffectiveLineBreaks(children, container);
                moved = true;
            }
            if (!moved)
                return false;

            // Remove line breaks that were cleaned up from the selection.
            var remaining = _selection.Where(item => children.Contains(item)).ToList();
            if (remaining.Count != _selection.Count)
                ReplaceSelection(remaining);
            SelectedLine = null;
            RefreshLines();
            UpdateXmlSource();
            IsDirty = true;
            return true;
        }

        // Pasting into a canvas: a canvas has no rows, so line breaks and row styles are removed; list areas cannot go into a canvas (a generation error), so they are wrapped in a flow panel.
        private List<CuiElement> FitIntoCanvas(List<CuiElement> items)
        {
            var kept = new List<CuiElement>();
            // Nesting depth inside a pasted canvas or panel; line breaks and row styles inside are kept as usual.
            int depth = 0;
            for (int k = 0; k < items.Count; k++)
            {
                CuiElement e = items[k];
                CuiElementType t = e.ElementType;
                if (depth == 0)
                {
                    if (t == CuiElementType.LineBreak || CuiElement.IsMarker(t))
                        continue;
                    if (t == CuiElementType.ListBegin)
                    {
                        int end = CuiLineLayout.FindRegionEnd(items, k, items.Count);
                        kept.Add(new CuiElement(CuiElementType.PanelBegin)
                        {
                            Parent = RootElement,
                            X = 8,
                            Y = 8,
                            Name = $"Panel{RootElement.Children.Count + 1}",
                        });
                        for (int j = k; j <= end; j++)
                            kept.Add(items[j]);
                        kept.Add(new CuiElement(CuiElementType.PanelEnd) { Parent = RootElement });
                        k = end;
                        continue;
                    }
                }

                if (CuiElement.IsRegionBegin(t))
                    depth++;
                else if (CuiElement.IsRegionEnd(t))
                    depth = Math.Max(0, depth - 1);
                kept.Add(e);
            }
            return kept;
        }

        // Selectable elements in document order: those drawn in the preview (in the rows of ComputeWindowLines), excluding end markers and row style markers.
        private List<CuiElement> LaidOutElements()
        {
            var result = new List<CuiElement>();
            if (RootElement == null)
                return result;

            var shown = new HashSet<CuiElement>();
            foreach (CuiLineInfo line in CuiPreviewRenderer.ComputeWindowLines(RootElement))
            {
                foreach (CuiElement e in line.Elements)
                {
                    if (!IsEndType(e.ElementType) && !CuiElement.IsMarker(e.ElementType))
                        shown.Add(e);
                }
            }
            foreach (CuiElement e in RootElement.Children)
            {
                if (shown.Contains(e))
                    result.Add(e);
            }
            return result;
        }

        // Replace the whole selection. elements may be _selection itself, so copy it first.
        private void ReplaceSelection(IEnumerable<CuiElement> elements)
        {
            var next = elements.ToList();
            foreach (CuiElement old in _selection)
            {
                if (!next.Contains(old))
                    old.IsSelected = false;
            }
            _selection.Clear();
            _selection.AddRange(next);

            _replacingSelection = true;
            try
            {
                SelectedElement = next.Count > 0 ? next[next.Count - 1] : RootElement;
            }
            finally
            {
                _replacingSelection = false;
            }

            // Changing SelectedElement clears IsSelected on the old primary selection, so set it again here for all.
            foreach (CuiElement e in _selection)
                e.IsSelected = true;
            NotifySelection();
        }

        // SelectedElement was set directly to something else (not by ReplaceSelection): the selection becomes only it; when it is not selectable (window, null, marker), the selection is empty.
        private void ResetSelectionTo(CuiElement? value)
        {
            foreach (CuiElement e in _selection)
            {
                if (e != value)
                    e.IsSelected = false;
            }
            _selection.Clear();
            if (value != null && IsSelectable(value))
                _selection.Add(value);
            NotifySelection();
        }

        // Selectable: elements directly under the window. The window itself and row style markers cannot be selected.
        private bool IsSelectable(CuiElement? e) =>
            e != null && RootElement != null && e != RootElement && RootElement.Children.Contains(e) && !CuiElement.IsMarker(e.ElementType);

        private void NotifySelection()
        {
            OnPropertyChanged(nameof(SelectedElements));
            OnPropertyChanged(nameof(SelectionCount));
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(HasMultipleSelection));
            OnPropertyChanged(nameof(SelectionSummary));
        }

        private static bool IsBeginType(CuiElementType t) => CuiElement.IsRegionBegin(t) || t == CuiElementType.ListBegin;

        private static bool IsEndType(CuiElementType t) => CuiElement.IsRegionEnd(t) || t == CuiElementType.ListEnd;

        // A start (canvas, panel, list area) together with its paired end: returns the index of the end; for other elements, or when no paired end is found, returns i.
        private static int BlockEnd(IList<CuiElement> children, int i)
        {
            CuiElementType t = children[i].ElementType;
            if (!IsBeginType(t))
                return i;
            int end = CuiLineLayout.FindRegionEnd(children, i, children.Count);
            return end > i && children[end].ElementType == CuiElement.EndOf(t) ? end : i;
        }

        // Skips row style markers from index on and returns the first index that is not a marker (no more than limit).
        private static int SkipMarkers(IList<CuiElement> children, int index, int limit)
        {
            while (index < limit && CuiElement.IsMarker(children[index].ElementType))
                index++;
            return index;
        }

        // Finds where head (the start of a unit in the container) moves to. [from, to] is moved and inserted before target (target is the index before the move).
        // container is the start of the enclosing canvas, panel or list area; null when directly in the window. Returns false when there is no unit to swap with.
        private static bool FindFlowMove(IList<CuiElement> children, CuiElement head, CuiFlowMove move, HashSet<CuiElement> heads,
            out CuiElement? container, out int from, out int to, out int target)
        {
            container = null;
            from = to = target = -1;
            int i = children.IndexOf(head);
            if (i < 0)
                return false;

            // Searching back, the first unpaired start is the container; if none is found, it is the window.
            int begin = -1;
            int depth = 0;
            for (int k = i - 1; k >= 0; k--)
            {
                CuiElementType t = children[k].ElementType;
                if (IsEndType(t))
                    depth++;
                else if (IsBeginType(t))
                {
                    if (depth == 0)
                    {
                        begin = k;
                        break;
                    }
                    depth--;
                }
            }
            int end = begin < 0 ? children.Count : CuiLineLayout.FindRegionEnd(children, begin, children.Count);
            if (begin >= 0)
                container = children[begin];

            // Unit: one ordinary element; a start together with its end (canvas, panel, list area) counts as one; row style markers do not count.
            var units = new List<(int Start, int End)>();
            for (int k = begin + 1; k < end; k++)
            {
                CuiElementType t = children[k].ElementType;
                if (CuiElement.IsMarker(t))
                    continue;
                if (IsBeginType(t))
                {
                    int blockEnd = CuiLineLayout.FindRegionEnd(children, k, end);
                    units.Add((k, blockEnd));
                    k = blockEnd;
                }
                else
                    units.Add((k, k));
            }

            int u = units.FindIndex(x => x.Start == i);
            if (u < 0)
                return false;

            if (move == CuiFlowMove.Earlier)
            {
                // Insert before the start of the previous unit. When the previous one is also being moved, this one stays put, keeping the order of the selected ones.
                if (u == 0 || heads.Contains(children[units[u - 1].Start]))
                    return false;
                target = units[u - 1].Start;
            }
            else if (move == CuiFlowMove.Later)
            {
                // Insert after the end of the next unit, then skip the row style markers right after it.
                if (u == units.Count - 1 || heads.Contains(children[units[u + 1].Start]))
                    return false;
                target = SkipMarkers(children, units[u + 1].End + 1, end);
            }
            else if (move == CuiFlowMove.LineUp)
            {
                // End of the previous row: insert before the nearest preceding line break.
                int line = -1;
                for (int j = u - 1; j >= 0 && line < 0; j--)
                {
                    if (children[units[j].Start].ElementType == CuiElementType.LineBreak)
                        line = units[j].Start;
                }
                if (line < 0)
                    return false;
                target = line;
            }
            else
            {
                // Start of the next row: insert after the nearest following line break, then skip the row style markers right after it.
                int line = -1;
                for (int j = u + 1; j < units.Count && line < 0; j++)
                {
                    if (children[units[j].Start].ElementType == CuiElementType.LineBreak)
                        line = units[j].End + 1;
                }
                if (line < 0)
                    return false;
                target = SkipMarkers(children, line, end);
            }

            from = units[u].Start;
            to = units[u].End;
            return true;
        }

        // Move [from, to] before the position whose pre-move index is target.
        private static void MoveBlock(IList<CuiElement> children, int from, int to, int target)
        {
            var block = new List<CuiElement>();
            for (int k = from; k <= to; k++)
                block.Add(children[k]);
            for (int k = to; k >= from; k--)
                children.RemoveAt(k);
            if (target > to)
                target -= block.Count;
            for (int k = 0; k < block.Count; k++)
                children.Insert(target + k, block[k]);
        }

        // Line breaks in a window or flow panel: with nothing before (the container's first unit), or when the previous unit is also a line break, it has no effect in the preview, so it is deleted.
        // Those in list areas are kept: a list area continues the row outside. container is null for the window.
        private static void RemoveIneffectiveLineBreaks(IList<CuiElement> children, CuiElement? container)
        {
            if (container != null && container.ElementType != CuiElementType.PanelBegin)
                return;
            int begin = container == null ? -1 : children.IndexOf(container);
            if (container != null && begin < 0)
                return;
            int limit = begin < 0 ? children.Count : CuiLineLayout.FindRegionEnd(children, begin, children.Count);

            bool hasContent = false;
            for (int k = begin + 1; k < limit; k++)
            {
                CuiElementType t = children[k].ElementType;
                if (CuiElement.IsMarker(t))
                    continue;
                if (t == CuiElementType.LineBreak)
                {
                    if (!hasContent)
                    {
                        children.RemoveAt(k);
                        limit--;
                        k--;
                        continue;
                    }
                    hasContent = false;
                    continue;
                }
                if (IsBeginType(t))
                    k = CuiLineLayout.FindRegionEnd(children, k, limit);
                hasContent = true;
            }
        }
    }
}
