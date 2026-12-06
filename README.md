<div align="center">

# CradleToolkit

**CradleLoader 的 Visual Studio 扩展 / Visual Studio extension for CradleLoader mod files**

[![License: LGPL v2.1](https://img.shields.io/badge/license-LGPL%202.1-blue.svg)](LICENSE.txt)
[![VSIX](https://img.shields.io/badge/VS%202022%2017.14%2B-5c2d91.svg)](https://visualstudio.microsoft.com/)
[![Status](https://img.shields.io/badge/status-WIP-orange.svg)]()

[English](#english) · [中文](#中文)

</div>

---

## 中文

### 简介

CradleToolkit 是 **CradleLoader** 的配套开发工具：一个 Visual Studio 扩展，从新建项目到导出 `.cmod` 一站式完成——项目模板、模组信息编辑页（Main.cminfo）、导出命令，以及 CradleLoader 各种文件的可视化编辑与代码生成。

### 做一个模组

1. **新建项目**：文件 → 新建 → 项目 → **CradleLoader Mod**。生成 `Main.cminfo`（模组清单）、入口类 `ModEntry`（继承 `CLMod`）、`Res\`（素材）和 `CradleMod.targets`（引用游戏、打包、部署的构建规则）。
2. **模组信息（Main.cminfo）**：项目根目录唯一的 `Main.cminfo`，双击打开编辑页（新项目还不知道游戏装在哪时会自动打开；也可以右键项目 → **CradleLoader Mod Info (Main.cminfo)**）。上半部分是清单：Id、版本、名字、作者、链接、游戏版本、简介、依赖，存进 `Main.cminfo`（打包时写成包里的 `About\About.xml`）；下半部分是本机设置（只对这台电脑有效）：游戏目录（含 `AliceInCradle.exe` 的那一层，游戏里要先装好 CradleLoader）和"编译后把 `.cmod` 复制到游戏的 `Mods\`"，存进 `<项目>.csproj.user`。选过的游戏目录会记成本机默认，以后新建的项目直接能编译。
3. **添加内容**：添加 → 新建项 → Visual C# → **CradleLoader** 分类，里面是 CradleLoader 的全部文件类型：`.cui`、`.clang`、`.cres`（资源清单）、`.ceffect`、`.cmap`、`.cmapc`、`.cnpc`、`.cai`、`.cmagic`、`.citem`、`.cplugin`、`.cskill`、`.cct`（合成配方表）。
4. **编译即打包**：每次编译都在输出目录的 `cmod\` 下整理出包的文件夹并压成 `<Id>.cmod`（命令行 `dotnet build` 也一样）；Debug 配置会带上 pdb。勾了部署就顺手复制到游戏的 `Mods\`。
5. **导出**：右键项目 → **Export .cmod...**（Main.cminfo 编辑页里也有）。有 Release 配置就用 Release 编译，然后把包存到你选的位置，默认文件名 `<Id>-<版本>.cmod`。

`Main.cminfo` 在解决方案里不能删、改名、移走；缺了的模组项目打开时会提示生成。项目里只认根目录这一份，再有别的 `.cminfo` 或旧的 `About\About.xml`，编译时报错说明要删哪个。

游戏目录的查找顺序：命令行 `-p:AicGameDir=...` → Main.cminfo 编辑页给这个项目填的 → 项目目录或上层目录里的 `aic_path.txt` → 本机默认（`%LOCALAPPDATA%\CradleToolkit\aic_path.txt`）。

### 编辑器

| 文件 | 编辑器 | 生成 |
| --- | --- | --- |
| `.cui` | 可视化 UI 编辑器，带实时预览、颜色/数值/列表专用控件；支持数据绑定和按集合生成的列表（见 [Cui/Docs/CuiBindings.md](Cui/Docs/CuiBindings.md)） | `.cui.g.cs` 强类型 UI 构建代码 + 交互逻辑的 code-behind 骨架 |
| `.clang` | 表格式多语言本地化编辑器：语言从游戏自带语言里点选、可单独启用/禁用，文案一律是可换行文本，支持 CSV 导入导出 | 强类型 Key 属性 + 编译期自动注册类（保存即生成，没有单独的生成按钮） |
| `.cres` | 资源清单：放在 `Res\` 下某个文件夹里，列出这个文件夹里的图片、声音等文件，带缩略图；文件可以拖进来（外面的会拷进文件夹），每条选读成什么类型 | `.cres.g.cs` 静态类：`[CLResourceFolder]` 是 `.cres` 所在文件夹，每条一个 `[CLResource]` 字段，游戏启动时自动填好；CUI Image 和 `.cnpc` 直接能选到 |
| `.ceffect` | 原版粒子语法编辑器：列出文件里的粒子、时间线和攻击残影，点一行跳到源码；列出的问题和构建时报的一样 | 自动设为 EmbeddedResource，由 CradleLoader 启动时注册 |
| `.cmap` | CP/PIC/LP/GRD/SM/JOINT 完整地图蓝图编辑器；可导入项目 `Res\` 里的图片当装饰图；地图脚本和 C# 事件（`X.cmap.cs`，标记点一键加调查/踩入事件） | `.cmap.g.cs` 地图载入入口和 `Key` 常量；XML 由 CradleLoader 编译为 TMAP v4 |
| `.cmapc` | 地图连接图（节点图）编辑器：每张 `.cmap` 是一个节点，在接口之间拉线表示地图之间的连接，下方列诊断；连接图是项目里唯一的一份（有多份时报错） | `.cmapc.g.cs` 连接图类（标 `CLCmapConnections`），形状和 `.cmap` 一样（`Payload`、`Xml`） |
| `.cnpc` | 自定义 NPC 表单编辑器（双击即开）：PXLS 角色（带姿势预览）、尺寸、血量、命中类型、阵营、默认行为 | `.cnpc.g.cs` NPC 注册代码 |
| `.cai` | AI 行为树节点图编辑器 | `.cai.g.cs` 行为 Id 常量（`Guard.cai` 生成 `GuardAI.Id`）；保存时校验，错误和警告带行号进错误列表，SubTree 指向的行为不在项目里、同 id 的其它文件也会提醒；`.cai` 本身仍是 EmbeddedResource，由 CradleLoader 载入 |
| `.cmagic` | 魔法参数编辑器，配一个手写 `RunAsync` 的 `.cmagic.cs` | `.cmagic.g.cs` 魔法定义 |
| `.citem` | 物品编辑器：id、名字和说明（直接写字或写 `&&key`）、分类、价格、堆叠、图标（原版图标编号，或 Res 里图片的 id，如 `Icons.Potion`，可以从项目图片里选，或导入 PNG）和颜色，顶部预览游戏里的样子；**Add OnUse** 在 `X.citem.cs` 里写使用效果 | `.citem.g.cs` 物品定义和 `X.Id` 常量；开了 OnUse 时转调 `X.citem.cs` 里的方法 |
| `.cplugin` | 插件编辑器：从项目的 `.citem` 里选所属物品，填占用格数；**Add OnEquip** 在 `X.cplugin.cs` 里写装上时做什么 | `.cplugin.g.cs` 插件定义和 `X.Id` 常量 |
| `.cskill` | 技能编辑器：所属物品、什么时候学会、列在技能菜单哪一页、触发键（点一下框、按下要用的键就录好，不录就是被动技能）；**Add OnEnable** 写开着时做什么，有触发键时 **Go to OnTrigger** 写按键时做什么，都在 `X.cskill.cs` | `.cskill.g.cs` 技能定义和 `X.Id` 常量 |
| `.cct` | 合成配方表编辑器：左边配方列表，右边详情——种类（料理、炼金釜、香氛、Actihol）、学会方式（开局就会 / 要配方书）、名字和说明（直接写字或 `&&key`）、炼金的产出物品、材料和任选组（物品带原版图标可选，类别多选，也可以引用别的配方）；底部列出问题；显示配方在游戏里的 key（`CL_RECIPE_UNLOCK`、`CLAPI.Crafting` 用） | `.cct.g.cs` 配方表类，CradleLoader 启动时装进原版配方表 |

- **`.cres` 不进包** —— 打包时 `Res\` 下的 `.cres` 和它生成的 `.cres.g.cs` 都会排除，包里只有素材本身
- **`.clang` 不用随包发布** —— 保存时生成的代码在 CradleLoader 启动时把 Key 和各语言文案注册进 CradleLoader 的文案表，发布包里不用带 `.clang` 文件；项目只需引用 `CradleLoader.dll`

### 构建

VSIX 项目**不能用 `dotnet build`**，要用 MSBuild：

```powershell
& "<VS 安装目录>\MSBuild\Current\Bin\MSBuild.exe" CradleToolkit.csproj /restore /p:Configuration=Debug
```

本仓库直接编译 CradleLoader 仓库里的几份源文件（`.cmap`、`.ceffect`、`.cmagic`、`.citem`/`.cplugin`/`.cskill`、
`.cai`/`.cnpc`、`.cct` 的读写与校验，以及 `&&key` 本地化写法的判定），编辑器存盘和游戏读取用同一份代码，
因此**要求 CradleLoader 与本仓库并排 clone 在同一个父目录下**；不在兄弟目录时，在 `Directory.Build.props.user`
里覆盖 `CradleLoaderDir` 属性，指向 CradleLoader 仓库里的 `CradleLoader` 项目目录。

### 相关项目

| 项目 | 说明 |
| --- | --- |
| [CradleLoader](https://github.com/AAAA9731/CradleLoader) | 运行时：本工具编辑的文件格式都由它在游戏里加载，部分源文件由本仓库直接编译 |

### 许可证

本项目基于 [LGPL-2.1](LICENSE.txt) 许可证开源。

感谢 Claude Code 节省的大量时间。

---

## English

### Overview

CradleToolkit is a companion development tool for **CradleLoader**: a Visual Studio
extension that takes a mod from "New Project" to an exported `.cmod` — a project template, a
Main.cminfo mod info page, an export command, and visual editing and code generation for CradleLoader's file formats.
It has no runtime component of its own — [CradleLoader](https://github.com/AAAA9731/CradleLoader)
loads every format at runtime, and this repo compiles several of its source files directly.

### Making a mod

1. **New project**: File → New → Project → **CradleLoader Mod**. You get `Main.cminfo` (the manifest), an entry class `ModEntry` (derives from `CLMod`), `Res\` for assets and `CradleMod.targets` (the build rules: game references, packing, deploying).
2. **Mod info (Main.cminfo)**: the one `Main.cminfo` in the project root; double-click it to open its editor page (it opens by itself when a new project doesn't know where the game is; you can also right-click the project → **CradleLoader Mod Info (Main.cminfo)**). The top half is the manifest — Id, version, name, author, URL, game version, description, dependencies — saved to `Main.cminfo` (packed as the package's `About\About.xml`). The bottom half is for this computer only: the game folder (the one containing `AliceInCradle.exe`, with CradleLoader installed) and "copy the `.cmod` into the game's `Mods\` after every build", saved to `<project>.csproj.user`. The folder you pick also becomes this computer's default, so new projects build right away.
3. **Add content**: Add → New Item → Visual C# → **CradleLoader** lists every CradleLoader file type: `.cui`, `.clang`, `.cres` (resource list), `.ceffect`, `.cmap`, `.cmapc`, `.cnpc`, `.cai`, `.cmagic`, `.citem`, `.cplugin`, `.cskill`, `.cct` (craft table).
4. **Every build packs**: each build lays out the package under `cmod\` in the output folder and zips it to `<Id>.cmod` (a command-line `dotnet build` does the same); Debug builds include the pdb. With deploying on, the package is also copied into the game's `Mods\`.
5. **Export**: right-click the project → **Export .cmod...** (also on the Main.cminfo page). It builds the Release configuration when there is one and saves the package where you choose, named `<Id>-<version>.cmod` by default.

`Main.cminfo` can't be deleted, renamed or moved inside the solution; a mod project missing it offers to create one when opened. Only the one in the project root counts: another `.cminfo`, or an old `About\About.xml`, fails the build with a message saying which file to delete.

The game folder is looked up in this order: `-p:AicGameDir=...` on the command line → the project's Main.cminfo page → `aic_path.txt` in the project folder or above → this computer's default (`%LOCALAPPDATA%\CradleToolkit\aic_path.txt`).

### Editors

| File | Editor | Generates |
| --- | --- | --- |
| `.cui` | Visual UI editor with live preview and dedicated colour/number/list controls; data binding and collection-driven lists ([Cui/Docs/CuiBindings.md](Cui/Docs/CuiBindings.md), Chinese) | `.cui.g.cs` build code + code-behind skeleton |
| `.clang` | Grid-style multi-language localization editor: pick languages from the ones the game ships, enable/disable each, every value is wrappable text, CSV import/export | Strongly-typed key properties + a compile-time auto-registration class (generated on save — there is no separate generate button) |
| `.cres` | Resource list: sits in a folder under `Res\` and lists the images, sounds and other files in it, with thumbnails; drop files in (files from elsewhere are copied into the folder) and pick what each one loads as | `.cres.g.cs` static class: `[CLResourceFolder]` is the `.cres` file's folder and each entry is a `[CLResource]` field filled in when the game starts; CUI Image and `.cnpc` can pick them directly |
| `.cmap` | Full CP/PIC/LP/GRD/SM/JOINT blueprint editor; imports images from the project's `Res\` as pictures; map script and C# events (`X.cmap.cs`, one click adds a check or stand event to a label point) | `.cmap.g.cs` load entry and `Key` constant; CradleLoader compiles the XML wrapper to TMAP v4 |
| `.cmapc` | Map connection graph editor: each `.cmap` is a node, and you drag wires between their ports to connect maps; diagnostics listed below. One per project (an error if there are several) | `.cmapc.g.cs` connection class (marked `CLCmapConnections`) with the same shape as `.cmap` (`Payload`, `Xml`) |
| `.ceffect` | Original particle-syntax editor: lists the particles, timelines and attack ghosts in the file (click one to jump to its source) and shows the same problems the build reports | Automatically marked EmbeddedResource and registered by CradleLoader at startup |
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

### License

Released under the [LGPL-2.1](LICENSE.txt) license.

Thanks to Claude Code for a bunch of times saved.
