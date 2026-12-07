# Writing localized text in .cui (the `&&` prefix)

Text you enter in the visual editor is fixed by default: enter "OK" and the game shows "OK", whatever language the player uses.

To make a field follow the game's language, start it with `&&` followed by a localization key:

```
Text = &&mymod_btn_ok
```

The generated code is `global::CradleLoader.CLAPI.Localization.Text("&&mymod_btn_ok")`: it looks in the game's text table first, then in strings registered by `.clang`. This is the same convention as `&&key` in the game's own controls.

Use only letters, digits and underscores in keys, and add your mod's name as a prefix (such as `mymod_btn_ok`). The game only accepts these three kinds of characters when parsing `&&key` in text, so a key with a dot gets cut off; the prefix keeps you from clashing with other mods and with the game (where the game already has a key, the vanilla text wins).

## Supported fields

| Control | Fields that accept `&&` |
|---|---|
| Text | `Text` |
| Button | `Text` (the caption on the button) |
| ButtonMulti | `Titles` (separated by `;` and checked one by one, so keys and plain text can be mixed) |
| Checks / Radio | `Descs` (each item) |
| Slider | `Text` (slider caption) |
| ColorCell | `Text` (caption) |
| Input | `Label` |
| SearchBar | `Hint` (the hint shown when the input box is empty) |

Fields that do not support it:

| Field | Reason |
|---|---|
| `Name` on every control | An identifier; callback methods are matched by it |
| `Keys` on Checks / Radio | The value your callback receives: data, not display text |
| `DescKeys` on Slider | Same as above |
| `Text` on Input (initial value) | Data pre-filled in the input box, not a label |
| `Skin` / `ImageSource` | Resource names |
| `BackendType` on Custom | A full type name used at compile time |

In short: text the player reads is supported; names the code relies on are not.

## How it decides

Only the start counts: if it begins with `&&` it is a key; everything else is generated as plain text:

| You enter | Result |
|---|---|
| `&&mymod_hello` | Looks up the text for `mymod_hello` |
| `&nbsp;Body` | Plain text `&nbsp;Body` |
| `Body&nbsp;more` | Plain text `Body&nbsp;more` |
| `&&` | Plain text `&&` (empty key) |

A single `&` is a literal `&`, so Text controls with `Html` turned on can use entities such as `&nbsp;` directly.

The table above is about what you enter in the editor's property panel. A `.cui` is XML, so `&` is saved as `&amp;` (`Text="&amp;&amp;mymod_hello"`); the editor handles this. You only need to write `&amp;` yourself when editing a `.cui` in a text editor.

## When a key is not found

The game shows the key itself (without `&&`), and the editor canvas shows `&&keyname` as entered; either way it is obvious the key was not found.

Properties generated from `.clang` (such as `Lang.mymod_hello`) call `ClangRuntime.Get`, which, like `CLAPI.Localization.Get`, looks in the game's text table first and then in the string table, returning `null` if neither has it.

In your own mod code you can register and get text without going through `.clang`, using `CLAPI.Localization`:

- `Register(key, neutral, values)`: register one entry. `neutral` is the text shown when no language overrides it (English is recommended), and `values` maps language codes to text (can be null). Only the first registration of a key counts; later ones are dropped with a warning in the log.
- `Get(key)`, `TryGet(key, out text)`, `Contains(key)`: get the text in the game's current language, or check whether the key exists. The lookup order is the same as for `Text`, **vanilla first**: if the game's text table has the key, the vanilla text is used; otherwise the string table is checked. If neither has it, `Get` returns `null` and `TryGet` returns `false`.

Keys can be written bare or as `&&key`; the rules are the same as above. When a mod's key has the same name as a vanilla key, the vanilla text is shown; the warning is logged the first time the key is looked up (once per key), not on registration.

## Editor preview

The canvas scans the `.clang` files in the current project: if the key is found it draws the text, and if not it draws `&&keyname`. Save after editing a `.clang` and the canvas refreshes on its own, without reopening the editor.

- The preview shows the neutral value from the `.clang`, not the text for the game's language.
- The preview does not look in the game's text table: vanilla keys also show as `&&keyname` on the canvas.
- The preview cells of Checks / Radio show `Keys`, not the localized `Descs`, so localization does not show on the canvas for these two controls.

## When a language change takes effect

Immediately after switching, with no need to restart the game.

Text is evaluated only once, when the window is built (`BuildUI`): `CUIRuntime` builds it on the first `Show`, and later Show and Hide calls just activate and deactivate the same window.
When the game's language changes (`CLAPI.Game.Callbacks.LocaleChanged`), CradleLoader rebuilds the CUIs that have already been built: ones being shown are rebuilt in place (without reopening or replaying the appear animation, and keyboard selection stays on the button in the same position); hidden ones are torn down first and rebuilt the next time they are shown.

A rebuild runs `BuildUI` again: values bound to the view model are read from the view model again, and unbound runtime state (text in input boxes, checked states and so on) goes back to its initial values.
