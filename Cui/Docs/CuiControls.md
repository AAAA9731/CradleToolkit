# Game-style controls

The Game-style controls group in the toolbox holds controls common on the game's own pages, and they look just like the game's (at runtime they use the game's own skins and windows).

## Button skins

A Button's `Skin` decides how it looks; pick one with the magnifier next to Skin in the property panel. Common ones:

| Skin | Look |
| --- | --- |
| `normal` (default), `normal_dark` | Pill-shaped button |
| `row`, `row_center`, `row_dark`, `row_dark_center` | A row in a list, text left-aligned or centered |
| `row_tab` | Tab |
| `row_toggle` | A row with a toggle on the right |
| `checkbox`, `checkbox_small`, `checkbox_dark` | Check box |
| `radio` | Radio dot |
| `mini`, `mini_dark`, `mini_sort` | Small button |
| `url`, `mini_link` | Link |
| `popper` | Pop-up picker |
| `transparent` | Text only |
| `kadomaru_icon`, `keycon_label` | Rounded icon, key label |

Bind the checked state of check boxes, toggles and tabs with `Checked` (two-way); tabs are usually one button each, each bound to an "is this the current page" property, with `Command` switching on click.
A check box or toggle row without `Checked` bound toggles itself when clicked; when locked (`Enabled` is false), clicking neither toggles it nor runs the command.
A Button with `FullWidth` fills the rest of the row and `Width` has no effect; common for list rows (followed by a `LineBreak`).

## Text styles

Text has three extra properties: `Radius` (rounded background corners), `MarginX` (distance from the text to the left and right edges; the game's default is 5) and `FullWidth` (fills the rest of the row; Width has no effect).
Section header and Note in the toolbox are section titles and note text preconfigured with these properties, matching the ones on the mod manager page.

## Search bar

A SearchBar is a whole row: "Search" on the left, an input box in the middle, and a note on the right. `Text` binds the query string (two-way, written back 8 frames after the player stops typing), and `Status` binds the text on the right (such as "3 found"); if it is not bound, the right side shows `Hint`.
Filtering happens in the view model: when the query string changes, change the visibility of list items or refill the collection. The difference between the two: changing each row's bound `Visible` updates the list as the player types; refilling the collection rebuilds the whole interface, and while the search box still has input focus, the rebuild waits until it loses focus (Enter, cancel, or clicking elsewhere), so the box being typed in is not torn down. To filter as the player types, use `Visible` (the mod manager page does it this way). The whole row can be hidden by binding `Visible`.

## Description popup

When a button has `Description` bound, hovering over it (or selecting it with the arrow keys) shows the description on the right of the window, aligned with that row; as on the game's settings page, the last one stays visible after the pointer moves away.
An empty description collapses the popup; a description that changes while shown updates in place; the popup collapses when the interface is rebuilt.
`DescriptionColor` binds the color of the description text: an `RRGGBBAA` string (such as `A82A20FF`; a leading `#` is fine, and 6 digits means opaque) or a `Color32`; null or an empty string uses the default color. A color that changes while shown also updates in place.

## Confirmation dialog

Call it from code:

```csharp
CuiDialog.Confirm("Delete this?", () => Delete(), () => { /* cancelled */ });
```

A message pops up in the middle of the screen with OK and Cancel buttons (pass a fourth and fifth argument to change their text); either button closes the dialog first and then calls back. `Close()` on the return value closes it early.
The dialog takes input focus and selects OK; when it closes, it plays the closing animation and hands focus and the selected button back to the window that had them before.
The dialog is drawn in front of all CUI windows, but does not block clicks on the windows below it; collapse or lock those windows first if needed. As with `Show`, call it after game assets are loaded.

For canvases and flow panels (positioning by coordinates, anchors, arrow-key navigation), see [CuiCanvas.md](CuiCanvas.md).
