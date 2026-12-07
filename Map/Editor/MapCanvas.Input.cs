using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CradleToolkit.Editors;

namespace CradleToolkit.Map.Editor;

/// <summary>WPF input: converts screen coordinates to map pixels and passes them to the tool methods. Middle button or Space+drag pans; the menu opens on right-button release.</summary>
public sealed partial class MapCanvas
{
    private bool _spaceHeld;
    private bool _panning;
    private Point _panAnchor;

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.ChangedButton == MouseButton.Right) return;

        CaptureMouse();
        Point screen = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && _spaceHeld))
        {
            _panning = true;
            _panAnchor = screen;
        }
        else
        {
            PointerDown(ToMap(screen), e.ChangedButton, Keyboard.Modifiers);
        }
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point screen = e.GetPosition(this);
        if (_panning)
        {
            PanBy(screen - _panAnchor);
            _panAnchor = screen;
        }

        Point map = ToMap(screen);
        CursorMoved?.Invoke(this, new MapCursorEventArgs(new Point(map.X / CellPixels, map.Y / CellPixels)));
        if (!_panning) PointerMove(map, Keyboard.Modifiers);
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        // Right-button release is not marked handled: WPF raises ContextMenuOpening and shows the menu only when the right-button MouseUp is unhandled.
        if (e.ChangedButton == MouseButton.Right) return;
        if (_panning)
        {
            if (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Left) _panning = false;
        }
        else
        {
            PointerUp(ToMap(e.GetPosition(this)), e.ChangedButton, Keyboard.Modifiers);
        }
        ReleaseMouseCapture();
        e.Handled = true;
    }

    /// <summary>
    /// Cleans up when mouse capture is lost (Alt+Tab, a modal dialog taking focus and so on): ends panning; edits already made during the drag are kept, only this stroke ends.
    /// Box selection is dropped instead of selecting at the position where capture was lost. On a normal release OnMouseUp has already ended the drag, so _drag is None and cleanup doesn't run twice.
    /// </summary>
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _panning = false;
        if (_drag != DragMode.None) StopDrag();
        InvalidateVisual();
    }

    /// <summary>Raised by WPF on right-button release. Rebuilds the menu for the cursor position; cancels opening when there is nothing.</summary>
    protected override void OnContextMenuOpening(ContextMenuEventArgs e)
    {
        base.OnContextMenuOpening(e);
        Point cursor = e.CursorLeft >= 0 ? new Point(e.CursorLeft, e.CursorTop) : Mouse.GetPosition(this);
        e.Handled = !UpdateContextMenuAt(ToMap(cursor));
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        WheelAt(e.GetPosition(this), e.Delta, Keyboard.Modifiers);
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (IsMouseCaptured) return;
        _cursorMap = null;
        _hover = null;
        CursorMoved?.Invoke(this, new MapCursorEventArgs(null));
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        Key key = CradleKeys.Of(e);
        if (key == Key.Space)
        {
            _spaceHeld = true;
            e.Handled = true;
            return;
        }
        if (KeyCommand(key, Keyboard.Modifiers)) e.Handled = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (CradleKeys.Of(e) == Key.Space) _spaceHeld = false;
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        _spaceHeld = false;
    }

    /// <summary>
    /// Wheel (delta is WPF's MouseWheelEventArgs.Delta, 120 per notch): scrolls vertically, horizontally with Shift,
    /// and zooms around the cursor with Ctrl. Each notch scrolls 60 screen pixels.
    /// </summary>
    internal void WheelAt(Point screen, int delta, ModifierKeys modifiers)
    {
        if ((modifiers & ModifierKeys.Control) != 0)
        {
            SetZoom(_zoom * Math.Pow(1.1, delta / 120.0), screen);
            return;
        }

        double step = delta / 2.0;
        _origin = (modifiers & ModifierKeys.Shift) != 0
            ? new Point(_origin.X + step, _origin.Y)
            : new Point(_origin.X, _origin.Y + step);
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Pans the view by screen pixels (called on each mouse move while dragging with the middle button or Space).</summary>
    internal void PanBy(Vector screenDelta)
    {
        _origin = new Point(_origin.X + screenDelta.X, _origin.Y + screenDelta.Y);
        InvalidateVisual();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }
}
