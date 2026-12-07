#nullable enable
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using CradleLoader.AI.Authoring;
using CradleToolkit.Localization;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>
/// Dragging a wire to create or attach nodes; double-click/right-click/palette drop on empty space to create detached nodes. Coordinates: screen values are points inside the Editor, canvas values are Nodify canvas coordinates.
/// canvas = ViewportLocation + screen / ViewportZoom.
/// </summary>
public partial class CaiEditorControl
{
    // Tag of the output point (small dot at the bottom), used to tell whether the output point was pressed.
    const string OutputTag = "cai-output";

    CaiWireSession? wireSession;
    CaiNodeViewModel? wireCandidate;
    Action<CaiNodeDescriptor>? pickerChosen;

    static bool IsOutputPoint(object? source) => source is FrameworkElement fe && Equals(fe.Tag, OutputTag);

    /// <summary>Screen point inside the editor → canvas coordinates.</summary>
    internal Point ToCanvas(Point screen)
        => new Point(Editor.ViewportLocation.X + screen.X / Editor.ViewportZoom,
                     Editor.ViewportLocation.Y + screen.Y / Editor.ViewportZoom);

    /// <summary>Canvas coordinates → screen point inside the editor.</summary>
    internal Point ToScreen(Point canvas)
        => new Point((canvas.X - Editor.ViewportLocation.X) * Editor.ViewportZoom,
                     (canvas.Y - Editor.ViewportLocation.Y) * Editor.ViewportZoom);

    // ---------- Wire dragging ----------

    /// <summary>Press on an output point: remembers the node and starts the wire once movement passes the threshold; on release without a wire, collapses or expands.</summary>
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
    /// Release. On a node: attaches it as a child of the source node (position unchanged). On empty space: first checks whether the source node can take another child,
    /// and if so opens the picker at the release point; the chosen node is created and attached.
    /// </summary>
    void FinishWire(Point screen)
    {
        CaiWireSession session = wireSession!;
        EndWireVisuals();

        if (NodeElementAt(screen)?.DataContext is CaiNodeViewModel target)
        {
            bool attached = viewModel.AttachAt(session.SourceId, target.Id, out string message);
            Report(attached ? message : Strings.AI_Rejected + message, !attached);
            return;
        }

        CaiDropPlan plan = viewModel.PlanDrop(null, session.SourceId, CaiDropPosition.Child);
        if (!plan.IsValid)
        {
            Report(Strings.AI_Rejected + plan.Message, true);
            return;
        }
        Point at = ToCanvas(screen);
        string parentId = session.SourceId;
        OpenPicker(screen, descriptor =>
        {
            bool ok = viewModel.CreateNodeAt(parentId, descriptor, at, out string message);
            Report(ok ? message : Strings.AI_Rejected + message, !ok);
        });
    }

    void CancelWire()
    {
        if (wireSession == null) return;
        EndWireVisuals();
        Report(Strings.AI_WireCancelled, false);
    }

    /// <summary>Ends the wire display and mouse capture. Sets wireSession to null before Mouse.Capture(null), so LostMouseCapture does not come back in.</summary>
    void EndWireVisuals()
    {
        wireSession = null;
        wireCandidate = null;
        WirePath.Visibility = Visibility.Collapsed;
        WirePath.Data = null;
        if (Mouse.Captured == Editor) Mouse.Capture(null);
    }

    // ---------- Double-click, right-click, palette drop: create a detached node at a canvas position ----------

    /// <summary>Double-click on empty space: opens the picker and creates a detached node at the double-click point. Double-clicks on nodes are ignored.</summary>
    void Editor_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        Point screen = e.GetPosition(Editor);
        if (NodeElementAt(screen) != null) return;
        OpenFreeNodePicker(screen);
    }

    /// <summary>"Add node here…" in the empty-canvas context menu: creates a detached node at the right-click point.</summary>
    MenuItem AddNodeHereItem()
    {
        Point screen = Mouse.GetPosition(Editor);
        return Item(Strings.AI_AddNodeHere, null, true, () => OpenFreeNodePicker(screen));
    }

    void OpenFreeNodePicker(Point screen)
    {
        Point at = ToCanvas(screen);
        OpenPicker(screen, descriptor =>
        {
            bool ok = viewModel.CreateNodeAt(null, descriptor, at, out string message);
            Report(ok ? message : Strings.AI_Rejected + message, !ok);
        });
    }

    /// <summary>Palette dropped on empty space: no picker, creates a detached node at the drop point.</summary>
    void DropPaletteOnBlank(DragEventArgs e, CaiPaletteItem palette)
    {
        Point at = ToCanvas(e.GetPosition(Editor));
        bool ok = viewModel.CreateNodeAt(null, palette.Descriptor, at, out string message);
        Report(ok ? message : Strings.AI_Rejected + message, !ok);
    }

    // ---------- Picker ----------

    /// <summary>Opens the picker at a screen point inside the editor. Calls <paramref name="onChosen"/> on selection; not called on cancel.</summary>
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

    /// <summary>Closes on clicking outside or cancel. Not confirmed means canceled.</summary>
    void PickerPopup_Closed(object? sender, EventArgs e)
    {
        if (pickerChosen == null) return;
        pickerChosen = null;
        Report(Strings.AI_Cancelled, false);
    }
}
