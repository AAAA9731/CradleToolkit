using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using CradleLoader.Map.Authoring;
using CradleToolkit.Editors;
using CradleToolkit.Map.Assets;
using CradleToolkit.Map.Editor.Elements;

namespace CradleToolkit.Map.Editor;

/// <summary>Tool state machine. Each press-to-release is one drag; edits during the drag are wrapped in one stroke.</summary>
public sealed partial class MapCanvas
{
    private enum DragMode
    {
        None,
        Move,
        Marquee,
        Paint,
        Erase,
        Fill,
        Label,
    }

    /// <summary>Snap step (cells) when dragging out a marker.</summary>
    private const double LabelStep = 0.25;

    /// <summary>Key of a new marker; renamed later in the panel.</summary>
    private const string NewLabelKey = "Ev_new";

    private DragMode _drag = DragMode.None;
    private MouseButton _dragButton;
    private Point _dragStart;
    private Point _dragCurrent;
    private Point _moveApplied;
    private (int X, int Y) _paintCell;
    private bool _strokeOpen;
    private bool _strokeChanged;
    private string _strokeName = "";
    private readonly HashSet<CmapElement> _strokeRemoved = new HashSet<CmapElement>(new ReferenceComparer<CmapElement>());
    private MapElementRef? _hover;
    private Point? _cursorMap;

    internal bool IsDragging => _drag != DragMode.None;

    /// <summary>Left button down (map pixels). Other buttons are ignored.</summary>
    internal void PointerDown(Point mapPixel, MouseButton button, ModifierKeys modifiers)
    {
        MapEditSession? session = _session;
        if (session == null || button != MouseButton.Left) return;
        if (_drag != DragMode.None) StopDrag();
        EnsureItems();

        _cursorMap = mapPixel;
        _dragButton = button;
        _dragStart = mapPixel;
        _dragCurrent = mapPixel;
        _moveApplied = new Point(0, 0);
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;

        switch (session.Tool)
        {
            case MapTool.Select:
                BeginSelect(mapPixel, ctrl);
                break;
            case MapTool.Brush:
                BeginPaint(mapPixel);
                break;
            case MapTool.Rect:
                if (session.BrushChip != null && !session.BrushChip.IsModImage && !session.IsLayerLocked(session.CurrentLayer))
                {
                    _drag = DragMode.Fill;
                    _strokeName = "Fill rect";
                }
                break;
            case MapTool.Erase:
                _drag = DragMode.Erase;
                _strokeName = "Erase";
                EraseAt(mapPixel, alt);
                break;
            case MapTool.Picker:
                PickAt(mapPixel);
                break;
            case MapTool.LabelPoint:
                if (!session.IsLayerLocked(session.CurrentLayer))
                {
                    _drag = DragMode.Label;
                    _strokeName = "Label point";
                }
                break;
        }
        InvalidateVisual();
    }

    /// <summary>Mouse move (map pixels). Updates the hover box when not dragging; while dragging, makes incremental edits for the tool.</summary>
    internal void PointerMove(Point mapPixel, ModifierKeys modifiers)
    {
        MapEditSession? session = _session;
        if (session == null) return;

        _cursorMap = mapPixel;
        bool alt = (modifiers & ModifierKeys.Alt) != 0;
        if (_drag == DragMode.None)
        {
            _hover = HoverAt(mapPixel, alt, session.Tool);
        }
        else
        {
            Point previous = _dragCurrent;
            _dragCurrent = mapPixel;
            switch (_drag)
            {
                case DragMode.Move:
                    MoveSelection(modifiers);
                    break;
                case DragMode.Paint:
                    PaintTo(mapPixel);
                    break;
                case DragMode.Erase:
                    EraseSegment(previous, mapPixel, alt);
                    break;
            }
        }
        InvalidateVisual();
    }

