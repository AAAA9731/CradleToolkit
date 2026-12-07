#nullable enable
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Nodify;
using Nodify.Events;
using Nodify.Interactivity;
using CradleToolkit.Editors;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Connections;

/// <summary>
/// .cmapc editor: the Nodify canvas on top (one node per .cmap, connections drawn between ports), the diagnostics list below.
/// Data and rules live in <see cref="CmapcGraphViewModel"/>; this only handles mouse, keyboard and buttons. Context menus are in CmapcEditorControl.Menus.cs.
/// </summary>
public partial class CmapcEditorControl : UserControl
{
    private readonly CmapcGraphViewModel graph = new CmapcGraphViewModel();
    private const int MaxFitAttempts = 20;
    private bool fitPending;
    private int fitAttempts;

    public CmapcEditorControl()
    {
        InitializeComponent();
        DataContext = graph;
        Editor.InputGestures = CreateGestures();
        graph.StateChanged += (_, _) => DirtyChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised when the dirty flag or undo state changes; <see cref="CmapcEditorPane"/> forwards it to VS.</summary>
    public event EventHandler? DirtyChanged;

    /// <summary>Raised by the "Save" button; <see cref="CmapcEditorPane"/> has VS save, same as Ctrl+S.</summary>
    public event EventHandler? SaveRequested;

    /// <summary>"Open map" in the context menu; the argument is the full path of the .cmap.</summary>
    public event Action<string>? OpenMapRequested;

    public CmapcGraphViewModel Graph => graph;

    public bool IsDirty => graph.IsDirty;

    public bool CanUndo => graph.CanUndo;

    public bool CanRedo => graph.CanRedo;

    public void Undo() => graph.Undo();

    public void Redo() => graph.Redo();

    /// <summary>When the original file could not be read, saving is not allowed because it would overwrite it; returns the reason. null when saving is allowed.</summary>
    public string? SaveBlockedReason => graph.LoadError.Length == 0 ? null : Strings.Map_ThisFileCanTBeRead + graph.LoadError;

    public void LoadFile(string filePath, bool isReload)
    {
        graph.Load(filePath, isReload);
        RequestFit();
    }

    public void SaveFile(string filePath) => graph.Save(filePath);

    // ---------- Toolbar ----------

    private void Undo_Click(object sender, RoutedEventArgs e) => graph.Undo();

    private void Redo_Click(object sender, RoutedEventArgs e) => graph.Redo();

    private void AutoArrange_Click(object sender, RoutedEventArgs e)
    {
        graph.AutoArrange();
        RequestFit();
    }

    private void Fit_Click(object sender, RoutedEventArgs e) => FitToView();

    private void Reload_Click(object sender, RoutedEventArgs e) => graph.ReloadMaps();

    private void Save_Click(object sender, RoutedEventArgs e) => SaveRequested?.Invoke(this, EventArgs.Empty);

    // ---------- Canvas ----------

    /// <summary>Raised by Nodify when a node drag ends; records an undo step if the position changed.</summary>
    private void Editor_ItemsMoved(object sender, ItemsMovedEventArgs e) => graph.NodesMoved();

    /// <summary>Double-clicking a diagnostics row selects its connection.</summary>
    private void Diagnostics_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is ListBox list && list.SelectedItem is CmapcDiagnosticItem { Link: { } link })
        {
            graph.SelectedLinks.Clear();
            graph.SelectedLinks.Add(link);
        }
    }

    /// <summary>VS's Delete command: deletes the selected connections. Returns false when no connection is selected.</summary>
    public bool EditCommand(CradleEditCommand command, bool execute)
    {
        if (command != CradleEditCommand.Delete || graph.SelectedLinks.Count == 0 || Keyboard.FocusedElement is ComboBox) return false;
        if (execute) graph.DeleteLinks(graph.SelectedLinks.ToList());
        return true;
    }

    private void Root_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBoxBase || Keyboard.FocusedElement is ComboBox) return;
        Key key = CradleKeys.Of(e);
        if (key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            if (!EditCommand(CradleEditCommand.Delete, execute: false)) return;
            EditCommand(CradleEditCommand.Delete, execute: true);
        }
        else if (key == Key.D0 && Keyboard.Modifiers == ModifierKeys.Control)
        {
            FitToView();
        }
        else
        {
            return;
        }

        e.Handled = true;
    }

    // Zoom and pan are computed here: Nodify's ViewportSize may be larger than the actual control, and FitToScreen would draw the graph outside the control.
    public void FitToView()
    {
        Rect extent = Editor.ItemsExtent;
        if (Editor.ActualWidth <= 0 || Editor.ActualHeight <= 0 || extent.Width <= 0) return;
        const double margin = 40;
        double zoom = Math.Min(Editor.ActualWidth / (extent.Width + 2 * margin), Editor.ActualHeight / (extent.Height + 2 * margin));
        zoom = Math.Max(Editor.MinViewportZoom, Math.Min(Editor.MaxViewportZoom, Math.Min(zoom, 1)));
        double visibleWidth = Editor.ActualWidth / zoom;
        double visibleHeight = Editor.ActualHeight / zoom;
        Editor.ViewportZoom = zoom;
        Editor.ViewportLocation = new Point(
            extent.X + extent.Width / 2 - visibleWidth / 2,
            extent.Y + extent.Height / 2 - visibleHeight / 2);
    }

    // Nodify's FitToScreen does nothing without containers, so wait for layout and the port bounds before zooming; wait at most a few frames.
    private void RequestFit()
    {
        if (fitPending || graph.Nodes.Count == 0) return;
        fitPending = true;
        fitAttempts = 0;
        CompositionTarget.Rendering += FitWhenLaidOut;
    }

    private void FitWhenLaidOut(object? sender, EventArgs e)
    {
        if (Editor.ActualWidth <= 0 || Editor.ItemsExtent.Width <= 0)
        {
            if (++fitAttempts < MaxFitAttempts) return;
        }
        else
        {
            FitToView();
        }

        CompositionTarget.Rendering -= FitWhenLaidOut;
        fitPending = false;
    }

    /// <summary>Middle button pans, right button is left for menus; Ctrl+wheel zooms, wheel pans vertically.</summary>
    private static EditorGestures CreateGestures()
    {
        var gestures = new EditorGestures();
        gestures.Editor.Pan.Value = new Nodify.Interactivity.MouseGesture(MouseAction.MiddleClick);
        gestures.Editor.ZoomModifierKey = ModifierKeys.Control;
        gestures.Editor.PanWithMouseWheel = true;
        return gestures;
    }
}
