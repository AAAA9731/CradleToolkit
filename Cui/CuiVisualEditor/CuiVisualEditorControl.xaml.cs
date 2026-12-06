using CradleToolkit.Cui.Wire;
using CradleToolkit.Editors;
using EnvDTE;
using Microsoft.VisualStudio.Shell;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    public partial class CuiVisualEditorControl : UserControl
    {
        public CuiVisualEditorViewModel ViewModel { get; }
        private bool _propertyChangePending;

        public CuiVisualEditorControl()
        {
            InitializeComponent();
            ViewModel = new CuiVisualEditorViewModel();
            DataContext = ViewModel;
            // 预览能拿到焦点就给预览（选中元素的键盘操作要预览有焦点），拿不到才给控件自己。
            Loaded += (s, e) => { if (!PreviewRenderer.Focus()) Focus(); };

            // 换了选中的元素或行之后，下一次编辑另起一步撤销，不并进换选之前那一步。
            ViewModel.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(CuiVisualEditorViewModel.SelectedElement)
                    || e.PropertyName == nameof(CuiVisualEditorViewModel.SelectedLine))
                    _propertyChangePending = false;
            };
        }

        private void ToolboxItem_Click(object sender, RoutedEventArgs e)
        {
            // 点工具箱按钮后焦点在按钮上，Del 等键到不了预览；加上元素后把焦点还给预览。
            if (sender is Button btn && btn.Tag is ToolboxItem item)
            {
                if (ViewModel.AddElement(item.Type, item.Preset) is string refused)
                    MessageBox.Show(refused, "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Information);
                else
                    PreviewRenderer.Focus();
            }
        }

        // 皮肤选择：列出原版有的皮肤键（见 CuiSkinCatalog），点一个填进 Skin。
        private void PickSkin_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || ViewModel.SelectedElement is not CuiElement element)
                return;

            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            foreach (CuiSkin skin in CuiSkinCatalog.Buttons)
            {
                var item = new MenuItem { Header = skin.DisplayName + "   (" + skin.Key + ")", IsChecked = element.Skin == skin.Key };
                item.Click += (_, _) =>
                {
                    OnPropertyChanged();
                    element.Skin = skin.Key;
                };
                menu.Items.Add(item);
            }
            CradleTheme.Apply(menu);
            menu.IsOpen = true;
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            ViewModel.DeleteSelection();
        }

        // Edit 菜单的命令。做完都把焦点还给预览，接着按键能用。
        private void CutMenu_Click(object sender, RoutedEventArgs e)
        {
            if (CopySelectionToClipboard())
                ViewModel.DeleteSelection();
            PreviewRenderer.Focus();
        }
        private void CopyMenu_Click(object sender, RoutedEventArgs e) { CopySelectionToClipboard(); PreviewRenderer.Focus(); }
        private void PasteMenu_Click(object sender, RoutedEventArgs e) { PasteFromClipboard(); PreviewRenderer.Focus(); }
        private void DuplicateMenu_Click(object sender, RoutedEventArgs e) { ViewModel.DuplicateSelection(); PreviewRenderer.Focus(); }
        private void DeleteMenu_Click(object sender, RoutedEventArgs e) { ViewModel.DeleteSelection(); PreviewRenderer.Focus(); }
        private void SelectAllMenu_Click(object sender, RoutedEventArgs e) { ViewModel.SelectAll(); PreviewRenderer.Focus(); }

        /// <summary>
        /// 回调页的"创建"按钮，Tag 是回调种类（OnClick、OnChanged、OnChangedDelay、OnColorChanged、OnBuildCompleted）。
        /// 没填方法名时起一个（重名时加后缀，见 <see cref="CuiVisualEditorViewModel.EnsureUniqueCallbackName"/>），
        /// 马上把方法桩写进 .cui.cs（不等保存 .cui），打开文件跳到那一行。填了方法名时只补桩、跳转。
        /// </summary>
        private void CreateHandler_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (sender is not Button btn || btn.Tag is not string hookKind)
                return;

            CuiElement element = ViewModel.SelectedElement;
            if (element == null)
                return;

            if (string.IsNullOrEmpty(ViewModel.FilePath))
            {
                MessageBox.Show("Save the .cui file before creating callback methods.", "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            CradleCuiGenerator.HandlerRequirement signature = CradleCuiGenerator.GetHandlerSignature(element.ElementType, hookKind);
            CuiCallbackHook hook = FindHook(element, hookKind);
            if (signature == null || hook == null)
                return;

            string methodName = hook.MethodName;
            if (string.IsNullOrEmpty(methodName))
            {
                methodName = ViewModel.EnsureUniqueCallbackName(GenerateDefaultHandlerName(element, hookKind));
                hook.MethodName = methodName;
                OnPropertyChanged();
            }

            // 名字不是合法的 C# 方法名就不写桩：写进 .cui.cs 会编译不过，生成器也会报错。自动起的名字已经净化过，只会是手填的名字走到这里。
            if (!CSharpLiteral.IsIdentifier(methodName))
            {
                MessageBox.Show($"\"{methodName}\" isn't a valid C# method name. Change the callback name in the property panel, then create the method again.", "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            signature.MethodName = methodName;

            try
            {
                var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
                ProjectItem cuiItem = dte?.Solution?.FindProjectItem(ViewModel.FilePath);
                string defaultNamespace = cuiItem != null ? CuiCodeBehindSync.NamespaceFor(cuiItem) : "";

                string codeBehindPath = CuiCodeBehindSync.EnsureCodeBehindFile(ViewModel.FilePath, defaultNamespace, cuiItem);
                int line = CuiCodeBehindSync.EnsureHandlerStub(codeBehindPath, CradleCuiGenerator.ComputeClassName(ViewModel.FilePath), signature);

                if (dte != null)
                {
                    dte.ItemOperations.OpenFile(codeBehindPath);
                    if (dte.ActiveDocument?.Selection is TextSelection selection)
                        selection.GotoLine(line, true);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to create the callback method: {ex.Message}", "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>按回调种类（<see cref="CuiCallbackHook.HookKind"/>）找元素上的回调；这种元素没有这个回调时返回 null。</summary>
        private static CuiCallbackHook FindHook(CuiElement e, string hookKind)
        {
            foreach (CuiCallbackHook hook in e.CallbackHooks)
            {
                if (hook.HookKind == hookKind)
                    return hook;
            }
            return null;
        }

        private static string GenerateDefaultHandlerName(CuiElement e, string hookKind)
        {
            // 元素名可能带空格、连字符（"Save as"、"btn-ok"），先净化成标识符，不然拼出的方法名不合法。
            string name = CSharpLiteral.SanitizeIdentifierPart(string.IsNullOrEmpty(e.Name) ? e.ElementType.ToString() : e.Name);
            return hookKind switch
            {
                "OnClick" => $"On{name}Click",
                "OnChanged" => $"On{name}Changed",
                "OnChangedDelay" => $"On{name}ChangedDelay",
                "OnColorChanged" => $"On{name}ColorChanged",
                "OnBuildCompleted" => $"On{name}BuildCompleted",
                _ => $"On{name}",
            };
        }

        // 视图模型

        private void OpenViewModel_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                EnsureViewModelClass(open: true);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to create the view model: {ex.Message}", "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 保证 Window 设了视图模型、而且类存在：没设就用 FooViewModel（和 .cui.cs 同一个命名空间）并写进 Window；
        /// 类找不到就在 .cui 旁边建一个，加进项目并挂到 .cui 下面。返回类型全名；.cui 还没保存过时返回 null。
        /// </summary>
        private string EnsureViewModelClass(bool open)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrEmpty(ViewModel.FilePath))
            {
                MessageBox.Show("Save the .cui file first.", "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }

            var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            ProjectItem cuiItem = dte?.Solution?.FindProjectItem(ViewModel.FilePath);
            string ns = CuiViewModelSync.NamespaceOf(ViewModel.FilePath + ".cs")
                ?? (cuiItem != null ? CuiCodeBehindSync.NamespaceFor(cuiItem) : "");

            string type = ViewModel.RootElement.ViewModel?.Trim();
            if (string.IsNullOrEmpty(type))
            {
                string shortName = CuiViewModelSync.DefaultClassName(ViewModel.FilePath);
                type = string.IsNullOrEmpty(ns) ? shortName : ns + "." + shortName;
                OnPropertyChanged();
                ViewModel.RootElement.ViewModel = type;
                ViewModel.UpdateXmlSource();
            }

            string path = CuiViewModelSync.EnsureSource(ViewModel.FilePath, type, ns, out bool created);
            if (created)
                CuiViewModelSync.AddToProject(cuiItem, path);
            if (open)
                dte?.ItemOperations.OpenFile(path);
            return type;
        }

        private void PickBindingProperty_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button || button.DataContext is not CuiBindingSlot slot)
                return;

            ViewModel.RefreshViewModelProperties();
            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            if (ViewModel.IsInsideList(ViewModel.SelectedElement) && slot.Target != "Items")
                menu.Items.Add(new MenuItem { Header = "Inside a list these are view model properties: add \", Source=ViewModel\" to use one", IsEnabled = false });
            if (ViewModel.ViewModelProperties.Count == 0)
                menu.Items.Add(new MenuItem { Header = "(no properties found in the view model)", IsEnabled = false });
            foreach ((string name, string type) in ViewModel.ViewModelProperties)
            {
                var item = new MenuItem { Header = name + "   : " + type };
                item.Click += (_, _) =>
                {
                    // 选一个属性是一步完整的修改：单独记一步撤销，不和前后在框里打字的修改合并。
                    _propertyChangePending = false;
                    slot.Expression = name;
                    OnPropertyChanged();
                    _propertyChangePending = false;
                };
                menu.Items.Add(item);
            }
            CradleTheme.Apply(menu);
            menu.IsOpen = true;
        }

        private void CreateBindingProperty_Click(object sender, RoutedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (sender is not Button button || button.DataContext is not CuiBindingSlot slot)
                return;

            CuiElement element = ViewModel.SelectedElement;
            if (element == null)
                return;

            if (slot.Target == "CommandParameter")
            {
                MessageBox.Show("A command parameter is usually the list item: type . (the item itself) or a property path.", "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (ViewModel.IsInsideList(element) && slot.Target != "Items")
            {
                MessageBox.Show("Inside a list, bindings refer to the item. Add the property to the item class yourself, or bind with Source=ViewModel.", "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                string type = EnsureViewModelClass(open: false);
                if (type == null)
                    return;

                string source = CuiViewModelSync.FindSource(ViewModel.FilePath, type)
                    ?? throw new InvalidOperationException($"The source of {type} was not found.");

                // 已经填了一个简单的属性名就用它，否则按元素名和绑定项起名。
                string current = slot.Expression?.Split(',')[0].Trim() ?? "";
                string property = System.Text.RegularExpressions.Regex.IsMatch(current, @"^[A-Za-z_]\w*$") ? current : DefaultBindingProperty(element, slot.Target);
                CuiBindingKind kind = slot.Target switch
                {
                    "Checked" => CuiBindingKind.Flag,
                    "Enabled" or "Visible" => CuiBindingKind.FlagOn,
                    "Value" => CuiBindingKind.Number,
                    "Selected" => CuiBindingKind.Index,
                    "Command" => CuiBindingKind.Command,
                    "Items" => CuiBindingKind.Items,
                    _ => CuiBindingKind.Text,
                };

                CuiViewModelSync.EnsureProperty(source, CuiViewModelSync.ShortName(type), property, kind);
                if (current.Length == 0)
                {
                    OnPropertyChanged();
                    slot.Expression = property;
                }

                // 命令和列表要接着写代码（命令做什么、数据项是什么），打开视图模型；其余的留在设计器里继续绑。
                if (kind is CuiBindingKind.Command or CuiBindingKind.Items)
                    (Package.GetGlobalService(typeof(DTE)) as DTE)?.ItemOperations.OpenFile(source);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Failed to add the property: {ex.Message}", "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static string DefaultBindingProperty(CuiElement e, string target)
        {
            string name = CSharpLiteral.SanitizeIdentifierPart(string.IsNullOrEmpty(e.Name) ? e.ElementType.ToString() : e.Name);
            return target switch
            {
                "Items" => string.IsNullOrEmpty(e.Name) ? "Items" : name + "Items",
                "Text" when e.ElementType == CuiElementType.Text => CSharpLiteral.SanitizeIdentifier(name),
                "Text" when e.ElementType == CuiElementType.Input => name + "Text",
                "Text" when e.ElementType == CuiElementType.SearchBar => name + "Query",
                "Text" => name + "Title",
                "Selected" => name + "Index",
                _ => name + target,
            };
        }

        /// <summary>回调页的"解绑"按钮：只清掉元素上的方法名，.cui.cs 里的方法不动。</summary>
        private void Unbind_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not Button btn || btn.Tag is not string hookKind)
                return;

            CuiElement element = ViewModel.SelectedElement;
            if (element == null)
                return;

            CuiCallbackHook hook = FindHook(element, hookKind);
            if (hook == null)
                return;

            hook.MethodName = "";
            OnPropertyChanged();
        }

        // 没有焦点时的 TextChanged 是换选元素后绑定重新赋值，不是用户在打字，不算修改。
        private void Property_Changed(object sender, TextChangedEventArgs e)
        {
            if (sender is TextBox tb && !tb.IsKeyboardFocusWithin) return;
            OnPropertyChanged();
        }

        private void Property_Changed(object sender, RoutedEventArgs e) => OnPropertyChanged();

        // CuiNumberBox.ValueChanged、CuiColorPicker.HexRgbaChanged 是普通 EventHandler。这两个事件只在用户编辑时触发，不用看焦点。
        private void Property_Changed(object sender, EventArgs e) => OnPropertyChanged();

        private void Combo_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox cb && !cb.IsKeyboardFocusWithin) return;
            OnPropertyChanged();
        }

        // 锚点下拉框：选中项跟着当前选中元素的锚点走（绑定是单向的）。只有用户真的换了值才调 SetAnchor；
        // 切换元素时绑定把选中项刷成新元素的锚点，那时值和元素现在的锚点一样，不算修改。
        private void Anchor_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox cb || cb.SelectedValue is not CuiAnchor anchor)
                return;
            CuiElement element = ViewModel.SelectedElement;
            if (element == null || element.Anchor == anchor)
                return;
            ViewModel.SetAnchor(element, anchor);
        }

        private void FrameType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox cb || cb.SelectedValue is not CuiFrameType frame)
                return;
            CuiElement element = ViewModel.SelectedElement;
            if (element == null || element.ElementType != CuiElementType.Window || element.FrameType == frame)
                return;
            element.FrameType = frame;
            _propertyChangePending = false;
            OnPropertyChanged();
            _propertyChangePending = false;
        }

        // 导航下拉框：选中项跟着元素的 NaviUp/Down/Left/Right 走（绑定是单向的）。只有用户在下拉框里选了才改：
        // 切换元素时选项列表和选中项都会换，那时下拉框没拿着焦点，不算修改。
        private void Navigation_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (sender is not ComboBox cb || cb.Tag is not string direction || !cb.IsKeyboardFocusWithin)
                return;
            CuiElement element = ViewModel.SelectedElement;
            string value = cb.SelectedValue as string ?? "";
            if (element == null || string.Equals(element.GetNavigation(direction).Trim(), value, StringComparison.Ordinal))
                return;
            ViewModel.SetNavigation(element, direction, value);
        }

        private void BringToFront_Click(object sender, RoutedEventArgs e) => ViewModel.BringToFront(ViewModel.SelectedElement);

        private void SendToBack_Click(object sender, RoutedEventArgs e) => ViewModel.SendToBack(ViewModel.SelectedElement);

        private void OnPropertyChanged()
        {
            if (!_propertyChangePending)
            {
                _propertyChangePending = true;
                ViewModel.SaveStateBeforePropertyChange();
            }
            ViewModel.MarkDirty();
        }

        // 改名前的名字：改完（离开名字框）时，导航里按旧名字指着它的跟着改。
        private CuiElement? _renaming;
        private string? _nameBeforeEdit;

        private void NameTextBox_GotFocus(object sender, RoutedEventArgs e)
        {
            _renaming = ViewModel.SelectedElement;
            _nameBeforeEdit = _renaming?.Name;
        }

        private void NameTextBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (ViewModel.SelectedElement is CuiElement selected && selected.Name != selected.Name?.Trim())
                selected.Name = selected.Name.Trim();
            ViewModel.EnsureUniqueElementName(ViewModel.SelectedElement);
            if (_renaming != null && _renaming == ViewModel.SelectedElement)
                ViewModel.RenameNavigationReferences(_nameBeforeEdit, _renaming.Name);
            _renaming = null;
            ViewModel.MarkDirty();
        }

        private void UserControl_KeyDown(object sender, KeyEventArgs e)
        {
            Key key = CradleKeys.Of(e);
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (key == Key.Z)
                {
                    Undo();
                    e.Handled = true;
                }
                else if (key == Key.Y)
                {
                    Redo();
                    e.Handled = true;
                }
                else if (key == Key.D)
                {
                    // VS 没有给编辑器窗格的"复制一份"命令，Ctrl+D 只在这里处理。
                    if (PreviewRenderer.IsKeyboardFocusWithin && ViewModel.HasSelection)
                    {
                        ViewModel.DuplicateSelection();
                        e.Handled = true;
                    }
                }
                else if (EditCommandOf(key) is CradleEditCommand command && EditCommand(command, false))
                {
                    EditCommand(command, true);
                    e.Handled = true;
                }
            }
            else if (Keyboard.Modifiers == ModifierKeys.None && key == Key.Delete && EditCommand(CradleEditCommand.Delete, false))
            {
                EditCommand(CradleEditCommand.Delete, true);
                e.Handled = true;
            }
        }

        // Ctrl+字母对应的编辑命令（VS 里这些键先走 VS 的命令，到不了这里；VS 外面、或 VS 说不支持时才到）。
        private static CradleEditCommand? EditCommandOf(Key key) => key switch
        {
            Key.C => CradleEditCommand.Copy,
            Key.X => CradleEditCommand.Cut,
            Key.V => CradleEditCommand.Paste,
            Key.A => CradleEditCommand.SelectAll,
            _ => null,
        };

        /// <summary>
        /// VS 的编辑命令（Delete、Copy、Cut、Paste、SelectAll）。焦点在连接图里时只管删手动连线；
        /// 焦点在预览里时对选中的元素做；其它情况返回 false，交给 WPF。
        /// </summary>
        public bool EditCommand(CradleEditCommand command, bool execute)
        {
            if (NavigationView.IsKeyboardFocusWithin)
            {
                if (command != CradleEditCommand.Delete || ViewModel.Navigation.SelectedLink == null)
                    return false;
                if (execute) ViewModel.Navigation.RemoveSelectedLink();
                return true;
            }

            if (!PreviewRenderer.IsKeyboardFocusWithin)
                return false;

            switch (command)
            {
                case CradleEditCommand.Delete:
                    if (!ViewModel.HasSelection) return false;
                    if (execute) ViewModel.DeleteSelection();
                    return true;
                case CradleEditCommand.Copy:
                    if (!ViewModel.HasSelection) return false;
                    if (execute) CopySelectionToClipboard();
                    return true;
                case CradleEditCommand.Cut:
                    if (!ViewModel.HasSelection) return false;
                    if (execute && CopySelectionToClipboard()) ViewModel.DeleteSelection();
                    return true;
                case CradleEditCommand.Paste:
                    if (!CuiVisualEditorViewModel.LooksLikeCuiClipboard(ClipboardText())) return false;
                    if (execute) PasteFromClipboard();
                    return true;
                case CradleEditCommand.SelectAll:
                    if (execute) ViewModel.SelectAll();
                    return true;
                default:
                    return false;
            }
        }

        // 选中的元素写进系统剪贴板（XML 文本）。写不进去时提示，返回 false（剪切就不删）。
        private bool CopySelectionToClipboard()
        {
            if (ViewModel.CopySelection() is not string xml)
                return false;
            try
            {
                Clipboard.SetText(xml);
                return true;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                MessageBox.Show("The clipboard is busy (another program is using it). Try again.", "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }
        }

        // 剪贴板里的文本；没有文本或读不了时为 null。
        private static string? ClipboardText()
        {
            try
            {
                return Clipboard.ContainsText() ? Clipboard.GetText() : null;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                return null;
            }
        }

        // 粘贴剪贴板里的 XML 元素；不行时弹出原因。
        private void PasteFromClipboard()
        {
            string? text = ClipboardText();
            string? error = text is null ? "The clipboard has no CUI elements to paste." : ViewModel.PasteXml(text);
            if (error != null)
                MessageBox.Show(error, "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void ApplySource_Click(object sender, RoutedEventArgs e)
        {
            // 从菜单点的，源码框没失去焦点，框里的改动还没写回 XmlSource。
            SourceEditor.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            _propertyChangePending = false;
            if (!ViewModel.ApplyXmlSource())
            {
                MessageBox.Show("XML parsing failed; please check the format.", "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void PreviewRenderer_ElementSelected(object sender, CuiElement element)
        {
            ViewModel.SelectElements(new[] { element });
        }

        // 预览里拖动、改尺寸：开始拖的时候存一步撤销；拖动中每一步只改元素本身（预览自己重画），
        // 拖完再刷新行和 XML 源码。
        private void PreviewRenderer_EditStarting(object sender, EventArgs e) => ViewModel.SaveStateBeforePropertyChange();

        private void PreviewRenderer_EditCompleted(object sender, EventArgs e) => ViewModel.MarkDirty();

        // 方向键微调：预览拿着焦点时按的，选中的画布元素一起挪（成组的整组一起挪）。按住 Ctrl 只挪选中的这一个。
        private void PreviewRenderer_NudgeRequested(object sender, Vector move)
        {
            ViewModel.NudgeSelection(move, single: (Keyboard.Modifiers & ModifierKeys.Control) != 0);
        }

        // 预览框选松手：按住 Ctrl 框的加进现有选择，否则换掉。
        private void PreviewRenderer_SelectionRequested(object sender, CuiSelectionRequestEventArgs e)
        {
            if (e.Additive)
                ViewModel.AddToSelection(e.Elements);
            else
                ViewModel.SelectElements(e.Elements);
        }

        // Ctrl+点元素：加选或取消选。
        private void PreviewRenderer_SelectionToggleRequested(object sender, CuiElement element) => ViewModel.ToggleSelection(element);

        // 流式里方向键挪选中的元素。
        private void PreviewRenderer_FlowMoveRequested(object sender, CuiFlowMove move) => ViewModel.MoveSelectionInFlow(move);

        // Tab / Shift+Tab：选下一个 / 上一个元素。
        private void PreviewRenderer_SelectNextRequested(object sender, int step) => ViewModel.SelectNext(step);

        // 预览四周的留白：平时左右 44（左边放行把手）、上下 20；有元素画到窗口外面时加大，滚动条能滚到它们，左边、上边超出去的也看得见。
        private const double PreviewMarginX = 44, PreviewMarginY = 20;

        private void PreviewRenderer_ExtentChanged(object sender, Rect extent)
        {
            double width = ViewModel.RootElement?.Width ?? 0, height = ViewModel.RootElement?.Height ?? 0;
            PreviewCanvas.Margin = new Thickness(
                Math.Max(PreviewMarginX, PreviewMarginY - extent.Left),
                Math.Max(PreviewMarginY, PreviewMarginY - extent.Top),
                Math.Max(PreviewMarginX, extent.Right - width + PreviewMarginY),
                Math.Max(PreviewMarginY, extent.Bottom - height + PreviewMarginY));
        }

        /// <summary>读文件。<paramref name="keepUndo"/> 为 true 时（文件在外面被改后重新载入）载入前的内容记一步撤销。</summary>
        public void LoadFromFile(string path, bool keepUndo = false)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ViewModel.LoadFromFile(path, keepUndo);
            _propertyChangePending = false;
            if (ViewModel.LoadError != null)
            {
                MessageBox.Show(
                    $"{Path.GetFileName(path)} couldn't be read:\n{ViewModel.LoadError}\n\nThe editor won't save over it. Fix the XML in the Source panel and use Run > Apply source changes, or open the file with the XML editor.",
                    "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        public void SaveToFile(string path)
        {
            ViewModel.SaveToFile(path);
            // 和 Undo、Redo 一样结束这一批属性编辑；不清的话，保存后的第一次改动会和保存前的那步撤销合成一步。
            _propertyChangePending = false;
        }

        public void Undo()
        {
            ViewModel.Undo();
            _propertyChangePending = false;
        }

        public void Redo()
        {
            ViewModel.Redo();
            _propertyChangePending = false;
        }
    }

    public class ElementTypeToColorConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return parameter as string switch
            {
                "CanAdd" => value is CuiElementType t && t != CuiElementType.Window,
                "NullVisible" => value == null ? Visibility.Visible : Visibility.Collapsed,
                "NotNullVisible" => value != null ? Visibility.Visible : Visibility.Collapsed,
                "ShowText" => IsTextEditableElement(value) ? Visibility.Visible : Visibility.Collapsed,
                // Window 的名字由生成器统一取 .cui 文件名，面板里不显示这个字段；画布、面板的结尾只是成对的记号，没有名字和尺寸。
                "ShowName" => value is CuiElementType nt && nt != CuiElementType.Window && !CuiElement.IsListMarker(nt) && !CuiElement.IsRegionEnd(nt) ? Visibility.Visible : Visibility.Collapsed,
                "ShowSize" => IsSizeEditableElement(value) ? Visibility.Visible : Visibility.Collapsed,
                // 搜索栏的高度是固定的（运行时 CuiSearchBar 的输入框高度），只能改宽度。
                "ShowHeight" => IsSizeEditableElement(value) && value is not CuiElementType.SearchBar ? Visibility.Visible : Visibility.Collapsed,
                "ShowRegion" => value is CuiElementType rt && CuiElement.IsRegionBegin(rt) ? Visibility.Visible : Visibility.Collapsed,
                "CanDelete" => value is CuiElementType dt && dt != CuiElementType.Window ? Visibility.Visible : Visibility.Collapsed,
                "ShowWindowExtra" => Is(value, CuiElementType.Window),
                "ShowTextExtra" => Is(value, CuiElementType.Text),
                "ShowSeparatorExtra" => Is(value, CuiElementType.Separator),
                "ShowButtonExtra" => Is(value, CuiElementType.Button),
                "ShowButtonMulti" => Is(value, CuiElementType.ButtonMulti),
                "ShowChecks" => Is(value, CuiElementType.Checks),
                "ShowRadio" => Is(value, CuiElementType.Radio),
                "ShowSlider" => Is(value, CuiElementType.Slider),
                "ShowInput" => Is(value, CuiElementType.Input),
                "ShowNumCounter" => Is(value, CuiElementType.NumCounter),
                "ShowColorCell" => Is(value, CuiElementType.ColorCell),
                "ShowImage" => Is(value, CuiElementType.Image),
                "ShowCustom" => Is(value, CuiElementType.Custom),
                "ShowSearchBar" => Is(value, CuiElementType.SearchBar),
                "EmptyListVisible" => value is IReadOnlyCollection<object> list && list.Count == 0
                    ? Visibility.Visible : Visibility.Collapsed,
                _ => value
            };
        }

        private static Visibility Is(object value, CuiElementType type)
            => value is CuiElementType t && t == type ? Visibility.Visible : Visibility.Collapsed;

        private static bool IsTextEditableElement(object value)
        {
            return value is CuiElementType et
                && et != CuiElementType.Window
                && et != CuiElementType.LineBreak
                && et != CuiElementType.Separator
                && et != CuiElementType.ButtonMulti
                && et != CuiElementType.Checks
                && et != CuiElementType.Radio
                && et != CuiElementType.Input
                && et != CuiElementType.NumCounter
                && et != CuiElementType.Image
                && et != CuiElementType.Custom
                && et != CuiElementType.SearchBar
                && !CuiElement.IsMarker(et)
                && !CuiElement.IsListMarker(et)
                && !CuiElement.IsRegionBegin(et)
                && !CuiElement.IsRegionEnd(et);
        }

        private static bool IsSizeEditableElement(object value)
        {
            return value is CuiElementType st
                && st != CuiElementType.LineBreak
                && st != CuiElementType.Separator
                && !CuiElement.IsMarker(st)
                && !CuiElement.IsListMarker(st)
                && !CuiElement.IsRegionEnd(st);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    public class CuiLineAlignToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var isDefault = value is CuiLineAlign align && align == CuiLineAlign.Left;
            return isDefault ? System.Windows.Media.Brushes.Gray : System.Windows.Media.Brushes.Orange;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
