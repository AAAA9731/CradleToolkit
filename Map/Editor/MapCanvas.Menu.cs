using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CradleLoader.Map.Authoring;

namespace CradleToolkit.Map.Editor;

/// <summary>右键菜单的一项。Action 为 null 且没有子项时只显示文字；Reason 是禁用的原因。</summary>
internal sealed class MapCanvasMenuItem
{
    private MapCanvasMenuItem(bool separator, string header, Action? action, bool enabled, string? reason)
    {
        IsSeparator = separator;
        Header = header;
        Action = action;
        IsEnabled = enabled;
        Reason = reason;
    }

    public MapCanvasMenuItem(string header, Action? action = null, bool enabled = true, string? reason = null)
        : this(false, header, action, enabled, reason)
    {
    }

    public static MapCanvasMenuItem Divider() => new MapCanvasMenuItem(true, "", null, true, null);

    public bool IsSeparator { get; }

    public string Header { get; }

    public Action? Action { get; }

    public bool IsEnabled { get; }

    public string? Reason { get; }

    /// <summary>非 null 时为可勾选项。</summary>
    public bool? IsChecked { get; set; }

    public List<MapCanvasMenuItem> Children { get; } = new List<MapCanvasMenuItem>();
}

/// <summary>右键菜单：按光标下的内容生成菜单项，替换画布自己的 ContextMenu。</summary>
public sealed partial class MapCanvas
{
    private const string EmptyClipboardReason = "Nothing copied. Ctrl+C copies the selection.";
    private const string LockedLayerReason = "The layer is locked.";

    /// <summary>"Edit in inspector" 的请求，参数是要编辑的元素。宿主订阅后把检查器切到它。</summary>
    internal event Action<MapElementRef>? InspectRequested;

    /// <summary>
    /// 光标下的右键菜单内容（地图像素）。光标下是未选中的元素时先把它选中；已在多选里的元素保留选择。
    /// </summary>
    internal List<MapCanvasMenuItem> ContextMenuFor(Point mapPixel)
    {
        var items = new List<MapCanvasMenuItem>();
        MapEditSession? session = _session;
        if (session == null) return items;
        EnsureItems();

        MapElementRef? hit = HitTest(mapPixel, IsVisibleLayer, labels: true, chipsOnly: false);
        if (!hit.HasValue) return EmptyItems(session, mapPixel);

        MapElementRef target = hit.Value;
        if (!session.Selection.Contains(target)) session.Select(new[] { target });
        if (session.Selection.Count > 1) return MultiItems(session);
        return SingleItems(session, target);
    }

    private bool IsVisibleLayer(int layer) => _session != null && _session.IsLayerVisible(layer);

    private List<MapCanvasMenuItem> MultiItems(MapEditSession session)
    {
        return new List<MapCanvasMenuItem>
        {
            new MapCanvasMenuItem("Delete", () => DeleteSelection()),
            MapCanvasMenuItem.Divider(),
            MoveToLayerMenu(session),
        };
    }

    private List<MapCanvasMenuItem> SingleItems(MapEditSession session, MapElementRef target)
    {
        var items = new List<MapCanvasMenuItem>();
        CmapElementKind kind = target.Element.Kind;
        bool isChip = kind == CmapElementKind.Chip;
        bool locked = session.IsLayerLocked(target.LayerIndex);

        items.Add(new MapCanvasMenuItem("Select", () => session.Select(new[] { target })));
        items.Add(new MapCanvasMenuItem("Delete", () => DeleteSelection()));
        if (kind == CmapElementKind.LabelPoint)
        {
            items.Add(new MapCanvasMenuItem("Edit in inspector", () =>
            {
                session.Select(new[] { target });
                InspectRequested?.Invoke(target);
            }));
            return items;
        }
        if (isChip)
        {
            items.Add(new MapCanvasMenuItem("Rotate", () => RotateSelectedChips()));
            items.Add(new MapCanvasMenuItem("Flip", () => FlipSelectedChips()));
        }
        items.Add(MapCanvasMenuItem.Divider());
        if (isChip)
        {
            string? lockReason = locked ? LockedLayerReason : null;
            items.Add(new MapCanvasMenuItem("Bring to front", () => ReorderSelection(toFront: true), !locked, lockReason));
            items.Add(new MapCanvasMenuItem("Send to back", () => ReorderSelection(toFront: false), !locked, lockReason));
            items.Add(MapCanvasMenuItem.Divider());
            items.Add(new MapCanvasMenuItem("Pick as brush", () => PickElement(target)));
        }
        items.Add(MoveToLayerMenu(session));
        return items;
    }

