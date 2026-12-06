using CradleToolkit.Cui.Wire;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GongSolutions.Wpf.DragDrop;
using Microsoft.VisualStudio.Shell;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Xml.Linq;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    public partial class CuiVisualEditorViewModel : ObservableObject
    {
        [ObservableProperty]
        private CuiElement _rootElement;

        [ObservableProperty]
        private CuiElement _selectedElement;

        [ObservableProperty]
        private CuiLineInfo _selectedLine;

        [ObservableProperty]
        private string _xmlSource = "";

        [ObservableProperty]
        private string _filePath;

        [ObservableProperty]
        private bool _isDirty;

        private readonly Stack<string> _undoStack = new Stack<string>();
        private readonly Stack<string> _redoStack = new Stack<string>();
        private bool _isUndoRedoing;

        public ObservableCollection<ToolboxGroup> ToolboxGroups { get; } = new ObservableCollection<ToolboxGroup>
        {
            new ToolboxGroup
            {
                GroupName = "Basic controls",
                Items = new ObservableCollection<ToolboxItem>
                {
                    new ToolboxItem { Type = CuiElementType.Button, DisplayName = "Button" },
                    new ToolboxItem { Type = CuiElementType.Text, DisplayName = "Text" },
                    new ToolboxItem { Type = CuiElementType.LineBreak, DisplayName = "Line break" },
                    new ToolboxItem { Type = CuiElementType.Separator, DisplayName = "Separator" }
                }
            },
            new ToolboxGroup
            {
                GroupName = "Game-style controls",
                Items = new ObservableCollection<ToolboxItem>
                {
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "row", DisplayName = "Row (list item)" },
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "row_toggle", DisplayName = "Row with switch" },
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "checkbox", DisplayName = "Check box" },
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "row_tab", DisplayName = "Tab" },
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "mini", DisplayName = "Mini button" },
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "url", DisplayName = "Link" },
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "popper", DisplayName = "Pop-up selector" },
                    new ToolboxItem { Type = CuiElementType.Text, Preset = "section", DisplayName = "Section header" },
                    new ToolboxItem { Type = CuiElementType.Text, Preset = "note", DisplayName = "Note" },
                    new ToolboxItem { Type = CuiElementType.SearchBar, DisplayName = "Search bar" }
                }
            },
            new ToolboxGroup
            {
                GroupName = "Selection and lists",
                Items = new ObservableCollection<ToolboxItem>
                {
                    new ToolboxItem { Type = CuiElementType.ButtonMulti, DisplayName = "Multi-button" },
                    new ToolboxItem { Type = CuiElementType.Checks, DisplayName = "Checkbox group" },
                    new ToolboxItem { Type = CuiElementType.Radio, DisplayName = "Radio group" }
                }
            },
            new ToolboxGroup
            {
                GroupName = "Numbers and input",
                Items = new ObservableCollection<ToolboxItem>
                {
                    new ToolboxItem { Type = CuiElementType.Slider, DisplayName = "Slider" },
                    new ToolboxItem { Type = CuiElementType.Input, DisplayName = "Input box" },
                    new ToolboxItem { Type = CuiElementType.NumCounter, DisplayName = "Number counter" }
                }
            },
            new ToolboxGroup
            {
                GroupName = "Images and colors",
                Items = new ObservableCollection<ToolboxItem>
                {
                    new ToolboxItem { Type = CuiElementType.Image, DisplayName = "Image" },
                    new ToolboxItem { Type = CuiElementType.ColorCell, DisplayName = "Color cell" }
                }
            },
            new ToolboxGroup
            {
                GroupName = "Advanced",
                Items = new ObservableCollection<ToolboxItem>
                {
                    new ToolboxItem { Type = CuiElementType.Custom, DisplayName = "Custom control" },
                    new ToolboxItem { Type = CuiElementType.ListBegin, DisplayName = "List (repeat per item)" },
                    new ToolboxItem { Type = CuiElementType.CanvasBegin, DisplayName = "Canvas (place by position)" },
                    new ToolboxItem { Type = CuiElementType.PanelBegin, DisplayName = "Panel (rows, inside a canvas)" }
                }
            }
        };

        public ICommand UndoCommand { get; }
        public ICommand RedoCommand { get; }

        public bool CanUndo => _undoStack.Count > 0;
        public bool CanRedo => _redoStack.Count > 0;

        public ObservableCollection<CuiLineInfo> Lines { get; } = new ObservableCollection<CuiLineInfo>();

        public IDropTarget LineDropHandler { get; }

        /// <summary>导航视图（预览上方的 Navigation 打开时代替预览）：画布里能导航的元素和它们之间的连线。</summary>
        public CuiNavigationViewModel Navigation { get; }

        /// <summary>预览换成导航视图：画布里拖线连方向键导航。</summary>
        [ObservableProperty]
        private bool _isNavigationMode;

        public CuiVisualEditorViewModel()
        {
            Navigation = new CuiNavigationViewModel(this);
            UndoCommand = new RelayCommand(Undo, () => CanUndo);
            RedoCommand = new RelayCommand(Redo, () => CanRedo);
            LineDropHandler = new CuiLineDropHandler(this);
            CreateNewDocument();
        }

        partial void OnSelectedElementChanging(CuiElement oldValue, CuiElement newValue)
        {
            if (oldValue != null) oldValue.IsSelected = false;
        }

        partial void OnSelectedElementChanged(CuiElement value)
        {
            if (value != null)
            {
                value.IsSelected = true;
                SelectedLine = null;
            }
            if (!_replacingSelection)
                ResetSelectionTo(value);
            NotifyCanvasState();
        }

        partial void OnRootElementChanged(CuiElement value)
        {
            SetLocalize(value);
            SelectedLine = null;
            RefreshLines();
            UpdateXmlSource();
            OnPropertyChanged(nameof(IsCanvasLayout));
            OnPropertyChanged(nameof(IsFlowLayout));
        }

        /// <summary>窗口按位置布局（预览上方的切换按钮绑这个）。改它会转换现有内容，见 <see cref="SetWindowLayout"/>。</summary>
        public bool IsCanvasLayout
        {
            get => RootElement?.Layout == CuiWindowLayout.Canvas;
            set
            {
                if (value != IsCanvasLayout)
                    SetWindowLayout(value ? CuiWindowLayout.Canvas : CuiWindowLayout.Flow);
            }
        }

        /// <summary>窗口按流式布局。</summary>
        public bool IsFlowLayout
        {
            get => !IsCanvasLayout;
            set
            {
                if (value)
                    IsCanvasLayout = false;
            }
        }

        /// <summary>
        /// 切换窗口的布局方式，现有内容尽量保持看到的样子：
        /// 流式 → 按位置：每个元素按现在排出来的位置填上 X、Y（左上角锚点）；换行和行对齐标记删掉（按位置布局里没有"行"）；
        /// 直接放在窗口里的列表区套进一块流式面板（列表区要放在面板里），面板大小取列表区现在占的范围（按示例项数）。
        /// 按位置 → 流式：直接放在窗口里的元素按从上到下、从左到右排好，上下错开的地方插换行；X、Y、锚点、手动导航清掉（流式里不用）。
        /// 画布、面板里面的内容不动。可以撤销。
        /// </summary>
        public void SetWindowLayout(CuiWindowLayout layout)
        {
            if (RootElement == null || RootElement.Layout == layout)
                return;

            SaveUndoState();
            if (layout == CuiWindowLayout.Canvas)
                ConvertToCanvas();
            else
                ConvertToFlow();

            RootElement.Layout = layout;
            SelectedElement = RootElement;
            RefreshLines();
            UpdateXmlSource();
            IsDirty = true;
            OnPropertyChanged(nameof(IsCanvasLayout));
            OnPropertyChanged(nameof(IsFlowLayout));
        }

        private void ConvertToCanvas()
        {
            var children = RootElement.Children;
            Rect content = CuiCanvasGeometry.WindowContent(RootElement);

            // 先按流式算出现在每个元素在哪（包括列表区的示例项），再改结构。
            var positions = new Dictionary<CuiElement, Rect>();
            var ghostBounds = new List<(CuiElement Element, Rect Rect)>();
            foreach (CuiLineInfo line in CuiPreviewRenderer.ComputeWindowLines(RootElement))
            {
                foreach (CuiElement element in line.Elements)
                {
                    Size size = line.Sizes.TryGetValue(element, out Size s) ? s : default;
                    positions[element] = new Rect(line.Positions[element], size);
                }

                foreach ((CuiElement ghost, Point at, Size size) in line.Ghosts)
                    ghostBounds.Add((ghost, new Rect(at, size)));
            }

            Rect RelativeTo(Rect r) => new Rect(r.X - content.X, r.Y - content.Y, r.Width, r.Height);

            var rebuilt = new List<CuiElement>();
            for (int i = 0; i < children.Count; i++)
            {
                CuiElement child = children[i];
                CuiElementType type = child.ElementType;
                if (type == CuiElementType.LineBreak || CuiElement.IsMarker(type))
                    continue;

                if (type == CuiElementType.ListBegin || CuiElement.IsRegionBegin(type))
                {
                    int end = CuiLineLayout.FindRegionEnd(children, i, children.Count);
                    var range = children.Skip(i).Take(end - i + 1).ToList();
                    if (type == CuiElementType.ListBegin)
                    {
                        // 列表区占的范围：里面元素的位置加上它们的示例项（示例项和元素同一批，算整体外框）。
                        Rect bounds = Rect.Empty;
                        foreach (CuiElement e in range)
                        {
                            if (positions.TryGetValue(e, out Rect r) && r.Width > 0 && !CuiElement.IsListMarker(e.ElementType))
                                bounds.Union(r);
                        }

                        foreach ((CuiElement ghost, Rect g) in ghostBounds)
                        {
                            if (range.Contains(ghost) && g.Width > 0)
                                bounds.Union(g);
                        }

                        Rect at = bounds.IsEmpty ? new Rect(content.X, content.Y, content.Width, 24) : RelativeTo(bounds);
                        var panel = new CuiElement(CuiElementType.PanelBegin) { Parent = RootElement, X = Math.Round(Math.Max(0, at.X)), Y = Math.Round(Math.Max(0, at.Y)) };
                        panel.Width = Math.Max(24, Math.Round(content.Width - panel.X));
                        panel.Height = Math.Max(24, Math.Round(at.Height));
                        panel.Name = "ListPanel" + (i + 1);
                        rebuilt.Add(panel);
                        rebuilt.AddRange(range);
                        rebuilt.Add(new CuiElement(CuiElementType.PanelEnd) { Parent = RootElement });
                        EnsureUniqueElementName(panel);
                    }
                    else
                    {
                        if (positions.TryGetValue(child, out Rect r))
                            PlaceAt(child, RelativeTo(r));
                        rebuilt.AddRange(range);
                    }

                    i = end;
                    continue;
                }

                if (positions.TryGetValue(child, out Rect rect))
                    PlaceAt(child, RelativeTo(rect));
                rebuilt.Add(child);
            }

            ReplaceChildren(rebuilt);
        }

        // 一个一个移除再加回：Clear 发的是 Reset，拿不到旧元素，预览和导航视图退订不了它们的事件。
        private void ReplaceChildren(List<CuiElement> rebuilt)
        {
            var children = RootElement.Children;
            for (int i = children.Count - 1; i >= 0; i--)
                children.RemoveAt(i);
            foreach (CuiElement e in rebuilt)
                children.Add(e);
        }

        private static void PlaceAt(CuiElement element, Rect rect)
        {
            element.Anchor = CuiAnchor.TopLeft;
            element.X = Math.Round(rect.X);
            element.Y = Math.Round(rect.Y);
        }

        private void ConvertToFlow()
        {
            var children = RootElement.Children;
            Size size = CuiCanvasGeometry.InnerSize(RootElement);

            // 直接放在窗口里的一个个单位（画布、面板连同里面的内容是一个单位），按现在的位置从上到下、从左到右排。
            var units = new List<(Rect Rect, List<CuiElement> Elements)>();
            for (int i = 0; i < children.Count; i++)
            {
                CuiElement child = children[i];
                int end = CuiElement.IsRegionBegin(child.ElementType) || child.ElementType == CuiElementType.ListBegin
                    ? CuiLineLayout.FindRegionEnd(children, i, children.Count)
                    : i;
                units.Add((CuiCanvasGeometry.RectIn(child, size), children.Skip(i).Take(end - i + 1).ToList()));
                i = end;
            }

            units.Sort((a, b) => a.Rect.Top != b.Rect.Top ? a.Rect.Top.CompareTo(b.Rect.Top) : a.Rect.Left.CompareTo(b.Rect.Left));

            // 先分行（上边比当前这一行的中线还低就算新的一行），再在每一行里按左边排，行与行之间插换行。
            var rows = new List<List<(Rect Rect, List<CuiElement> Elements)>>();
            double rowTop = double.NaN, rowBottom = double.NaN;
            foreach (var unit in units)
            {
                if (double.IsNaN(rowTop) || unit.Rect.Top >= rowTop + (rowBottom - rowTop) / 2)
                {
                    rows.Add(new List<(Rect, List<CuiElement>)>());
                    rowTop = unit.Rect.Top;
                    rowBottom = unit.Rect.Bottom;
                }
                else
                {
                    rowBottom = Math.Max(rowBottom, unit.Rect.Bottom);
                }

                rows[rows.Count - 1].Add(unit);
            }

            var rebuilt = new List<CuiElement>();
            foreach (var row in rows)
            {
                if (rebuilt.Count > 0)
                    rebuilt.Add(new CuiElement(CuiElementType.LineBreak) { Parent = RootElement });
                foreach ((Rect _, List<CuiElement> elements) in row.OrderBy(u => u.Rect.Left))
                {
                    // 流式里不用位置和手动导航（生成器会报错），只清直接放在窗口里的这一个；画布、面板里面的不动。
                    CuiElement head = elements[0];
                    head.X = 0;
                    head.Y = 0;
                    head.Anchor = CuiAnchor.TopLeft;
                    head.NaviUp = head.NaviDown = head.NaviLeft = head.NaviRight = "";
                    rebuilt.AddRange(elements);
                }
            }

            ReplaceChildren(rebuilt);
        }

        partial void OnSelectedLineChanging(CuiLineInfo oldValue, CuiLineInfo newValue)
        {
            if (oldValue != null)
                foreach (var el in oldValue.Elements)
                    el.IsLineSelected = false;
        }

        partial void OnSelectedLineChanged(CuiLineInfo value)
        {
            if (value != null)
            {
                foreach (var el in value.Elements)
                    el.IsLineSelected = true;
                SelectedElement = null;
            }
            OnPropertyChanged(nameof(SelectedLineAlign));
        }

        public CuiLineAlign SelectedLineAlign
        {
            get => SelectedLine?.Align ?? CuiLineAlign.Left;
            set
            {
                if (SelectedLine != null)
                    SetLineAlign(SelectedLine, value);
            }
        }

        /// <summary>选中的元素直接放在某块画布里：属性面板里才显示 X、Y、锚点，以及置顶、置底。</summary>
        public bool SelectedInCanvas => RootElement != null && SelectedElement != null
            && CuiCanvasGeometry.CanvasOf(RootElement, SelectedElement) != null;

        // 画布、导航相关的属性跟选中的元素以及它在树里的位置有关，选中变了、结构变了都要重新通知界面。
        private void NotifyCanvasState()
        {
            OnPropertyChanged(nameof(SelectedInCanvas));
            OnPropertyChanged(nameof(SelectedIsNavigationNode));
            OnPropertyChanged(nameof(NavigationChoices));
        }

        /// <summary>选中的元素直接放在画布里而且能导航：属性面板里才显示 Navigation 段。</summary>
        public bool SelectedIsNavigationNode => SelectedInCanvas && CuiNavigationPlanner.IsNode(SelectedElement, RootElement.Children);

        /// <summary>属性面板 Navigation 段四个下拉框的选项：自动、不导航，以及同一块画布里别的能导航、有名字的元素。</summary>
        public IReadOnlyList<CuiNavigationChoice> NavigationChoices
        {
            get
            {
                var choices = new List<CuiNavigationChoice>
                {
                    new CuiNavigationChoice("", "Automatic"),
                    new CuiNavigationChoice(CuiNavigationPlanner.None, "Stop here (None)"),
                };
                if (SelectedIsNavigationNode)
                {
                    foreach (CuiElement peer in NavigationPeers(SelectedElement))
                    {
                        string name = peer.Name?.Trim() ?? "";
                        if (name.Length > 0)
                            choices.Add(new CuiNavigationChoice(name, name));
                    }
                }

                return choices;
            }
        }

        /// <summary>和 <paramref name="element"/> 在同一块画布里、能导航的别的元素（按文档顺序）。</summary>
        private List<CuiElement> NavigationPeers(CuiElement? element)
        {
            CuiElement? root = RootElement;
            CuiElement? canvas = root == null ? null : CuiCanvasGeometry.CanvasOf(root, element);
            if (root == null || canvas == null)
                return new List<CuiElement>();
            return CuiCanvasGeometry.DirectChildren(root, canvas)
                .Where(c => c != element && CuiNavigationPlanner.IsNode(c, root.Children))
                .ToList();
        }

        partial void OnIsNavigationModeChanged(bool value)
        {
            if (value)
                Navigation.Rebuild();
        }

        /// <summary>
        /// 改一个方向的导航（导航视图右键、属性面板的 Navigation 段都走这里）。<paramref name="value"/> 为空是自动；
        /// <see cref="CuiNavigationPlanner.None"/> 是这个方向不导航；否则是同一块画布里另一个能导航的元素的名字，连成双向的，见 <see cref="LinkNavigation"/>。
        /// </summary>
        /// <returns>改了返回 true；没变化或者不能这么改（不在画布里、目标不对）返回 false，什么都不动。</returns>
        public bool SetNavigation(CuiElement? element, string direction, string? value)
        {
            value = value?.Trim() ?? "";
            if (value.Length == 0 || value == CuiNavigationPlanner.None)
                return ApplyNavigation(element, direction, value, null);

            CuiElement? target = NavigationPeers(element).FirstOrDefault(p => (p.Name?.Trim() ?? "") == value);
            return target != null && ApplyNavigation(element, direction, value, target);
        }

        /// <summary>
        /// 连一条手动导航：<paramref name="element"/> 按 <paramref name="direction"/> 到 <paramref name="target"/>，<paramref name="target"/> 按反方向回来（导航视图拖线）。
        /// 两头原来的手动连线、"不导航"都去掉，被顶掉的连线另一头退回自动，所以每个方向最多一条手动连线；连线记在发起的一方。
        /// 目标没名字时先起一个（连线按名字记）。
        /// </summary>
        public bool LinkNavigation(CuiElement element, string direction, CuiElement target)
        {
            if (element == null || target == null || element == target || !CuiNavigationPlanner.IsNode(element, RootElement.Children)
                || !NavigationPeers(element).Contains(target))
                return false;

            if (string.IsNullOrWhiteSpace(target.Name))
            {
                SaveUndoState();
                target.Name = $"{target.ElementType}{RootElement.Children.IndexOf(target) + 1}";
                EnsureUniqueElementName(target);
                if (!ApplyNavigation(element, direction, target.Name, target, undoSaved: true))
                    UpdateXmlSource();
                return true;
            }

            return ApplyNavigation(element, direction, target.Name.Trim(), target);
        }

        /// <summary>去掉一条手动连线（<paramref name="from"/> 按 <paramref name="direction"/> 到 <paramref name="to"/>，记在哪一头都算）。两头都退回自动。</summary>
        public bool RemoveNavigationLink(CuiElement from, string direction, CuiElement to)
        {
            if (from == null || to == null || RootElement == null)
                return false;

            string back = CuiNavigationPlanner.Opposite(direction);
            bool forward = Same(from.GetNavigation(direction), to.Name);
            bool reverse = Same(to.GetNavigation(back), from.Name);
            if (!forward && !reverse)
                return false;

            SaveUndoState();
            if (forward)
                from.SetNavigation(direction, "");
            if (reverse)
                to.SetNavigation(back, "");
            UpdateXmlSource();
            IsDirty = true;
            return true;
        }

        private static bool Same(string reference, string name)
            => !string.IsNullOrWhiteSpace(name) && string.Equals(reference?.Trim(), name.Trim(), StringComparison.Ordinal);

        private bool ApplyNavigation(CuiElement? element, string direction, string value, CuiElement? target, bool undoSaved = false)
        {
            if (element == null || RootElement == null || Array.IndexOf(CuiNavigationPlanner.Directions, direction) < 0
                || CuiCanvasGeometry.CanvasOf(RootElement, element) == null || !CuiNavigationPlanner.IsNode(element, RootElement.Children))
                return false;

            // 先算出要改成什么（同一处改多次以最后一次为准），和现在一样就什么都不做，也不记撤销。
            List<CuiElement> peers = NavigationPeers(element);
            var changes = new Dictionary<(CuiElement, string), string>();
            void ClearEndpoint(CuiElement x, string d)
            {
                changes[(x, d)] = "";
                string back = CuiNavigationPlanner.Opposite(d);
                foreach (CuiElement y in peers.Append(element))
                {
                    if (y != x && Same(y.GetNavigation(back), x.Name))
                        changes[(y, back)] = "";
                }
            }

            ClearEndpoint(element, direction);
            if (target != null)
                ClearEndpoint(target, CuiNavigationPlanner.Opposite(direction));
            if (value.Length > 0)
                changes[(element, direction)] = value;

            var effective = changes.Where(c => (c.Key.Item1.GetNavigation(c.Key.Item2)?.Trim() ?? "") != c.Value).ToList();
            if (effective.Count == 0)
                return false;

            if (!undoSaved)
                SaveUndoState();
            foreach (var change in effective)
                change.Key.Item1.SetNavigation(change.Key.Item2, change.Value);
            UpdateXmlSource();
            IsDirty = true;
            return true;
        }

        /// <summary>元素改名以后，导航里按旧名字指着它的跟着改；新名字为空时去掉这些连线（没名字就连不上）。</summary>
        public void RenameNavigationReferences(string? oldName, string? newName)
        {
            oldName = oldName?.Trim() ?? "";
            newName = newName?.Trim() ?? "";
            if (RootElement == null || oldName.Length == 0 || oldName == newName)
                return;

            foreach (CuiElement e in RootElement.Children)
            {
                foreach (string direction in CuiNavigationPlanner.Directions)
                {
                    if (Same(e.GetNavigation(direction), oldName))
                        e.SetNavigation(direction, newName);
                }
            }

            UpdateXmlSource();
        }

        /// <summary>导航里指着这些名字的都去掉（删元素以后）。</summary>
        private void ClearNavigationReferences(ICollection<string> names)
        {
            if (names.Count == 0)
                return;
            foreach (CuiElement e in RootElement.Children)
            {
                foreach (string direction in CuiNavigationPlanner.Directions)
                {
                    string reference = e.GetNavigation(direction)?.Trim() ?? "";
                    if (reference.Length > 0 && names.Contains(reference))
                        e.SetNavigation(direction, "");
                }
            }
        }

        public void RefreshLines()
        {
            Lines.Clear();
            if (RootElement == null) return;
            CollapseRedundantMarkers();
            // 只有列表区示例项的行不是真的行，不给行把手；按位置布局的窗口没有行（行样式标记放进去生成时会报错）。
            if (RootElement.Layout != CuiWindowLayout.Canvas)
            {
                foreach (var line in CuiPreviewRenderer.ComputeWindowLines(RootElement))
                {
                    if (!line.IsGhostOnly)
                        Lines.Add(line);
                }
            }
            NotifyCanvasState();
        }

        // 连续几个 LineStyle、DefaultLineStyle 只留最后一个（只有它起作用）；它和之前生效的对齐一样时也删掉。
        private void CollapseRedundantMarkers()
        {
            var children = RootElement.Children;
            var toRemove = new List<CuiElement>();
            // 为 null 表示对齐未知（列表前后），那里的行样式标记一律保留。
            CuiLineAlign? runningAlign = CuiLineAlign.Left;
            // 画布、面板各自从左对齐开始（运行时 BeginPanel 把面板设成 LEFT），结束后回到外面的对齐。
            var outer = new Stack<CuiLineAlign?>();
            int i = 0;
            while (i < children.Count)
            {
                CuiElementType type = children[i].ElementType;
                if (CuiElement.IsRegionBegin(type))
                {
                    outer.Push(runningAlign);
                    runningAlign = CuiLineAlign.Left;
                    i++;
                    continue;
                }

                if (CuiElement.IsRegionEnd(type))
                {
                    if (outer.Count > 0)
                        runningAlign = outer.Pop();
                    i++;
                    continue;
                }

                // 列表体会被重复执行，进去的对齐由体内的标记决定；列表结束后对齐取决于执行了几次，都不能拿来和后面的标记比较。
                if (CuiElement.IsListMarker(type))
                    runningAlign = null;

                if (!CuiElement.IsMarker(type))
                {
                    i++;
                    continue;
                }

                int j = i;
                while (j < children.Count && CuiElement.IsMarker(children[j].ElementType))
                    j++;

                for (int k = i; k < j - 1; k++)
                    toRemove.Add(children[k]);

                var last = children[j - 1];
                var lastAlign = last.ElementType == CuiElementType.DefaultLineStyle ? CuiLineAlign.Left : last.LineAlign;
                if (lastAlign == runningAlign)
                    toRemove.Add(last);
                else
                    runningAlign = lastAlign;

                i = j;
            }

            foreach (var el in toRemove)
                children.Remove(el);
        }

        public void SetLineAlign(CuiLineInfo line, CuiLineAlign align)
        {
            if (line == null || RootElement == null || line.Align == align) return;
            SaveUndoState();

            var nextLine = CuiPreviewRenderer.ComputeWindowLines(RootElement)
                .FirstOrDefault(l => l.StartIndex > line.EndIndex);
            if (nextLine != null)
            {
                if (nextLine.LeadingMarker == null)
                    EnsureExplicitMarker(nextLine, nextLine.Align);
            }
            else if (align != CuiLineAlign.Left && line.Elements.Count > 0)
            {
                // 最后一行：后面补一个 DefaultLineStyle 收回左对齐，否则之后加在末尾的元素也跟着这个对齐。
                var lastElement = line.Elements[line.Elements.Count - 1];
                int resetAt = RootElement.Children.IndexOf(lastElement) + 1;
                RootElement.Children.Insert(resetAt, new CuiElement(CuiElementType.DefaultLineStyle) { Parent = RootElement });
            }

            var children = RootElement.Children;
            if (line.LeadingMarker != null)
            {
                int idx = children.IndexOf(line.LeadingMarker);
                children.RemoveAt(idx);
                children.Insert(idx, CreateMarker(align));
            }
            else
            {
                children.Insert(line.StartIndex, CreateMarker(align));
            }

            SelectedLine = null;
            RefreshLines();
            UpdateXmlSource();
            IsDirty = true;
        }

        public void MoveLine(CuiLineInfo source, int targetIndexInLines)
        {
            if (source == null || RootElement == null || source.Elements.Count == 0) return;
            var linesSnapshot = Lines.ToList();
            int sourceIndex = linesSnapshot.IndexOf(source);
            if (sourceIndex < 0) return;
            if (targetIndexInLines == sourceIndex || targetIndexInLines == sourceIndex + 1) return;
            // 列表区里有换行时一行只是列表区的一部分（开头、结尾在别的行），挪走会拆散列表区。
            if (!ListMarkersPaired(source.Elements)) return;

            SaveUndoState();
            SelectedLine = null;

            var nextLine = linesSnapshot.ElementAtOrDefault(sourceIndex + 1);
            var targetLine = targetIndexInLines >= 0 && targetIndexInLines < linesSnapshot.Count
                ? linesSnapshot[targetIndexInLines]
                : null;

            // 先给挪动会影响到对齐的几行写上明确的行样式，挪完各行的对齐不变。
            EnsureExplicitMarker(source, source.Align);
            if (nextLine != null) EnsureExplicitMarker(nextLine, nextLine.Align);
            if (targetLine != null) EnsureExplicitMarker(targetLine, targetLine.Align);

            var children = RootElement.Children;
            var moveSet = new List<CuiElement> { source.LeadingMarker };
            moveSet.AddRange(source.Elements);

            foreach (var el in moveSet)
                children.Remove(el);

            int insertAt = targetLine?.LeadingMarker != null
                ? children.IndexOf(targetLine.LeadingMarker)
                : children.Count;
            if (insertAt < 0) insertAt = children.Count;

            foreach (var el in moveSet)
                children.Insert(insertAt++, el);

            RefreshLines();
            UpdateXmlSource();
            IsDirty = true;
        }

        private static bool ListMarkersPaired(IEnumerable<CuiElement> elements)
        {
            int depth = 0;
            foreach (CuiElement e in elements)
            {
                if (e.ElementType == CuiElementType.ListBegin)
                    depth++;
                else if (e.ElementType == CuiElementType.ListEnd && --depth < 0)
                    return false;
            }

            return depth == 0;
        }

        private void EnsureExplicitMarker(CuiLineInfo line, CuiLineAlign align)
        {
            if (line.LeadingMarker != null || line.Elements.Count == 0) return;
            var marker = CreateMarker(align);
            int insertAt = RootElement.Children.IndexOf(line.Elements[0]);
            RootElement.Children.Insert(insertAt, marker);
            line.LeadingMarker = marker;
        }

        private CuiElement CreateMarker(CuiLineAlign align)
        {
            if (align == CuiLineAlign.Left)
                return new CuiElement(CuiElementType.DefaultLineStyle) { Parent = RootElement };
            return new CuiElement(CuiElementType.LineStyle) { LineAlign = align, Parent = RootElement };
        }

        /// <summary>视图模型类上的公开属性（名字、类型），Bindings 页的下拉菜单用；调用 <see cref="RefreshViewModelProperties"/> 更新。</summary>
        public List<(string Name, string Type)> ViewModelProperties { get; private set; } = new List<(string Name, string Type)>();

        /// <summary>重新读视图模型类的源文件。文件还没保存、没设视图模型或找不到源文件时清空。</summary>
        public void RefreshViewModelProperties()
        {
            ViewModelProperties = new List<(string Name, string Type)>();
            string type = RootElement?.ViewModel;
            if (string.IsNullOrWhiteSpace(type) || string.IsNullOrEmpty(FilePath))
                return;
            string source = CuiViewModelSync.FindSource(FilePath, type);
            if (source != null)
                ViewModelProperties = CuiViewModelSync.ListProperties(source, CuiViewModelSync.ShortName(type));
        }

        /// <summary>元素是不是在某个列表区（ListBegin 和 ListEnd 之间）里：那里的绑定默认指向数据项而不是视图模型。</summary>
        public bool IsInsideList(CuiElement element)
        {
            int depth = 0;
            foreach (CuiElement child in RootElement.Children)
            {
                if (child == element)
                    return depth > 0;
                if (child.ElementType == CuiElementType.ListBegin) depth++;
                else if (child.ElementType == CuiElementType.ListEnd && depth > 0) depth--;
            }
            return false;
        }

        public void CreateNewDocument()
        {
            RootElement = new CuiElement(CuiElementType.Window);
            SelectedElement = RootElement;
            FilePath = null;
            IsDirty = false;
            _loadFailed = false;
            LoadError = null;
            ClearUndo();
        }

        /// <summary>
        /// 上次读文件或应用源码失败的原因（XML 写错、数值写错、不认识的元素）；成功时为 null。
        /// 打开的文件读不出来时编辑器不往它上面存，免得一个空窗口覆盖掉原文件。
        /// </summary>
        public string? LoadError { get; private set; }

        private bool _loadFailed;

        // 上一次序列化的结果：属性面板改值时，绑定已经先把新值写进元素，撤销要存的是改之前的这一份。
        private string _committedXml = "";

        private void ClearUndo()
        {
            _undoStack.Clear();
            _redoStack.Clear();
            NotifyUndoState();
        }

        private void NotifyUndoState()
        {
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            (UndoCommand as IRelayCommand)?.NotifyCanExecuteChanged();
            (RedoCommand as IRelayCommand)?.NotifyCanExecuteChanged();
        }

        /// <summary>
        /// 加一个元素（放在选中的元素后面）；<paramref name="preset"/> 是工具箱里"原版风格控件"那一组的预设（皮肤、尺寸、文字样式）。
        /// 画布里按位置放：列表区自动套一个流式面板，换行、行样式放不进去（返回原因，什么都不加）。
        /// </summary>
        partial void OnFilePathChanged(string value)
        {
            SetLocalize(RootElement);
            RefreshLines();
        }

        // 预览按项目里的 .clang 显示 &&key，排版估算文字大小也按显示出来的文案。
        private void SetLocalize(CuiElement root)
        {
            if (root == null)
                return;

            ClangKeyCatalog? catalog = string.IsNullOrEmpty(FilePath) ? null : ClangKeyCatalog.ForCuiFile(FilePath);
            root.Localize = catalog == null
                ? null
                : raw => CradleLoader.Localization.LocalizedString.TryGetKey(raw, out string key) && catalog.TryGet(key, out string text) ? text : raw;
        }

        public string? AddElement(CuiElementType type, string preset)
        {
            if (type == CuiElementType.Window) return null;

            int insertIndex = RootElement.Children.Count;
            int selectedIndex = SelectedElement != null && SelectedElement != RootElement
                ? RootElement.Children.IndexOf(SelectedElement)
                : -1;
            if (selectedIndex >= 0)
                insertIndex = selectedIndex + 1;

            bool inCanvas = CuiCanvasGeometry.CanvasAt(RootElement, insertIndex) != null;
            if (inCanvas && (type == CuiElementType.LineBreak || CuiElement.IsMarker(type)))
                return "A canvas places elements by X and Y, so line breaks and line styles don't apply there. Add a Panel to the canvas and put rows in it.";

            SaveUndoState();
            SelectedLine = null;

            var elem = new CuiElement(type) { Parent = RootElement };
            ApplyPreset(elem, preset);
            bool isLayoutElement = type == CuiElementType.LineBreak || type == CuiElementType.Separator || CuiElement.IsListMarker(type);
            if (!isLayoutElement)
                elem.Name = $"{PresetName(type, preset)}{RootElement.Children.Count + 1}";

            // 列表区不能直接放在画布里（生成时报错）：先放一个流式面板，列表区放进面板。
            if (inCanvas && type == CuiElementType.ListBegin)
            {
                var panel = new CuiElement(CuiElementType.PanelBegin) { Parent = RootElement, X = 8, Y = 8 };
                panel.Name = $"Panel{RootElement.Children.Count + 1}";
                RootElement.Children.Insert(insertIndex, panel);
                RootElement.Children.Insert(insertIndex + 1, new CuiElement(CuiElementType.PanelEnd) { Parent = RootElement });
                EnsureUniqueElementName(panel);
                insertIndex++;
            }

            RootElement.Children.Insert(insertIndex, elem);
            // 列表区、画布、流式面板成对出现：放下开头时紧跟着放一个结尾；选中开头再加元素，元素就放进里面。
            if (type == CuiElementType.ListBegin || CuiElement.IsRegionBegin(type))
                RootElement.Children.Insert(insertIndex + 1, new CuiElement(CuiElement.EndOf(type)) { Parent = RootElement });
            // 直接放进画布的新元素离左上角 8 像素（同网格），不贴着画布的边。
            if (CuiCanvasGeometry.CanvasOf(RootElement, elem) != null)
            {
                elem.X = 8;
                elem.Y = 8;
            }
            if (!isLayoutElement)
                EnsureUniqueElementName(elem);
            SelectedElement = type == CuiElementType.ListBegin ? elem : isLayoutElement ? RootElement : elem;
            RefreshLines();
            UpdateXmlSource();
            IsDirty = true;
            return null;
        }

        // 原版页面里的常用样式：行、开关、页签……用的是原版皮肤（见 CuiSkinCatalog）；分区标题和说明文字照模组管理页的参数。
        private static void ApplyPreset(CuiElement e, string preset)
        {
            switch (preset)
            {
                case "row": e.Skin = "row"; e.Width = 360; e.Height = 26; e.Text = "Row"; break;
                case "row_toggle": e.Skin = "row_toggle"; e.Width = 360; e.Height = 28; e.Text = "Option"; break;
                case "checkbox": e.Skin = "checkbox"; e.Width = 200; e.Height = 28; e.Text = "Option"; break;
                case "row_tab": e.Skin = "row_tab"; e.Width = 120; e.Height = 30; e.Text = "Tab"; break;
                case "mini": e.Skin = "mini"; e.Width = 80; e.Height = 22; e.Text = "Mini"; break;
                case "url": e.Skin = "url"; e.Width = 160; e.Height = 24; e.Text = "Link"; break;
                case "popper": e.Skin = "popper"; e.Width = 200; e.Height = 28; e.Text = "Choose"; break;
                case "section":
                    e.Text = "Section"; e.FullWidth = true; e.Height = 24; e.Size = 16; e.Radius = 4; e.MarginX = 12; e.Color = "383838FF";
                    break;
                case "note":
                    e.Text = "Note"; e.FullWidth = true; e.Height = 20; e.Size = 13; e.Radius = 3; e.MarginX = 18; e.Color = "383838FF";
                    break;
            }
        }

        private static string PresetName(CuiElementType type, string preset) => preset switch
        {
            "row" => "Row",
            "row_toggle" => "Switch",
            "checkbox" => "Check",
            "row_tab" => "Tab",
            "mini" => "Mini",
            "url" => "Link",
            "popper" => "Selector",
            "section" => "Section",
            "note" => "Note",
            _ when type == CuiElementType.CanvasBegin => "Canvas",
            _ when type == CuiElementType.PanelBegin => "Panel",
            _ => type.ToString(),
        };

        /// <summary>名字和别的元素重了（或是 None）时加 "_0"、"_1"…… 直到不重。</summary>
        public void EnsureUniqueElementName(CuiElement element)
        {
            if (element == null || RootElement == null || string.IsNullOrEmpty(element.Name)) return;

            var otherNames = new HashSet<string>(
                RootElement.Children
                    .Where(c => c != element && !string.IsNullOrEmpty(c.Name))
                    .Select(c => c.Name));
            // "None" 在导航里表示"不导航"，不能当元素名。
            otherNames.Add(CuiNavigationPlanner.None);

            element.Name = MakeUnique(element.Name, otherNames);
        }

        /// <summary>
        /// 和文档里已经绑定的回调方法名重了时加 "_0"、"_1"……，免得两个不相干的回调起了一样的默认名、共用一个方法。
        /// </summary>
        public string EnsureUniqueCallbackName(string baseName)
        {
            if (string.IsNullOrEmpty(baseName) || RootElement == null) return baseName;

            var boundNames = new HashSet<string>();
            void Collect(CuiElement e)
            {
                foreach (var hook in e.CallbackHooks)
                    if (hook.IsBound) boundNames.Add(hook.MethodName);
            }
            Collect(RootElement);
            foreach (var child in RootElement.Children)
                Collect(child);

            return MakeUnique(baseName, boundNames);
        }

        // 被占用时加 "_0"、"_1"…… 直到不重；没重时原样返回。
        private static string MakeUnique(string baseName, ICollection<string> taken)
        {
            if (!taken.Contains(baseName)) return baseName;

            for (int i = 0; ; i++)
            {
                string candidate = $"{baseName}_{i}";
                if (!taken.Contains(candidate)) return candidate;
            }
        }

        public void DeleteElement(CuiElement element)
        {
            if (element == null || element == RootElement) return;
            SaveUndoState();
            SelectedLine = null;
            if (element.Parent != null)
            {
                // 删掉的元素（画布、面板连同里面的）不在了，导航里指着它们的也去掉，免得生成时报"指向不存在的元素"。
                var before = element.Parent.Children.ToList();
                RemoveWithPair(element.Parent.Children, element);
                var removed = new HashSet<string>(before.Except(element.Parent.Children)
                    .Select(e => e.Name?.Trim() ?? "").Where(n => n.Length > 0), StringComparer.Ordinal);
                ClearNavigationReferences(removed);
            }
            SelectedElement = RootElement;
            RefreshLines();
            UpdateXmlSource();
            IsDirty = true;
        }

        // 成对的开头连同结尾一起删：画布、面板连同里面的元素；列表区只删开头和结尾，里面的元素留下。
        // 找不到配对的结尾时只删这一个。
        private static void RemoveWithPair(IList<CuiElement> children, CuiElement element)
        {
            int from = children.IndexOf(element);
            if (from < 0)
                return;

            // 删结尾就当删配对的开头：结尾单独删掉会留下不配对的开头，生成时报错。
            if (CuiElement.IsRegionEnd(element.ElementType) || element.ElementType == CuiElementType.ListEnd)
            {
                int begin = FindPairBegin(children, from);
                if (begin >= 0)
                {
                    RemoveWithPair(children, children[begin]);
                    return;
                }
            }

            CuiElementType type = element.ElementType;
            bool isBegin = CuiElement.IsRegionBegin(type) || type == CuiElementType.ListBegin;
            int end = isBegin ? CuiLineLayout.FindRegionEnd(children, from, children.Count) : -1;
            if (!isBegin || end <= from || children[end].ElementType != CuiElement.EndOf(type))
            {
                children.RemoveAt(from);
            }
            else if (type == CuiElementType.ListBegin)
            {
                // 先删后面的结尾，前面的下标才不会错位。
                children.RemoveAt(end);
                children.RemoveAt(from);
            }
            else
            {
                for (int i = end; i >= from; i--)
                    children.RemoveAt(i);
            }
        }

        /// <summary>和 <paramref name="endIndex"/> 处的结尾配对的开头的下标；找不到时为 -1。</summary>
        private static int FindPairBegin(IList<CuiElement> children, int endIndex)
        {
            int depth = 0;
            for (int k = endIndex; k >= 0; k--)
            {
                CuiElementType t = children[k].ElementType;
                if (CuiElement.IsRegionEnd(t) || t == CuiElementType.ListEnd)
                    depth++;
                else if (CuiElement.IsRegionBegin(t) || t == CuiElementType.ListBegin)
                {
                    depth--;
                    if (depth == 0)
                        return k;
                }
            }

            return -1;
        }

        /// <summary>
        /// 方向键微调画布里的元素：挪 <paramref name="move"/> 像素。和它连成一组的（一排页签、一列勾选框……，见 <see cref="CuiCanvasGeometry.GroupOf"/>）一起挪，
        /// <paramref name="single"/> 时只挪它自己。不吸附（吸附只在拖动时做）；不在画布里时不动。
        /// </summary>
        public void Nudge(CuiElement element, Vector move, bool single = false)
        {
            if (element == null || RootElement == null) return;
            CuiElement? canvas = CuiCanvasGeometry.CanvasOf(RootElement, element);
            if (canvas == null) return;

            // 先定下哪几个一起挪：挪了一个以后再找组，挪动中的位置会让别的连不上。
            List<CuiElement> members = single ? new List<CuiElement> { element } : CuiCanvasGeometry.GroupOf(RootElement, element);
            SaveUndoState();
            Size size = CuiCanvasGeometry.InnerSize(canvas);
            var rects = members.Select(m => CuiCanvasGeometry.RectIn(m, size)).ToList();
            for (int i = 0; i < members.Count; i++)
            {
                Rect r = rects[i];
                r.Offset(move);
                CuiCanvasGeometry.Apply(members[i], r, size, resize: false);
            }

            MarkDirty();
        }

        /// <summary>
        /// 改锚点。元素在画布里的位置不动：先按旧锚点算出它占的区域，换了锚点后再反算 X、Y，所以数值会变、位置不变。
        /// 不在画布里时只改锚点（运行时不起作用，但保存下来）。
        /// </summary>
        public void SetAnchor(CuiElement element, CuiAnchor anchor)
        {
            if (element == null || RootElement == null || element.Anchor == anchor) return;
            CuiElement? canvas = CuiCanvasGeometry.CanvasOf(RootElement, element);
            SaveUndoState();
            if (canvas == null)
            {
                element.Anchor = anchor;
            }
            else
            {
                Size size = CuiCanvasGeometry.InnerSize(canvas);
                Rect r = CuiCanvasGeometry.RectIn(element, size);
                // 画布里 FullWidth 的宽度是"从 X 到画布右边"，换了锚点以后这个基准就变了，所以先固定成当前的宽度，位置才不会跳。
                if ((element.ElementType == CuiElementType.Text || element.ElementType == CuiElementType.Button) && element.FullWidth)
                {
                    element.FullWidth = false;
                    element.Width = r.Width;
                }
                element.Anchor = anchor;
                CuiCanvasGeometry.Apply(element, r, size, resize: false);
            }
            MarkDirty();
        }

        /// <summary>
        /// 置顶：挪到所在画布的结尾之前（后声明的在前面）。只对直接放在画布里的元素；画布、面板的开头连同里面的内容一起挪，
        /// 和它连成一组的（见 <see cref="CuiCanvasGeometry.GroupOf"/>）整组一起挪，组内先后不变。
        /// </summary>
        public void BringToFront(CuiElement element) => MoveWithinCanvas(element, toFront: true);

        /// <summary>置底：挪到所在画布的开头之后。</summary>
        public void SendToBack(CuiElement element) => MoveWithinCanvas(element, toFront: false);

        private void MoveWithinCanvas(CuiElement element, bool toFront)
        {
            if (element == null || RootElement == null) return;
            var children = RootElement.Children;
            CuiElement? canvas = CuiCanvasGeometry.CanvasOf(RootElement, element);
            if (canvas == null) return;

            // 按位置布局的窗口本身就是画布：开头在第一个元素之前，结尾在最后一个之后。
            bool window = canvas.ElementType == CuiElementType.Window;
            int canvasBegin = window ? -1 : children.IndexOf(canvas);
            int canvasEnd = window ? children.Count : CuiLineLayout.FindRegionEnd(children, canvasBegin, children.Count);

            // 要挪的：整组（不成组时就是它自己），画布、面板连同里面的内容（开头到结尾）；按文档顺序。
            // 直接放在画布里的列表区（手写的，生成时会报错）也整个挪，不拆开开头和结尾。
            var block = new List<CuiElement>();
            foreach (CuiElement member in CuiCanvasGeometry.GroupOf(RootElement, element))
            {
                int from = children.IndexOf(member);
                if (member.ElementType == CuiElementType.ListEnd)
                {
                    int begin = FindPairBegin(children, from);
                    if (begin < 0) return;
                    from = begin;
                }

                int to = CuiElement.IsRegionBegin(children[from].ElementType) || children[from].ElementType == CuiElementType.ListBegin
                    ? CuiLineLayout.FindRegionEnd(children, from, children.Count)
                    : from;
                // 没配对上的开头（FindRegionEnd 返回最后一个下标）会超出画布：不挪。
                if (to >= canvasEnd) return;
                block.AddRange(children.Skip(from).Take(to - from + 1).Where(e => !block.Contains(e)));
            }

            // 已经在最前或最后的不动，也不记撤销。
            var inside = children.Skip(canvasBegin + 1).Take(canvasEnd - canvasBegin - 1).ToList();
            var others = inside.Where(e => !block.Contains(e)).ToList();
            if ((toFront ? others.Concat(block) : block.Concat(others)).SequenceEqual(inside))
                return;

            SaveUndoState();
            // 先都拿出来，段内顺序不变。
            foreach (CuiElement el in block)
                children.Remove(el);

            // 拿走之后画布的下标变了，重新找。
            int insertAt;
            if (window)
            {
                insertAt = toFront ? children.Count : 0;
            }
            else
            {
                canvasBegin = children.IndexOf(canvas);
                insertAt = toFront
                    ? CuiLineLayout.FindRegionEnd(children, canvasBegin, children.Count)
                    : canvasBegin + 1;
            }
            foreach (var el in block)
                children.Insert(insertAt++, el);

            SelectedElement = element;
            RefreshLines();
            UpdateXmlSource();
            IsDirty = true;
        }

        private void SaveUndoState()
        {
            if (_isUndoRedoing) return;
            UpdateXmlSource();
            _undoStack.Push(XmlSource);
            _redoStack.Clear();
            NotifyUndoState();
        }

        public void Undo() => ExecuteUndoRedo(_undoStack, _redoStack);

        public void Redo() => ExecuteUndoRedo(_redoStack, _undoStack);

        private void ExecuteUndoRedo(Stack<string> fromStack, Stack<string> toStack)
        {
            if (fromStack.Count == 0) return;
            _isUndoRedoing = true;
            try
            {
                UpdateXmlSource();
                toStack.Push(XmlSource);
                XmlSource = fromStack.Pop();
                TryParseXmlSource();
                NotifyUndoState();
            }
            finally
            {
                _isUndoRedoing = false;
            }
        }

        public void UpdateXmlSource()
        {
            if (RootElement == null)
            {
                XmlSource = "";
                return;
            }
            var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), RootElement.ToXml());
            XmlSource = doc.ToString();
            _committedXml = XmlSource;
        }

        /// <summary>把源码页的改动应用到元素树，成功时记一步撤销（撤回到应用前）。读不出来时返回 false，什么都不动。</summary>
        public bool ApplyXmlSource()
        {
            string before = _committedXml;
            bool hadContent = !_loadFailed;
            if (!TryParseXmlSource())
                return false;
            if (hadContent && !_isUndoRedoing)
            {
                _undoStack.Push(before);
                _redoStack.Clear();
                NotifyUndoState();
            }

            return true;
        }

        public bool TryParseXmlSource()
        {
            try
            {
                var doc = XDocument.Parse(XmlSource);
                var root = CuiElement.FromXml(doc.Root);
                if (root == null || root.ElementType != CuiElementType.Window)
                    throw new InvalidDataException($"The root element must be <Window>, not <{doc.Root?.Name.LocalName}>.");
                RootElement = root;
                SelectedElement = root;
                IsDirty = true;
                LoadError = null;
                _loadFailed = false;
                return true;
            }
            catch (Exception ex) when (ex is System.Xml.XmlException || ex is FormatException || ex is InvalidDataException || ex is OverflowException)
            {
                LoadError = ex.Message;
                return false;
            }
        }

        /// <summary>读文件。<paramref name="keepUndo"/> 为 true 时载入前的内容记一步撤销（照 VS 重新载入 .cs 的做法），载入前或载入后读不出来时照样清空撤销。</summary>
        public void LoadFromFile(string path, bool keepUndo = false)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            string? before = null;
            if (keepUndo && !_loadFailed && RootElement != null)
            {
                UpdateXmlSource();
                before = XmlSource;
            }

            var content = File.ReadAllText(path, Encoding.UTF8);
            XmlSource = content;
            FilePath = path;
            _loadFailed = !TryParseXmlSource();
            IsDirty = false;
            if (before != null && !_loadFailed)
            {
                _undoStack.Push(before);
                _redoStack.Clear();
                NotifyUndoState();
            }
            else
            {
                ClearUndo();
            }

            // 读不出来时源码页显示原文，可以改了再应用。
            if (_loadFailed)
                XmlSource = content;
        }

        /// <summary>不能存盘的原因：打开时没读出来的文件（<see cref="LoadError"/>）不写，免得覆盖原文。能存时为 null。</summary>
        public string? SaveBlockedReason(string path)
            => _loadFailed ? $"{Path.GetFileName(path)} couldn't be read ({LoadError}), so it isn't saved over. Fix the XML in the Source panel and use Run > Apply source changes first." : null;

        /// <summary>另存一份到 <paramref name="path"/>，编辑器还是编辑原来的文件（VS 的"保存副本"）。</summary>
        public void SaveCopyToFile(string path)
        {
            if (SaveBlockedReason(path) is string reason)
                throw new InvalidOperationException(reason);
            UpdateXmlSource();
            SafeFile.WriteAllText(path, XmlSource, Encoding.UTF8);
        }

        /// <summary>写盘，之后编辑的就是 <paramref name="path"/>。不能存时（<see cref="SaveBlockedReason"/>）抛 <see cref="InvalidOperationException"/>，原文件保持原样。</summary>
        public void SaveToFile(string path)
        {
            if (SaveBlockedReason(path) is string reason)
                throw new InvalidOperationException(reason);
            UpdateXmlSource();
            SafeFile.WriteAllText(path, XmlSource, Encoding.UTF8);
            FilePath = path;
            IsDirty = false;
        }

        public void MarkDirty()
        {
            IsDirty = true;
            RefreshLines();
            UpdateXmlSource();
        }

        /// <summary>属性面板开始改一个值时调：绑定已经把新值写进元素了，存的是改之前序列化的那一份。</summary>
        public void SaveStateBeforePropertyChange()
        {
            if (_isUndoRedoing) return;
            _undoStack.Push(_committedXml);
            _redoStack.Clear();
            NotifyUndoState();
        }
    }

    public class ToolboxGroup
    {
        public string GroupName { get; set; }
        public ObservableCollection<ToolboxItem> Items { get; set; } = new ObservableCollection<ToolboxItem>();
    }

    public partial class ToolboxItem : ObservableObject
    {
        public CuiElementType Type { get; set; }
        public string DisplayName { get; set; }

        /// <summary>预设（皮肤、尺寸、文字样式），见 CuiVisualEditorViewModel.ApplyPreset；空表示元素的默认值。</summary>
        public string Preset { get; set; }
    }
}
