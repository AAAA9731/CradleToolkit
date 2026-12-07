using System.Collections.Generic;
using System.Linq;
using System.Windows;
using CradleLoader.Map.Authoring;

namespace CradleToolkit.Map.Editor;

/// <summary>Copy and paste: copy keeps clones of the selected elements (shared within the process, so they can be pasted into another map), and paste clones them again.</summary>
public sealed partial class MapCanvas
{
    private static readonly List<CmapElement> CopiedElements = new List<CmapElement>();

    /// <summary>Whether the clipboard has elements (used by the menu and VS's paste command to decide whether to enable).</summary>
    internal static bool HasClipboard => CopiedElements.Count > 0;

    /// <summary>The selection has copyable elements (joints don't count).</summary>
    private bool HasCopyableSelection() => _session!.Selection.Any(r => r.Element.Kind != CmapElementKind.Joint);

    /// <summary>Ctrl+C. Joints are not copied. Returns whether anything was copied.</summary>
    private bool CopySelection()
    {
        MapEditSession session = _session!;
        List<CmapElement> selected = session.Selection
            .Select(r => r.Element)
            .Where(e => e.Kind != CmapElementKind.Joint)
            .ToList();
        if (selected.Count == 0) return false;

        CopiedElements.Clear();
        foreach (CmapElement element in selected) CopiedElements.Add(MapElementCloner.Clone(element));
        return true;
    }

    /// <summary>
    /// Ctrl+X: copies, then deletes the elements that went into the clipboard. Joints don't go into the clipboard, so they stay in place (deleting would lose them);
    /// joint points bound to the cut tiles are unbound by the session, in the same undo step as the delete. Joints in the selection stay selected.
    /// </summary>
    private void CutSelection()
    {
        if (!CopySelection()) return;
        MapEditSession session = _session!;
        session.Remove(session.Selection.Where(r => r.Element.Kind != CmapElementKind.Joint).ToList());
    }

    /// <summary>
    /// Clones the clipboard elements and moves them to cell: the top-left element in the clipboard lands on cell, the rest keep their relative positions.
    /// The clones' Id is cleared to avoid duplicating the originals.
    /// </summary>
    internal static List<CmapElement> ClipboardClonesAt(double cellX, double cellY)
    {
        if (CopiedElements.Count == 0) return new List<CmapElement>();

        float minX = CopiedElements.Min(e => e.X);
        float minY = CopiedElements.Min(e => e.Y);
        return CopiedElements.Select(source =>
        {
            CmapElement clone = MapElementCloner.Clone(source);
            clone.Id = "";
            clone.X = (float)(source.X - minX + cellX);
            clone.Y = (float)(source.Y - minY + cellY);
            return clone;
        }).ToList();
    }

    /// <summary>
    /// Pastes at the cell containing mapPixel (one undo step); the session selects the new elements. Returns false when there is nothing to paste, while dragging, or when the current layer is locked.
    /// </summary>
    private bool PasteAt(Point mapPixel)
    {
        MapEditSession session = _session!;
        int layer = session.CurrentLayer;
        if (IsDragging || CopiedElements.Count == 0 || session.IsLayerLocked(layer)) return false;

        (int X, int Y) cell = CellOf(mapPixel);
        List<CmapElement> clones = ClipboardClonesAt(cell.X, cell.Y);
        session.BeginStroke("Paste");
        try
        {
            session.InsertElements(layer, clones);
        }
        finally
        {
            session.EndStroke();
        }
        return true;
    }

    /// <summary>Paste position for Ctrl+V: the latest cursor position; the view center when there is none.</summary>
    private Point PasteAnchor() => _cursorMap ?? ToMap(new Point(ActualWidth / 2, ActualHeight / 2));
}
