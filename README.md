<div align="center">

# CradleToolkit

**Visual Studio extension for CradleLoader mod files**

[![License: LGPL v2.1](https://img.shields.io/badge/license-LGPL%202.1-blue.svg)](LICENSE.txt)
[![VSIX](https://img.shields.io/badge/VS%202022%2017.14%2B-5c2d91.svg)](https://visualstudio.microsoft.com/)
[![Status](https://img.shields.io/badge/status-WIP-orange.svg)]()

</div>

---

## Overview

CradleToolkit is a companion development tool for **CradleLoader**: a Visual Studio
extension that takes a mod from "New Project" to an exported `.cmod` — a project template, a
Main.cminfo mod info page, an export command, and visual editing and code generation for CradleLoader's file formats.
It has no runtime component of its own — [CradleLoader](https://github.com/AAAA9731/CradleLoader)
loads every format at runtime, and this repo compiles several of its source files directly.

The UI follows Visual Studio's language: English, or Simplified Chinese when Visual Studio runs in Chinese.
UI text lives in `Localization/Strings.resx` (English) and `Localization/Strings.zh-Hans.resx` (Chinese); files the Toolkit writes into your project (generated code, templates) are always English.

## Making a mod

1. **New project**: File → New → Project → **CradleLoader Mod**. You get `Main.cminfo` (the manifest), an entry class `ModEntry` (derives from `CLMod`), `Res\` (resources) and `CradleMod.targets` (the build rules: game references, packing, deploying).
2. **Mod info (Main.cminfo)**: the one `Main.cminfo` in the project root; double-click it to open its editor page (it opens by itself when a new project doesn't know where the game is; you can also right-click the project → **CradleLoader Mod Info (Main.cminfo)**). The top half is the manifest — Id, version, name, author, URL, game version, description, dependencies — saved to `Main.cminfo` (packed as the package's `About\About.xml`). The bottom half is for this computer only: the game folder (the one containing `AliceInCradle.exe`, with CradleLoader installed) and "copy the `.cmod` into the game's `Mods\` after every build", saved to `<project>.csproj.user`. The folder you pick also becomes this computer's default, so new projects build right away.
3. **Add content**: Add → New Item → Visual C# → **CradleLoader** lists every CradleLoader file type: `.cui`, `.clang`, `.cres` (resource list), `.ceffect`, `.cmap`, `.cmapc`, `.cnpc`, `.cai`, `.cmagic`, `.citem`, `.cplugin`, `.cskill`, `.cct` (craft table).
4. **Every build packs**: each build lays out the package under `cmod\` in the output folder and zips it to `<Id>.cmod` (a command-line `dotnet build` does the same); Debug builds include the pdb. With deploying on, the package is also copied into the game's `Mods\`.
5. **Export**: right-click the project → **Export .cmod...** (also on the Main.cminfo page). It builds the Release configuration when there is one and saves the package where you choose, named `<Id>-<version>.cmod` by default.

`Main.cminfo` can't be deleted, renamed or moved inside the solution; a mod project missing it offers to create one when opened. Only the one in the project root counts: another `.cminfo`, or an old `About\About.xml`, fails the build with a message saying which file to delete.

The game folder is looked up in this order: `-p:AicGameDir=...` on the command line → the project's Main.cminfo page → `aic_path.txt` in the project folder or above → this computer's default (`%LOCALAPPDATA%\CradleToolkit\aic_path.txt`).

## Editors

| File | Editor | Generates |
| --- | --- | --- |
| `.cui` | Visual UI editor with live preview and dedicated color/number/list controls; data binding and collection-driven lists (see [Cui/Docs/CuiBindings.md](Cui/Docs/CuiBindings.md)) | `.cui.g.cs` build code + code-behind skeleton |
| `.clang` | Grid-style multi-language localization editor: pick languages from the ones the game ships, enable/disable each, every value is wrappable text, CSV import/export | Strongly-typed key properties + a compile-time auto-registration class (generated on save — there is no separate generate button) |
| `.cres` | Resource list: sits in a folder under `Res\` and lists the images, sounds and other files in it, with thumbnails; drop files in (files from elsewhere are copied into the folder) and pick what each one loads as | `.cres.g.cs` static class: `[CLResourceFolder]` is the `.cres` file's folder and each entry is a `[CLResource]` field filled in when the game starts; CUI Image and `.cnpc` can pick them directly |
| `.cmap` | Full CP/PIC/LP/GRD/SM/JOINT blueprint editor; imports images from the project's `Res\` as pictures; map script and C# events (`X.cmap.cs`, one click adds a check or step-on event to a marker) | `.cmap.g.cs` load entry and `Key` constant; CradleLoader compiles the XML wrapper to TMAP v4 |
| `.cmapc` | Map connection graph editor: each `.cmap` is a node, and you drag wires between their ports to connect maps; diagnostics listed below. One per project (an error if there are several) | `.cmapc.g.cs` connection class (marked `CLCmapConnections`) with the same shape as `.cmap` (`Payload`, `Xml`) |
| `.ceffect` | Vanilla particle-syntax editor: lists the particles, timelines and attack ghosts in the file (click one to jump to its source) and shows the same problems the build reports | Automatically marked EmbeddedResource and registered by CradleLoader at startup |
| `.cnpc` | Custom NPC form editor (opens on double-click): PXLS character (with a pose preview), size, HP, hit type, faction, default behavior | `.cnpc.g.cs` NPC registration |
| `.cai` | Node-graph editor for AI behavior trees | `.cai.g.cs` behavior id constant (`Guard.cai` gives `GuardAI.Id`); validated on save, errors and warnings with line numbers in the Error List, SubTree targets missing from the project and other files with the same id are reported too; the `.cai` itself stays an EmbeddedResource loaded by CradleLoader |
| `.cmagic` | Magic parameter editor, paired with a hand-written `RunAsync` in `.cmagic.cs` | `.cmagic.g.cs` magic definition |
| `.citem` | Item editor: id, name and description (plain text or `&&key`), category, price, stack limit, icon (a game icon number, or the id of a Res image such as `Icons.Potion`; pick a Res image or import a PNG) and color, with a preview of how it looks in game; **Add OnUse** writes what using it does in `X.citem.cs` | `.citem.g.cs` item definition and an `X.Id` constant; with OnUse on, it calls the method in `X.citem.cs` |
| `.cplugin` | Plugin editor: pick the owning item from the project's `.citem` files and the slot cost; **Add OnEquip** writes what it does while equipped in `X.cplugin.cs` | `.cplugin.g.cs` plugin definition and an `X.Id` constant |
| `.cskill` | Skill editor: owning item, when it's learned, which Skills menu tab lists it, and an optional trigger key (click the box and press the keys to record it); **Add OnEnable** writes what it does while on, and with a trigger key **Go to OnTrigger** writes what pressing the key does, both in `X.cskill.cs` | `.cskill.g.cs` skill definition and an `X.Id` constant |
| `.cct` | Craft table editor: recipe list on the left, details on the right — kind (cooking, alchemy pot, aroma, Actihol), how it is learned (from the start / needs the recipe book), name and description (plain text or `&&key`), the alchemy result, ingredients and choice groups (items picked with the game's icons, categories multi-select, other recipes); problems listed at the bottom; shows the recipe's in-game key (for `CL_RECIPE_UNLOCK` and `CLAPI.Crafting`) | `.cct.g.cs` craft table class; CradleLoader adds the recipes to the game's recipe table at startup |

- **`.cres` files don't ship** — packing leaves out `.cres` files under `Res\` and the `.cres.g.cs` they generate; the package holds only the assets
- **`.clang` files don't ship** — the code generated on save registers the keys and their text with CradleLoader at startup, so the release package doesn't carry `.clang` files; a reference to `CradleLoader.dll` is all a project needs

## Building

VSIX projects **cannot be built with `dotnet build`** — use MSBuild:

```powershell
& "<VS install>\MSBuild\Current\Bin\MSBuild.exe" CradleToolkit.csproj /restore /p:Configuration=Debug
```

This repo compiles several source files straight from the CradleLoader repository (reading, writing and
validating `.cmap`, `.ceffect`, `.cmagic`, `.citem`/`.cplugin`/`.cskill`, `.cai`/`.cnpc` and `.cct`, plus the `&&key`
localization rule), so the editors save exactly what the game reads. **CradleLoader and this repo must be
cloned side by side under one parent directory**; if it lives elsewhere, set the `CradleLoaderDir` property
in `Directory.Build.props.user` to the `CradleLoader` project folder inside that repository.

## Related Projects

| Project | Description |
| --- | --- |
| [CradleLoader](https://github.com/AAAA9731/CradleLoader) | The runtime — it loads every format this tool edits; some of its source files are compiled into this repo |

## License

Released under the [LGPL-2.1](LICENSE.txt) license.

Thanks to Claude Code for saving a great deal of time.
