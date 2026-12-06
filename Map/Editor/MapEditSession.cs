using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Assets;
using CradleToolkit.Map.Editor.Elements;

namespace CradleToolkit.Map.Editor;

public enum MapTool
{
    Select,
    Brush,
    Rect,
    Erase,
    Picker,
    LabelPoint,
}

[Flags]
public enum MapChangeKind
{
    None = 0,
    Elements = 1,
    Layers = 2,
    Map = 4,
    Selection = 8,
    View = 16,
    Catalog = 32,
    Tool = 64,
}

public readonly struct MapElementRef : IEquatable<MapElementRef>
{
    public MapElementRef(int layerIndex, CmapElement element)
    {
        LayerIndex = layerIndex;
        Element = element;
    }

    public int LayerIndex { get; }

    public CmapElement Element { get; }

    public bool Equals(MapElementRef other) => LayerIndex == other.LayerIndex && ReferenceEquals(Element, other.Element);

    public override bool Equals(object? obj) => obj is MapElementRef other && Equals(other);

    public override int GetHashCode() => (LayerIndex * 397) ^ (Element is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Element));
}

public sealed class MapChangedEventArgs : EventArgs
{
    public MapChangedEventArgs(MapChangeKind kind) => Kind = kind;

    public MapChangeKind Kind { get; }
}

/// <summary>
/// 地图编辑会话：持有一份 <see cref="CmapDocument"/>，修改都经过这里的公开方法，以便撤销、脏标记和事件。
/// 元素放进文档后不原地修改，改动用克隆替换（<see cref="Replace"/>、<see cref="Move"/>）。
/// 撤销记录的是整份文档状态（地图属性、图层、各层元素数组）的前后快照，最多 200 步。
/// </summary>
public sealed class MapEditSession
{
    private const int MaxSteps = 200;
    private const double CellPixels = 28.0;

    private readonly CmapDocument _document;
    private readonly List<HistoryStep> _steps = new List<HistoryStep>();
    private readonly List<MapElementRef> _selection = new List<MapElementRef>();
    private readonly IReadOnlyList<MapElementRef> _selectionView;

    // 会话内的图层显隐和锁定，按图层对象记录；不写入文件，也不进撤销历史。
    private readonly HashSet<CmapLayer> _hidden = new HashSet<CmapLayer>();
    private readonly HashSet<CmapLayer> _locked = new HashSet<CmapLayer>();

    // _steps[i] 把第 i 个状态变成第 i+1 个。_savedPosition 为 -1 时，已保存的状态已不在历史里。
    private int _position;
    private int _savedPosition;
    private bool _reportedDirty;

    private int _strokeDepth;
    private DocState? _strokeBefore;
    private string _strokeName = "";

    private CmapLayer? _currentLayer;
    private MapChipCatalog? _catalog;
    private MapTool _tool;
    private MapChipInfo? _brushChip;
    private MapElementKind? _labelTemplate;
    private int _brushRotation;
    private bool _brushFlip;
    private bool _showGrid = true;
    private bool _showLabels = true;
    private bool _showInvisible;
    private bool _showCollision;

    private MapEditSession(CmapDocument document)
    {
        _document = document;
        _selectionView = _selection.AsReadOnly();
        _currentLayer = KeyLayerOrFirst();
    }

    public static MapEditSession Load(string path) => FromDocument(CmapDocument.Load(path));

