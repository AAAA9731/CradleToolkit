# 数据绑定（MVVM）

`.cui` 可以把控件接到一个视图模型（ViewModel）上：视图模型的属性变了，控件跟着变；勾选、滑条、输入框、单选由玩家改动时写回视图模型。按钮可以绑命令，列表按集合逐项生成。

## 视图模型

新建 `.cui`（添加 → 新建项 → CradleLoader → CUI Interface）时会一起建好视图模型：`Foo.cui` 旁边多一个 `FooViewModel.cs`（挂在 `Foo.cui` 下面），Window 的 `ViewModel` 已经指向它，直接就能绑。
已有的 `.cui` 在 Window 的属性里点 ViewModel 旁边的按钮，没有就建一个、有就打开。`ViewModel` 填的是类的全名，例如 `MyMod.SettingsViewModel`。生成的类里会多一个同名属性：

```csharp
public SettingsViewModel ViewModel { get; set; }   // 默认 new SettingsViewModel()
```

- 视图模型类要有公开的无参构造函数；想自己创建就在 `.cui.cs` 的构造函数里给 `ViewModel` 赋值。
- 运行中换成另一个对象时，已经建好的界面按新对象重建。
- 视图模型实现 `INotifyPropertyChanged` 才会跟着变；继承 `CradleLoader.UI.CuiViewModel` 最省事，属性写成 `set => Set(ref field, value)`。通知要在主线程发。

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

## 绑定

选中元素，在属性面板的 Bindings 页填属性路径；XML 里写成 `属性="{Binding 路径}"`。每一项右边两个按钮：放大镜列出视图模型现有的属性；加号在视图模型里加一个属性并绑上（已经有同名的就直接绑），类型按这一项定（文字是 `string`、勾选和显隐是 `bool`、滑条是 `float`、单选是 `int`、命令是带处理方法的 `CuiCommand`、列表是 `ObservableCollection`）。

```xml
<Text Text="{Binding Title}" Visible="{Binding ShowTitle}" />
<Button Text="{Binding SaveLabel}" Command="{Binding Save}" />
<Slider Value="{Binding Volume}" />
```

| 元素 | 可以绑的项 |
| --- | --- |
| Text | `Text`、`Visible` |
| Button | `Text`（标题）、`Checked`（双向）、`Enabled`、`Command`、`CommandParameter`、`Description`（悬停时窗口右边显示的说明）、`DescriptionColor`（说明的文字颜色）、`Visible` |
| Slider | `Value`（双向）、`Text`（标题）、`Enabled`、`Visible` |
| Input | `Text`（双向，玩家停手 `ChangedDelayMaxT` 帧后写回）、`Enabled`、`Visible` |
| Radio | `Selected`（选中第几项，从 0 数，双向） |
| SearchBar | `Text`（查询串，双向，停手 8 帧后写回）、`Status`（右边的说明文字）、`Visible`（整行显隐） |
| Image、Custom | `Visible` |
| CanvasBegin、PanelBegin | `Visible`（整个画布、面板） |

- 路径可以带点：`Settings.Volume` 监听的是 `Settings` 这个对象的 `Volume`。
- `Mode=OneWay` 只从数据到控件，不写回：`{Binding Volume, Mode=OneWay}`。
- 滑条写回时视图模型改了值（比如在 setter 里钳到范围内），滑条显示改过的值。
- 属性类型不用和控件一致：数字、布尔、字符串、枚举之间按需转换（数字用不变区域格式），转换不了时属性保持原值。
- `Enabled` 为 false 时按钮锁住（变灰、点了没反应）。
- `Visible` 为 false 的块不占位置，方向键也走不到藏起来的按钮：画布、面板里的按钮一起藏，滑条连数值框一起藏。
- `Command` 绑 `System.Windows.Input.ICommand`（`CuiCommand` 就是）：点击执行，`CanExecute` 为 false 时按钮锁住；条件变了调用 `RaiseCanExecuteChanged()`，锁定状态跟着刷新。`CommandParameter` 绑到视图模型属性（比如 `{Binding SelectedItem}`）时，这个属性变了也会重新查 `CanExecute`。视图模型把这个属性换成另一个命令对象（发了属性变化通知）时，按钮改用新的。同一个按钮不要同时绑 `Enabled` 和 `Command`（锁定状态由命令的 `CanExecute` 决定）。