    private List<MapCanvasMenuItem> EmptyItems(MapEditSession session, Point mapPixel)
    {
        bool locked = session.IsLayerLocked(session.CurrentLayer);
        bool canPaste = CopiedElements.Count > 0 && !locked;
        string? pasteReason = CopiedElements.Count == 0 ? EmptyClipboardReason : (locked ? LockedLayerReason : null);
        return new List<MapCanvasMenuItem>
        {
            new MapCanvasMenuItem("Paste", () => PasteAt(mapPixel), canPaste, pasteReason),
            new MapCanvasMenuItem("Add label point here", () => AddLabelAt(mapPixel), !locked,
                locked ? LockedLayerReason : null),
            SpawnMenuItem(session, mapPixel),
            DoorMenuItem(session, mapPixel),
            MapCanvasMenuItem.Divider(),
            new MapCanvasMenuItem("Fit to map", () => FitToMap()),
            new MapCanvasMenuItem("Grid", () => session.ShowGrid = !session.ShowGrid) { IsChecked = session.ShowGrid },
            new MapCanvasMenuItem("Labels", () => session.ShowLabels = !session.ShowLabels) { IsChecked = session.ShowLabels },
        };
    }

    /// <summary>子菜单列出各层。目标层已锁定，或选中的元素都已在该层里时禁用。</summary>
    private MapCanvasMenuItem MoveToLayerMenu(MapEditSession session)
    {
        var menu = new MapCanvasMenuItem("Move to layer");
        for (int i = 0; i < session.Document.Layers.Count; i++)
        {
            int target = i;
            bool targetLocked = session.IsLayerLocked(target);
            bool allInTarget = session.Selection.Count > 0 && session.Selection.All(r => r.LayerIndex == target);
            string? reason = targetLocked ? "That layer is locked." : (allInTarget ? "Already in this layer." : null);
            menu.Children.Add(new MapCanvasMenuItem(target + ": " + session.Document.Layers[target].Name,
                () => MoveSelectionToLayer(target), !targetLocked && !allInTarget, reason));
        }
        return menu;
    }

    /// <summary>在光标处加一个零尺寸标记点（吸附到 1/4 格）。</summary>
    private void AddLabelAt(Point mapPixel)
    {
        MapEditSession session = _session!;
        int layer = session.CurrentLayer;
        if (session.IsLayerLocked(layer)) return;

        Point cell = SnapCell(mapPixel, LabelStep);
        session.AddLabelPoint(layer, NewLabelKey, new Rect(cell.X, cell.Y, 0, 0));
    }

    /// <summary>Bring to front（toFront）/ Send to back：作用于选中的元素，各自在所在层内移动。</summary>
    private void ReorderSelection(bool toFront)
    {
        MapEditSession session = _session!;
        if (session.Selection.Count == 0) return;
        session.ReorderElements(session.Selection.ToList(), toFront);
    }

    /// <summary>Move to layer：把选中的元素移到目标层末尾（一步撤销）。</summary>
    private void MoveSelectionToLayer(int targetLayer)
    {
        MapEditSession session = _session!;
        if (session.Selection.Count == 0) return;
        session.MoveToLayer(session.Selection.ToList(), targetLayer);
    }

    private bool RotateSelectedChips() => EditSelectedChips("Rotate", RotateChip);

    private bool FlipSelectedChips() => EditSelectedChips("Flip", FlipChip);

    private static void RotateChip(CmapElement e)
    {
        e.Rotation = (e.Rotation + 1) & 3;
        (e.VisualWidth, e.VisualHeight) = (e.VisualHeight, e.VisualWidth);
    }

    /// <summary>
    /// 翻转。翻转且透明度为 0 的图块存不了盘（TMAP 不能编码），所以翻转时把透明度提到 1，和检查器的翻转按钮一致。
    /// </summary>
    private static void FlipChip(CmapElement e)
    {
        e.Flip = !e.Flip;
        if (e.Flip && e.Opacity == 0) e.Opacity = 1;
    }

    /// <summary>
    /// 按光标下的内容重填画布的 ContextMenu（地图像素）。没有可用项时返回 false，调用方取消弹出。
    /// 菜单对象始终挂着同一个：WPF 在右键时按 ContextMenu 是否为空来找弹菜单的元素，置空会让下一次右键找不到画布。
    /// 由 OnContextMenuOpening 调用。
    /// </summary>
    internal bool UpdateContextMenuAt(Point mapPixel)
    {
        if (ContextMenu == null) ContextMenu = new ContextMenu();
        ContextMenu menu = ContextMenu;
        menu.Items.Clear();
        List<MapCanvasMenuItem> items = ContextMenuFor(mapPixel);
        foreach (MapCanvasMenuItem item in items) menu.Items.Add(ToMenuElement(item));
        return items.Count > 0;
    }

    private Control ToMenuElement(MapCanvasMenuItem item)
    {
        if (item.IsSeparator) return new Separator();

        var element = new MenuItem { Header = item.Header, IsEnabled = item.IsEnabled, ToolTip = item.Reason };
        if (item.IsChecked.HasValue)
        {
            element.IsCheckable = true;
            element.IsChecked = item.IsChecked.Value;
        }
        foreach (MapCanvasMenuItem child in item.Children) element.Items.Add(ToMenuElement(child));
        if (item.Action != null)
        {
            Action action = item.Action;
            element.Click += (s, e) =>
            {
                action();
                InvalidateVisual();
            };
        }
        return element;
    }
}
