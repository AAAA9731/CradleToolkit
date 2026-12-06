using CradleToolkit.Cui.Wire;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Xml;
using System.Xml.Linq;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    // 多选、删除、复制粘贴、全选、微调、流式里挪位置。
    // 选择：_selection 按选中先后排，最后一个是 SelectedElement（属性面板显示它）。
    public partial class CuiVisualEditorViewModel
    {
        private const string NotCuiClipboard = "The clipboard doesn't hold CUI elements.";

        // 选中的元素，按选中先后。
        private readonly List<CuiElement> _selection = new List<CuiElement>();

        // 正在整体换选择（ReplaceSelection 设 SelectedElement）时为 true：这时 SelectedElement 的变化不重置选择。
        private bool _replacingSelection;

        /// <summary>选中的元素，按选中先后；最后一个是 <see cref="SelectedElement"/>。只选了窗口或什么都没选时为空。</summary>
        public IReadOnlyList<CuiElement> SelectedElements => _selection;

        public int SelectionCount => _selection.Count;

        public bool HasSelection => _selection.Count > 0;

        public bool HasMultipleSelection => _selection.Count > 1;

        /// <summary>选了多个时属性面板上方的提示，如 "3 elements selected. Properties below are for Button2."；选了一个或没选时为空。</summary>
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
                return $"{count} elements selected. Properties below are for {label}.";
            }
        }

        /// <summary>换掉整个选择。<paramref name="primary"/> 在里面时它排最后，即属性面板显示它。</summary>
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

        /// <summary>加进现有选择（Ctrl+框选）。新加的最后一个成为主选中；没有可加的时选择不变。</summary>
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

        /// <summary>Ctrl+点：选中的取消选，没选的加到最后（成为主选中）。</summary>
        public void ToggleSelection(CuiElement element)
        {
            if (!IsSelectable(element))
                return;
            var list = new List<CuiElement>(_selection);
            if (!list.Remove(element))
                list.Add(element);
            ReplaceSelection(list);
        }

        /// <summary>清空选择，只选窗口。</summary>
        public void ClearSelection() => ReplaceSelection(new List<CuiElement>());

        /// <summary>选中所有能选的元素（预览里画出来的，按文档顺序；不含结尾标记和行样式标记）。主选中在里面时仍是主选中。</summary>
        public void SelectAll()
        {
            var list = LaidOutElements();
            if (SelectedElement != null && list.Remove(SelectedElement))
                list.Add(SelectedElement);
            ReplaceSelection(list);
        }

        /// <summary>Tab（step 为 1）、Shift+Tab（-1）：选文档顺序里的下一个、上一个，循环。没有选中时取第一个或最后一个。</summary>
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

        /// <summary>删掉选中的全部元素。成对的开头、结尾连同里面的元素一起删（列表区只删开头、结尾）。</summary>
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
        /// 选中的元素转成剪贴板文本：<c>CuiClipboard</c> 下面的一串元素，按文档顺序。选中的开头连同配对的结尾和里面的元素一起复制。
        /// 没有可复制的元素时返回 null。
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

        /// <summary>剪贴板文本能不能是 CUI 元素：去掉前导空白后以 "&lt;" 开头。</summary>
        public static bool LooksLikeCuiClipboard(string? text) =>
            text != null && text.TrimStart().StartsWith("<", StringComparison.Ordinal);

        /// <summary>
        /// 粘贴 XML 片段（<see cref="CopySelection"/> 的结果，或 CUI 的 XML 元素）：插在选中的后面，粘贴进来的元素改为选中。
        /// 成功返回 null；否则返回给用户看的一句英文。
        /// </summary>
        public string? PasteXml(string text)
        {
            if (RootElement == null)
                return "Nothing to paste into.";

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
                // 剪贴板里可能是任何文本，读不出来的（XML 不对、属性值不对、未知元素……）都当"不是 CUI"。
                return NotCuiClipboard;
            }
            if (items.Count == 0)
                return NotCuiClipboard;

            var children = RootElement.Children;
            // 插在选中的（开头连同结尾）最后面；没有选中时插在最后。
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
                    return "Line breaks and line styles don't apply in a canvas, so there is nothing to paste here.";
            }

            SaveUndoState();
            SelectedLine = null;
            for (int k = 0; k < items.Count; k++)
                children.Insert(insertAt + k, items[k]);

            // 和现有元素重名的加 _0、_1……。剪贴板里每个有名字的旧名都记下来，导航指着它们的跟着改。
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
                    // 流式里不用位置和手动导航，生成时会报错。
                    e.X = 0;
                    e.Y = 0;
                    e.Anchor = CuiAnchor.TopLeft;
                    e.NaviUp = e.NaviDown = e.NaviLeft = e.NaviRight = "";
                    continue;
                }
                // 手动导航只在同一块画布里解析（见 CuiNavigationPlanner.Plan）。指向的名字既不是这次粘贴的，画布里也没有，
                // 就是复制来源的失效导航，清掉；None 是有意义的（不让走），保留。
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
                // 贴进画布的元素往右下挪一格网格，免得和原来的叠在一起。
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

        /// <summary>Ctrl+D：复制一份放在选中的后面。</summary>
        public void DuplicateSelection()
        {
            string? xml = CopySelection();
            if (xml != null)
                PasteXml(xml);
        }

        /// <summary>
        /// 画布里方向键微调选中的元素，挪 <paramref name="move"/> 像素。每个元素连同它的组（<see cref="CuiCanvasGeometry.GroupOf"/>）一起挪；
        /// <paramref name="single"/> 时只挪它自己。不在画布里的不动。不吸附（同 <see cref="Nudge"/>）。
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

            // 挪之前把每个的区域都算好：挪了一个以后再算别的，位置会对不上。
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
        /// 流式里方向键挪选中的元素：只在它所在的容器（窗口、流式面板、列表区）里挪，不进不出。直接放在画布里的不动（画布里方向键是微调）。
        /// 挪动了返回 true。
        /// </summary>
        public bool MoveSelectionInFlow(CuiFlowMove move)
        {
            if (RootElement == null)
                return false;
            var children = RootElement.Children;

            // 要挪的单位的开头：结尾换成配对的开头，行样式标记不挪，画布里的不挪，去重。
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

            // 往后挪（Later、LineDown）时从后面的开始挪，往前挪时从前面的开始，免得挪动时互相挡住。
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

            // 换行被清掉的，从选择里去掉。
            var remaining = _selection.Where(item => children.Contains(item)).ToList();
            if (remaining.Count != _selection.Count)
                ReplaceSelection(remaining);
            SelectedLine = null;
            RefreshLines();
            UpdateXmlSource();
            IsDirty = true;
            return true;
        }

        // 粘贴进画布：画布里没有行，去掉换行和行样式；列表区放不进画布（生成时报错），包进一个流式面板。
        private List<CuiElement> FitIntoCanvas(List<CuiElement> items)
        {
            var kept = new List<CuiElement>();
            // 在贴进来的画布、面板里面的层数；里面的换行、行样式照常保留。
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

        // 文档顺序里能选的元素：预览里画出来的（ComputeWindowLines 的行里的），不含结尾标记和行样式标记。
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

        // 整体换选择。elements 可能就是 _selection 本身，先复制一份再改。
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

            // SelectedElement 的 Changing 会把旧的主选中的 IsSelected 清掉，这里统一补上。
            foreach (CuiElement e in _selection)
                e.IsSelected = true;
            NotifySelection();
        }

        // SelectedElement 被直接设成别的（不是 ReplaceSelection 设的）：选择只剩它；不能选的（窗口、null、标记）时选择为空。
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

        // 能选的：直接放在窗口下面的元素。窗口本身和行样式标记不能选。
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

        // 开头（画布、面板、列表区）连同配对的结尾，返回结尾的下标；别的元素、找不到配对的结尾时返回 i。
        private static int BlockEnd(IList<CuiElement> children, int i)
        {
            CuiElementType t = children[i].ElementType;
            if (!IsBeginType(t))
                return i;
            int end = CuiLineLayout.FindRegionEnd(children, i, children.Count);
            return end > i && children[end].ElementType == CuiElement.EndOf(t) ? end : i;
        }

        // 从 index 起跳过行样式标记，返回第一个不是标记的下标（不超过 limit）。
        private static int SkipMarkers(IList<CuiElement> children, int index, int limit)
        {
            while (index < limit && CuiElement.IsMarker(children[index].ElementType))
                index++;
            return index;
        }

        // 找 head（它是容器里的一个单位的开头）挪到哪。挪的是 [from, to]，插到 target 前面（target 按挪之前的下标）。
        // container 是包住它的画布、面板、列表区的开头，直接在窗口里时为 null。找不到能换的单位时返回 false。
        private static bool FindFlowMove(IList<CuiElement> children, CuiElement head, CuiFlowMove move, HashSet<CuiElement> heads,
            out CuiElement? container, out int from, out int to, out int target)
        {
            container = null;
            from = to = target = -1;
            int i = children.IndexOf(head);
            if (i < 0)
                return false;

            // 往前找没配上的开头就是容器；找不到是窗口。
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

            // 单位：普通元素一个；开头连同结尾（画布、面板、列表区）算一个；行样式标记不算。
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
                // 插到前一个单位的开头前面。前一个也在要挪的里面时这一个不动，保持选中几个的先后。
                if (u == 0 || heads.Contains(children[units[u - 1].Start]))
                    return false;
                target = units[u - 1].Start;
            }
            else if (move == CuiFlowMove.Later)
            {
                // 插到后一个单位的结尾后面，再跳过紧跟着的行样式标记。
                if (u == units.Count - 1 || heads.Contains(children[units[u + 1].Start]))
                    return false;
                target = SkipMarkers(children, units[u + 1].End + 1, end);
            }
            else if (move == CuiFlowMove.LineUp)
            {
                // 上一行末尾：插到前面最近的换行前面。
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
                // 下一行开头：插到后面最近的换行后面，再跳过紧跟着的行样式标记。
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

        // 把 [from, to] 挪到挪之前下标为 target 的位置前面。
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

        // 窗口、流式面板里的换行：前面没有东西（容器的第一个单位）或前一个单位也是换行时，预览里不起作用，删掉。
        // 列表区里的不删：列表区接着外面那一行排。container 为 null 时是窗口。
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