## 列表

工具箱里的 List 放下的是一对标记 `ListBegin` / `ListEnd`。给 `ListBegin` 绑 `Items`，夹在两者之间的元素按集合逐项各建一遍：

```xml
<ListBegin Items="{Binding Mods}" />
<Button Skin="row" Text="{Binding Label}" Command="{Binding Toggle, Source=ViewModel}" CommandParameter="{Binding .}" />
<LineBreak />
<ListEnd />
```

- 列表里的绑定默认从这一行的数据项取；要用视图模型上的属性写 `Source=ViewModel`；`{Binding .}` 是数据项本身，常用作命令参数（配 `CuiCommand<T>`）。
- 集合用 `ObservableCollection<T>`（或别的 `INotifyCollectionChanged`）时，增删后下一帧整个界面按新数据重建；同一帧里多次变化只重建一次。行里的属性变化（比如某一项的 `Label`）原地更新，不重建。
- 集合要是有类型的（`IEnumerable<T>`），行里的绑定才能写 `item.属性`。
- 列表可以嵌套；列表里的元素不生成下面说的控件属性。

## 有名字的控件

不在列表里、名字是合法 C# 标识符（可以是中文）的元素，生成成类上的属性，`.cui.cs` 里直接用（建好之后才有值，`OnBuildCompleted` 里就能用）：

| 元素 | 属性类型 |
| --- | --- |
| Text | `XX.FillBlock` |
| Button | `XX.aBtn` |
| Slider | `nel.aBtnMeterNel` |
| Input | `XX.LabeledInputField` |
| Radio | `XX.BtnContainerRadio<XX.aBtn>` |
| Checks、ButtonMulti | `XX.BtnContainer<XX.aBtn>` |
| NumCounter | `XX.BtnContainerNumCounter<XX.aBtnNumCounter>` |
| Image、Custom | `XX.FillImageBlock` |
| SearchBar | `CradleLoader.UI.CuiSearchBar`（`Field` 是输入框，`Status` 是右边的文字） |
| CanvasBegin、PanelBegin | `XX.Designer` |

和 `Name`、`ViewModel`、`GetUIWindow`、`BuildUI`、类名同名，或以两个下划线开头的元素不生成属性。列表外的元素不能重名，否则生成时报错。

## 窗口

- 第一次 `Show`（构建窗口）要在游戏资源加载完之后：模组的 `OnDataLoaded` 还太早，放进 `CLAPI.Game.Assets.WhenReady(...)`，太早调用会抛 `InvalidOperationException`。
- Window 的 `Scroll`：内容比窗口高时可以滚动。
- Window 的 Frame（`FrameType`）：窗口边框的样式（原版 `UiBox` 的边框类型）。Take focus when clicked（`Focusable`）：点窗口时它拿到键盘焦点，和别的窗口一起显示时用。
- `CUIRuntime.Rebuild()`：按视图模型现在的状态重建内容；显示中的原地刷新（不重开、不重播出现动画），隐藏中的下次显示时再建。
- Window 的 `Internal="true"`：生成的类是 `internal`，只在本程序集内使用。
- Window 的 `AutoRegister`：默认按名字 `模组 Id/文件名` 注册，第一次按名字取时才创建（见 [CuiCodeBehind.md](CuiCodeBehind.md)）。`AutoRegister="false"` 时不注册，由代码自己 `new` 出来，交给 `CUIRuntime` 显示。

原版风格的控件（行、页签、勾选框、搜索栏、说明浮窗、确认框）见 [CuiControls.md](CuiControls.md)。