    /// <summary>Left button up. Tools that drag out a shape commit here.</summary>
    internal void PointerUp(Point mapPixel, MouseButton button, ModifierKeys modifiers)
    {
        if (_drag == DragMode.None || button != _dragButton) return;
        _dragCurrent = mapPixel;
        _cursorMap = mapPixel;

        MapEditSession? session = _session;
        if (session != null)
        {
            switch (_drag)
            {
                case DragMode.Marquee:
                    FinishMarquee(modifiers);
                    break;
                case DragMode.Fill:
                    FinishFill();
                    break;
                case DragMode.Label:
                    FinishLabel();
                    break;
            }
        }
        StopDrag();
        InvalidateVisual();
    }

    /// <summary>Keyboard commands (when the canvas has focus). Returns true when handled. Ctrl and Alt combinations are not handled here (Ctrl+Z/Y go to VS).</summary>
    internal bool KeyCommand(Key key, ModifierKeys modifiers)
    {
        MapEditSession? session = _session;
        if (session == null || (modifiers & ModifierKeys.Alt) != 0) return false;
        if ((modifiers & ModifierKeys.Control) != 0)
        {
            if (key == Key.C) return CopySelection();
            return key == Key.V && PasteAt(PasteAnchor());
        }
        bool fine = (modifiers & ModifierKeys.Shift) != 0;

        switch (key)
        {
            case Key.V: return SetTool(MapTool.Select);
            case Key.B: return SetTool(MapTool.Brush);
            case Key.U: return SetTool(MapTool.Rect);
            case Key.E: return SetTool(MapTool.Erase);
            case Key.I: return SetTool(MapTool.Picker);
            case Key.L: return SetTool(MapTool.LabelPoint);
            case Key.R: return Rotate();
            case Key.F: return Flip();
            case Key.Escape:
                CancelDrag();
                session.ClearSelection();
                return true;
            case Key.Delete: return DeleteSelection();
            case Key.Left: return Nudge(-1, 0, fine);
            case Key.Right: return Nudge(1, 0, fine);
            case Key.Up: return Nudge(0, -1, fine);
            case Key.Down: return Nudge(0, 1, fine);
            default: return false;
        }
    }

    /// <summary>
    /// Canvas implementation of VS's edit commands (Delete, Copy, Cut), sharing code with the keyboard and menu.
    /// When <paramref name="execute"/> is false, only reports whether it can be done now. Not done while dragging.
    /// </summary>
    internal bool EditCommand(CradleEditCommand command, bool execute)
    {
        MapEditSession? session = _session;
        if (session == null || IsDragging) return false;
        switch (command)
        {
            case CradleEditCommand.Delete:
                if (session.Selection.Count == 0) return false;
                if (execute) DeleteSelection();
                return true;
            case CradleEditCommand.Copy:
                if (!HasCopyableSelection()) return false;
                if (execute) CopySelection();
                return true;
            case CradleEditCommand.Cut:
                if (!HasCopyableSelection()) return false;
                if (execute) CutSelection();
                return true;
            default:
                return false;
        }
    }

    private bool SetTool(MapTool tool)
    {
        if (_drag != DragMode.None) StopDrag();
        _session!.Tool = tool;
        return true;
    }

    private void BeginSelect(Point p, bool ctrl)
    {
        MapEditSession session = _session!;
        MapElementRef? hit = HitTest(p, VisibleUnlocked, labels: true, chipsOnly: false);
        if (!hit.HasValue)
        {
            _drag = DragMode.Marquee;
            return;
        }

        MapElementRef target = hit.Value;
        if (ctrl)
        {
            List<MapElementRef> refs = session.Selection.ToList();
            if (!refs.Remove(target)) refs.Add(target);
            session.Select(refs);
            return;
        }

        if (!session.Selection.Contains(target)) session.Select(new[] { target });
        _drag = DragMode.Move;
        _strokeName = "Move";
    }

    private void BeginPaint(Point p)
    {
        MapEditSession session = _session!;
        if (session.BrushChip == null || session.IsLayerLocked(session.CurrentLayer)) return;
        _drag = DragMode.Paint;
        _strokeName = "Brush";
        _paintCell = CellOf(p);
        PaintCell(_paintCell.X, _paintCell.Y);
    }

