# CradleToolkit for VS Code

[English](#english) · [简体中文](#简体中文)

## English

Edit, build and export CradleLoader mods on Windows x64. After installing, search for **CradleToolkit** in the VS Code Command Palette. Projects and runtime files keep CradleLoader's existing formats, so the same project also opens in the Visual Studio extension.

### Usage

1. Run **New Mod Project**, or open a folder that contains an existing CradleLoader mod project.
2. Open **Main.cminfo** to set the mod info. Use **Configure Game Folder and Deployment** to choose an AliceInCradle folder with CradleLoader installed, or keep using an existing `aic_path.txt`.
3. Run **New CradleLoader File** to add content. Saving generates `*.g.cs`; errors and warnings appear in the Problems panel.
4. Use **Build Mod** or **Export .cmod**. Export uses a Release build and writes a package named with its version.

Requires the **.NET SDK 8 or later for Windows x64, with the Desktop Runtime**. Project commands need a trusted workspace. Older mod projects that explicitly mark `.cai` and `.ceffect` as `EmbeddedResource` keep their project setting; new mod projects embed both formats automatically at build time.

### Editors

Supports `.cminfo`, `.cui`, `.clang`, `.cres`, `.ceffect`, `.cmap`, `.cmapc`, `.cnpc`, `.cai`, `.cmagic`, `.citem`, `.cplugin`, `.cskill` and `.cct`. Edit fields and child elements in a structure tree, see a layout sketch for CUI, map and AI files, or open the raw text. The particle editor has a section index that jumps to source lines. The CUI, map, magic, item, plugin and skill editors open their C# companion files. The map editor creates event methods for the map and its tagged points.

Maps and CUI show an in-editor sketch. Native game-asset rendering, drag-and-drop map layout and connections, language CSV, resource import and the game icon picker are in the Visual Studio extension.

### Building the extension

Put the CradleLoader source next to the CradleToolkit repository. Install the .NET SDK and Node.js 22 or later, then run `npm run package` in this folder. The output goes to `dist/` and can be loaded with **Install from VSIX** in the VS Code Extensions view. `npm run build` only compiles the engine and copies the templates; start a development host with `code --extensionDevelopmentPath=<this folder>`.

Documentation: [Developing in VS Code](https://doc.cradleofstella.com/guide/basics/vscode)

---

## 简体中文

在 Windows x64 上编辑、构建和导出 CradleLoader 模组。安装扩展后，在 VS Code 命令面板搜索 **CradleToolkit**。工程和运行时继续使用 CradleLoader 原有格式，同一个项目也能用 Visual Studio 扩展打开。

### 使用

1. 运行 **新建模组项目**，或打开包含现有 CradleLoader 模组项目的文件夹。
2. 打开 **Main.cminfo** 设置模组信息。用 **配置游戏目录和部署** 选择已安装 CradleLoader 的 AliceInCradle 目录，也可继续使用已有的 `aic_path.txt`。
3. 运行 **新建 CradleLoader 文件** 添加内容。保存时生成 `*.g.cs`，错误和警告显示在 VS Code 的“问题”面板。
4. 使用 **构建模组** 或 **导出 .cmod**。导出使用 Release 构建，生成带版本号的包。

需要安装 Windows x64 **.NET 8 或更高版本的 .NET SDK（含 Desktop Runtime）**。项目操作需要信任工作区。已有的旧模组项目若已显式将 `.cai`、`.ceffect` 标为 `EmbeddedResource`，会继续使用其项目配置。新建模组项目在构建时自动嵌入这两种格式。

### 编辑器

支持 `.cminfo`、`.cui`、`.clang`、`.cres`、`.ceffect`、`.cmap`、`.cmapc`、`.cnpc`、`.cai`、`.cmagic`、`.citem`、`.cplugin`、`.cskill` 和 `.cct`。通过结构树编辑字段和子元素，在 CUI、地图和 AI 文件中查看布局示意，或直接打开原始文本。粒子编辑器提供段落索引，可跳转到源代码行。CUI、地图、魔法、物品、插件装备和技能编辑器有 C# 伴随文件入口。地图编辑器可为地图和标签点生成事件方法。

地图与 CUI 使用编辑器内示意预览。Visual Studio 版的原生游戏素材渲染、拖拽布图和连线、语言 CSV、资源导入及游戏图标选择仍需通过原版编辑器使用。

### 构建扩展

将 CradleLoader 源码放在 CradleToolkit 仓库的同级目录。安装 .NET SDK 和 Node.js 22 或更高版本，然后在本目录运行 `npm run package`。构建产物位于 `dist/`，可通过 VS Code 扩展面板中的 **从 VSIX 安装** 加载。`npm run build` 仅编译引擎和复制模板，可用 `code --extensionDevelopmentPath=<此目录>` 启动开发宿主。

文档：[用 VS Code 开发](https://doc.cradleofstella.com/zh/guide/basics/vscode)
