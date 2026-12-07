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
/// Map editing session: holds one <see cref="CmapDocument"/>; all changes go through its public methods for undo, the dirty flag and events.
/// Elements in the document are not modified in place; changes replace them with clones (<see cref="Replace"/>, <see cref="Move"/>).
/// Undo records before and after snapshots of the whole document state (map properties, layers, each layer's element array), up to 200 steps.
/// </summary>
public sealed class MapEditSession
{
    private const int MaxSteps = 200;
    private const double CellPixels = 28.0;

    private readonly CmapDocument _document;
    private readonly List<HistoryStep> _steps = new List<HistoryStep>();
    private readonly List<MapElementRef> _selection = new List<MapElementRef>();
    private readonly IReadOnlyList<MapElementRef> _selectionView;

    // Per-session layer visibility and lock, keyed by layer object; not written to the file and not in undo history.
    private readonly HashSet<CmapLayer> _hidden = new HashSet<CmapLayer>();
    private readonly HashSet<CmapLayer> _locked = new HashSet<CmapLayer>();

    // _steps[i] turns state i into state i+1. When _savedPosition is -1, the saved state is no longer in the history.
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

    /// <summary>Writes to disk (Validate runs first). Throws on failure, leaving the dirty flag unchanged.</summary>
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

    /// <summary>Index of the current layer. Still points to the same layer object after layers are added, removed or moved; clamped into range when it is deleted.</summary>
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

    /// <summary>The value normalized to 0..3 (quarter turns).</summary>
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

    /// <summary>Kind used when the marker tool places a new point; when null, the new point's key is Ev_new and comment is empty. Changing it raises Changed(Tool).</summary>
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

    /// <summary>Replaces the selection. Layer numbers in references follow actual positions in the document; elements not in the document are ignored.</summary>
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

    /// <summary>Starts a stroke: edits until <see cref="EndStroke"/> merge into one undo step. Can nest; only the outermost counts.</summary>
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

    /// <summary>Places a chip at the end of the given layer. Returns null when the layer is locked or an identical chip already exists.</summary>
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

    /// <summary>Places a mod image (picture element) at the end of the given layer. Returns null when the layer is locked or an identical picture already exists.</summary>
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
    /// Center coordinates (cells, may be fractional) of a mod image placed at cell (cellX, cellY). Computed from the rotated bounding box,
    /// so the box's top-left lands exactly on the cell's top-left; rotation is in quarter turns, width and height swap when odd.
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

    /// <summary>Fills cells using the chip's occupied size as the step; skips identical chips already there. Returns how many were placed.</summary>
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

    /// <summary>Deletes elements (skipping locked layers). If a deleted tile or picture is referenced by a joint, the joint point is unbound in the same undo step as the delete.</summary>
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

    /// <summary>Moves the referenced elements by dx, dy cells (clone and replace; joint points move too). Locked layers are skipped.</summary>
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
    /// Clones the target element, lets mutate change it, puts it back in place and returns the new object; old references in the selection are replaced with it.
    /// Doesn't check layer locks (explicit edits in the panel ignore locks). Throws InvalidOperationException when the target is not in the document.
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

    /// <summary>Adds a marker at the end of the layer (FocusX/FocusY = -1) and selects it. cells are in cells, may be fractional.</summary>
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

    /// <summary>Inserts a new layer at index (not key, color #7F7F7FFF). index may equal the layer count.</summary>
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

    /// <summary>Deletes a layer and its elements. The last layer can't be deleted; when the key layer is deleted, the new layer 0 becomes the key layer.</summary>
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

    /// <summary>Moves a layer from fromIndex to toIndex (the index after the move).</summary>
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

    /// <summary>Calls mutate on an existing layer object. Change only Name, Color, Comment; not Elements or IsKeyLayer.</summary>
    public void UpdateLayer(int layerIndex, Action<CmapLayer> mutate)
    {
        if (mutate == null) throw new ArgumentNullException(nameof(mutate));
        CmapLayer layer = LayerAt(layerIndex);
        Edit("Edit layer", () => mutate(layer));
    }

