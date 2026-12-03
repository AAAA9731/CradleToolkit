<div align="center">

# CradleToolkit

**CradleLoader 的 Visual Studio 扩展 / Visual Studio extension for CradleLoader mod files**

[![License: LGPL v2.1](https://img.shields.io/badge/license-LGPL%202.1-blue.svg)](LICENSE.txt)
[![VSIX](https://img.shields.io/badge/Visual%20Studio-2022%2B-5c2d91.svg)](https://visualstudio.microsoft.com/)
[![Status](https://img.shields.io/badge/status-WIP-orange.svg)]()

[English](#english) · [中文](#中文)

</div>

---

## 中文

### 简介

CradleToolkit 是 **CradleLoader** 的配套开发工具：一个 Visual Studio 扩展，为 CradleLoader 自有文件格式提供可视化编辑与代码生成。

### 特性

| 文件 | 编辑器 | 生成 |
| --- | --- | --- |
| `.cui` | 可视化 UI 编辑器，带实时预览、颜色/数值/列表专用控件 | `.g.cs` 强类型 UI 构建代码 + 交互逻辑的 code-behind 骨架 |
| `.clang` | 表格式多语言本地化编辑器：语言从游戏自带语言里点选、可单独启用/禁用，文案一律是可换行文本，支持 CSV 导入导出 | 强类型 Key 属性 + 编译期自动注册类（保存即生成，没有单独的生成按钮） |
| `.ceffect` | 原版粒子语法编辑器，带 **Debug in game** 真机推送 | 自动设为 EmbeddedResource，由 CradleLoader 启动时注册 |
| `.cmap` | CP/PIC/LP/GRD/SM/JOINT 完整地图蓝图编辑器 | `.g.cs` 地图载入入口；XML 由 CradleLoader 编译为 TMAP v4 |
| `.citem` | 物品聚合根编辑器：身份、库存、文案、图标和 Behavior | `.citem.g.cs` 物品定义提供器与稳定 Id |
| `.cplugin` | 游戏内插件切面编辑器，通过 `ItemId` 关联 `.citem` | `.cplugin.g.cs` Enhancer Facet 注册代码 |
| `.cskill` | 技能切面编辑器：所属物品、模式、解锁策略和 Behavior | `.cskill.g.cs` Skill Facet 注册代码 |

- **粒子真机调试** —— 打开 `.ceffect` 后点击 **Debug in game**，把项目内特效推送到运行中的游戏；F9 打开 IMGUI 预览页（需要目标插件类标 `[CEffectDebugEnabled]`）
- **项目模板** —— "添加新建项"里可直接创建 `.cui` / `.clang` / `.ceffect` / `.cmap` / `.cai` / `.cnpc` / `.cmagic` / `.citem` / `.cplugin` / `.cskill`
- **`.clang` 不用随包发布** —— 保存时生成的代码在 CradleLoader 启动时把 Key 和各语言文案注册进 CradleLoader 的文案表，发布包里不用带 `.clang` 文件；项目只需引用 `CradleLoader.dll`

### 构建

VSIX 项目**不能用 `dotnet build`**，要用 MSBuild：

```powershell
& "<VS 安装目录>\MSBuild\Current\Bin\MSBuild.exe" CradleToolkit.csproj /restore /p:Configuration=Debug
```

本仓库直接编译 CradleLoader 仓库里的几份源文件（`.cmap`、`.ceffect`、`.cmagic`、`.citem`/`.cplugin`/`.cskill`、
`.cai`/`.cnpc` 的读写与校验，以及 `&&key` 本地化写法的判定），编辑器存盘和游戏读取用同一份代码，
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
extension providing visual editing and code generation for CradleLoader's custom file formats.
It has no runtime component of its own — [CradleLoader](https://github.com/AAAA9731/CradleLoader)
loads every format at runtime, and this repo compiles several of its source files directly.

### Features

| File | Editor | Generates |
| --- | --- | --- |
| `.cui` | Visual UI editor with live preview and dedicated colour/number/list controls | `.g.cs` build code + code-behind skeleton |
| `.clang` | Grid-style multi-language localization editor: pick languages from the ones the game ships, enable/disable each, every value is wrappable text, CSV import/export | Strongly-typed key properties + a compile-time auto-registration class (generated on save — there is no separate generate button) |
| `.cmap` | Full CP/PIC/LP/GRD/SM/JOINT blueprint editor | `.g.cs` load entry; CradleLoader compiles the XML wrapper to TMAP v4 |
| `.ceffect` | Original particle-syntax editor with **Debug in game** live push | Automatically marked EmbeddedResource and registered by CradleLoader at startup |
| `.citem` | Item aggregate editor for identity, inventory, presentation, and Behavior | `.citem.g.cs` item provider and stable Id |
| `.cplugin` | Enhancer-facet editor linked to a `.citem` through `ItemId` | `.cplugin.g.cs` plugin facet registration |
| `.cskill` | Skill-facet editor for owner item, mode, unlock policy, and Behavior | `.cskill.g.cs` skill facet registration |

- **In-game particle debugging** — open a `.ceffect`, click **Debug in game**, then press F9 in the running game to inspect and play it (target plugin class must be tagged `[CEffectDebugEnabled]`)
- **Item templates** — create `.cui` / `.clang` / `.ceffect` / `.cmap` / `.cai` / `.cnpc` / `.cmagic` / `.citem` / `.cplugin` / `.cskill` from "Add New Item"
- **`.clang` files don't ship** — the code generated on save registers the keys and their text with CradleLoader at startup, so the release package doesn't carry `.clang` files; a reference to `CradleLoader.dll` is all a project needs

### Building

VSIX projects **cannot be built with `dotnet build`** — use MSBuild:

```powershell
& "<VS install>\MSBuild\Current\Bin\MSBuild.exe" CradleToolkit.csproj /restore /p:Configuration=Debug
```

This repo compiles several source files straight from the CradleLoader repository (reading, writing and
validating `.cmap`, `.ceffect`, `.cmagic`, `.citem`/`.cplugin`/`.cskill` and `.cai`/`.cnpc`, plus the `&&key`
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
