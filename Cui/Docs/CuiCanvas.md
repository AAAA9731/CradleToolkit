# 画布和流式面板

画布（`CanvasBegin`）里的控件按坐标摆放，流式面板（`PanelBegin`）里的控件照常一行一行排。两者都是成对的标记，可以互相嵌套：画布里放面板，面板里放列表区，面板里也能再放画布。

工具箱里的 "Canvas (place by position)" 和 "Panel (rows, inside a canvas)" 就是它们。编辑器里放下开头时会自动补上结尾；选中开头再加控件，控件就放进里面。

## 整个窗口按位置布局

预览上方的 "Layout" 切换：Flow（流式，原版从左往右、一行一行排）或 Position（按位置，整个窗口内容区就是一块画布）。.cui 里写成 Window 的 `Layout="Canvas"`，生成代码在放控件前调 `CuiCanvas.BeginWindow(designer)`、放完调 `CuiCanvas.EndWindow(designer)`。

按位置布局时，直接放在窗口里的控件和画布里的一样用 `X`、`Y`、`Anchor`（原点是窗口内容区左上角，可滚动的窗口锚点按可见区域算），规则也一样：不能直接放换行、行样式、列表区，列表区放进面板。

切换时现有内容按看到的样子转换，可以撤销：
- Flow → Position：每个控件按现在排出来的位置填上 X、Y；换行和行样式删掉；直接放在窗口里的列表区套进一块流式面板，面板大小取列表区现在占的范围（按示例项数）。
- Position → Flow：控件按从上到下、从左到右排好，上下错开的地方插换行；X、Y、锚点和手动导航清掉。画布、面板里面的内容不动。

## 写法

```xml
<Window Width="520" Height="480" ViewModel="MyMod.SettingsVm">
  <CanvasBegin Name="Board" Width="480" Height="300" Scroll="true" Visible="{Binding ShowAdvanced}" />
  <Button Name="Ok" X="10" Y="10" Width="100" Height="28" Text="OK" />
  <Button Name="Cancel" X="10" Y="10" Anchor="TopRight" Width="100" Height="28" Text="Cancel" NaviLeft="Ok" />
  <PanelBegin Name="Rows" X="10" Y="50" Width="200" Height="100" Scroll="true" />
  <ListBegin Items="{Binding Mods}" />
  <Button Width="180" Height="24" FullWidth="true" Text="{Binding Label}" />
  <LineBreak />
  <ListEnd />
  <PanelEnd />
  <CanvasEnd />
</Window>
```

画布和面板的开头都有 `Name`、`Width`、`Height`，可以加 `Scroll`、`Visible`（绑定）。

## 规则

- 成对的标记：`CanvasBegin` 到 `CanvasEnd`，`PanelBegin` 到 `PanelEnd`，列表区 `ListBegin` 到 `ListEnd`。
- `X`、`Y`、`Anchor` 只在直接放在画布里的控件上起作用；在面板、列表区里或画布外面，它们被忽略。`Navi*` 写在这些地方，生成代码时报错。
- 画布里不能直接放换行（`LineBreak`）、行样式（`LineStyle`、`DefaultLineStyle`）和列表区（`ListBegin`），要放进面板里。生成器遇到会报错；编辑器的工具箱不让往画布里加换行和行样式，加列表区时自动套一块面板。
- 画布本身在流式窗口里占一块位置，前后照常换行；面板也可以直接放在流式窗口里，就是一块固定大小的子面板。
- `FullWidth`：画布里的 `Text`、`Button` 占从 `X` 到画布右边的宽度，`Width` 不起作用。在流式里是占满这一行剩下的宽度。
- `Scroll`：内容超出高度时可以滚动，滚动范围取流式部分和定位控件最右下角的较大值。可滚动时右边让出 16 像素的滚动条。
- `Visible` 绑在画布或面板上时整块一起显示、隐藏。显隐切换后里面的控件回到原来的位置。

## 坐标和锚点

- 坐标单位是像素，原点在画布内容区左上角，y 向下。
- `Anchor` 取 `TopLeft`、`Top`、`TopRight`、`Left`、`Center`、`Right`、`BottomLeft`、`Bottom`、`BottomRight`，默认 `TopLeft`。
- `X`、`Y` 是离锚点的距离：水平方向，左、中锚点往右为正，右锚点往左为正；竖直方向，上、中锚点往下为正，下锚点往上为正。
- 控件占的区域是 `Width` × `Height`（`FullWidth` 的除外）。用 `Center` 锚点时，控件中心离画布中心的距离就是 `X`、`Y`。

## 叠放

