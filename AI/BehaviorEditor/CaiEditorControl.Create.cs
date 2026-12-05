#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CradleLoader.AI.Authoring;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>
/// 拖线建节点和挂节点、双击/右键/面板拖放到空白处建游离节点。坐标：屏幕量是 Editor 内的点，画布量是 Nodify 的画布坐标。
/// 画布 = ViewportLocation + 屏幕 / ViewportZoom。
/// </summary>
public partial class CaiEditorControl
{
    // 输出点（底部小圆点）的 Tag，用来判断按下的是不是输出点。
    const string OutputTag = "cai-output";

    CaiWireSession? wireSession;
    CaiNodeViewModel? wireCandidate;
    Action<CaiNodeDescriptor>? pickerChosen;

    static bool IsOutputPoint(object? source) => source is FrameworkElement fe && Equals(fe.Tag, OutputTag);

    /// <summary>编辑器内的屏幕点 → 画布坐标。</summary>
    internal Point ToCanvas(Point screen)
        => new Point(Editor.ViewportLocation.X + screen.X / Editor.ViewportZoom,
                     Editor.ViewportLocation.Y + screen.Y / Editor.ViewportZoom);

    /// <summary>画布坐标 → 编辑器内的屏幕点。</summary>
    internal Point ToScreen(Point canvas)
        => new Point((canvas.X - Editor.ViewportLocation.X) * Editor.ViewportZoom,
                     (canvas.Y - Editor.ViewportLocation.Y) * Editor.ViewportZoom);

    // ---------- 拖线 ----------

    /// <summary>从输出点按下：记下节点，等移动超过阈值再开始拉线；松开时没拉线就折叠或展开。</summary>
    void BeginOutputPress(object? source)
    {
        wireCandidate = (source as FrameworkElement)?.DataContext as CaiNodeViewModel;
        nodeDragCandidate = null;
    }

    void BeginWireFrom(CaiNodeViewModel node, Point screen)
    {
        CaiWireSession? session = viewModel.BeginWire(node.Id);
        if (session == null) return;
        wireSession = session;
        Mouse.Capture(Editor);
        UpdateWireAt(screen);
    }

    void UpdateWireAt(Point screen)
    {
        if (wireSession == null) return;
        viewModel.UpdateWire(wireSession, ToCanvas(screen));
        WirePath.Data = new LineGeometry(ToScreen(wireSession.Start), screen);
        WirePath.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 松手。松在节点上：把节点挂成源节点的子节点（位置不变）。松在空白处：先检查源节点能否再加子节点，
    /// 能的话在松手处弹出选择框，选中后建节点挂上。
    /// </summary>
    void FinishWire(Point screen)
    {
        CaiWireSession session = wireSession!;
        EndWireVisuals();

        if (NodeElementAt(screen)?.DataContext is CaiNodeViewModel target)
        {
            bool attached = viewModel.AttachAt(session.SourceId, target.Id, out string message);
            Report(attached ? message : "Rejected: " + message, !attached);
            return;
        }

        CaiDropPlan plan = viewModel.PlanDrop(null, session.SourceId, CaiDropPosition.Child);
        if (!plan.IsValid)
        {
            Report("Rejected: " + plan.Message, true);
            return;
        }
        Point at = ToCanvas(screen);
        string parentId = session.SourceId;
        OpenPicker(screen, descriptor =>
        {
            bool ok = viewModel.CreateNodeAt(parentId, descriptor, at, out string message);
            Report(ok ? message : "Rejected: " + message, !ok);
        });
    }

    void CancelWire()
    {
        if (wireSession == null) return;
        EndWireVisuals();
        Report("Wire cancelled.", false);
    }

    /// <summary>结束拉线的显示和鼠标捕获。会先把 wireSession 置空，再 Mouse.Capture(null)，避免 LostMouseCapture 再次进来。</summary>
    void EndWireVisuals()
    {
        wireSession = null;
        wireCandidate = null;
        WirePath.Visibility = Visibility.Collapsed;
        WirePath.Data = null;
        if (Mouse.Captured == Editor) Mouse.Capture(null);
    }

    // ---------- 双击、右键、面板拖放：在指定画布位置建游离节点 ----------

    /// <summary>双击空白处：弹出选择框，选中后在双击处建游离节点。双击节点不处理。</summary>
    void Editor_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        Point screen = e.GetPosition(Editor);
        if (NodeElementAt(screen) != null) return;
        OpenFreeNodePicker(screen);
    }

    /// <summary>空白画布右键菜单的 "Add node here…"：在右键位置建游离节点。</summary>
    MenuItem AddNodeHereItem()
    {
        Point screen = Mouse.GetPosition(Editor);
        return Item("Add node here…", null, true, () => OpenFreeNodePicker(screen));
    }

    void OpenFreeNodePicker(Point screen)
    {
        Point at = ToCanvas(screen);
        OpenPicker(screen, descriptor =>
        {
            bool ok = viewModel.CreateNodeAt(null, descriptor, at, out string message);
            Report(ok ? message : "Rejected: " + message, !ok);
        });
    }

    /// <summary>面板拖到空白处：不弹框，直接在落点建游离节点。</summary>
    void DropPaletteOnBlank(DragEventArgs e, CaiPaletteItem palette)
    {
        Point at = ToCanvas(e.GetPosition(Editor));
        bool ok = viewModel.CreateNodeAt(null, palette.Descriptor, at, out string message);
        Report(ok ? message : "Rejected: " + message, !ok);
    }

    // ---------- 选择框 ----------

    /// <summary>在编辑器内的屏幕点弹出选择框。选中调用 <paramref name="onChosen"/>；取消不调用。</summary>
    void OpenPicker(Point screen, Action<CaiNodeDescriptor> onChosen)
    {
        pickerChosen = onChosen;
        Picker.Open(viewModel.PaletteEntries);
        PickerPopup.HorizontalOffset = screen.X;
        PickerPopup.VerticalOffset = screen.Y;
        PickerPopup.IsOpen = true;
        Picker.FocusSearch();
    }

    void Picker_Chosen(object? sender, EventArgs e)
    {
        Action<CaiNodeDescriptor>? done = pickerChosen;
        CaiPaletteItem? item = Picker.Picked;
        pickerChosen = null;
        PickerPopup.IsOpen = false;
        if (done != null && item != null) done(item.Descriptor);
    }

    void Picker_Cancelled(object? sender, EventArgs e) => PickerPopup.IsOpen = false;

    /// <summary>点到外面或取消时关闭。没有确认过就是取消。</summary>
    void PickerPopup_Closed(object? sender, EventArgs e)
    {
        if (pickerChosen == null) return;
        pickerChosen = null;
        Report("Cancelled.", false);
    }
}
