# Code generated from .cui and the code file

When you save `Foo.cui`, the extension generates two files that are two halves of the same class `FOO` (`partial class`):

| File | Written by | Contents |
|------|------|------|
| `Foo.cui.g.cs` | The extension, completely rewritten on every save; hidden in Solution Explorer | `ICUI`'s `Name`, `GetUIWindow` and `BuildUI`, plus properties for named elements |
| `Foo.cui.cs` | You. A skeleton is created on the first save; after that the extension only adds method stubs | Callback methods and the rest of the interaction logic |

The class name is the file name turned into an identifier and upper-cased (`Foo.cui` → `FOO`, `my ui.cui` → `MY_UI`). The generated half is `public partial class FOO : ICUI` (`internal` if Internal is checked on the Window); in `Foo.cui.cs` write `partial class FOO` with no access modifier. When you rename a `.cui` in Solution Explorer, the extension renames `Foo.cui.cs` to `Bar.cui.cs` and changes the partial class name inside to `BAR` (only the class declaration and constructor names change; fix other references to the old class name in the file yourself); the view model `FooViewModel.cs` is renamed to `BarViewModel.cs` with its class name changed too, and the class name part of the `.cui`'s `ViewModel` property is updated to match. The view model only follows along if the `.cui` has no `ViewModel` or it is exactly `FooViewModel`; if the `.cui` is open, this change stays in the editor and you need to save it yourself. If `Foo.cui.cs` and `Bar.cui.cs` both exist, or `FooViewModel.cs` and `BarViewModel.cs` both exist, neither is touched; a warning is written to the Output pane (CradleToolkit), and you have to merge them yourself. If you rename files outside VS, the extension does not touch these files; update them yourself.

## Name

The generated `Name` is `mod Id/file name`, for example `MyMod/Settings` (the mod Id is the mod package's Id; outside a mod package it is the assembly name). Use the full name when fetching an interface by name: `UIAPI.Cui.Show("MyMod/Settings")`.

The Window's `AutoRegister` is on by default: the class is marked `[CUIAutoRegistration("file name")]`, the name is registered at startup, and the instance and view model are only created the first time it is fetched by name (`UIAPI.Cui.Get`/`Show`, or when a title screen button or ESC menu category added by name is opened).

## Callbacks

Properties on elements that take a method name connect to methods in `Foo.cui.cs`:

| Property | Elements | Method signature |
|------|------|----------|
| `OnClick` | Button, ButtonMulti, Checks, Radio, Slider, NumCounter | `bool MethodName(XX.aBtn _B)` |
| `OnChanged` | Radio | `bool MethodName(XX.BtnContainerRadio<XX.aBtn> container, int previous, int current)` |
| `OnChanged` | Slider | `bool MethodName(XX.aBtnMeter button, float previous, float current)` |
| `OnChanged`, `OnChangedDelay` | Input | `bool MethodName(XX.LabeledInputField field)` (`OnChangedDelay` is called a moment after typing stops) |
| `OnColorChanged` | ColorCell | `bool MethodName(XX.aBtnColorCell button, UnityEngine.Color32 previous, UnityEngine.Color32 current)` |
| `OnBuildCompleted` | Window | `void MethodName(XX.UiBoxDesigner designer)`: called after all controls are built and bindings have their initial values |

The method name must be a valid C# method name; otherwise it is an error at generation time.

When you save the `.cui`, for each method name that has no method in `Foo.cui.cs` yet, the extension adds a stub with the signature above at the end of `partial class FOO` (`OnChanged` and `OnChangedDelay` return `true`, other `bool` methods return `false`, and `void` methods have an empty body). Existing methods are left alone; several elements using the same method name get only one stub. The button next to a callback in the properties panel adds the stub right away and jumps to the method.

The return value of `OnChanged` and `OnChangedDelay` decides whether the change is accepted: `true` accepts it; `false` rejects it, and the radio selection, slider value or input text goes back to what it was (when `OnChangedDelay` returns `false`, the input text goes back to its previous value). That is why the stubs return `true` by default; change it to `false` yourself when you want to reject a change.

## Named elements

Elements outside list areas whose names are valid C# identifiers (non-ASCII letters are fine) get a property of the same name that you can use directly in code. The property's type is the block the game returns when adding that control: `FillBlock` for Text, `aBtn` for Button, `Designer` for canvases and panels, and `CuiSearchBar` for search bars. Elements whose names match a generated member (`Name`, `ViewModel`, `GetUIWindow`, `BuildUI`, the class name) or start with two underscores do not get properties. Within one window, elements outside list areas cannot share a name; that is an error at generation time.

## Image and Custom

The picture of an `Image` is chosen in the properties panel. The choices come from entries read as Image in the project's `.cres` resource lists, and from `MImage` static fields marked `[CLResource]` in hand-written `[CLResourceFolder]` classes.

For `Custom`, `BackendType` takes a full class name (such as `MyMod.Controls.Graph`). You write this class yourself: it implements `CradleLoader.UI.ICuiCustomControl` and has a public parameterless constructor. The generated code creates it with `new` and attaches it to a placeholder block with `CuiCustomControl.Attach`; its content is drawn with `CradleLoader.Drawing` in its `Draw(DrawContext ctx, CuiCustomControlBounds bounds)`, and when its state changes and it needs redrawing, call `CuiCustomControl.Invalidate(this)`. The editor preview shows only a placeholder square.
Custom-drawn content is never left half-clipped by a scroll area: inside a scrollable window or panel, the placeholder block is hidden entirely whenever it is not fully within the visible area, and shown again when scrolled back.

## Deleted Foo.cui.cs

The next save of `Foo.cui` recreates a skeleton with stubs for the methods in use at that point; the code you wrote does not come back.
