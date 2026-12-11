<div align="center">

# CradleToolkit

**Visual Studio and VS Code extensions for CradleLoader mod files**

[Documentation](https://doc.cradleofstella.com/) · [CradleLoader](https://cradleofstella.com/)

[![License: LGPL v2.1](https://img.shields.io/badge/license-LGPL%202.1-blue.svg)](LICENSE.txt)
[![VSIX](https://img.shields.io/badge/VS%202022%2017.14%2B-5c2d91.svg)](https://visualstudio.microsoft.com/)

</div>

---

[English](#english) · [简体中文](#简体中文)

## English

### Overview

CradleToolkit is a companion development tool for **CradleLoader**: a Visual Studio
extension that takes a mod from "New Project" to an exported `.cmod` — a project template, a
Main.cminfo mod info page, an export command, and visual editing and code generation for CradleLoader's file formats.
It has no runtime component of its own — [CradleLoader](https://github.com/AAAA9731/CradleLoader)
loads every format at runtime, and this repo compiles several of its source files directly.

The UI follows Visual Studio's language: English, or Simplified Chinese when Visual Studio runs in Chinese.
UI text lives in `Localization/Strings.resx` (English) and `Localization/Strings.zh-Hans.resx` (Chinese); files the Toolkit writes into your project (generated code, templates) are always English.

### Install

- **Visual Studio** 2022 17.14 or later: Extensions → Manage Extensions, search for **CradleToolkit**, install, and restart Visual Studio.
- **VS Code**: in the Extensions view, search for **CradleToolkit for VS Code** (ID `alon9731.cradle-toolkit-vsc`). It edits, builds and exports the same projects; its source is the `vscode/` folder on the [`vscode`](https://github.com/AAAA9731/CradleToolkit/tree/vscode) branch, and [Developing in VS Code](https://doc.cradleofstella.com/guide/basics/vscode) describes it.

The rest of this README describes the Visual Studio extension.

### Making a mod

1. **New project**: File → New → Project → **CradleLoader Mod**. You get `Main.cminfo` (the manifest), an entry class `ModEntry` (derives from `CLMod`), `Res\` (resources) and `CradleMod.targets` (the build rules: game references, packing, deploying).
2. **Mod info (Main.cminfo)**: the one `Main.cminfo` in the project root; double-click it to open its editor page (it opens by itself when a new project doesn't know where the game is; you can also right-click the project → **CradleLoader Mod Info (Main.cminfo)**). The top half is the manifest — Id, version, name, author, URL, game version, description, dependencies — saved to `Main.cminfo` (packed as the package's `About\About.xml`). The bottom half is for this computer only: the game folder (the one containing `AliceInCradle.exe`, with CradleLoader installed) and "copy the `.cmod` into the game's `Mods\` after every build", saved to `<project>.csproj.user`. The folder you pick also becomes this computer's default, so new projects build right away.
3. **Add content**: Add → New Item → Visual C# → **CradleLoader** lists every CradleLoader file type: `.cui`, `.clang`, `.cres` (resource list), `.ceffect`, `.cmap`, `.cmapc`, `.cnpc`, `.cai`, `.cmagic`, `.citem`, `.cplugin`, `.cskill`, `.cct` (craft table).
4. **Every build packs**: each build lays out the package under `cmod\` in the output folder and zips it to `<Id>.cmod` (a command-line `dotnet build` does the same); Debug builds include the pdb. With deploying on, the package is also copied into the game's `Mods\`.
5. **Export**: right-click the project → **Export .cmod...** (also on the Main.cminfo page). It builds the Release configuration when there is one and saves the package where you choose, named `<Id>-<version>.cmod` by default.

`Main.cminfo` can't be deleted, renamed or moved inside the solution; a mod project missing it offers to create one when opened. Only the one in the project root counts: another `.cminfo`, or an old `About\About.xml`, fails the build with a message saying which file to delete.

The game folder is looked up in this order: `-p:AicGameDir=...` on the command line → the project's Main.cminfo page → `aic_path.txt` in the project folder or above → this computer's default (`%LOCALAPPDATA%\CradleToolkit\aic_path.txt`).

### Editors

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

### Building

VSIX projects **cannot be built with `dotnet build`** — use MSBuild:

```powershell
& "<VS install>\MSBuild\Current\Bin\MSBuild.exe" CradleToolkit.csproj /restore /p:Configuration=Debug
```

This repo compiles several source files straight from the CradleLoader repository (reading, writing and
validating `.cmap`, `.ceffect`, `.cmagic`, `.citem`/`.cplugin`/`.cskill`, `.cai`/`.cnpc` and `.cct`, plus the `&&key`
localization rule), so the editors save exactly what the game reads. **CradleLoader and this repo must be
cloned side by side under one parent directory**; if it lives elsewhere, set the `CradleLoaderDir` property
in `Directory.Build.props.user` to the `CradleLoader` project folder inside that repository.

### Related Projects

| Project | Description |
| --- | --- |
| [CradleLoader](https://github.com/AAAA9731/CradleLoader) | The runtime — it loads every format this tool edits; some of its source files are compiled into this repo |
| [Documentation](https://doc.cradleofstella.com/) | Guides and API reference for making mods |

### License

Released under the [LGPL-2.1](LICENSE.txt) license.

Thanks to Claude Code for saving a great deal of time.

---

## 简体中文

### 概述

CradleToolkit 是 **CradleLoader** 的配套开发工具：这是一个 Visual Studio 扩展，可以带你完成从「新建项目」到导出 `.cmod` 的全过程——包括项目模板、`Main.cminfo` 模组信息页、导出命令，以及针对 CradleLoader 各种文件格式的可视化编辑和代码生成。
它本身没有运行时组件——[CradleLoader](https://github.com/AAAA9731/CradleLoader) 在运行时加载所有格式，本仓库则直接编译其中的若干源文件。

工具界面跟随 Visual Studio 的语言：Visual Studio 使用中文时显示简体中文，否则显示英文。界面文本位于 `Localization/Strings.resx`（英文）和 `Localization/Strings.zh-Hans.resx`（中文）；工具写入你项目中的文件（生成的代码、模板）始终为英文。

### 安装

- **Visual Studio** 2022 17.14 或更高版本：扩展 → 管理扩展，搜索 **CradleToolkit**，安装后重启 Visual Studio。
- **VS Code**：在扩展视图中搜索 **CradleToolkit for VS Code**（ID `alon9731.cradle-toolkit-vsc`）。它用于编辑、构建和导出同样的项目；其源码位于 [`vscode`](https://github.com/AAAA9731/CradleToolkit/tree/vscode) 分支的 `vscode/` 文件夹中，[用 VS Code 开发](https://doc.cradleofstella.com/zh/guide/basics/vscode) 一文对此有详细说明。

本 README 的其余部分介绍的是 Visual Studio 扩展。

### 制作模组

1. **新建项目**：文件 → 新建 → 项目 → **CradleLoader Mod**。你会得到 `Main.cminfo`（清单）、入口类 `ModEntry`（继承自 `CLMod`）、`Res\`（资源）以及 `CradleMod.targets`（构建规则：游戏引用、打包、部署）。
2. **模组信息（Main.cminfo）**：项目根目录中唯一的 `Main.cminfo`；双击即可打开其编辑页（当新项目不知道游戏位置时会自动打开；你也可以右键项目 → **CradleLoader Mod Info (Main.cminfo)**）。上半部分是清单——Id、版本、名称、作者、URL、游戏版本、描述、依赖项——保存到 `Main.cminfo`（打包后即模组包中的 `About\About.xml`）。下半部分仅对本机有效：游戏目录（包含 `AliceInCradle.exe` 且已安装 CradleLoader 的文件夹），以及「每次构建后将 `.cmod` 复制到游戏的 `Mods\`」选项，保存到 `<project>.csproj.user`。你选择的文件夹也会成为本机的默认值，因此新项目可以立即构建。
3. **添加内容**：添加 → 新建项 → Visual C# → **CradleLoader** 会列出所有 CradleLoader 文件类型：`.cui`、`.clang`、`.cres`（资源列表）、`.ceffect`、`.cmap`、`.cmapc`、`.cnpc`、`.cai`、`.cmagic`、`.citem`、`.cplugin`、`.cskill`、`.cct`（制作台）。
4. **每次构建都会打包**：每次构建都会在输出文件夹的 `cmod\` 下整理出模组包，并压缩为 `<Id>.cmod`（命令行 `dotnet build` 同样如此）；Debug 构建会包含 pdb。启用部署后，模组包还会被复制到游戏的 `Mods\` 中。
5. **导出**：右键项目 → **Export .cmod...**（在 Main.cminfo 页面中同样可用）。若存在 Release 配置，则以 Release 配置构建，并将模组包保存到你选择的位置，默认命名为 `<Id>-<version>.cmod`。

`Main.cminfo` 不能在解决方案内删除、重命名或移动；缺少它的模组项目在打开时会提示创建。只有项目根目录中的那个文件有效：其他 `.cminfo` 或旧的 `About\About.xml` 会导致构建失败，并提示应删除哪个文件。

游戏目录的查找顺序为：命令行中的 `-p:AicGameDir=...` → 项目的 Main.cminfo 页面 → 项目文件夹或其上级中的 `aic_path.txt` → 本机默认值（`%LOCALAPPDATA%\CradleToolkit\aic_path.txt`）。

### 编辑器

| 文件 | 编辑器 | 生成内容 |
| --- | --- | --- |
| `.cui` | 可视化 UI 编辑器，带实时预览以及专用的颜色/数字/列表控件；支持数据绑定和由集合驱动的列表（参见 [Cui/Docs/CuiBindings.md](Cui/Docs/CuiBindings.md)） | `.cui.g.cs` 构建代码 + 代码隐藏文件骨架 |
| `.clang` | 网格式多语言本地化编辑器：从游戏自带的语言中选择语言，逐个启用/禁用；每个值都是可换行的文本；支持 CSV 导入/导出 | 强类型的键属性 + 编译期自动注册类（保存时生成——没有单独的生成按钮） |
| `.cres` | 资源列表：位于 `Res\` 下的某个文件夹中，列出该文件夹内的图片、声音及其他文件，并显示缩略图；可以把文件拖入（来自其他位置的文件会被复制到该文件夹），并选择每个文件的加载方式 | `.cres.g.cs` 静态类：`[CLResourceFolder]` 为 `.cres` 文件所在的文件夹，每个条目是一个 `[CLResource]` 字段，在游戏启动时填充；CUI Image 和 `.cnpc` 可以直接选择它们 |
| `.cmap` | 完整的 CP/PIC/LP/GRD/SM/JOINT 蓝图编辑器；可从项目的 `Res\` 导入图片作为图片使用；地图脚本与 C# 事件（`X.cmap.cs`，一键即可为标记添加检查或踩踏事件） | `.cmap.g.cs` 加载入口和 `Key` 常量；CradleLoader 会将 XML 包装编译为 TMAP v4 |
| `.cmapc` | 地图连接图编辑器：每个 `.cmap` 是一个节点，拖动它们端口之间的连线即可连接地图；诊断信息见下文。每个项目只能有一个（若有多个则报错） | `.cmapc.g.cs` 连接类（标记为 `CLCmapConnections`），结构与 `.cmap` 相同（`Payload`、`Xml`） |
| `.ceffect` | 原版粒子语法编辑器：列出文件中的粒子、时间线和攻击幽灵（点击即可跳转到其源码），并显示构建时报告的相同问题 | 自动标记为 EmbeddedResource，并由 CradleLoader 在启动时注册 |
| `.cnpc` | 自定义 NPC 表单编辑器（双击打开）：PXLS 角色（带姿势预览）、尺寸、HP、命中类型、阵营、默认行为 | `.cnpc.g.cs` NPC 注册 |
| `.cai` | AI 行为树的节点图编辑器 | `.cai.g.cs` 行为 id 常量（`Guard.cai` 生成 `GuardAI.Id`）；保存时校验，错误和警告连同行号显示在错误列表中；项目中缺失的 SubTree 目标以及具有相同 id 的其他文件也会被报告；`.cai` 本身仍作为 EmbeddedResource 由 CradleLoader 加载 |
| `.cmagic` | 魔法参数编辑器，与 `.cmagic.cs` 中手写的 `RunAsync` 配对 | `.cmagic.g.cs` 魔法定义 |
| `.citem` | 物品编辑器：id、名称和描述（纯文本或 `&&key`）、类别、价格、堆叠上限、图标（游戏图标编号，或 Res 图片的 id，如 `Icons.Potion`；可以选择 Res 图片或导入 PNG）以及颜色，并带有游戏中外观的预览；**Add OnUse** 会在 `X.citem.cs` 中写入使用该物品时的效果 | `.citem.g.cs` 物品定义和 `X.Id` 常量；启用 OnUse 时，会调用 `X.citem.cs` 中的方法 |
| `.cplugin` | 插件编辑器：从项目的 `.citem` 文件中选择所属物品，并设置槽位消耗；**Add OnEquip** 会在 `X.cplugin.cs` 中写入装备期间的效果 | `.cplugin.g.cs` 插件定义和 `X.Id` 常量 |
| `.cskill` | 技能编辑器：所属物品、学习时机、技能菜单中由哪个标签页列出，以及可选的触发按键（点击输入框并按下按键即可录入）；**Add OnEnable** 会在 `X.cskill.cs` 中写入启用期间的效果；设置了触发按键后，**Go to OnTrigger** 会写入按下该键时的效果，两者都位于 `X.cskill.cs` 中 | `.cskill.g.cs` 技能定义和 `X.Id` 常量 |
| `.cct` | 制作台编辑器：左侧为配方列表，右侧为详情——类型（烹饪、炼金锅、香气、Actihol）、学习方式（从一开始就会 / 需要配方书）、名称和描述（纯文本或 `&&key`）、炼金结果、材料和选择组（用游戏图标选择物品，类别可多选，其他配方）；问题列在底部；显示配方在游戏中的键（用于 `CL_RECIPE_UNLOCK` 和 `CLAPI.Crafting`） | `.cct.g.cs` 制作台类；CradleLoader 在启动时将配方添加到游戏的配方表中 |

- **`.cres` 文件不随模组发布**——打包时会排除 `Res\` 下的 `.cres` 文件及其生成的 `.cres.g.cs`；模组包中只包含资源
- **`.clang` 文件不随模组发布**——保存时生成的代码会在启动时向 CradleLoader 注册键及其文本，因此发布包不包含 `.clang` 文件；项目只需引用 `CradleLoader.dll` 即可

### 构建

VSIX 项目**无法使用 `dotnet build` 构建**——请使用 MSBuild：

```powershell
& "<VS install>\MSBuild\Current\Bin\MSBuild.exe" CradleToolkit.csproj /restore /p:Configuration=Debug
```

本仓库直接从 CradleLoader 仓库编译若干源文件（用于读取、写入和校验 `.cmap`、`.ceffect`、`.cmagic`、`.citem`/`.cplugin`/`.cskill`、`.cai`/`.cnpc` 和 `.cct`，以及 `&&key` 本地化规则），确保编辑器保存的内容与游戏读取的完全一致。**CradleLoader 与本仓库必须并排克隆到同一个父目录下**；若位置不同，请在 `Directory.Build.props.user` 中设置 `CradleLoaderDir` 属性，指向该仓库中的 `CradleLoader` 项目文件夹。

### 相关项目

| 项目 | 说明 |
| --- | --- |
| [CradleLoader](https://github.com/AAAA9731/CradleLoader) | 运行时——加载本工具编辑的所有格式；其部分源文件被编译进本仓库 |
| [文档](https://doc.cradleofstella.com/zh/) | 模组制作指南和 API 参考 |

### 许可证

基于 [LGPL-2.1](LICENSE.txt) 许可证发布。

感谢 Claude Code 节省了大量时间。