    /// <summary>Places one brush chip at the cursor cell. The occupied grid is centered on the cursor cell (width and height swap for odd rotations).</summary>
    private void PaintCell(int cx, int cy)
    {
        MapEditSession session = _session!;
        MapChipInfo? chip = session.BrushChip;
        if (chip == null) return;

        BrushFootprint(chip, session.BrushRotation, out int cols, out int rows);
        EnsureStroke();
        if (session.PlaceChip(session.CurrentLayer, chip, cx - (cols - 1) / 2, cy - (rows - 1) / 2,
                session.BrushRotation, session.BrushFlip) != null)
        {
            _strokeChanged = true;
        }
    }

    /// <summary>Places cell by cell from the previous brush cell to the current one, so fast moves leave no gaps.</summary>
    private void PaintTo(Point p)
    {
        (int X, int Y) target = CellOf(p);
        if (_session!.BrushChip?.IsModImage == true)
        {
            // Mod images aren't laid along the path; dragging only updates the cursor cell, and a click places one.
            _paintCell = target;
            return;
        }
        int steps = Math.Max(Math.Abs(target.X - _paintCell.X), Math.Abs(target.Y - _paintCell.Y));
        for (int i = 1; i <= steps; i++)
        {
            int x = _paintCell.X + (int)Math.Round((target.X - _paintCell.X) * (double)i / steps, MidpointRounding.AwayFromZero);
            int y = _paintCell.Y + (int)Math.Round((target.Y - _paintCell.Y) * (double)i / steps, MidpointRounding.AwayFromZero);
            PaintCell(x, y);
        }
        _paintCell = target;
    }

