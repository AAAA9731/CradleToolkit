# Data binding (MVVM)

A `.cui` can connect controls to a view model (ViewModel): when a view model property changes, the control follows; when the player changes a check box, slider, input box or radio choice, the value is written back to the view model. Buttons can be bound to commands, and lists are generated item by item from collections.

## View models

Creating a `.cui` (Add → New Item → CradleLoader → CUI Interface) also creates its view model: a `FooViewModel.cs` appears next to `Foo.cui` (nested under `Foo.cui`), and the Window's `ViewModel` already points at it, so you can bind right away.
For an existing `.cui`, click the button next to ViewModel in the Window's properties: it creates one if there is none, or opens it. `ViewModel` holds the full class name, such as `MyMod.SettingsViewModel`. The generated class gets a property with the same name:

```csharp
public SettingsViewModel ViewModel { get; set; }   // defaults to new SettingsViewModel()
```

- The view model class needs a public parameterless constructor; to create it yourself, assign `ViewModel` in the constructor in `.cui.cs`.
- If you swap in another object while running, the interface already built is rebuilt from the new object.
- The interface only follows changes if the view model implements `INotifyPropertyChanged`; deriving from `CradleLoader.UI.CuiViewModel` is the easiest way, with properties written as `set => Set(ref field, value)`. Raise notifications on the main thread.

```csharp
public sealed class SettingsViewModel : CuiViewModel
{
    bool autoSave;
    public bool AutoSave { get => autoSave; set => Set(ref autoSave, value); }
    public CuiCommand Save { get; }
    public SettingsViewModel() => Save = new CuiCommand(SaveNow);
    void SaveNow() { }
}
```

## Bindings

Select an element and fill in a property path on the Bindings page of the property panel; in XML it is `Property="{Binding path}"`. Each entry has two buttons on the right: the magnifier lists the view model's existing properties; the plus adds a property to the view model and binds it (or just binds it if one with that name exists). The type depends on the entry (`string` for text, `bool` for checked state and visibility, `float` for sliders, `int` for radio choices, a `CuiCommand` with a handler method for commands, and `ObservableCollection` for lists).

```xml
<Text Text="{Binding Title}" Visible="{Binding ShowTitle}" />
<Button Text="{Binding SaveLabel}" Command="{Binding Save}" />
<Slider Value="{Binding Volume}" />
```

| Element | Bindable entries |
| --- | --- |
| Text | `Text`, `Visible` |
| Button | `Text` (caption), `Checked` (two-way), `Enabled`, `Command`, `CommandParameter`, `Description` (description shown on the right of the window on hover), `DescriptionColor` (text color of the description), `Visible` |
| Slider | `Value` (two-way), `Text` (caption), `Enabled`, `Visible` |
| Input | `Text` (two-way, written back `ChangedDelayMaxT` frames after the player stops typing), `Enabled`, `Visible` |
| Radio | `Selected` (index of the selected option, from 0, two-way) |
| SearchBar | `Text` (query string, two-way, written back 8 frames after typing stops), `Status` (the note text on the right), `Visible` (the whole row) |
| Image, Custom | `Visible` |
| CanvasBegin, PanelBegin | `Visible` (the whole canvas or panel) |

