# 原版风格控件

工具箱的 Game-style controls 一组放的是原版页面里常见的控件，外观和原版一样（运行时用的就是原版的皮肤和窗口）。

## 按钮皮肤

Button 的 `Skin` 决定长什么样，属性面板里 Skin 旁边的放大镜可以挑。常用的：

| Skin | 样子 |
| --- | --- |
| `normal`（默认）、`normal_dark` | 胶囊形按钮 |
| `row`、`row_center`、`row_dark`、`row_dark_center` | 列表里的一行，文字靠左或居中 |
| `row_tab` | 页签 |
| `row_toggle` | 一行，右边带开关 |
| `checkbox`、`checkbox_small`、`checkbox_dark` | 勾选框 |
| `radio` | 单选圆点 |
| `mini`、`mini_dark`、`mini_sort` | 小按钮 |
| `url`、`mini_link` | 链接 |
| `popper` | 弹出选择框 |
| `transparent` | 只有文字 |
| `kadomaru_icon`、`keycon_label` | 圆角图标、按键标签 |

勾选框、开关、页签的选中状态用 `Checked` 绑定（双向）；页签一般一个按钮一个，各绑一个"是不是当前页"的属性，点击用 `Command` 切换。
勾选框和开关行没绑 `Checked` 时点一下自己切换；锁住（`Enabled` 为 false）时点了不切换，命令也不执行。
Button 的 `FullWidth` 占满这一行剩下的宽度，`Width` 不起作用，列表行常用（后面接 `LineBreak`）。

## 文字样式

Text 多了三项：`Radius`（背景圆角）、`MarginX`（文字离左右边的距离，原版默认 5）、`FullWidth`（占满这一行剩下的宽度，Width 不起作用）。
工具箱里的 Section header 和 Note 就是用这几项配好的分区标题和说明文字，和模组管理页的一样。

## 搜索栏

SearchBar 是一整行：左边"搜索"，中间输入框，右边一段说明。`Text` 绑查询串（双向，玩家停手 8 帧后写回），`Status` 绑右边的文字（比如"找到 3 个"），没绑时右边显示 `Hint`。
筛选在视图模型里做：查询串变了就改列表项的显隐或重新填集合。整行可以绑 `Visible` 藏起来。

## 说明浮窗

按钮绑了 `Description`，鼠标移到它上面（或用方向键选中）时，窗口右边、和这一行对齐的地方显示这段说明，和原版设置页一样移开后仍显示最后一项。
说明为空时收起；显示中的说明变了会就地更新；界面重建时收起。
`DescriptionColor` 绑说明文字的颜色：`RRGGBBAA` 字符串（如 `A82A20FF`，可以带 `#`，只写 6 位时不透明），或 `Color32`；为 null 或空串时用默认色。显示中的颜色变了同样就地更新。

## 确认框

代码里调用：

```csharp
CuiDialog.Confirm("确定要删除吗？", () => Delete(), () => { /* 取消 */ });
```

屏幕中央弹出一段说明和"确定""取消"两个按钮（文字可以传第四、五个参数换掉），点哪个都先关掉确认框再回调；返回值的 `Close()` 可以提前关掉。
确认框拿走输入焦点并选中"确定"，关掉时播收起动画，焦点和选中的按钮还给打开前的窗口。
确认框画在所有 CUI 窗口前面，但不拦下面窗口的点击，需要时先把下面的窗口收起来或锁住。和 `Show` 一样要在游戏资源加载完之后调用。

画布和流式面板（按坐标摆放、锚点、方向键导航）见 [CuiCanvas.md](CuiCanvas.md)。