    private void EraseSegment(Point a, Point b, bool alt)
    {
        int n = Math.Max(1, (int)Math.Ceiling((b - a).Length / 7));
        for (int i = 1; i <= n; i++)
        {
            double t = i / (double)n;
            EraseAt(new Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t), alt);
        }
    }

    /// <summary>Deletes the topmost chip or picture under the cursor. When alt is true it can be on any visible unlocked layer.</summary>
    private void EraseAt(Point p, bool alt)
    {
        MapEditSession session = _session!;
        MapElementRef? hit = HitTest(p,
            layer => alt ? VisibleUnlocked(layer) : (layer == session.CurrentLayer && VisibleUnlocked(layer)),
            labels: false, chipsOnly: true);
        if (!hit.HasValue) return;

        MapElementRef target = hit.Value;
        EnsureStroke();
        session.Remove(new[] { target });
        _strokeRemoved.Add(target.Element);
        _strokeChanged = true;
    }

    private void PickAt(Point p)
    {
        MapElementRef? hit = HitTest(p, _ => true, labels: false, chipsOnly: true);
        if (hit.HasValue) PickElement(hit.Value);
    }

    /// <summary>Eyedropper: takes the image, rotation, flip and layer of a chip or mod image (a picture starting with res:) into the brush and switches to the brush tool. Pictures of vanilla images are not picked.</summary>
    private void PickElement(MapElementRef target)
    {
        MapEditSession session = _session!;
        CmapElement element = target.Element;
        bool modPicture = element.Kind == CmapElementKind.Picture && CmapImageSource.IsModImage(element.Image);
        if (element.Kind != CmapElementKind.Chip && !modPicture) return;
        MapChipInfo? chip = session.Catalog?.Resolve(element.Image);
        if (chip == null) return;

        // A picture's Rotation is in degrees, a chip's in quarter turns.
        int quarters = modPicture ? (int)Math.Round(element.Rotation / 90.0, MidpointRounding.AwayFromZero) : element.Rotation;
        session.BrushChip = chip;
        session.BrushRotation = ((quarters % 4) + 4) % 4;
        session.BrushFlip = element.Flip;
        session.CurrentLayer = target.LayerIndex;
        session.Tool = MapTool.Brush;
    }

    /// <summary>
    /// Dragging selected elements. Snaps to whole cells (when all are chips) or 1/4 cell; 1/28 cell with Shift.
    /// Each move applies the increment to the current selection, which the session updates as elements are replaced.
    /// </summary>
    private void MoveSelection(ModifierKeys modifiers)
    {
        MapEditSession session = _session!;
        IReadOnlyList<MapElementRef> selection = session.Selection;
        if (selection.Count == 0) return;

        bool allChips = selection.All(r => r.Element.Kind == CmapElementKind.Chip);
        double step = (modifiers & ModifierKeys.Shift) != 0 ? 1.0 / CellPixels : (allChips ? 1.0 : LabelStep);
        double targetX = SnapTo((_dragCurrent.X - _dragStart.X) / CellPixels, step);
        double targetY = SnapTo((_dragCurrent.Y - _dragStart.Y) / CellPixels, step);
        double dx = Math.Round(targetX - _moveApplied.X, 6);
        double dy = Math.Round(targetY - _moveApplied.Y, 6);
        if (dx == 0 && dy == 0) return;

        EnsureStroke();
        session.Move(selection.ToList(), dx, dy);
        _strokeChanged = true;
        _moveApplied = new Point(_moveApplied.X + dx, _moveApplied.Y + dy);
    }

    private void FinishMarquee(ModifierKeys modifiers)
    {
        MapEditSession session = _session!;
        bool ctrl = (modifiers & ModifierKeys.Control) != 0;
        Rect area = new Rect(_dragStart, _dragCurrent);
        if (area.Width * _zoom < 2 && area.Height * _zoom < 2)
        {
            // Click on empty space: clears the selection (kept with Ctrl).
            if (!ctrl) session.ClearSelection();
            return;
        }

        List<MapElementRef> refs = ctrl ? session.Selection.ToList() : new List<MapElementRef>();
        foreach (MapElementRef r in ElementsIn(area, labels: true))
        {
            if (!refs.Contains(r)) refs.Add(r);
        }
        session.Select(refs);
    }

    private void FinishFill()
    {
        MapEditSession session = _session!;
        MapChipInfo? chip = session.BrushChip;
        if (chip == null || session.IsLayerLocked(session.CurrentLayer)) return;

        EnsureStroke();
        int count = session.FillRect(session.CurrentLayer, chip, CellRectOf(_dragStart, _dragCurrent),
            session.BrushRotation, session.BrushFlip);
        if (count > 0) _strokeChanged = true;
    }

    /// <summary>
    /// Places the marker on release. With a LabelTemplate, the key is the kind prefix plus a number and comment is prefilled with the kind's default META;
    /// both steps are in one stroke, so one undo removes the whole marker.
    /// </summary>
    private void FinishLabel()
    {
        MapEditSession session = _session!;
        int layer = session.CurrentLayer;
        if (session.IsLayerLocked(layer)) return;

        EnsureStroke();
        MapElementKind? template = session.LabelTemplate;
        if (template == null)
        {
            session.AddLabelPoint(layer, NewLabelKey, LabelCells());
        }
        else
        {
            IEnumerable<string> keys = session.Document.Layers[layer].Elements
                .Where(e => e.Kind == CmapElementKind.LabelPoint).Select(e => e.Key);
            CmapElement added = session.AddLabelPoint(layer, template.NewKey(keys), LabelCells());
            string comment = template.DefaultComment();
            if (comment.Length > 0) session.Replace(new MapElementRef(layer, added), e => e.Comment = comment);
        }
        _strokeChanged = true;
    }

    /// <summary>Rectangle dragged out for a marker (cells, all four corners snapped to 1/4 cell).</summary>
    private Rect LabelCells() => new Rect(SnapCell(_dragStart, LabelStep), SnapCell(_dragCurrent, LabelStep));

    private MapElementRef? HoverAt(Point p, bool alt, MapTool tool)
    {
        switch (tool)
        {
            case MapTool.Select:
                return HitTest(p, VisibleUnlocked, labels: true, chipsOnly: false);
            case MapTool.Erase:
                return HitTest(p, layer => alt ? VisibleUnlocked(layer) : (layer == _session!.CurrentLayer && VisibleUnlocked(layer)),
                    labels: false, chipsOnly: true);
            case MapTool.Picker:
                return HitTest(p, _ => true, labels: false, chipsOnly: true);
            default:
                return null;
        }
    }

    /// <summary>R: rotates the brush with the brush tool, otherwise rotates each selected chip by 90 degrees.</summary>
    private bool Rotate()
    {
        if (IsDragging) return false;
        MapEditSession session = _session!;
        if (session.Tool == MapTool.Brush)
        {
            session.BrushRotation = (session.BrushRotation + 1) & 3;
            return true;
        }
        return RotateSelectedChips();
    }

    /// <summary>F: flips the brush with the brush tool, otherwise flips the selected chips.</summary>
    private bool Flip()
    {
        if (IsDragging) return false;
        MapEditSession session = _session!;
        if (session.Tool == MapTool.Brush)
        {
            session.BrushFlip = !session.BrushFlip;
            return true;
        }
        return FlipSelectedChips();
    }

    /// <summary>Applies one change to each selected chip, all as one undo step. Returns false when no chip is selected.</summary>
    private bool EditSelectedChips(string name, Action<CmapElement> mutate)
    {
        MapEditSession session = _session!;
        List<MapElementRef> chips = session.Selection.Where(r => r.Element.Kind == CmapElementKind.Chip).ToList();
        if (chips.Count == 0) return false;

        session.BeginStroke(name);
        try
        {
            foreach (MapElementRef r in chips) session.Replace(r, mutate);
        }
        finally
        {
            session.EndStroke();
        }
        return true;
    }

    private bool DeleteSelection()
    {
        MapEditSession session = _session!;
        if (IsDragging || session.Selection.Count == 0) return false;
        session.Remove(session.Selection.ToList());
        session.ClearSelection();
        return true;
    }

    /// <summary>Arrow keys move the selected elements: 1 cell by default, 1/28 cell with Shift.</summary>
    private bool Nudge(double dx, double dy, bool fine)
    {
        MapEditSession session = _session!;
        if (IsDragging || session.Selection.Count == 0) return false;
        double step = fine ? 1.0 / CellPixels : 1.0;
        session.Move(session.Selection.ToList(), dx * step, dy * step);
        return true;
    }

    private void EnsureStroke()
    {
        if (_strokeOpen) return;
        _session!.BeginStroke(_strokeName);
        _strokeOpen = true;
    }

    /// <summary>Ends the drag, keeping the edits made.</summary>
    private void StopDrag()
    {
        if (_strokeOpen) _session?.EndStroke();
        _strokeOpen = false;
        _drag = DragMode.None;
        _strokeChanged = false;
        _strokeRemoved.Clear();
    }

    /// <summary>Cancels the drag: undoes the edits made during this drag (only this step).</summary>
    private void CancelDrag()
    {
        bool changed = _strokeChanged;
        StopDrag();
        if (changed) _session?.Undo();
    }

    /// <summary>Size of a chip's occupied grid; width and height swap for odd rotations.</summary>
    private static void BrushFootprint(MapChipInfo chip, int rotation, out int cols, out int rows)
    {
        bool sideways = (rotation & 1) != 0;
        cols = sideways ? chip.Rows : chip.Columns;
        rows = sideways ? chip.Columns : chip.Rows;
    }

    private static (int X, int Y) CellOf(Point mapPixel)
        => ((int)Math.Floor(mapPixel.X / CellPixels), (int)Math.Floor(mapPixel.Y / CellPixels));

    /// <summary>Whole-cell rectangle between two corners (both end cells included).</summary>
    private static Int32Rect CellRectOf(Point a, Point b)
    {
        int x0 = (int)Math.Floor(Math.Min(a.X, b.X) / CellPixels);
        int y0 = (int)Math.Floor(Math.Min(a.Y, b.Y) / CellPixels);
        int x1 = (int)Math.Floor(Math.Max(a.X, b.X) / CellPixels);
        int y1 = (int)Math.Floor(Math.Max(a.Y, b.Y) / CellPixels);
        return new Int32Rect(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    private static Point SnapCell(Point mapPixel, double step)
        => new Point(SnapTo(mapPixel.X / CellPixels, step), SnapTo(mapPixel.Y / CellPixels, step));

    private static double SnapTo(double value, double step) => Math.Round(value / step, MidpointRounding.AwayFromZero) * step;
}