    /// <summary>Makes the given layer the only key layer.</summary>
    public void SetKeyLayer(int layerIndex)
    {
        LayerAt(layerIndex);
        Edit("Set key layer", () =>
        {
            for (int i = 0; i < _document.Layers.Count; i++)
                _document.Layers[i].IsKeyLayer = i == layerIndex;
        });
    }

    /// <summary>Calls mutate on the document. Change only Key, Width, Height, Background, Comment, Script.</summary>
    public void UpdateMap(Action<CmapDocument> mutate)
    {
        if (mutate == null) throw new ArgumentNullException(nameof(mutate));
        Edit("Edit map", () => mutate(_document));
    }

    /// <summary>
    /// Replaces the current document with all of document's content (map properties, CSP, editor extra strings, grid rectangles, layers) as one undo step.
    /// <see cref="Document"/> stays the same object; document's layer objects are moved in directly, so don't use document afterwards. Clears the selection and makes the key layer current.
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
            // The old document's tiles were all replaced; joint points in the new document pointing at missing tiles must be unbound too, otherwise it can't be saved.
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
    /// Appends clones of elements to the end of layer layerIndex (clones' Id cleared), selects the new elements and returns their references.
    /// The caller's objects are not put into the document; when the layer is locked, does nothing and returns an empty list.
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
    /// Moves the referenced elements to the end (toFront) or start (!toFront) of their own layers, keeping their relative order. Locked layers are skipped.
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
    /// Moves the referenced elements to the end of layer targetLayerIndex in their original document order; element objects stay the same and the selection follows.
    /// Does nothing when the target layer is locked; elements on locked source layers stay.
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
    /// Inserts a copy of a layer above layerIndex: name plus "_copy", same color and comment, not a key layer, elements cloned.
    /// Returns the new layer's index (i.e. layerIndex). Copying works even when the source layer is locked.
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

    /// <summary>Undo and redo are not allowed during a stroke.</summary>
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

    /// <summary>false when the current state matches the saved one.</summary>
    public bool IsDirty => _position != _savedPosition;

    /// <summary>Marks the current position as saved (also after loading).</summary>
    public void MarkSaved()
    {
        _savedPosition = _position;
        UpdateDirty();
    }

    public event EventHandler<MapChangedEventArgs>? Changed;

    public event EventHandler? DirtyChanged;

    // ---- Common path for edits ----

    /// <summary>
    /// Runs one edit. Outside a stroke it is its own undo step; on error it rolls back this edit and rethrows.
    /// The event's Kind comes from comparing the before and after snapshots.
    /// </summary>
    /// <summary>extra is merged into the event's Kind only when this edit actually changed something.</summary>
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

    /// <summary>After element or layer changes, aligns the selection to the current layer numbers; deleted elements leave the selection; old objects in replaced are swapped for new ones.</summary>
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
    /// After deleting tiles or pictures, unbinds joint points pointing at Ids that no longer exist (ChipId cleared; TmapWriter treats empty as an unbound point).
    /// Otherwise the whole map fails Validate with "Joint references an unknown put id" and can't be saved.
    /// Joints are changed by clone and replace, so old objects in undo snapshots are unaffected; joints on locked layers are changed too, otherwise saving still fails.
    /// Returns a map from old joints to new joints for ReconcileSelection to swap the selection; empty when nothing changed.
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

    // ---- Snapshots ----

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

        // Elements are aligned by layer object: adding, removing and moving layers don't count as element changes by themselves; only a different element array on some layer does.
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

    // ---- Lookup and helpers ----

    private CmapLayer LayerAt(int layerIndex)
    {
        if ((uint)layerIndex >= (uint)_document.Layers.Count) throw new ArgumentOutOfRangeException(nameof(layerIndex));
        return _document.Layers[layerIndex];
    }

    /// <summary>Finds an element by the reference's layer number; when the layer number is wrong and the whole document doesn't have it, returns false.</summary>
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

    /// <summary>The referenced elements that are actually in the document and on unlocked layers.</summary>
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

    /// <summary>Copies an element with Id cleared to avoid duplicating the original (joints still reference the original chips).</summary>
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

    /// <summary>Cells a chip occupies; width and height swap for odd rotations.</summary>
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

    // ---- History data ----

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

        // Extra data kept as is: the editor doesn't change it; it changes only when the whole document is replaced. Grid rectangles are compared by object reference.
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
