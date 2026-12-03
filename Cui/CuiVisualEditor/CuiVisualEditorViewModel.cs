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
                    new ToolboxItem { Type = CuiElementType.Custom, DisplayName = "Custom control" }
                }
            }
        };

        public ICommand AddElementCommand { get; }
        public ICommand DeleteElementCommand { get; }
        public ICommand UndoCommand { get; }
        public ICommand RedoCommand { get; }

        public bool CanUndo => _undoStack.Count > 0;
        public bool CanRedo => _redoStack.Count > 0;

        public ObservableCollection<CuiLineInfo> Lines { get; } = new ObservableCollection<CuiLineInfo>();

        public IDropTarget LineDropHandler { get; }

        public CuiVisualEditorViewModel()
        {
            AddElementCommand = new RelayCommand<CuiElementType>(AddElement);
            DeleteElementCommand = new RelayCommand<CuiElement>(DeleteElement, e => e != null && e != RootElement);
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
        }

        partial void OnRootElementChanged(CuiElement value)
        {
            SelectedLine = null;
            RefreshLines();
            UpdateXmlSource();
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

        public void RefreshLines()
        {
            Lines.Clear();
            if (RootElement == null) return;
            CollapseRedundantMarkers();
            foreach (var line in CuiPreviewRenderer.ComputeWindowLines(RootElement))
                Lines.Add(line);
        }

        // Collapses runs of consecutive LineStyle/DefaultLineStyle markers down to the last one
        // (only the last matters, state-machine style), and drops that last one too if it doesn't
        // actually change the align that was already in effect before it.
        private void CollapseRedundantMarkers()
        {
            var children = RootElement.Children;
            var toRemove = new List<CuiElement>();
            var runningAlign = CuiLineAlign.Left;
            int i = 0;
            while (i < children.Count)
            {
                if (!CuiElement.IsMarker(children[i].ElementType))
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
                // 这一行目前是文档最后一行：如果不在它后面补一个 DefaultLineStyle 把状态收回 Left，
                // 这次设的 align 会变成"悬空"的状态一直持续下去——用户以后随手拖一个新控件进来，
                // 会因为继承了这个从未被重置的状态而莫名其妙跟着居中（对应"按钮组永远居中"的反馈）。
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

            SaveUndoState();
            SelectedLine = null;

            var nextLine = linesSnapshot.ElementAtOrDefault(sourceIndex + 1);
            var targetLine = targetIndexInLines >= 0 && targetIndexInLines < linesSnapshot.Count
                ? linesSnapshot[targetIndexInLines]
                : null;

            // Make every line whose effective style would otherwise change as a side effect
            // of moving `source` explicit first, so the move is purely visual/positional.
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

        public void CreateNewDocument()
        {
            RootElement = new CuiElement(CuiElementType.Window);
            SelectedElement = RootElement;
            FilePath = null;
            IsDirty = false;
        }

        public void AddElement(CuiElementType type)
        {
            if (type == CuiElementType.Window) return;
            SaveUndoState();
            SelectedLine = null;

            var elem = new CuiElement(type) { Parent = RootElement };
            bool isLayoutElement = type == CuiElementType.LineBreak || type == CuiElementType.Separator;
            if (!isLayoutElement)
                elem.Name = $"{type}{RootElement.Children.Count + 1}";

            int insertIndex = RootElement.Children.Count;
            int selectedIndex = SelectedElement != null && SelectedElement != RootElement
                ? RootElement.Children.IndexOf(SelectedElement)
                : -1;
            if (selectedIndex >= 0)
                insertIndex = selectedIndex + 1;

            RootElement.Children.Insert(insertIndex, elem);
            if (!isLayoutElement)
                EnsureUniqueElementName(elem);
            SelectedElement = isLayoutElement ? RootElement : elem;
            RefreshLines();
            UpdateXmlSource();
            IsDirty = true;
        }

        // Ensures `element.Name` doesn't collide with any other named element under RootElement.
        // On collision, appends "_0", "_1", ... to the current name until it's unique.
        public void EnsureUniqueElementName(CuiElement element)
        {
            if (element == null || RootElement == null || string.IsNullOrEmpty(element.Name)) return;

            var otherNames = new HashSet<string>(
                RootElement.Children
                    .Where(c => c != element && !string.IsNullOrEmpty(c.Name))
                    .Select(c => c.Name));

            element.Name = MakeUnique(element.Name, otherNames);
        }

        // Returns a copy of `baseName` guaranteed not to collide with any callback method name
        // already bound (in any element's CallbackHooks) elsewhere in the document. On collision,
        // appends "_0", "_1", ... until unique — same convention as EnsureUniqueElementName — so two
        // unrelated callbacks never silently end up sharing one code-behind method just because their
        // auto-generated default names happened to match (e.g. two elements sharing a Name in
        // different branches, or a Window's OnBuildCompleted colliding with a child's OnClick).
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

        // 名字已被占用时追加 "_0"/"_1"/... 直到不冲突；没冲突则原样返回。
        // EnsureUniqueElementName（元素 Name）和 EnsureUniqueCallbackName（回调方法名）共用，
        // 两处的去重后缀规则因此不会各自漂移。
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
            element.Parent?.Children.Remove(element);
            SelectedElement = RootElement;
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
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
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
                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));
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
        }

        public bool TryParseXmlSource()
        {
            try
            {
                var doc = XDocument.Parse(XmlSource);
                var root = CuiElement.FromXml(doc.Root);
                if (root != null && root.ElementType == CuiElementType.Window)
                {
                    RootElement = root;
                    SelectedElement = root;
                    IsDirty = true;
                    return true;
                }
            }
            catch { }
            return false;
        }

        public void LoadFromFile(string path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var content = File.ReadAllText(path, Encoding.UTF8);
            XmlSource = content;
            if (TryParseXmlSource())
            {
                FilePath = path;
                IsDirty = false;
            }
        }

        public void SaveToFile(string path)
        {
            UpdateXmlSource();
            File.WriteAllText(path, XmlSource, Encoding.UTF8);
            FilePath = path;
            IsDirty = false;
        }

        public void MarkDirty()
        {
            IsDirty = true;
            RefreshLines();
            UpdateXmlSource();
        }

        public void SaveStateBeforePropertyChange()
        {
            SaveUndoState();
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
    }
}
