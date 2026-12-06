# .cui 生成的代码和代码文件

保存 `Foo.cui` 时插件生成两个文件，它们是同一个类 `FOO` 的两半（`partial class`）：

| 文件 | 谁写 | 内容 |
|------|------|------|
| `Foo.cui.g.cs` | 插件，每次保存整个重写；解决方案资源管理器里隐藏 | `ICUI` 的 `Name`、`GetUIWindow`、`BuildUI`，以及有名字的元素对应的属性 |
| `Foo.cui.cs` | 你。第一次保存时建一个骨架，之后插件只往里补方法桩 | 回调方法和其余交互逻辑 |

类名是文件名净化成标识符后转大写（`Foo.cui` → `FOO`，`my ui.cui` → `MY_UI`）。生成的一半是 `public partial class FOO : ICUI`（Window 勾了 Internal 时是 `internal`），`Foo.cui.cs` 里写 `partial class FOO`，不带访问修饰符。在解决方案资源管理器里重命名 `.cui` 时，插件把 `Foo.cui.cs` 跟着改名成 `Bar.cui.cs`，里面 partial 类的类名换成 `BAR`（只换类声明和构造函数的名字，文件里别处引用旧类名的地方要自己改）；视图模型 `FooViewModel.cs` 也改名成 `BarViewModel.cs`、类名跟着换，`.cui` 里 `ViewModel` 属性的类名部分同步改。视图模型只在 `.cui` 没写 `ViewModel`、或写的就是 `FooViewModel` 时才跟着动；`.cui` 开着时这个改动留在编辑器里，要自己存盘。`Foo.cui.cs` 和 `Bar.cui.cs` 同时存在、或 `FooViewModel.cs` 和 `BarViewModel.cs` 同时存在时，两边都不动，输出窗格（CradleToolkit）里会写警告，要自己合并。在 VS 外面改了文件名时插件不会动这些文件，要自己改。

## 名字

生成的 `Name` 是 `模组 Id/文件名`，例如 `MyMod/Settings`（模组 Id 是模组包的 Id；不在模组包里时是程序集名）。按名字取界面时写全名：`UIAPI.Cui.Show("MyMod/Settings")`。

Window 的 `AutoRegister` 默认打开：类上标 `[CUIAutoRegistration("文件名")]`，启动时登记名字，第一次按名字取（`UIAPI.Cui.Get`/`Show`、按名字加的标题按钮和 ESC 菜单分类被打开）时才创建实例和视图模型。

## 回调

元素上填方法名的属性接到 `Foo.cui.cs` 里的方法上：

| 属性 | 元素 | 方法签名 |
|------|------|----------|
| `OnClick` | Button、ButtonMulti、Checks、Radio、Slider、NumCounter | `bool 方法名(XX.aBtn _B)` |
| `OnChanged` | Radio | `bool 方法名(XX.BtnContainerRadio<XX.aBtn> container, int previous, int current)` |
| `OnChanged` | Slider | `bool 方法名(XX.aBtnMeter button, float previous, float current)` |
| `OnChanged`、`OnChangedDelay` | Input | `bool 方法名(XX.LabeledInputField field)`（`OnChangedDelay` 在停止输入一会儿后才调） |
| `OnColorChanged` | ColorCell | `bool 方法名(XX.aBtnColorCell button, UnityEngine.Color32 previous, UnityEngine.Color32 current)` |
| `OnBuildCompleted` | Window | `void 方法名(XX.UiBoxDesigner designer)`：所有控件建完、绑定填好初值之后调 |

方法名要是合法的 C# 方法名，否则生成时报错。

保存 `.cui` 时，填了方法名但 `Foo.cui.cs` 里还没有这个方法的，插件按上表的签名在 `partial class FOO` 的末尾补一个桩（`OnChanged`、`OnChangedDelay` 的返回 `true`，其余 `bool` 的返回 `false`，`void` 的方法体为空）。已有的方法不动；几个元素用同一个方法名只补一个。属性面板里回调旁边的按钮会立刻补桩并跳到那个方法。

`OnChanged`、`OnChangedDelay` 的返回值决定这次改动接不接受：返回 `true` 接受；返回 `false` 拒绝，单选的选中项、滑条的值、输入框的文字都退回原来的（`OnChangedDelay` 返回 `false` 时输入框的文字退回原值）。所以桩默认返回 `true`，要拒绝某次改动时自己改成 `false`。

## 有名字的元素

不在列表区里、名字是合法 C# 标识符（可以是中文）的元素，生成同名属性，代码里直接用。属性的类型是原版加这个控件时返回的块：Text 是 `FillBlock`，Button 是 `aBtn`，画布、面板是 `Designer`，搜索栏是 `CuiSearchBar`。名字和生成的成员（`Name`、`ViewModel`、`GetUIWindow`、`BuildUI`、类名）重名、或以两个下划线开头的不生成属性。同一个窗口里，列表区外的元素不能重名，否则生成时报错。

## Image 和 Custom

`Image` 的图片在属性面板里选，来源是项目里 `.cres` 资源清单中按 Image 读的条目，以及手写的 `[CLResourceFolder]` 类中标了 `[CLResource]` 的 `MImage` 静态字段。

`Custom` 的 `BackendType` 填一个类的全名（如 `MyMod.Controls.Graph`），这个类自己写：实现 `CradleLoader.UI.ICuiCustomControl`，有公开的无参构造函数。生成代码 `new` 出这个类并用 `CuiCustomControl.Attach` 挂到占位块上；内容由它的 `Draw(DrawContext ctx, CuiCustomControlBounds bounds)` 用 `CradleLoader.Drawing` 画，状态变了要重画时调 `CuiCustomControl.Invalidate(this)`。编辑器预览里只显示一个占位方块。
自己画的内容不会被滚动区裁掉一半：放在可滚动的窗口或面板里时，占位块没有整块落在可视范围内就整块隐藏，滚回来再显示。

## 删掉了 Foo.cui.cs

下次保存 `Foo.cui` 时重建一个骨架，补上当时用到的方法桩；原来写的代码不会回来。