- Paths can contain dots: `Settings.Volume` listens to `Volume` on the `Settings` object.
- `Mode=OneWay` only goes from data to control, never back: `{Binding Volume, Mode=OneWay}`.
- If the view model changes the value as the slider writes it back (such as clamping it to a range in the setter), the slider shows the changed value.
- The property type does not have to match the control: numbers, booleans, strings and enums are converted as needed (numbers with the invariant culture); if conversion fails, the property keeps its value.
- When `Enabled` is false, the button is locked (grayed out, clicks do nothing).
- A block with `Visible` false takes up no space, and arrow keys cannot reach hidden buttons: buttons in a canvas or panel are hidden with it, and a slider is hidden together with its value box.
- `Command` binds a `System.Windows.Input.ICommand` (`CuiCommand` is one): clicking runs it, and the button is locked while `CanExecute` is false; when the conditions change, call `RaiseCanExecuteChanged()` and the locked state refreshes. When `CommandParameter` is bound to a view model property (such as `{Binding SelectedItem}`), a change to that property also re-checks `CanExecute`. If the view model replaces this property with another command object (and raises a property change notification), the button switches to the new one. Do not bind both `Enabled` and `Command` on the same button (the command's `CanExecute` decides the locked state).

## Lists

The List in the toolbox drops a pair of markers, `ListBegin` / `ListEnd`. Bind `Items` on `ListBegin`, and the elements between the two are built once per item in the collection:

```xml
<ListBegin Items="{Binding Mods}" />
<Button Skin="row" Text="{Binding Label}" Command="{Binding Toggle, Source=ViewModel}" CommandParameter="{Binding .}" />
<LineBreak />
<ListEnd />
```

- Bindings inside a list read from that row's data item by default; to use a property on the view model, write `Source=ViewModel`; `{Binding .}` is the data item itself, often used as a command parameter (with `CuiCommand<T>`).
- With an `ObservableCollection<T>` (or another `INotifyCollectionChanged`), adding or removing items rebuilds the whole interface from the new data on the next frame; several changes in one frame cause only one rebuild. Property changes within a row (such as one item's `Label`) update in place without a rebuild.
- The collection must be typed (`IEnumerable<T>`) for bindings in a row to use `item.Property`.
- Lists can be nested; elements inside a list do not get the control properties described below.

## Named controls

Elements outside lists whose names are valid C# identifiers (non-ASCII letters are fine) are generated as properties on the class, which you can use directly in `.cui.cs` (they have values once the interface is built; `OnBuildCompleted` can already use them):

| Element | Property type |
| --- | --- |
| Text | `XX.FillBlock` |
| Button | `XX.aBtn` |
| Slider | `nel.aBtnMeterNel` |
| Input | `XX.LabeledInputField` |
| Radio | `XX.BtnContainerRadio<XX.aBtn>` |
| Checks, ButtonMulti | `XX.BtnContainer<XX.aBtn>` |
| NumCounter | `XX.BtnContainerNumCounter<XX.aBtnNumCounter>` |
| Image, Custom | `XX.FillImageBlock` |
| SearchBar | `CradleLoader.UI.CuiSearchBar` (`Field` is the input box, `Status` the text on the right) |
| CanvasBegin, PanelBegin | `XX.Designer` |

Elements named `Name`, `ViewModel`, `GetUIWindow`, `BuildUI` or the class name, or whose names start with two underscores, do not get properties. Elements outside lists cannot share a name; that is an error at generation time.

## The window

- The first `Show` (which builds the window) must come after game assets are loaded: your mod's `OnDataLoaded` is still too early; put it in `CLAPI.Game.Assets.WhenReady(...)`. Calling it too early throws `InvalidOperationException`.
- The Window's `Scroll`: content taller than the window can scroll.
- The Window's Frame (`FrameType`): the style of the window border (a vanilla `UiBox` border type). Take focus when clicked (`Focusable`): clicking the window gives it keyboard focus; use it when shown alongside other windows.
- `CUIRuntime.Rebuild()`: rebuilds the content from the view model's current state; a shown window refreshes in place (no reopening, no replayed appear animation), and a hidden one is built the next time it is shown.
- The Window's `Internal="true"`: the generated class is `internal`, for use only within this assembly.
- The Window's `AutoRegister`: by default registered by the name `mod Id/file name` and created the first time it is fetched by name (see [CuiCodeBehind.md](CuiCodeBehind.md)). With `AutoRegister="false"` it is not registered; create it yourself with `new` and hand it to `CUIRuntime` to show.

For game-style controls (rows, tabs, check boxes, search bars, description popups, confirmation dialogs), see [CuiControls.md](CuiControls.md).
