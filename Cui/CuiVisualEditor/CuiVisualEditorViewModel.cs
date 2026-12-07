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
using CradleToolkit.Localization;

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
                GroupName = Strings.Cui_BasicControls,
                Items = new ObservableCollection<ToolboxItem>
                {
                    new ToolboxItem { Type = CuiElementType.Button, DisplayName = Strings.Cui_Button },
                    new ToolboxItem { Type = CuiElementType.Text, DisplayName = Strings.Cui_Text },
                    new ToolboxItem { Type = CuiElementType.LineBreak, DisplayName = Strings.Cui_LineBreak },
                    new ToolboxItem { Type = CuiElementType.Separator, DisplayName = Strings.Cui_Separator }
                }
            },
            new ToolboxGroup
            {
                GroupName = Strings.Cui_GameStyleControls,
                Items = new ObservableCollection<ToolboxItem>
                {
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "row", DisplayName = Strings.Cui_RowListItem },
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "row_toggle", DisplayName = Strings.Cui_RowWithSwitch },
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "checkbox", DisplayName = Strings.Cui_CheckBox },
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "row_tab", DisplayName = Strings.Cui_Tab },
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "mini", DisplayName = Strings.Cui_MiniButton },
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "url", DisplayName = Strings.Cui_Link },
                    new ToolboxItem { Type = CuiElementType.Button, Preset = "popper", DisplayName = Strings.Cui_PopUpSelector },
                    new ToolboxItem { Type = CuiElementType.Text, Preset = "section", DisplayName = Strings.Cui_SectionHeader },
                    new ToolboxItem { Type = CuiElementType.Text, Preset = "note", DisplayName = Strings.Cui_Note },
                    new ToolboxItem { Type = CuiElementType.SearchBar, DisplayName = Strings.Cui_SearchBar }
                }
            },
            new ToolboxGroup
            {
                GroupName = Strings.Cui_SelectionAndLists,
                Items = new ObservableCollection<ToolboxItem>
                {
                    new ToolboxItem { Type = CuiElementType.ButtonMulti, DisplayName = Strings.Cui_MultiButton },
                    new ToolboxItem { Type = CuiElementType.Checks, DisplayName = Strings.Cui_CheckboxGroup },
                    new ToolboxItem { Type = CuiElementType.Radio, DisplayName = Strings.Cui_RadioGroup }
                }
            },
            new ToolboxGroup
            {
                GroupName = Strings.Cui_NumbersAndInput,
                Items = new ObservableCollection<ToolboxItem>
                {
                    new ToolboxItem { Type = CuiElementType.Slider, DisplayName = Strings.Cui_Slider },
                    new ToolboxItem { Type = CuiElementType.Input, DisplayName = Strings.Cui_InputBox },
                    new ToolboxItem { Type = CuiElementType.NumCounter, DisplayName = Strings.Cui_NumberCounter }
                }
            },
            new ToolboxGroup
            {
                GroupName = Strings.Cui_ImagesAndColors,
                Items = new ObservableCollection<ToolboxItem>
                {
                    new ToolboxItem { Type = CuiElementType.Image, DisplayName = Strings.Cui_Image },
                    new ToolboxItem { Type = CuiElementType.ColorCell, DisplayName = Strings.Cui_ColorCell }
                }
            },
            new ToolboxGroup
            {
                GroupName = Strings.Cui_Advanced,
                Items = new ObservableCollection<ToolboxItem>
                {
                    new ToolboxItem { Type = CuiElementType.Custom, DisplayName = Strings.Cui_CustomControl },
                    new ToolboxItem { Type = CuiElementType.ListBegin, DisplayName = Strings.Cui_ListRepeatPerItem },
                    new ToolboxItem { Type = CuiElementType.CanvasBegin, DisplayName = Strings.Cui_CanvasPlaceByPosition },
                    new ToolboxItem { Type = CuiElementType.PanelBegin, DisplayName = Strings.Cui_PanelRowsInsideACanvas }
                }
            }
        };

        public ICommand UndoCommand { get; }
        public ICommand RedoCommand { get; }

        public bool CanUndo => _undoStack.Count > 0;
        public bool CanRedo => _redoStack.Count > 0;

        public ObservableCollection<CuiLineInfo> Lines { get; } = new ObservableCollection<CuiLineInfo>();

        public IDropTarget LineDropHandler { get; }

        /// <summary>Navigation view (replaces the preview when Navigation above the preview is on): the navigable elements in canvases and the links between them.</summary>
        public CuiNavigationViewModel Navigation { get; }

        /// <summary>Switches the preview to the navigation view: drag wires in a canvas to link arrow-key navigation.</summary>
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

        /// <summary>Window uses positioned layout (the toggle above the preview binds to this). Changing it converts existing content; see <see cref="SetWindowLayout"/>.</summary>
        public bool IsCanvasLayout
        {
            get => RootElement?.Layout == CuiWindowLayout.Canvas;
            set
            {
                if (value != IsCanvasLayout)
                    SetWindowLayout(value ? CuiWindowLayout.Canvas : CuiWindowLayout.Flow);
            }
        }

        /// <summary>Window uses flow layout.</summary>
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
        /// Switches the window's layout, keeping existing content looking as close to the same as possible:
        /// flow → positioned: each element gets X and Y (top-left anchor) from where it is laid out now; line breaks and row alignment markers are removed (positioned layout has no "rows");
        /// list areas placed directly in the window are wrapped in a flow panel (list areas must be in a panel), sized to the area the list currently takes (with its sample entries).
        /// positioned → flow: elements placed directly in the window are ordered top to bottom, left to right, with line breaks where they shift vertically; X, Y, anchor and manual navigation are cleared (not used in flow).
        /// Content inside canvases and panels is left alone. Can be undone.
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

            // First compute where each element is now in flow layout (including list area samples), then change the structure.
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
                        // Area taken by a list area: the positions of its elements plus their sample entries (samples are in the same batch as the elements; take the overall bounding box).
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

        // Remove one by one and add back: Clear sends Reset, which has no old elements, so the preview and navigation view could not unsubscribe from their events.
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

            // Units placed directly in the window (a canvas or panel together with its content is one unit), ordered top to bottom, left to right by their current positions.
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

            // Split into rows first (a top edge below the current row's center line starts a new row), then order each row by left edge, inserting line breaks between rows.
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
                    // Flow layout does not use positions or manual navigation (the generator would report errors); only this element placed directly in the window is cleared; content inside canvases and panels is left alone.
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

        /// <summary>The selected element is placed directly in a canvas: only then does the property panel show X, Y, anchor, and Bring to front / Send to back.</summary>
        public bool SelectedInCanvas => RootElement != null && SelectedElement != null
            && CuiCanvasGeometry.CanvasOf(RootElement, SelectedElement) != null;

        // Canvas and navigation properties depend on the selected element and its place in the tree, so notify the UI again when the selection or structure changes.
        private void NotifyCanvasState()
        {
            OnPropertyChanged(nameof(SelectedInCanvas));
            OnPropertyChanged(nameof(SelectedIsNavigationNode));
            OnPropertyChanged(nameof(NavigationChoices));
        }

        /// <summary>The selected element is placed directly in a canvas and is navigable: only then does the property panel show the Navigation section.</summary>
        public bool SelectedIsNavigationNode => SelectedInCanvas && CuiNavigationPlanner.IsNode(SelectedElement, RootElement.Children);

        /// <summary>Options of the four dropdowns in the Navigation section of the property panel: automatic, stop here, and other navigable, named elements in the same canvas.</summary>
        public IReadOnlyList<CuiNavigationChoice> NavigationChoices
        {
            get
            {
                var choices = new List<CuiNavigationChoice>
                {
                    new CuiNavigationChoice("", Strings.Cui_Automatic),
                    new CuiNavigationChoice(CuiNavigationPlanner.None, Strings.Cui_StopHereNone),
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

        /// <summary>Other navigable elements in the same canvas as <paramref name="element"/> (in document order).</summary>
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
        /// Changes the navigation for one direction (both the navigation view's context menu and the Navigation section of the property panel come here). An empty <paramref name="value"/> is automatic;
        /// <see cref="CuiNavigationPlanner.None"/> means stop here in this direction; otherwise it is the name of another navigable element in the same canvas, linked both ways; see <see cref="LinkNavigation"/>.
        /// </summary>
        /// <returns>True when changed; false when nothing changed or the change is not allowed (not in a canvas, wrong target), in which case nothing is touched.</returns>
        public bool SetNavigation(CuiElement? element, string direction, string? value)
        {
            value = value?.Trim() ?? "";
            if (value.Length == 0 || value == CuiNavigationPlanner.None)
                return ApplyNavigation(element, direction, value, null);

            CuiElement? target = NavigationPeers(element).FirstOrDefault(p => (p.Name?.Trim() ?? "") == value);
            return target != null && ApplyNavigation(element, direction, value, target);
        }

        /// <summary>
        /// Links one manual navigation: <paramref name="element"/> leads to <paramref name="target"/> by <paramref name="direction"/>, and <paramref name="target"/> leads back by the opposite direction (dragging a wire in the navigation view).
        /// Existing manual links and "Stop here" at both ends are removed, and the other ends of displaced links go back to automatic, so each direction has at most one manual link; the link is recorded on the initiating side.
        /// When the target has no name, one is made up first (links are recorded by name).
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

        /// <summary>Removes a manual link (<paramref name="from"/> to <paramref name="to"/> by <paramref name="direction"/>, recorded at either end). Both ends go back to automatic.</summary>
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

            // Work out the final values first (the last of several changes to the same spot wins); if they match the current ones, do nothing and record no undo.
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

        /// <summary>After an element is renamed, navigation pointing to it by the old name follows; when the new name is empty, those links are removed (no name, no link).</summary>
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

        /// <summary>Removes all navigation pointing to these names (after deleting elements).</summary>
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
            // Rows made only of list area samples are not real rows and get no row handle; windows with positioned layout have no rows (row style markers there are a generation error).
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

        // Of several consecutive LineStyle and DefaultLineStyle markers keep only the last (only it takes effect); also delete it when it matches the alignment already in effect.
        private void CollapseRedundantMarkers()
        {
            var children = RootElement.Children;
            var toRemove = new List<CuiElement>();
            // Null means the alignment is unknown (around lists); row style markers there are always kept.
            CuiLineAlign? runningAlign = CuiLineAlign.Left;
            // Canvases and panels each start left-aligned (BeginPanel sets the panel to LEFT at runtime) and return to the outer alignment when they end.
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

                // The list body runs repeatedly, so the alignment inside is decided by markers in the body; after the list, the alignment depends on how many times it ran, so neither can be compared with later markers.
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
                // Last row: append a DefaultLineStyle to restore left alignment, otherwise elements added at the end later would also take this alignment.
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
            // When a list area contains line breaks, a row is only part of the list area (its start or end is on another row), and moving it would break up the list area.
            if (!ListMarkersPaired(source.Elements)) return;

            SaveUndoState();
            SelectedLine = null;

            var nextLine = linesSnapshot.ElementAtOrDefault(sourceIndex + 1);
            var targetLine = targetIndexInLines >= 0 && targetIndexInLines < linesSnapshot.Count
                ? linesSnapshot[targetIndexInLines]
                : null;

            // First write explicit row styles on the rows whose alignment the move would affect, so every row keeps its alignment after the move.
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

        /// <summary>Public properties of the view model class (name, type), for the dropdown on the Bindings page; updated by calling <see cref="RefreshViewModelProperties"/>.</summary>
        public List<(string Name, string Type)> ViewModelProperties { get; private set; } = new List<(string Name, string Type)>();

        /// <summary>Rereads the source file of the view model class. Clears the list when the file is not saved yet, no view model is set, or the source file is not found.</summary>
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

        /// <summary>Whether an element is inside a list area (between ListBegin and ListEnd): bindings there point to the data item by default rather than the view model.</summary>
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
        /// Why the last file read or source apply failed (bad XML, bad values, unknown elements); null on success.
        /// When an opened file cannot be read, the editor does not save over it, so an empty window does not overwrite the original file.
        /// </summary>
        public string? LoadError { get; private set; }

        private bool _loadFailed;

        // Result of the last serialization: when the property panel changes a value, the binding has already written the new value into the element, so undo must store this earlier copy.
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
        /// Adds an element (after the selected element); <paramref name="preset"/> is a preset from the toolbox's "game-style controls" group (skin, size, text style).
        /// In a canvas it is placed by position: a list area is wrapped in a flow panel automatically, and line breaks and row styles cannot go in (returns the reason and adds nothing).
        /// </summary>
        partial void OnFilePathChanged(string value)
        {
            SetLocalize(RootElement);
            RefreshLines();
        }

        // The preview shows &&key from the project's .clang files, and layout estimates text size from the displayed text too.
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
                return Strings.Cui_ACanvasPlacesElementsByX;

            SaveUndoState();
            SelectedLine = null;

            var elem = new CuiElement(type) { Parent = RootElement };
            ApplyPreset(elem, preset);
            bool isLayoutElement = type == CuiElementType.LineBreak || type == CuiElementType.Separator || CuiElement.IsListMarker(type);
            if (!isLayoutElement)
                elem.Name = $"{PresetName(type, preset)}{RootElement.Children.Count + 1}";

            // A list area cannot go directly in a canvas (a generation error): place a flow panel first and put the list area in it.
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
            // List areas, canvases and flow panels come in pairs: placing a start places an end right after it; with the start selected, added elements go inside.
            if (type == CuiElementType.ListBegin || CuiElement.IsRegionBegin(type))
                RootElement.Children.Insert(insertIndex + 1, new CuiElement(CuiElement.EndOf(type)) { Parent = RootElement });
            // New elements placed directly in a canvas sit 8 pixels from the top-left (same as the grid), not against the canvas edge.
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

        // Common styles from the game's pages: rows, toggles, tabs... use the game's skins (see CuiSkinCatalog); section titles and description text follow the mod manager page's parameters.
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

        /// <summary>When the name clashes with another element (or is None), appends "_0", "_1"... until unique.</summary>
        public void EnsureUniqueElementName(CuiElement element)
        {
            if (element == null || RootElement == null || string.IsNullOrEmpty(element.Name)) return;

            var otherNames = new HashSet<string>(
                RootElement.Children
                    .Where(c => c != element && !string.IsNullOrEmpty(c.Name))
                    .Select(c => c.Name));
            // "None" means "stop here" in navigation, so it cannot be an element name.
            otherNames.Add(CuiNavigationPlanner.None);

            element.Name = MakeUnique(element.Name, otherNames);
        }

        /// <summary>
        /// When the name clashes with a callback method name already bound in the document, appends "_0", "_1"..., so two unrelated callbacks do not get the same default name and share one method.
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

        // When taken, appends "_0", "_1"... until unique; returned unchanged when there is no clash.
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
                // Deleted elements (canvases and panels with their content) are gone, so navigation pointing to them is removed too, avoiding a "points to a missing element" generation error.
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

        // A paired start is deleted together with its end: canvases and panels with the elements inside; for list areas only the start and end are deleted and the elements inside stay.
        // When no paired end is found, only this one is deleted.
        private static void RemoveWithPair(IList<CuiElement> children, CuiElement element)
        {
            int from = children.IndexOf(element);
            if (from < 0)
                return;

            // Deleting an end counts as deleting its paired start: deleting an end alone would leave an unpaired start, a generation error.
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
                // Delete the later end first so earlier indexes do not shift.
                children.RemoveAt(end);
                children.RemoveAt(from);
            }
            else
            {
                for (int i = end; i >= from; i--)
                    children.RemoveAt(i);
            }
        }

        /// <summary>Index of the start paired with the end at <paramref name="endIndex"/>; -1 when not found.</summary>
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
        /// Nudges an element in a canvas with arrow keys by <paramref name="move"/> pixels. Elements grouped with it (a row of tabs, a column of check boxes...; see <see cref="CuiCanvasGeometry.GroupOf"/>) move together;
        /// with <paramref name="single"/>, only itself. No snapping (snapping happens only while dragging); does nothing outside a canvas.
        /// </summary>
        public void Nudge(CuiElement element, Vector move, bool single = false)
        {
            if (element == null || RootElement == null) return;
            CuiElement? canvas = CuiCanvasGeometry.CanvasOf(RootElement, element);
            if (canvas == null) return;

            // Decide first which ones move together: finding groups after moving one would break the connections because of the positions mid-move.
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
        /// Changes the anchor. The element's position in the canvas stays put: its area is computed with the old anchor, then X and Y are computed back with the new anchor, so the numbers change but the position does not.
        /// Outside a canvas only the anchor changes (no effect at runtime, but saved).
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
                // In a canvas the width of FullWidth is "from X to the canvas's right edge", and changing the anchor changes that reference, so fix it at the current width first so the position does not jump.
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
        /// Bring to front: moves to just before the end of its canvas (later declarations are in front). Only for elements placed directly in a canvas; a canvas or panel start moves with its content,
        /// and elements grouped with it (see <see cref="CuiCanvasGeometry.GroupOf"/>) move as a group, keeping their order within the group.
        /// </summary>
        public void BringToFront(CuiElement element) => MoveWithinCanvas(element, toFront: true);

        /// <summary>Send to back: moves to just after the start of its canvas.</summary>
        public void SendToBack(CuiElement element) => MoveWithinCanvas(element, toFront: false);

        private void MoveWithinCanvas(CuiElement element, bool toFront)
        {
            if (element == null || RootElement == null) return;
            var children = RootElement.Children;
            CuiElement? canvas = CuiCanvasGeometry.CanvasOf(RootElement, element);
            if (canvas == null) return;

            // A window with positioned layout is itself a canvas: its start is before the first element and its end after the last.
            bool window = canvas.ElementType == CuiElementType.Window;
            int canvasBegin = window ? -1 : children.IndexOf(canvas);
            int canvasEnd = window ? children.Count : CuiLineLayout.FindRegionEnd(children, canvasBegin, children.Count);

            // What to move: the whole group (just itself when not grouped), canvases and panels with their content (start to end); in document order.
            // List areas placed directly in a canvas (hand-written, a generation error) also move whole, without separating start and end.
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
                // An unpaired start (FindRegionEnd returns the last index) would run past the canvas: do not move.
                if (to >= canvasEnd) return;
                block.AddRange(children.Skip(from).Take(to - from + 1).Where(e => !block.Contains(e)));
            }

            // Already at the front or back: do not move and record no undo.
            var inside = children.Skip(canvasBegin + 1).Take(canvasEnd - canvasBegin - 1).ToList();
            var others = inside.Where(e => !block.Contains(e)).ToList();
            if ((toFront ? others.Concat(block) : block.Concat(others)).SequenceEqual(inside))
                return;

            SaveUndoState();
            // Take them all out first, keeping the order within the block.
            foreach (CuiElement el in block)
                children.Remove(el);

            // The canvas indexes changed after taking them out, so find it again.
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

        /// <summary>Applies changes from the source page to the element tree, recording an undo step (back to before the apply) on success. Returns false when it cannot be read, touching nothing.</summary>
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
                    throw new InvalidDataException(string.Format(Strings.Cui_TheRootElementMustBeWindow, doc.Root?.Name.LocalName));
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

        /// <summary>Reads the file. When <paramref name="keepUndo"/> is true, the content before loading is recorded as an undo step (as VS does when reloading a .cs); if reading fails before or after loading, undo is cleared anyway.</summary>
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

            // When it cannot be read, the source page shows the original text, which can be edited and applied.
            if (_loadFailed)
                XmlSource = content;
        }

        /// <summary>Why the file cannot be saved: a file that could not be read on open (<see cref="LoadError"/>) is not written, so the original is not overwritten. Null when saving is allowed.</summary>
        public string? SaveBlockedReason(string path)
            => _loadFailed ? string.Format(Strings.Cui_CouldnTBeReadSoIt, Path.GetFileName(path), LoadError) : null;

        /// <summary>Saves a copy to <paramref name="path"/>; the editor keeps editing the original file (VS "Save Copy").</summary>
        public void SaveCopyToFile(string path)
        {
            if (SaveBlockedReason(path) is string reason)
                throw new InvalidOperationException(reason);
            UpdateXmlSource();
            SafeFile.WriteAllText(path, XmlSource, Encoding.UTF8);
        }

        /// <summary>Writes to disk; from then on <paramref name="path"/> is the file being edited. When saving is not allowed (<see cref="SaveBlockedReason"/>), throws <see cref="InvalidOperationException"/> and leaves the original file unchanged.</summary>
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

        /// <summary>Called when the property panel starts changing a value: the binding has already written the new value into the element, so the copy serialized before the change is stored.</summary>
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

        /// <summary>Preset (skin, size, text style); see CuiVisualEditorViewModel.ApplyPreset. Empty means the element's defaults.</summary>
        public string Preset { get; set; }
    }
}
