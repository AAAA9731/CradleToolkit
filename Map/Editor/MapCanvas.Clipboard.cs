using System.Collections.Generic;
using System.Linq;
using System.Windows;
using CradleLoader.Map.Authoring;

namespace CradleToolkit.Map.Editor;

/// <summary>复制和粘贴：复制保存选中元素的克隆（进程内共享，可以在不同地图之间粘贴），粘贴时再克隆。</summary>
public sealed partial class MapCanvas
{
    private static readonly List<CmapElement> CopiedElements = new List<CmapElement>();

    /// <summary>剪贴板里有没有元素（菜单和 VS 的粘贴命令用来决定是否启用）。</summary>
    internal static bool HasClipboard => CopiedElements.Count > 0;

    /// <summary>选中里有能复制的元素（关节不算）。</summary>
    private bool HasCopyableSelection() => _session!.Selection.Any(r => r.Element.Kind != CmapElementKind.Joint);

    /// <summary>Ctrl+C。关节不复制。返回是否复制了东西。</summary>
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
    /// Ctrl+X：复制后删掉进了剪贴板的元素。关节不进剪贴板，所以留在原地（删了就找不回来）；
    /// 被剪走的图块上绑的关节点由会话解除绑定，和删除在同一步撤销里。选择里的关节保持选中。
    /// </summary>
    private void CutSelection()
    {
        if (!CopySelection()) return;
        MapEditSession session = _session!;
        session.Remove(session.Selection.Where(r => r.Element.Kind != CmapElementKind.Joint).ToList());
    }

    /// <summary>
    /// 把剪贴板里的元素克隆一份，平移到 cell 处：剪贴板里最左上角的元素落在 cell，其余保持相对位置。
    /// 克隆的 Id 清空，避免和原元素重复。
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
    /// 在 mapPixel 所在的格粘贴（一步撤销），新元素被会话选中。没有可粘贴的元素、拖动中或当前层锁定时返回 false。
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

    /// <summary>Ctrl+V 的粘贴位置：最近的光标位置；没有时用视野中心。</summary>
    private Point PasteAnchor() => _cursorMap ?? ToMap(new Point(ActualWidth / 2, ActualHeight / 2));
}