- 后声明的在前面。画布结束时，后放的控件挪到和它重叠的先放控件（连同嵌套面板里的内容）前面。
- 编辑器里的 "Bring to front"、"Send to back" 就是调这个顺序。

## 由几块组成的控件

带数值框的滑条、搜索栏这类控件由几块组成。登记的位置给第一块，紧接着的块往右接，上边对齐，间隔 14 像素（和窗口里块之间的间隔一样，所以在画布里和在流式里长得一样）。

## 导航

方向键导航有两种来源：没写的方向自动找，写了的方向按手动连线走。

### 自动导航

- 某个方向没有手动指定时，按位置自动找：只看在这个方向上、整体更靠那一边的控件；和自己侧向有重叠的优先；其余取"13 × 正对距离² + 侧向中心偏差²"最小的。
- 参与导航的控件：`Button`、`Slider`、`Input`、`Radio`（Radio group）、`Checks`（Checkbox group）、`ButtonMulti`（Multi-button）、`SearchBar`（连它的输入框）。`NumCounter`、`ColorCell`、`Custom` 不参与。
- 直接放在画布里的子画布、面板，取它里面直接放的按钮、滑条、输入框、颜色格和搜索栏（列表行也算；组里的、更里层面板里的不算）。一个都没有时它不参与导航，在它上面写 `Navi*` 生成时报错。
- 某个方向上找不到目标就不写，留给原版去连画布外面的控件。
- 一组按钮（单选组、多选组、按钮组）当一个整体：组内的导航交给原版，连接接在组靠这个方向那一边的按钮上。

### 手动导航

- 在控件上写 `NaviUp`、`NaviDown`、`NaviLeft`、`NaviRight`，值是同一块画布里另一个控件的名字；`None` 表示这个方向不导航。
- 手动连线一律双向：A 写 `NaviRight="B"`，就是 A 按右到 B，同时 B 按左回到 A，B 上不用再写。
- 手动的顶替自动的。同一个方向只能有一个手动目标。用编辑器连线时会自动保证这一点：新连线占用的两头原来的手动连线和"不导航"都去掉，被顶掉的连线另一头退回自动。手写 XML 让两条连线抢同一个方向时，按控件在文件里的先后，后面的生效，被顶掉的那一端可能还指着原来的控件，所以手写时尽量别这么写。
- 目标必须是同一块画布里能导航的控件；指向别处或指向自己都会报错。列表区里的行不能手动连，保持自动。
- 目标被隐藏时，原版沿同一方向找下一个看得见的按钮，所以中间藏掉一个也能走过去。
- 编辑：用导航视图拖线（见下面"导航视图"），或者在属性面板的 Navigation 段里给四个方向各选一项（Automatic、Stop here (None)、同一块画布里有名字的控件），规则和拖线一样。也可以在源代码页里直接写。
- 改控件名字时，导航里按旧名字指着它的跟着改；删掉控件时，指着它的手动导航一起去掉。连到没名字的控件时先给它起个名字（连线按名字记）。

### 导航视图

预览上方勾上 Navigation，预览换成导航视图：窗口照常画在底下，每块画布里能导航的控件上盖一个框，四条边的中点各有一个连接点。

- 连接点的颜色是这个方向按键以后的结果：橙色是手动连的，蓝色是自动找的，红色带叉是不导航，空心是这块画布里这个方向上没有控件（交给原版去连画布外面的）。鼠标停在连接点上显示到哪。
- 线：橙色实线是手动连的，蓝色虚线是自动找的；双向的两头都有箭头。右上角的 Show automatic 可以只看手动的。
- 连线：从一个连接点按住拖到另一个控件上（它的连接点或者它本身都行）。A 的右边拖到 B，就是 A 按右到 B、B 按左回到 A，回来的方向总是相反的那个。只能连同一块画布里的控件，连别处的会在上面提示。
- 去掉手动连线：按住 Alt 点线，或者右键线选 Remove link，或者点一下线选中再按 Delete。自动的线去不掉，不想要就在连接点上设不导航或者连到别处。
- 右键连接点：Stop here (None) 设这个方向不导航，Automatic 退回自动（也会去掉这一头的手动连线）。按住 Alt 点连接点也是退回自动。
- 点框选中控件，属性面板跟着显示它。右键或中键拖动平移，滚轮缩放，Home 回到原来的位置和大小；控件的位置在这里不能拖，要回到布局预览改。
- 写错的手动导航（指向不存在的控件、别的画布里的、自己）在上面用红字列出来，生成代码时会报错。

## 编辑器操作

