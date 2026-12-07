using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using CradleLoader.Map.Authoring;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Editor;

/// <summary>One context menu item. With a null Action and no children, it shows text only; Reason is why it is disabled.</summary>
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

    /// <summary>When not null, the item is checkable.</summary>
    public bool? IsChecked { get; set; }

    public List<MapCanvasMenuItem> Children { get; } = new List<MapCanvasMenuItem>();
}

/// <summary>Context menu: builds items from what is under the cursor and replaces the canvas's own ContextMenu.</summary>
public sealed partial class MapCanvas
{
    private static readonly string EmptyClipboardReason = Strings.Map_NothingCopiedCtrlCCopiesThe;
    private static readonly string LockedLayerReason = Strings.Map_TheLayerIsLocked;

    /// <summary>Request for "Edit in inspector"; the argument is the element to edit. The host subscribes and switches the inspector to it.</summary>
    internal event Action<MapElementRef>? InspectRequested;

    /// <summary>
    /// Context menu contents under the cursor (map pixels). An unselected element under the cursor is selected first; an element already in a multi-selection keeps the selection.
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
            new MapCanvasMenuItem(Strings.Map_Delete, () => DeleteSelection()),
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

        items.Add(new MapCanvasMenuItem(Strings.Map_Select, () => session.Select(new[] { target })));
        items.Add(new MapCanvasMenuItem(Strings.Map_Delete, () => DeleteSelection()));
        if (kind == CmapElementKind.LabelPoint)
        {
            items.Add(new MapCanvasMenuItem(Strings.Map_EditInInspector, () =>
            {
                session.Select(new[] { target });
                InspectRequested?.Invoke(target);
            }));
            return items;
        }
        if (isChip)
        {
            items.Add(new MapCanvasMenuItem(Strings.Map_Rotate, () => RotateSelectedChips()));
            items.Add(new MapCanvasMenuItem(Strings.Map_Flip, () => FlipSelectedChips()));
        }
        items.Add(MapCanvasMenuItem.Divider());
        if (isChip)
        {
            string? lockReason = locked ? LockedLayerReason : null;
            items.Add(new MapCanvasMenuItem(Strings.Map_BringToFront, () => ReorderSelection(toFront: true), !locked, lockReason));
            items.Add(new MapCanvasMenuItem(Strings.Map_SendToBack, () => ReorderSelection(toFront: false), !locked, lockReason));
            items.Add(MapCanvasMenuItem.Divider());
            items.Add(new MapCanvasMenuItem(Strings.Map_PickAsBrush, () => PickElement(target)));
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
            new MapCanvasMenuItem(Strings.Map_Paste, () => PasteAt(mapPixel), canPaste, pasteReason),
            new MapCanvasMenuItem(Strings.Map_AddLabelPointHere, () => AddLabelAt(mapPixel), !locked,
                locked ? LockedLayerReason : null),
            SpawnMenuItem(session, mapPixel),
            DoorMenuItem(session, mapPixel),
            MapCanvasMenuItem.Divider(),
            new MapCanvasMenuItem(Strings.Map_FitToMap, () => FitToMap()),
            new MapCanvasMenuItem(Strings.Map_Grid, () => session.ShowGrid = !session.ShowGrid) { IsChecked = session.ShowGrid },
            new MapCanvasMenuItem(Strings.Map_Labels, () => session.ShowLabels = !session.ShowLabels) { IsChecked = session.ShowLabels },
        };
    }

    /// <summary>The submenu lists each layer. Disabled when the target layer is locked, or when all selected elements are already on that layer.</summary>
    private MapCanvasMenuItem MoveToLayerMenu(MapEditSession session)
    {
        var menu = new MapCanvasMenuItem(Strings.Map_MoveToLayer);
        for (int i = 0; i < session.Document.Layers.Count; i++)
        {
            int target = i;
            bool targetLocked = session.IsLayerLocked(target);
            bool allInTarget = session.Selection.Count > 0 && session.Selection.All(r => r.LayerIndex == target);
            string? reason = targetLocked ? Strings.Map_ThatLayerIsLocked : (allInTarget ? Strings.Map_AlreadyInThisLayer : null);
            menu.Children.Add(new MapCanvasMenuItem(target + ": " + session.Document.Layers[target].Name,
                () => MoveSelectionToLayer(target), !targetLocked && !allInTarget, reason));
        }
        return menu;
    }

    /// <summary>Adds a zero-size marker at the cursor (snapped to 1/4 cell).</summary>
    private void AddLabelAt(Point mapPixel)
    {
        MapEditSession session = _session!;
        int layer = session.CurrentLayer;
        if (session.IsLayerLocked(layer)) return;

        Point cell = SnapCell(mapPixel, LabelStep);
        session.AddLabelPoint(layer, NewLabelKey, new Rect(cell.X, cell.Y, 0, 0));
    }

    /// <summary>Bring to front (toFront) / Send to back: applies to the selected elements, each moving within its own layer.</summary>
    private void ReorderSelection(bool toFront)
    {
        MapEditSession session = _session!;
        if (session.Selection.Count == 0) return;
        session.ReorderElements(session.Selection.ToList(), toFront);
    }

    /// <summary>Move to layer: moves the selected elements to the end of the target layer (one undo step).</summary>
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
    /// Flip. A flipped tile with opacity 0 can't be saved (TMAP can't encode it), so flipping raises opacity to 1, same as the inspector's flip button.
    /// </summary>
    private static void FlipChip(CmapElement e)
    {
        e.Flip = !e.Flip;
        if (e.Flip && e.Opacity == 0) e.Opacity = 1;
    }

    /// <summary>
    /// Refills the canvas's ContextMenu for what is under the cursor (map pixels). Returns false when there are no items, and the caller cancels opening.
    /// The menu object is always the same one: on right-click WPF looks for the element to open a menu by whether ContextMenu is null, and nulling it would make the next right-click miss the canvas.
    /// Called by OnContextMenuOpening.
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
