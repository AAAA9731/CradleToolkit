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

/// <summary>工具状态机。一次按下到松开是一次拖动；拖动中的编辑包在一个笔画里。</summary>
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

    /// <summary>拖出标记点时的吸附步长（格）。</summary>
    private const double LabelStep = 0.25;

    /// <summary>新标记点的 key，之后由面板改名。</summary>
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

    /// <summary>左键按下（地图像素）。其它按钮忽略。</summary>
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

    /// <summary>鼠标移动（地图像素）。没有拖动时更新悬停框；拖动时按工具做增量编辑。</summary>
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

    /// <summary>左键松开。拖出形状的工具在这里提交。</summary>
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

    /// <summary>键盘命令（画布有焦点时）。返回 true 表示已处理。Ctrl 和 Alt 组合不在这里处理（Ctrl+Z/Y 交给 VS）。</summary>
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
    /// VS 的编辑命令（Delete、Copy、Cut）在画布上的实现，和键盘、菜单走同一段代码。
    /// <paramref name="execute"/> 为 false 时只报告现在能不能做。拖动中不做。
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
                if (execute)
                {
                    CopySelection();
                    DeleteSelection();
                }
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

    /// <summary>在光标格放一个笔刷芯片。占用格网以光标格为中心（奇数旋转时宽高对调）。</summary>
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

    /// <summary>从上一个笔刷格到当前格逐格放置，快速移动时不留空隙。</summary>
    private void PaintTo(Point p)
    {
        (int X, int Y) target = CellOf(p);
        if (_session!.BrushChip?.IsModImage == true)
        {
            // 模组图片不沿路径铺开，拖动时只更新光标格，点一下放一张。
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

    /// <summary>删除光标下最上面的 chip 或 picture。alt 为 true 时可以是任何可见未锁定的层。</summary>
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

    /// <summary>取色：把 chip 或模组图片（res: 开头的 picture）的图、旋转、翻转和层带到笔刷，并切到笔刷工具。原版图片的 picture 不取。</summary>
    private void PickElement(MapElementRef target)
    {
        MapEditSession session = _session!;
        CmapElement element = target.Element;
        bool modPicture = element.Kind == CmapElementKind.Picture && CmapImageSource.IsModImage(element.Image);
        if (element.Kind != CmapElementKind.Chip && !modPicture) return;
        MapChipInfo? chip = session.Catalog?.Resolve(element.Image);
        if (chip == null) return;

        // 图片的 Rotation 是度数，芯片的 Rotation 是四分之一圈。
        int quarters = modPicture ? (int)Math.Round(element.Rotation / 90.0, MidpointRounding.AwayFromZero) : element.Rotation;
        session.BrushChip = chip;
        session.BrushRotation = ((quarters % 4) + 4) % 4;
        session.BrushFlip = element.Flip;
        session.CurrentLayer = target.LayerIndex;
        session.Tool = MapTool.Brush;
    }

    /// <summary>
    /// 选中元素的拖动。按整格（全是 chip 时）或 1/4 格吸附，按住 Shift 为 1/28 格。
    /// 每次都按当前选择移动增量，选择会被会话随着元素替换而更新。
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
            // 点在空白处：清空选择（Ctrl 时保留）。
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
    /// 松开时放下标记点。有 LabelTemplate 时 key 用种类前缀加序号，comment 预填种类的默认 META；
    /// 两步在同一个笔画里，撤销一步拿掉整个点。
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

    /// <summary>标记点拖出的矩形（格，四个角都吸附到 1/4 格）。</summary>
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

    /// <summary>R：笔刷工具时转笔刷，否则把选中的 chip 各转 90 度。</summary>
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

    /// <summary>F：笔刷工具时翻转笔刷，否则翻转选中的 chip。</summary>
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

    /// <summary>对选中的 chip 各做一次修改，整体是一个撤销步。没有选中的 chip 时返回 false。</summary>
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

    /// <summary>方向键移动选中的元素：默认 1 格，Shift 为 1/28 格。</summary>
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

    /// <summary>结束拖动，保留已做的编辑。</summary>
    private void StopDrag()
    {
        if (_strokeOpen) _session?.EndStroke();
        _strokeOpen = false;
        _drag = DragMode.None;
        _strokeChanged = false;
        _strokeRemoved.Clear();
    }

    /// <summary>取消拖动：撤销本次拖动里已经做的编辑（只撤销这一步）。</summary>
    private void CancelDrag()
    {
        bool changed = _strokeChanged;
        StopDrag();
        if (changed) _session?.Undo();
    }

    /// <summary>芯片的占用格网尺寸，奇数旋转时宽高对调。</summary>
    private static void BrushFootprint(MapChipInfo chip, int rotation, out int cols, out int rows)
    {
        bool sideways = (rotation & 1) != 0;
        cols = sideways ? chip.Rows : chip.Columns;
        rows = sideways ? chip.Columns : chip.Rows;
    }

    private static (int X, int Y) CellOf(Point mapPixel)
        => ((int)Math.Floor(mapPixel.X / CellPixels), (int)Math.Floor(mapPixel.Y / CellPixels));

    /// <summary>两个角之间的整格矩形（含两端格）。</summary>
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