    public static MapEditSession FromDocument(CmapDocument document)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        return new MapEditSession(document);
    }

    public CmapDocument Document => _document;

    /// <summary>写盘（内部先 Validate）。失败时抛出异常，脏标记不变。</summary>
    public void Save(string path)
    {
        _document.Save(path);
        MarkSaved();
    }

    public MapChipCatalog? Catalog
    {
        get => _catalog;
        set
        {
            if (ReferenceEquals(_catalog, value)) return;
            _catalog = value;
            Raise(MapChangeKind.Catalog);
        }
    }

    /// <summary>当前图层的下标。图层增删移动后仍指向同一个图层对象；它被删掉时夹到有效范围。</summary>
    public int CurrentLayer
    {
        get
        {
            int index = _currentLayer == null ? -1 : _document.Layers.IndexOf(_currentLayer);
            return index >= 0 ? index : Math.Max(0, _document.Layers.FindIndex(layer => layer.IsKeyLayer));
        }
        set
        {
            if (_document.Layers.Count == 0) return;
            CmapLayer layer = _document.Layers[Math.Min(Math.Max(value, 0), _document.Layers.Count - 1)];
            if (ReferenceEquals(layer, _currentLayer)) return;
            _currentLayer = layer;
            Raise(MapChangeKind.Tool);
        }
    }

    public bool IsLayerVisible(int layerIndex) => !_hidden.Contains(LayerAt(layerIndex));

    public void SetLayerVisible(int layerIndex, bool visible)
    {
        CmapLayer layer = LayerAt(layerIndex);
        bool changed = visible ? _hidden.Remove(layer) : _hidden.Add(layer);
        if (changed) Raise(MapChangeKind.View);
    }

    public bool IsLayerLocked(int layerIndex) => _locked.Contains(LayerAt(layerIndex));

    public void SetLayerLocked(int layerIndex, bool locked)
    {
        CmapLayer layer = LayerAt(layerIndex);
        bool changed = locked ? _locked.Add(layer) : _locked.Remove(layer);
        if (changed) Raise(MapChangeKind.View);
    }

    public MapTool Tool
    {
        get => _tool;
        set
        {
            if (_tool == value) return;
            _tool = value;
            Raise(MapChangeKind.Tool);
        }
    }

    public MapChipInfo? BrushChip
    {
        get => _brushChip;
        set
        {
            if (ReferenceEquals(_brushChip, value)) return;
            _brushChip = value;
            Raise(MapChangeKind.Tool);
        }
    }

    /// <summary>取值归一到 0..3（四分之一圈）。</summary>
    public int BrushRotation
    {
        get => _brushRotation;
        set
        {
            int rotation = ((value % 4) + 4) % 4;
            if (rotation == _brushRotation) return;
            _brushRotation = rotation;
            Raise(MapChangeKind.Tool);
        }
    }

    public bool BrushFlip
    {
        get => _brushFlip;
        set
        {
            if (_brushFlip == value) return;
            _brushFlip = value;
            Raise(MapChangeKind.Tool);
        }
    }

    /// <summary>标记点工具放下新点时用的种类；null 时新点的 key 为 Ev_new、comment 为空。改动会触发 Changed(Tool)。</summary>
    public MapElementKind? LabelTemplate
    {
        get => _labelTemplate;
        set
        {
            if (ReferenceEquals(_labelTemplate, value)) return;
            _labelTemplate = value;
            Raise(MapChangeKind.Tool);
        }
    }

    public bool ShowGrid { get => _showGrid; set => SetView(ref _showGrid, value); }

    public bool ShowLabels { get => _showLabels; set => SetView(ref _showLabels, value); }

    public bool ShowInvisible { get => _showInvisible; set => SetView(ref _showInvisible, value); }

    public bool ShowCollision { get => _showCollision; set => SetView(ref _showCollision, value); }

    public IReadOnlyList<MapElementRef> Selection => _selectionView;

    /// <summary>替换选择。引用里的层号以文档中的实际位置为准；不在文档里的元素被忽略。</summary>
    public void Select(IEnumerable<MapElementRef> refs)
    {
        if (refs == null) throw new ArgumentNullException(nameof(refs));
        Dictionary<CmapElement, int> layerOf = ElementLayers();
        var next = new List<MapElementRef>();
        var seen = new HashSet<CmapElement>();
        foreach (MapElementRef r in refs)
        {
            if (r.Element != null && layerOf.TryGetValue(r.Element, out int layer) && seen.Add(r.Element))
                next.Add(new MapElementRef(layer, r.Element));
        }
        SetSelection(next);
    }

    public void ClearSelection() => SetSelection(new List<MapElementRef>());

    /// <summary>开始一个笔画：之后到 <see cref="EndStroke"/> 为止的编辑合成一步撤销。可嵌套，只有最外层生效。</summary>
    public void BeginStroke(string name)
    {
        if (_strokeDepth == 0)
        {
            _strokeName = name ?? "";
            _strokeBefore = Capture();
        }
        _strokeDepth++;
    }

    public void EndStroke()
    {
        if (_strokeDepth == 0) throw new InvalidOperationException("No stroke is open.");
        if (--_strokeDepth > 0) return;

        DocState before = _strokeBefore!;
        _strokeBefore = null;
        DocState after = Capture();
        if (Diff(before, after) != MapChangeKind.None)
            PushStep(new HistoryStep(_strokeName, before, after));
        UpdateDirty();
    }

    /// <summary>在指定图层末尾放一个芯片。图层锁定或已有完全相同的芯片时返回 null。</summary>
    public CmapElement? PlaceChip(int layerIndex, MapChipInfo chip, int cellX, int cellY, int rotation, bool flip)
    {
        if (chip == null) throw new ArgumentNullException(nameof(chip));
        if (chip.IsModImage) return PlacePicture(layerIndex, chip, cellX, cellY, rotation, flip);
        CmapLayer layer = LayerAt(layerIndex);
        if (_locked.Contains(layer)) return null;

        int rot = rotation & 3;
        string image = ImageOf(chip);
        if (HasChip(layer, image, cellX, cellY, rot, flip)) return null;

        CmapElement? placed = null;
        Edit("Place chip", () =>
        {
            placed = NewChip(chip, image, cellX, cellY, rot, flip);
            layer.Elements.Add(placed);
        });
        return placed;
    }

    /// <summary>在指定图层末尾放一张模组图片（picture 元素）。图层锁定或已有完全相同的图片时返回 null。</summary>
    public CmapElement? PlacePicture(int layerIndex, MapChipInfo image, int cellX, int cellY, int rotation, bool flip)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        CmapLayer layer = LayerAt(layerIndex);
        if (_locked.Contains(layer)) return null;

        int rot = rotation & 3;
        (float x, float y) = PictureCenter(image, cellX, cellY, rot);
        if (layer.Elements.Any(e => e.Kind == CmapElementKind.Picture && e.Image == image.Path && e.X == x && e.Y == y
            && e.Rotation == rot * 90 && e.Flip == flip)) return null;

        CmapElement? placed = null;
        Edit("Place picture", () =>
        {
            placed = new CmapElement
            {
                Kind = CmapElementKind.Picture,
                Image = image.Path,
                X = x,
                Y = y,
                Rotation = rot * 90,
                Flip = flip,
                Opacity = 100,
                PatternId = 0,
                VisualWidth = (float)(Math.Max(image.Width, 1) / CellPixels),
                VisualHeight = (float)(Math.Max(image.Height, 1) / CellPixels),
            };
            layer.Elements.Add(placed);
        });
        return placed;
    }

    /// <summary>
    /// 模组图片放在格 (cellX, cellY) 时的中心坐标（格，可带小数）。按旋转后的外框算，
    /// 所以外框左上角正好落在该格的左上角；rotation 为四分之一圈，奇数时宽高对调。
    /// </summary>
    public static (float X, float Y) PictureCenter(MapChipInfo image, int cellX, int cellY, int rotation)
    {
        if (image == null) throw new ArgumentNullException(nameof(image));
        int rot = rotation & 3;
        bool quarter = (rot & 1) != 0;
        double w = quarter ? image.Height : image.Width;
        double h = quarter ? image.Width : image.Height;
        return ((float)(cellX + w / CellPixels / 2), (float)(cellY + h / CellPixels / 2));
    }

    /// <summary>以芯片占用格为步长，把 cells 铺满；跳过已有的相同芯片。返回放下的个数。</summary>
    public int FillRect(int layerIndex, MapChipInfo chip, Int32Rect cells, int rotation, bool flip)
    {
        if (chip == null) throw new ArgumentNullException(nameof(chip));
        if (chip.IsModImage) return 0;
        CmapLayer layer = LayerAt(layerIndex);
        if (_locked.Contains(layer) || cells.Width <= 0 || cells.Height <= 0) return 0;

        int rot = rotation & 3;
        (int footWidth, int footHeight) = Footprint(chip, rot);
        int placed = 0;
        Edit("Fill rect", () =>
        {
            string image = ImageOf(chip);
            var existing = new HashSet<(string, float, float, int, bool)>();
            foreach (CmapElement element in layer.Elements)
            {
                if (element.Kind == CmapElementKind.Chip)
                    existing.Add((element.Image, element.X, element.Y, element.Rotation, element.Flip));
            }

            for (int y = cells.Y; y < cells.Y + cells.Height; y += footHeight)
            {
                for (int x = cells.X; x < cells.X + cells.Width; x += footWidth)
                {
                    if (!existing.Add((image, x, y, rot, flip))) continue;
                    layer.Elements.Add(NewChip(chip, image, x, y, rot, flip));
                    placed++;
                }
            }
        });
        return placed;
    }

    /// <summary>删除元素（锁定层跳过）。被删的图块或图片若被关节引用，关节点解除绑定，和删除算同一步撤销。</summary>
    public void Remove(IEnumerable<MapElementRef> refs)
    {
        if (refs == null) throw new ArgumentNullException(nameof(refs));
        List<MapElementRef> targets = refs.ToList();
        Edit("Delete", () =>
        {
            foreach (MapElementRef target in targets)
            {
                if (!TryLocate(target, out int layerIndex, out int index)) continue;
                if (_locked.Contains(_document.Layers[layerIndex])) continue;
                _document.Layers[layerIndex].Elements.RemoveAt(index);
            }
            ReconcileSelection(UnbindDanglingJoints());
        });
    }

    /// <summary>把引用的元素平移 dx、dy 格（克隆后替换；joint 的点一起移）。锁定层跳过。</summary>
    public void Move(IEnumerable<MapElementRef> refs, double dxCells, double dyCells)
    {
        if (refs == null) throw new ArgumentNullException(nameof(refs));
        if (dxCells == 0 && dyCells == 0) return;
        List<MapElementRef> targets = refs.ToList();
        Edit("Move", () =>
        {
            var replaced = new Dictionary<CmapElement, CmapElement>();
            foreach (MapElementRef target in targets)
            {
                if (!TryLocate(target, out int layerIndex, out int index)) continue;
                CmapLayer layer = _document.Layers[layerIndex];
                if (_locked.Contains(layer)) continue;

                CmapElement old = layer.Elements[index];
                CmapElement moved = MapElementCloner.Clone(old);
                moved.X = (float)(old.X + dxCells);
                moved.Y = (float)(old.Y + dyCells);
                foreach (CmapJointPoint point in moved.Points)
                {
                    point.X = (float)(point.X + dxCells);
                    point.Y = (float)(point.Y + dyCells);
                }
                layer.Elements[index] = moved;
                replaced[old] = moved;
            }
            ReconcileSelection(replaced);
        });
    }

    /// <summary>
    /// 克隆目标元素、交给 mutate 修改，再放回原位置，返回新对象；选择里的旧引用同时换成新对象。
    /// 不检查图层锁定（面板的显式编辑不受锁定限制）。目标不在文档里时抛出 InvalidOperationException。
    /// </summary>
    public CmapElement Replace(MapElementRef target, Action<CmapElement> mutate)
    {
        if (mutate == null) throw new ArgumentNullException(nameof(mutate));
        if (!TryLocate(target, out int layerIndex, out int index))
            throw new InvalidOperationException("The element is not in the map.");

        CmapElement? result = null;
        Edit("Edit element", () =>
        {
            CmapElement old = target.Element;
            CmapElement clone = MapElementCloner.Clone(old);
            mutate(clone);
            _document.Layers[layerIndex].Elements[index] = clone;
            result = clone;
            ReconcileSelection(new Dictionary<CmapElement, CmapElement> { [old] = clone });
        });
        return result!;
    }

    /// <summary>在图层末尾加一个标记点（FocusX/FocusY = -1），并选中它。cells 单位是格，可带小数。</summary>
    public CmapElement AddLabelPoint(int layerIndex, string key, Rect cells)
    {
        if (key == null) throw new ArgumentNullException(nameof(key));
        CmapLayer layer = LayerAt(layerIndex);
        CmapElement? added = null;
        Edit("Add label point", () =>
        {
            added = new CmapElement
            {
                Kind = CmapElementKind.LabelPoint,
                Key = key,
                X = (float)cells.X,
                Y = (float)cells.Y,
                Width = (float)cells.Width,
                Height = (float)cells.Height,
                FocusX = -1,
                FocusY = -1,
                VisualWidth = (float)Math.Max(cells.Width, 1.0 / CellPixels),
                VisualHeight = (float)Math.Max(cells.Height, 1.0 / CellPixels),
            };
            layer.Elements.Add(added);
            ReplaceSelectionItems(new List<MapElementRef> { new MapElementRef(layerIndex, added) });
        });
        return added!;
    }

    /// <summary>在 index 处插入新图层（非 key，颜色 #7F7F7FFF）。index 可以等于层数。</summary>
    public void AddLayer(int index, string name)
    {
        if (name == null) throw new ArgumentNullException(nameof(name));
        if (index < 0 || index > _document.Layers.Count) throw new ArgumentOutOfRangeException(nameof(index));
        Edit("Add layer", () =>
        {
            _document.Layers.Insert(index, new CmapLayer { Name = name, IsKeyLayer = false, Color = "#7F7F7FFF", Comment = "" });
            ReconcileSelection(null);
        });
    }

    /// <summary>删除图层及其中的元素。不能删最后一层；删的是 key 层时，新的第 0 层成为 key 层。</summary>
    public void RemoveLayer(int layerIndex)
    {
        CmapLayer layer = LayerAt(layerIndex);
        if (_document.Layers.Count <= 1) throw new InvalidOperationException("A map must keep at least one layer.");
        Edit("Remove layer", () =>
        {
            _document.Layers.RemoveAt(layerIndex);
            if (layer.IsKeyLayer) _document.Layers[0].IsKeyLayer = true;
            if (ReferenceEquals(_currentLayer, layer))
                _currentLayer = _document.Layers[Math.Min(layerIndex, _document.Layers.Count - 1)];
            ReconcileSelection(UnbindDanglingJoints());
        });
    }

    /// <summary>把图层从 fromIndex 移到 toIndex（移动后的下标）。</summary>
    public void MoveLayer(int fromIndex, int toIndex)
    {
        LayerAt(fromIndex);
        if (toIndex < 0 || toIndex >= _document.Layers.Count) throw new ArgumentOutOfRangeException(nameof(toIndex));
        if (fromIndex == toIndex) return;
        Edit("Move layer", () =>
        {
            CmapLayer layer = _document.Layers[fromIndex];
            _document.Layers.RemoveAt(fromIndex);
            _document.Layers.Insert(toIndex, layer);
            ReconcileSelection(null);
        });
    }

    /// <summary>对现有图层对象调用 mutate。只改 Name、Color、Comment；不要改 Elements 和 IsKeyLayer。</summary>
    public void UpdateLayer(int layerIndex, Action<CmapLayer> mutate)
    {
        if (mutate == null) throw new ArgumentNullException(nameof(mutate));
        CmapLayer layer = LayerAt(layerIndex);
        Edit("Edit layer", () => mutate(layer));
    }

    /// <summary>把指定图层设为唯一的 key 层。</summary>
    public void SetKeyLayer(int layerIndex)
    {
        LayerAt(layerIndex);
        Edit("Set key layer", () =>
        {
            for (int i = 0; i < _document.Layers.Count; i++)
                _document.Layers[i].IsKeyLayer = i == layerIndex;
        });
    }

    /// <summary>对文档调用 mutate。只改 Key、Width、Height、Background、Comment、Script。</summary>
    public void UpdateMap(Action<CmapDocument> mutate)
    {
        if (mutate == null) throw new ArgumentNullException(nameof(mutate));
        Edit("Edit map", () => mutate(_document));
    }

    /// <summary>
    /// 用 document 的全部内容（地图属性、CSP、编辑器附加串、网格矩形、图层）替换当前文档，算一步撤销。
    /// <see cref="Document"/> 仍是同一个对象；document 的图层对象直接搬进来，之后不要再用 document。清空选择，当前层改为 key 层。
    /// </summary>
    public void ReplaceDocument(CmapDocument document)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));
        if (document.Layers.Count == 0) throw new ArgumentException("The document has no layers.", nameof(document));
        if (_strokeDepth != 0) throw new InvalidOperationException("Can't replace the document during a stroke.");

        Edit("Replace map", () =>
        {
            _document.Version = document.Version;
            _document.Key = document.Key;
            _document.Width = document.Width;
            _document.Height = document.Height;
            _document.Background = document.Background;
            _document.Comment = document.Comment;
            _document.CspExpectedCount = document.CspExpectedCount;
            _document.Script = document.Script;
            ReplaceList(_document.CspKeys, document.CspKeys);
            ReplaceList(_document.EditorAdditional, document.EditorAdditional);
            ReplaceList(_document.MeshRects, document.MeshRects);
            _document.Layers.Clear();
            _document.Layers.AddRange(document.Layers);
            _selection.Clear();
            _currentLayer = KeyLayerOrFirst();
            // 旧文档的图块整体被换掉了；新文档里若有指向不存在图块的关节点，也要解除，否则存不了盘。
            UnbindDanglingJoints();
        }, MapChangeKind.Selection);
    }

    private static void ReplaceList<T>(List<T> target, IEnumerable<T> source)
    {
        var copy = new List<T>(source);
        target.Clear();
        target.AddRange(copy);
    }

    /// <summary>
    /// 把 elements 的克隆接到 layerIndex 层末尾（克隆的 Id 清空），选中新元素并返回它们的引用。
    /// 调用方给的对象不会被放进文档；图层锁定时什么都不做，返回空列表。
    /// </summary>
    public IReadOnlyList<MapElementRef> InsertElements(int layerIndex, IEnumerable<CmapElement> elements)
    {
        if (elements == null) throw new ArgumentNullException(nameof(elements));
        CmapLayer layer = LayerAt(layerIndex);
        List<CmapElement> sources = elements.ToList();
        var added = new List<MapElementRef>();
        if (_locked.Contains(layer) || sources.Count == 0) return added;

        Edit("Insert elements", () =>
        {
            foreach (CmapElement source in sources)
            {
                CmapElement copy = CopyWithoutId(source);
                layer.Elements.Add(copy);
                added.Add(new MapElementRef(layerIndex, copy));
            }
            ReplaceSelectionItems(added);
        }, MapChangeKind.Selection);
        return added;
    }

    /// <summary>
    /// 把引用的元素挪到各自所在层的末尾（toFront）或开头（!toFront），层内相对顺序不变。锁定层跳过。
    /// </summary>
    public void ReorderElements(IEnumerable<MapElementRef> refs, bool toFront)
    {
        if (refs == null) throw new ArgumentNullException(nameof(refs));
        HashSet<CmapElement> targets = UnlockedTargets(refs);
        if (targets.Count == 0) return;

        Edit("Reorder elements", () =>
        {
            foreach (CmapLayer layer in _document.Layers)
            {
                if (_locked.Contains(layer)) continue;
                List<CmapElement> moved = layer.Elements.Where(e => targets.Contains(e)).ToList();
                if (moved.Count == 0) continue;

                List<CmapElement> rest = layer.Elements.Where(e => !targets.Contains(e)).ToList();
                layer.Elements.Clear();
                if (toFront)
                {
                    layer.Elements.AddRange(rest);
                    layer.Elements.AddRange(moved);
                }
                else
                {
                    layer.Elements.AddRange(moved);
                    layer.Elements.AddRange(rest);
                }
            }
        }, MapChangeKind.Selection);
    }

    /// <summary>
    /// 把引用的元素移到 targetLayerIndex 层末尾，按文档中原来的先后顺序排列；元素对象不变，选择跟着走。
    /// 目标层锁定时什么都不做；源层锁定的元素不动。
    /// </summary>
    public void MoveToLayer(IEnumerable<MapElementRef> refs, int targetLayerIndex)
    {
        if (refs == null) throw new ArgumentNullException(nameof(refs));
        CmapLayer target = LayerAt(targetLayerIndex);
        if (_locked.Contains(target)) return;
        HashSet<CmapElement> targets = UnlockedTargets(refs);
        if (targets.Count == 0) return;

        Edit("Move to layer", () =>
        {
            var moved = new List<CmapElement>();
            foreach (CmapLayer layer in _document.Layers)
            {
                if (_locked.Contains(layer)) continue;
                List<CmapElement> hits = layer.Elements.Where(e => targets.Contains(e)).ToList();
                if (hits.Count == 0) continue;
                layer.Elements.RemoveAll(e => targets.Contains(e));
                moved.AddRange(hits);
            }
            target.Elements.AddRange(moved);
            ReconcileSelection(null);
        }, MapChangeKind.Selection);
    }

    /// <summary>
    /// 在 layerIndex 上方插入一份复制的图层：名字加 "_copy"，颜色和注释相同，非 key 层，元素是克隆。
    /// 返回新层的下标（即 layerIndex）。源层锁定时仍可复制。
    /// </summary>
    public int DuplicateLayer(int layerIndex)
    {
        CmapLayer source = LayerAt(layerIndex);
        Edit("Duplicate layer", () =>
        {
            var copy = new CmapLayer
            {
                Name = source.Name + "_copy",
                IsKeyLayer = false,
                Color = source.Color,
                Comment = source.Comment,
            };
            foreach (CmapElement element in source.Elements) copy.Elements.Add(CopyWithoutId(element));
            _document.Layers.Insert(layerIndex, copy);
            ReconcileSelection(null);
        }, MapChangeKind.Selection);
        return layerIndex;
    }

    /// <summary>笔画中不能撤销或重做。</summary>
    public bool CanUndo => _strokeDepth == 0 && _position > 0;

    public bool CanRedo => _strokeDepth == 0 && _position < _steps.Count;

    public void Undo()
    {
        if (!CanUndo) return;
        DocState current = Capture();
        var selectionBefore = new List<MapElementRef>(_selection);
        CmapLayer? layerBefore = _currentLayer;

        _position--;
        Restore(_steps[_position].Before);
        FinishHistoryMove(current, selectionBefore, layerBefore);
    }

    public void Redo()
    {
        if (!CanRedo) return;
        DocState current = Capture();
        var selectionBefore = new List<MapElementRef>(_selection);
        CmapLayer? layerBefore = _currentLayer;

        Restore(_steps[_position].After);
        _position++;
        FinishHistoryMove(current, selectionBefore, layerBefore);
    }

    /// <summary>当前状态与保存时一致时为 false。</summary>
    public bool IsDirty => _position != _savedPosition;

    /// <summary>把当前位置记为已保存（载入后也是）。</summary>
    public void MarkSaved()
    {
        _savedPosition = _position;
        UpdateDirty();
    }

    public event EventHandler<MapChangedEventArgs>? Changed;

    public event EventHandler? DirtyChanged;

    // ---- 编辑的公共路径 ----

    /// <summary>
    /// 执行一次编辑。不在笔画里时自成一步撤销；出错时把这次编辑回滚并重新抛出。
    /// 事件的 Kind 由前后快照比较得出。
    /// </summary>
    /// <summary>extra 只在这次编辑确实改了东西时并入事件的 Kind。</summary>
    private void Edit(string name, Action action, MapChangeKind extra = MapChangeKind.None)
    {
        bool own = _strokeDepth == 0;
        if (own) BeginStroke(name);

        DocState before = Capture();
        var selectionBefore = new List<MapElementRef>(_selection);
        CmapLayer? layerBefore = _currentLayer;
        try
        {
            action();
        }
        catch
        {
            Restore(before);
            _selection.Clear();
            _selection.AddRange(selectionBefore);
            _currentLayer = layerBefore;
            if (own)
            {
                _strokeDepth = 0;
                _strokeBefore = null;
            }
            throw;
        }

        MapChangeKind kind = Diff(before, Capture());
        if (!SameRefs(selectionBefore, _selection)) kind |= MapChangeKind.Selection;
        if (!ReferenceEquals(layerBefore, _currentLayer)) kind |= MapChangeKind.Tool;
        if (kind != MapChangeKind.None) kind |= extra;
        if (own) EndStroke();
        Raise(kind);
    }

    private void FinishHistoryMove(DocState before, List<MapElementRef> selectionBefore, CmapLayer? layerBefore)
    {
        _selection.Clear();
        if (_currentLayer == null || !_document.Layers.Contains(_currentLayer))
            _currentLayer = KeyLayerOrFirst();

        MapChangeKind kind = Diff(before, Capture());
        if (selectionBefore.Count != 0) kind |= MapChangeKind.Selection;
        if (!ReferenceEquals(layerBefore, _currentLayer)) kind |= MapChangeKind.Tool;
        UpdateDirty();
        Raise(kind);
    }

    private void SetSelection(List<MapElementRef> next)
    {
        if (SameRefs(_selection, next)) return;
        ReplaceSelectionItems(next);
        Raise(MapChangeKind.Selection);
    }

    private void ReplaceSelectionItems(List<MapElementRef> next)
    {
        _selection.Clear();
        _selection.AddRange(next);
    }

    /// <summary>元素或图层变动后，把选择对齐到现在的层号；被删的元素从选择里去掉；replaced 里的旧对象换成新对象。</summary>
    private void ReconcileSelection(Dictionary<CmapElement, CmapElement>? replaced)
    {
        if (_selection.Count == 0) return;
        Dictionary<CmapElement, int> layerOf = ElementLayers();
        var next = new List<MapElementRef>(_selection.Count);
        foreach (MapElementRef r in _selection)
        {
            CmapElement element = r.Element;
            if (replaced != null && replaced.TryGetValue(element, out CmapElement? newElement)) element = newElement;
            if (layerOf.TryGetValue(element, out int layer)) next.Add(new MapElementRef(layer, element));
        }
        ReplaceSelectionItems(next);
    }

    /// <summary>
    /// 删掉图块或图片后，关节里指向已不存在 Id 的点解除绑定（ChipId 清空，TmapWriter 把空的当作不绑定的点）。
    /// 不处理的话整张图在 Validate 时报 "Joint references an unknown put id"，存不了盘。
    /// 关节按"克隆后替换"改，撤销快照里的旧对象不受影响；锁定层的关节也要改，否则存盘照样失败。
    /// 返回旧关节到新关节的映射，供 ReconcileSelection 把选择换成新对象；没有改动时为空。
    /// </summary>
    private Dictionary<CmapElement, CmapElement> UnbindDanglingJoints()
    {
        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (CmapLayer layer in _document.Layers)
        {
            foreach (CmapElement element in layer.Elements)
            {
                if ((element.Kind == CmapElementKind.Chip || element.Kind == CmapElementKind.Picture) && !string.IsNullOrEmpty(element.Id))
                    live.Add(element.Id);
            }
        }

        var replaced = new Dictionary<CmapElement, CmapElement>();
        foreach (CmapLayer layer in _document.Layers)
        {
            for (int i = 0; i < layer.Elements.Count; i++)
            {
                CmapElement old = layer.Elements[i];
                if (old.Kind != CmapElementKind.Joint || !old.Points.Any(point => IsDangling(point.ChipId, live))) continue;

                CmapElement clone = MapElementCloner.Clone(old);
                foreach (CmapJointPoint point in clone.Points)
                {
                    if (IsDangling(point.ChipId, live)) point.ChipId = "";
                }
                layer.Elements[i] = clone;
                replaced[old] = clone;
            }
        }
        return replaced;
    }

    private static bool IsDangling(string chipId, HashSet<string> live) => !string.IsNullOrEmpty(chipId) && !live.Contains(chipId);

    private void Raise(MapChangeKind kind)
    {
        if (kind != MapChangeKind.None) Changed?.Invoke(this, new MapChangedEventArgs(kind));
    }

    private void SetView(ref bool field, bool value)
    {
        if (field == value) return;
        field = value;
        Raise(MapChangeKind.View);
    }

    private void PushStep(HistoryStep step)
    {
        if (_position < _steps.Count) _steps.RemoveRange(_position, _steps.Count - _position);
        if (_savedPosition > _position) _savedPosition = -1;

        _steps.Add(step);
        _position = _steps.Count;
        if (_steps.Count > MaxSteps)
        {
            _steps.RemoveAt(0);
            _position--;
            _savedPosition = _savedPosition > 0 ? _savedPosition - 1 : -1;
        }
    }

    private void UpdateDirty()
    {
        bool dirty = IsDirty;
        if (dirty == _reportedDirty) return;
        _reportedDirty = dirty;
        DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    // ---- 快照 ----

    private DocState Capture()
    {
        var layers = new LayerState[_document.Layers.Count];
        for (int i = 0; i < layers.Length; i++)
        {
            CmapLayer layer = _document.Layers[i];
            layers[i] = new LayerState(layer, layer.Name, layer.IsKeyLayer, layer.Color, layer.Comment, layer.Elements.ToArray());
        }
        return new DocState(_document.Key, _document.Width, _document.Height, _document.Background,
            _document.Comment, _document.CspExpectedCount, layers)
        {
            Version = _document.Version,
            CspKeys = _document.CspKeys.ToArray(),
            EditorAdditional = _document.EditorAdditional.ToArray(),
            MeshRects = _document.MeshRects.ToArray(),
            Script = _document.Script,
        };
    }

    private void Restore(DocState state)
    {
        _document.Key = state.Key;
        _document.Width = state.Width;
        _document.Height = state.Height;
        _document.Background = state.Background;
        _document.Comment = state.Comment;
        _document.CspExpectedCount = state.CspExpectedCount;
        _document.Version = state.Version;
        _document.Script = state.Script;
        ReplaceList(_document.CspKeys, state.CspKeys);
        ReplaceList(_document.EditorAdditional, state.EditorAdditional);
        ReplaceList(_document.MeshRects, state.MeshRects);

        _document.Layers.Clear();
        foreach (LayerState ls in state.Layers)
        {
            CmapLayer layer = ls.Layer;
            layer.Name = ls.Name;
            layer.IsKeyLayer = ls.IsKeyLayer;
            layer.Color = ls.Color;
            layer.Comment = ls.Comment;
            layer.Elements.Clear();
            layer.Elements.AddRange(ls.Elements);
            _document.Layers.Add(layer);
        }
    }

    private static MapChangeKind Diff(DocState a, DocState b)
    {
        MapChangeKind kind = MapChangeKind.None;
        if (a.Key != b.Key || a.Width != b.Width || a.Height != b.Height || a.Background != b.Background
            || a.Comment != b.Comment || a.CspExpectedCount != b.CspExpectedCount || a.Version != b.Version
            || a.Script != b.Script
            || !a.CspKeys.SequenceEqual(b.CspKeys) || !a.EditorAdditional.SequenceEqual(b.EditorAdditional)
            || !a.MeshRects.SequenceEqual(b.MeshRects))
        {
            kind |= MapChangeKind.Map;
        }

        bool layers = a.Layers.Length != b.Layers.Length;
        for (int i = 0; !layers && i < a.Layers.Length; i++)
            layers = !a.Layers[i].SameAs(b.Layers[i]);
        if (layers) kind |= MapChangeKind.Layers;

        // 元素按图层对象对齐：层的增删和移动本身不算元素变化，只有某层的元素数组不同才算。
        var previous = new Dictionary<CmapLayer, CmapElement[]>();
        foreach (LayerState ls in a.Layers) previous[ls.Layer] = ls.Elements;
        bool elements = false;
        foreach (LayerState ls in b.Layers)
        {
            if (previous.TryGetValue(ls.Layer, out CmapElement[]? old))
            {
                if (!SameElements(old, ls.Elements)) elements = true;
                previous.Remove(ls.Layer);
            }
            else if (ls.Elements.Length != 0)
            {
                elements = true;
            }
        }
        foreach (CmapElement[] removed in previous.Values)
        {
            if (removed.Length != 0) elements = true;
        }
        if (elements) kind |= MapChangeKind.Elements;

        return kind;
    }

    private static bool SameElements(CmapElement[] a, CmapElement[] b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            if (!ReferenceEquals(a[i], b[i])) return false;
        }
        return true;
    }

    private static bool SameRefs(IReadOnlyList<MapElementRef> a, IReadOnlyList<MapElementRef> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!a[i].Equals(b[i])) return false;
        }
        return true;
    }

    // ---- 查找与辅助 ----

    private CmapLayer LayerAt(int layerIndex)
    {
        if ((uint)layerIndex >= (uint)_document.Layers.Count) throw new ArgumentOutOfRangeException(nameof(layerIndex));
        return _document.Layers[layerIndex];
    }

    /// <summary>按引用的层号找元素；层号不对时整文档找不到则返回 false。</summary>
    private bool TryLocate(MapElementRef target, out int layerIndex, out int index)
    {
        if (target.Element != null && (uint)target.LayerIndex < (uint)_document.Layers.Count)
        {
            index = _document.Layers[target.LayerIndex].Elements.IndexOf(target.Element);
            if (index >= 0)
            {
                layerIndex = target.LayerIndex;
                return true;
            }
        }
        layerIndex = -1;
        index = -1;
        return false;
    }

    private Dictionary<CmapElement, int> ElementLayers()
    {
        var map = new Dictionary<CmapElement, int>();
        for (int i = 0; i < _document.Layers.Count; i++)
        {
            foreach (CmapElement element in _document.Layers[i].Elements) map[element] = i;
        }
        return map;
    }

    /// <summary>引用里的元素中，实际在文档里且所在层未锁定的。</summary>
    private HashSet<CmapElement> UnlockedTargets(IEnumerable<MapElementRef> refs)
    {
        Dictionary<CmapElement, int> layerOf = ElementLayers();
        var result = new HashSet<CmapElement>();
        foreach (MapElementRef r in refs)
        {
            if (r.Element != null && layerOf.TryGetValue(r.Element, out int layer) && !_locked.Contains(_document.Layers[layer]))
                result.Add(r.Element);
        }
        return result;
    }

    /// <summary>复制元素，Id 清空，避免和原元素重复（joint 仍引用原来的芯片）。</summary>
    private static CmapElement CopyWithoutId(CmapElement source)
    {
        CmapElement copy = MapElementCloner.Clone(source);
        copy.Id = "";
        return copy;
    }

    private CmapLayer? KeyLayerOrFirst()
    {
        if (_document.Layers.Count == 0) return null;
        return _document.Layers.FirstOrDefault(layer => layer.IsKeyLayer) ?? _document.Layers[0];
    }

    private static string ImageOf(MapChipInfo chip) => chip.Path + "#" + chip.Id.ToString(CultureInfo.InvariantCulture);

    private static bool HasChip(CmapLayer layer, string image, float x, float y, int rotation, bool flip)
        => layer.Elements.Any(e => e.Kind == CmapElementKind.Chip && e.Image == image && e.X == x && e.Y == y
            && e.Rotation == rotation && e.Flip == flip);

    /// <summary>芯片占用的格数，奇数旋转时宽高对调。</summary>
    private static (int Width, int Height) Footprint(MapChipInfo chip, int rotation)
    {
        bool quarter = (rotation & 1) != 0;
        int columns = Math.Max(1, quarter ? chip.Rows : chip.Columns);
        int rows = Math.Max(1, quarter ? chip.Columns : chip.Rows);
        return (columns, rows);
    }

    private static CmapElement NewChip(MapChipInfo chip, string image, float x, float y, int rotation, bool flip)
    {
        bool quarter = (rotation & 1) != 0;
        return new CmapElement
        {
            Kind = CmapElementKind.Chip,
            Image = image,
            X = x,
            Y = y,
            Rotation = rotation,
            Flip = flip,
            Opacity = 100,
            PatternId = 0,
            VisualWidth = (float)(Math.Max(quarter ? chip.Height : chip.Width, 1) / CellPixels),
            VisualHeight = (float)(Math.Max(quarter ? chip.Width : chip.Height, 1) / CellPixels),
        };
    }

    // ---- 历史记录的数据 ----

    private sealed class LayerState
    {
        public LayerState(CmapLayer layer, string name, bool isKeyLayer, string color, string comment, CmapElement[] elements)
        {
            Layer = layer;
            Name = name;
            IsKeyLayer = isKeyLayer;
            Color = color;
            Comment = comment;
            Elements = elements;
        }

        public CmapLayer Layer { get; }

        public string Name { get; }

        public bool IsKeyLayer { get; }

        public string Color { get; }

        public string Comment { get; }

        public CmapElement[] Elements { get; }

        public bool SameAs(LayerState other)
            => ReferenceEquals(Layer, other.Layer) && Name == other.Name && IsKeyLayer == other.IsKeyLayer
                && Color == other.Color && Comment == other.Comment;
    }

    private sealed class DocState
    {
        public DocState(string key, int width, int height, string background, string comment, int cspExpectedCount, LayerState[] layers)
        {
            Key = key;
            Width = width;
            Height = height;
            Background = background;
            Comment = comment;
            CspExpectedCount = cspExpectedCount;
            Layers = layers;
        }

        public string Key { get; }

        public int Width { get; }

        public int Height { get; }

        public string Background { get; }

        public string Comment { get; }

        public int CspExpectedCount { get; }

        public LayerState[] Layers { get; }

        // 原样保留的附加数据：编辑器不改它们，只有整份替换文档时会变。网格矩形按对象引用比较。
        public int Version { get; set; }

        public string[] CspKeys { get; set; } = Array.Empty<string>();

        public string[] EditorAdditional { get; set; } = Array.Empty<string>();

        public CmapMeshRect[] MeshRects { get; set; } = Array.Empty<CmapMeshRect>();

        public string Script { get; set; } = "";
    }

    private sealed class HistoryStep
    {
        public HistoryStep(string name, DocState before, DocState after)
        {
            Name = name;
            Before = before;
            After = after;
        }

        public string Name { get; }

        public DocState Before { get; }

        public DocState After { get; }
    }
}