- 拖动：画布里的控件按住拖，越过 3 像素才算开始拖动。
- 成组：页签（`row_tab`）、勾选框（`checkbox*`）、单选点（`radio`）这几种按钮，同一块画布里同一种的横着或竖着挨着（另一个方向上对齐、重叠一半以上，间隔 0 到 20 像素）就连成一组，比如流式转过来的一排页签、一列勾选框。拖动、方向键微调、置顶置底时整组一起动，吸附按整组的外框算；选中时整组外面画一个虚线框。按住 Ctrl 拖动或按方向键只动选中的这一个，拖开超过 20 像素就不在组里了。叠在一起的不算挨着（新加的控件都在左上角，要能单独拖开）。单选组、多选组、按钮组本来就是一个元素，整个一起动。成组只是编辑器里的操作，生成的代码里每个控件照样各有各的位置。
- 窗口外面：放到窗口外面（或流式内容比窗口高）的控件照样能点中、拖回来；预览四周的留白跟着加大，滚动条能滚到它们。
- 改尺寸：选中的控件出现把手。能改尺寸的是 `Button`、`Text`、`Image`、`Input`、`Custom`、`ColorCell`、画布和面板；单选组、多选组、按钮组、滑条、数字转轮的大小由内容算出来，搜索栏占满一行，都只能挪动。占满宽度的文字和按钮不能横向拉。
- 画布和面板在流式里时只能拉右边和下边。
- 网格：移动时按锚点偏移、改尺寸时按边，吸到 8 像素网格上。被参考线吸住的方向不再按网格吸。拖动时画出网格。
- 参考线：离同一块画布里其它控件的左、中、右（上、中、下），或画布自己的边和中线 5 像素以内时吸过去，画一条品红色的线。
- 按住 Alt 拖动：不吸附，网格和参考线都不管。
- 方向键：预览拿着焦点（点一下预览）时，选中的画布控件挪 1 像素；按住 Shift 挪 8 像素。方向键微调不吸附。
- 属性面板的 "Canvas position" 段：X、Y、Anchor，只在选中画布里的控件时显示。改锚点时控件位置不动，X、Y 按新锚点重新算。
- "Bring to front"、"Send to back"：把控件挪到所在画布里的最前或最底。画布、面板连同里面的内容一起挪，里面的顺序不变。
- 删除：画布、面板连同里面的内容一起删；列表区只删开头和结尾，里面的控件留下。
- 新加进画布的控件离画布左上角 8 像素。
- 选中画布或面板时，属性面板的 "Canvas / Panel" 段里有 Scroll。

## 运行时 API

手写代码时用下面这些（生成的代码也是调它们）：

```csharp
// 开一块画布：之后放进 designer 的控件都进这块画布，直到 End。
CuiCanvas.Begin(designer, "Board", 480, 300, scroll: true);
CuiCanvas.At(designer, 10, 10);                       // 下一个控件的位置，左上角锚点
// 照常用原版的方法放控件
CuiCanvas.At(designer, 10, 10, CuiAnchor.TopRight);   // 再下一个控件，右上角锚点
// 照常放控件
CuiCanvas.End(designer);

// 导航连接要在控件都放好之后做（画布 End 之后）
CuiNavigation.Link(okButton, CuiDirection.Right, cancelButton);   // 双向
CuiNavigation.Set(okButton, CuiDirection.Down, rowsPanel);        // 单向
CuiNavigation.Block(okButton, CuiDirection.Up);                   // 这个方向不导航
```

- `CuiCanvas.Begin`、`BeginPanel(designer, name, width, height, scroll)`：开画布或面板，返回它自己的子面板（`Designer`）。`scroll` 默认 `false`。
- `CuiCanvas.At(designer, x, y, anchor)`：登记下一个放进来的控件的位置，`anchor` 默认 `TopLeft`，必须在 Begin 和 End 之间调用。
- `CuiCanvas.End(designer)`：结束最里层还开着的画布或面板，大小保持 Begin 时的，不按内容缩放。没有开着的就抛 `InvalidOperationException`。
- `CuiCanvas.BeginWindow(designer)`、`EndWindow(designer)`：整个窗口按位置布局，在 BuildUI 开头和结尾各调一次（重建时会重新登记）。
- `CuiNavigation.Link(from, direction, to)`：双向连接，标成优先，原版重算导航时不覆盖。`Set`：只连一个方向。`Block`：这个方向不导航（原版的做法是连到自己）。
- `CuiNavTarget`：导航的一端。可以直接传按钮（`aBtn`，滑条、输入框也是按钮）、一组按钮（`BtnContainer<aBtn>`，单选、多选、按钮组），或面板（`Designer`，取里面直接放的按钮）。
- `CuiDirection`：`Left`、`Up`、`Right`、`Down`。
