# Canvases and flow panels

Controls in a canvas (`CanvasBegin`) are placed by coordinates; controls in a flow panel (`PanelBegin`) are laid out row by row as usual. Both are paired markers and can nest in each other: a panel in a canvas, a list area in a panel, and another canvas in a panel.

"Canvas (place by position)" and "Panel (rows, inside a canvas)" in the toolbox are these two. In the editor, placing a start adds the end automatically; with the start selected, added controls go inside.

## Positioned layout for the whole window

The "Layout" toggle above the preview: Flow (the game's left-to-right, row-by-row layout) or Position (the whole window content area is one canvas). In .cui it is written as `Layout="Canvas"` on the Window, and the generated code calls `CuiCanvas.BeginWindow(designer)` before placing controls and `CuiCanvas.EndWindow(designer)` after.

With positioned layout, controls placed directly in the window use `X`, `Y` and `Anchor` just like in a canvas (the origin is the top-left of the window content area; in a scrollable window, anchors use the visible area), with the same rules: no line breaks, row styles or list areas directly; list areas go in a panel.

Switching converts existing content to match how it looks, and can be undone:
- Flow → Position: each control gets X and Y from where it is laid out now; line breaks and row styles are removed; list areas placed directly in the window are wrapped in a flow panel, sized to the area the list currently takes (with its sample entries).
- Position → Flow: controls are ordered top to bottom, left to right, with line breaks where they shift vertically; X, Y, anchor and manual navigation are cleared. Content inside canvases and panels is left alone.

## Syntax

```xml
<Window Width="520" Height="480" ViewModel="MyMod.SettingsVm">
  <CanvasBegin Name="Board" Width="480" Height="300" Scroll="true" Visible="{Binding ShowAdvanced}" />
  <Button Name="Ok" X="10" Y="10" Width="100" Height="28" Text="OK" />
  <Button Name="Cancel" X="10" Y="10" Anchor="TopRight" Width="100" Height="28" Text="Cancel" NaviLeft="Ok" />
  <PanelBegin Name="Rows" X="10" Y="50" Width="200" Height="100" Scroll="true" />
  <ListBegin Items="{Binding Mods}" />
  <Button Width="180" Height="24" FullWidth="true" Text="{Binding Label}" />
  <LineBreak />
  <ListEnd />
  <PanelEnd />
  <CanvasEnd />
</Window>
```

Canvas and panel starts both have `Name`, `Width` and `Height`, and can add `Scroll` and `Visible` (binding).

## Rules

- Paired markers: `CanvasBegin` to `CanvasEnd`, `PanelBegin` to `PanelEnd`, and list areas `ListBegin` to `ListEnd`.
- `X`, `Y` and `Anchor` only work on controls placed directly in a canvas; in a panel, in a list area or outside a canvas they are ignored. `Navi*` written in those places is an error at generation time.
- A canvas cannot directly hold line breaks (`LineBreak`), row styles (`LineStyle`, `DefaultLineStyle`) or list areas (`ListBegin`); put them in a panel. The generator reports an error for them; the editor's toolbox does not let you add line breaks or row styles to a canvas, and wraps an added list area in a panel automatically.
- A canvas itself takes one block in a flow window, with line breaks before and after as usual; a panel can also be placed directly in a flow window, as a fixed-size subpanel.
- `FullWidth`: `Text` and `Button` in a canvas span from `X` to the canvas's right edge, and `Width` has no effect. In flow layout it fills the rest of the row.
- `Scroll`: content taller than the area can scroll; the scroll range is the larger of the flow part and the bottom-right of the positioned controls. When scrollable, 16 pixels on the right are left for the scroll bar.
- `Visible` bound on a canvas or panel shows and hides the whole block. After toggling, the controls inside return to their original positions.

## Coordinates and anchors

- Coordinates are in pixels, with the origin at the top-left of the canvas content area and y pointing down.
- `Anchor` is one of `TopLeft`, `Top`, `TopRight`, `Left`, `Center`, `Right`, `BottomLeft`, `Bottom`, `BottomRight`; the default is `TopLeft`.
- `X` and `Y` are the distance from the anchor: horizontally, positive is rightward for left and center anchors and leftward for right anchors; vertically, positive is downward for top and center anchors and upward for bottom anchors.
- A control takes `Width` × `Height` (except with `FullWidth`). With the `Center` anchor, `X` and `Y` are the distance from the control's center to the canvas center.

## Stacking

- Later declarations are in front. When a canvas ends, later controls are moved in front of earlier controls they overlap (along with the content of nested panels).
- "Bring to front" and "Send to back" in the editor change this order.

## Controls made of several blocks

Controls such as sliders with a value box and search bars are made of several blocks. The registered position goes to the first block, and the following blocks continue to the right, top-aligned, 14 pixels apart (the same gap as between blocks in a window, so they look the same in a canvas as in flow layout).

## Navigation

Arrow-key navigation comes from two sources: directions left unset are found automatically, and set directions follow manual links.

### Automatic navigation

- When a direction is not set manually, it is found by position: only controls in that direction, lying more toward that side overall, count; those overlapping sideways win; otherwise the one with the smallest "13 × head-on distance² + sideways center offset²" wins.
- Controls that take part in navigation: `Button`, `Slider`, `Input`, `Radio` (Radio group), `Checks` (Checkbox group), `ButtonMulti` (Multi-button), `SearchBar` (linked to its input box). `NumCounter`, `ColorCell` and `Custom` do not take part.
- A nested canvas or panel placed directly in a canvas uses the buttons, sliders, input boxes, color cells and search bars placed directly in it (list rows count; those in groups or in deeper panels do not). With none of these it does not take part in navigation, and `Navi*` written on it is an error at generation time.
- When no target is found in a direction, nothing is written, leaving the game to connect to controls outside the canvas.
- A group of buttons (radio group, check group, button group) counts as one unit: navigation within the group is left to the game, and links attach to the group's button on the side facing that direction.

### Manual navigation

- Write `NaviUp`, `NaviDown`, `NaviLeft` or `NaviRight` on a control; the value is the name of another control in the same canvas, and `None` means stop here in this direction.
- Manual links are always two-way: when A has `NaviRight="B"`, A goes right to B and B goes left back to A; nothing needs to be written on B.
- Manual links replace automatic ones. Each direction can have only one manual target. Linking in the editor guarantees this: existing manual links and "Stop here" at both ends of a new link are removed, and the other ends of displaced links go back to automatic. When hand-written XML has two links competing for the same direction, the one later in the file wins, and the displaced end may still point at its old control, so avoid writing that by hand.
- The target must be a navigable control in the same canvas; pointing elsewhere or at itself is an error. Rows in a list area cannot be linked manually and stay automatic.
- When the target is hidden, the game looks for the next visible button in the same direction, so hiding one in the middle does not block the way.
- Editing: drag wires in the navigation view (see "Navigation view" below), or pick one option for each of the four directions in the Navigation section of the property panel (Automatic, Stop here (None), or a named control in the same canvas), with the same rules as dragging. You can also write it directly on the source page.
- When a control is renamed, navigation pointing to it by the old name follows; when a control is deleted, manual navigation pointing to it is removed too. Linking to an unnamed control gives it a name first (links are recorded by name).

### Navigation view

Check Navigation above the preview to switch it to the navigation view: the window is still drawn underneath, each navigable control in a canvas gets a frame on top, and each of the four edge midpoints has a connector.

- The connector color shows the result of that arrow key: orange is a manual link, blue is found automatically, red with a cross is stop here, and hollow means no control in that direction in this canvas (left to the game to connect outside the canvas). Hovering over a connector shows where it leads.
- Lines: solid orange lines are manual links, dashed blue lines are automatic; two-way lines have arrows at both ends. Show automatic at the top right can hide the automatic ones.
- Linking: drag from a connector onto another control (its connector or the control itself). Dragging from A's right side to B means A goes right to B and B goes left back to A; the way back is always the opposite direction. Only controls in the same canvas can be linked; trying elsewhere shows a hint at the top.
- Removing a manual link: Alt+click the line, right-click the line and choose Remove link, or click the line to select it and press Delete. Automatic lines cannot be removed; if you do not want one, set Stop here on the connector or link it elsewhere.
- Right-click a connector: Stop here (None) stops navigation in this direction, Automatic goes back to automatic (also removing this end's manual link). Alt+click on a connector also goes back to automatic.
- Clicking a frame selects the control, and the property panel shows it. Drag with the right or middle button to pan, use the wheel to zoom, and press Home to return to the original position and size; controls cannot be moved here, so go back to the layout preview to change positions.
- Invalid manual navigation (pointing to a missing control, one in another canvas, or itself) is listed in red at the top; it is an error at generation time.

## Editor operations

- Dragging: press and drag a control in a canvas; the drag starts only after moving 3 pixels.
- Groups: tab (`row_tab`), check box (`checkbox*`) and radio dot (`radio`) buttons of the same kind in the same canvas that touch horizontally or vertically (aligned in the other direction with over half overlapping, 0 to 20 pixels apart) form a group, such as a row of tabs or a column of check boxes converted from flow layout. Dragging, arrow-key nudging and Bring to front / Send to back move the whole group, and snapping uses the group's bounding box; when selected, a dashed frame surrounds the group. Hold Ctrl while dragging or pressing arrow keys to move only the selected one; dragged more than 20 pixels away, it leaves the group. Overlapping controls do not count as touching (new controls all start at the top-left and must be draggable on their own). Radio groups, check groups and button groups are already one element and move as a whole. Groups are only an editor operation; in the generated code every control still has its own position.
- Outside the window: controls placed outside the window (or flow content taller than the window) can still be clicked and dragged back; the padding around the preview grows so the scroll bars can reach them.
- Resizing: a selected control shows handles. `Button`, `Text`, `Image`, `Input`, `Custom`, `ColorCell`, canvases and panels can be resized; radio groups, check groups, button groups, sliders and number counters get their size from their content, and the search bar fills its row, so these can only be moved. Full-width text and buttons cannot be stretched horizontally.
- Canvases and panels in flow layout can only be stretched at the right and bottom.
- Grid: snaps to an 8-pixel grid, by anchor offset when moving and by edge when resizing. Directions caught by a guide line do not also snap to the grid. The grid is drawn while dragging.
- Guide lines: within 5 pixels of the left, center or right (top, middle or bottom) of other controls in the same canvas, or of the canvas's own edges and center lines, the control snaps to it and a magenta line is drawn.
- Alt+drag: no snapping, ignoring both grid and guide lines.
- Arrow keys: while the preview has focus (click the preview), the selected canvas controls move 1 pixel; with Shift, 8 pixels. Arrow-key nudging does not snap.
- The "Canvas position" section of the property panel: X, Y and Anchor, shown only when a control in a canvas is selected. Changing the anchor keeps the control in place and recomputes X and Y for the new anchor.
- "Bring to front" and "Send to back": move a control to the front or back of its canvas. Canvases and panels move with their content, keeping the order inside.
- Delete: canvases and panels are deleted with their content; for list areas only the start and end are deleted, and the controls inside stay.
- Controls newly added to a canvas sit 8 pixels from its top-left.
- With a canvas or panel selected, the "Canvas / Panel" section of the property panel has Scroll.

## Runtime API

Use these when writing code by hand (the generated code calls them too):

```csharp
// Start a canvas: controls placed into designer after this go into the canvas until End.
CuiCanvas.Begin(designer, "Board", 480, 300, scroll: true);
CuiCanvas.At(designer, 10, 10);                       // position of the next control, top-left anchor
// place controls with the game's methods as usual
CuiCanvas.At(designer, 10, 10, CuiAnchor.TopRight);   // the control after that, top-right anchor
// place controls as usual
CuiCanvas.End(designer);

// Link navigation after all controls are placed (after the canvas's End)
CuiNavigation.Link(okButton, CuiDirection.Right, cancelButton);   // two-way
CuiNavigation.Set(okButton, CuiDirection.Down, rowsPanel);        // one-way
CuiNavigation.Block(okButton, CuiDirection.Up);                   // stop here in this direction
```

- `CuiCanvas.Begin`, `BeginPanel(designer, name, width, height, scroll)`: start a canvas or panel and return its own subpanel (`Designer`). `scroll` defaults to `false`.
- `CuiCanvas.At(designer, x, y, anchor)`: registers the position of the next control placed in; `anchor` defaults to `TopLeft`. Must be called between Begin and End.
- `CuiCanvas.End(designer)`: ends the innermost open canvas or panel; its size stays as given at Begin and does not shrink to fit content. Throws `InvalidOperationException` when none is open.
- `CuiCanvas.BeginWindow(designer)`, `EndWindow(designer)`: positioned layout for the whole window, called once each at the start and end of BuildUI (registered again on rebuild).
- `CuiNavigation.Link(from, direction, to)`: a two-way link, marked as preferred so the game does not overwrite it when recomputing navigation. `Set`: links one direction only. `Block`: stop here in this direction (the game's way is to link to itself).
- `CuiNavTarget`: one end of a navigation link. You can pass a button directly (`aBtn`; sliders and input boxes are buttons too), a group of buttons (`BtnContainer<aBtn>`: radio, check and button groups), or a panel (`Designer`, using the buttons placed directly in it).
- `CuiDirection`: `Left`, `Up`, `Right`, `Down`.
