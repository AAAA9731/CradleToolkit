# 在 .cui 里写本地化文本（`&&` 前缀）

可视化编辑器里填的文字默认是写死的原文：填"确定"，游戏里就显示"确定"，跟玩家用什么语言无关。

想让某个字段跟着语言走，在最前面写 `&&`，后面写本地化键：

```
Text = &&mymod_btn_ok
```

生成的代码是 `global::CradleLoader.CLAPI.Localization.Text("&&mymod_btn_ok")`：先查游戏原版的文本表，再查 `.clang` 注册的文案。和原版控件里 `&&key` 的写法是同一个约定。

键只用字母、数字和下划线，并带上自己的模组名前缀（如 `mymod_btn_ok`）。原版在文字里解析 `&&key` 时只认这三种字符，带点号的键会被截断；前缀避免和别的模组、和原版撞键（原版有的键以原版为准）。

## 哪些字段支持

| 控件 | 支持 `&&` 的字段 |
|---|---|
| Text | `Text` |
| Button | `Text`（按钮上显示的标题） |
| ButtonMulti | `Titles`（`;` 分隔，逐项判断，可以键和原文混着写） |
| Checks / Radio | `Descs`（逐项） |
| Slider | `Text`（滑条标题） |
| ColorCell | `Text`（标题） |
| Input | `Label` |
| SearchBar | `Hint`（输入框空着时的提示） |

不支持的字段：

| 字段 | 原因 |
|---|---|
| 所有控件的 `Name` | 标识符，回调方法靠它匹配 |
| Checks / Radio 的 `Keys` | 回调里拿到的返回值，是数据不是文案 |
| Slider 的 `DescKeys` | 同上 |
| Input 的 `Text`（初始值） | 输入框里预填的数据，不是标签 |
| `Skin` / `ImageSource` | 资源名 |
| Custom 的 `BackendType` | 编译期类型全名 |

简单记：玩家会读到的那行字支持，代码要认的名字不支持。

## 判定规则

只看开头是不是 `&&`，其余一律按原文生成：

| 你填的 | 生成结果 |
|---|---|
| `&&mymod_hello` | 查 `mymod_hello` 的文案 |
| `&nbsp;正文` | 原文 `&nbsp;正文` |
| `正文&nbsp;更多` | 原文 `正文&nbsp;更多` |
| `&&` | 原文 `&&`（键为空） |

单个 `&` 就是字面的 `&`，开了 `Html` 的 Text 控件里可以直接写 `&nbsp;` 这类实体。

上表说的是在编辑器属性面板里填什么。`.cui` 是 XML，存盘时 `&` 会写成 `&amp;`（`Text="&amp;&amp;mymod_hello"`），编辑器会处理；只有直接用文本编辑器改 `.cui` 时才要自己写 `&amp;`。

## 键查不到时

游戏里显示键本身（不带 `&&`），编辑器画布上原样显示 `&&键名`，两处都能一眼看出键没查到。

`.clang` 生成的属性（`Lang.mymod_hello` 这类）调 `ClangRuntime.Get`，和 `CLAPI.Localization.Get` 一样先查原版文本表、再查文案表，两边都没有返回 `null`。

模组自己写代码时，不经过 `.clang` 也能登记和取文案，用 `CLAPI.Localization`：

- `Register(key, neutral, values)`：登记一条。`neutral` 是所有语言都没有覆盖时显示的文字（建议填英文），`values` 是语言代码到文字的映射（可以为 null）。同一个 key 只认第一次登记，后来的记一行警告后丢弃。
- `Get(key)`、`TryGet(key, out text)`、`Contains(key)`：按游戏当前语言取文字或判断有没有这个 key。查表顺序和 `Text` 一样，**原版优先**：原版文本表有这个 key 就用原版的文字，没有再查文案表。两边都没有时 `Get` 返回 `null`，`TryGet` 返回 `false`。

key 写裸 key 或 `&&key` 都行，规则同上。模组的 key 和原版重名时显示原版的文字；这个警告是在第一次查到该 key 时记的（每个 key 一次），登记时不报。

## 编辑器预览

画布会扫当前项目里的 `.clang` 文件，查到就画出文案，查不到就画 `&&键名`。改完 `.clang` 保存，画布自动刷新，不用重开编辑器。

- 预览显示的是 `.clang` 里的中性值，不按游戏语言选。
- 预览不查原版文本表：原版自己的键在画布上也显示成 `&&键名`。
- Checks / Radio 的预览格子画的是 `Keys`，不是会本地化的 `Descs`，这两个控件在画布上看不出本地化效果。

## 换语言之后什么时候生效

切完就生效，不用重开游戏。

文本只在窗口构建（`BuildUI`）时求值一次：`CUIRuntime` 第一次 `Show` 时构建，之后的 Show/Hide 只是激活、停用同一个窗口。
游戏语言切换（`CLAPI.Game.Callbacks.LocaleChanged`）时，CradleLoader 重建已经构建过的 CUI：正在显示的原地重建（不重开、不重播出现动画，键盘选中留在同一位置的按钮上）；隐藏的先拆掉，下次显示时重建。

重建会重新走一遍 `BuildUI`：绑在视图模型上的值从视图模型重新读，没绑定的运行时状态（输入框里的字、勾选状态等）回到初始值。
