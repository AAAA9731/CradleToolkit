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
            // Give focus to the preview if it can take it (keyboard actions on selected elements need the preview focused); otherwise to the control itself.
            Loaded += (s, e) => { if (!PreviewRenderer.Focus()) Focus(); };

            // After changing the selected element or row, the next edit starts a new undo step instead of merging into the step before the change.
            ViewModel.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(CuiVisualEditorViewModel.SelectedElement)
                    || e.PropertyName == nameof(CuiVisualEditorViewModel.SelectedLine))
                    _propertyChangePending = false;
            };
        }

        private void ToolboxItem_Click(object sender, RoutedEventArgs e)
        {
            // After clicking a toolbox button the focus is on the button, so Del and other keys do not reach the preview; give focus back to the preview after adding the element.
            if (sender is Button btn && btn.Tag is ToolboxItem item)
            {
                if (ViewModel.AddElement(item.Type, item.Preset) is string refused)
                    MessageBox.Show(refused, "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Information);
                else
                    PreviewRenderer.Focus();
            }
        }

        // Skin picker: lists the skin keys the game has (see CuiSkinCatalog); clicking one fills it into Skin.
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

        // Edit menu commands. All return focus to the preview afterwards so key presses keep working.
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
        /// The "Create" button on the callback page; Tag is the callback kind (OnClick, OnChanged, OnChangedDelay, OnColorChanged, OnBuildCompleted).
        /// When no method name is filled in, one is made up (with a suffix on clashes; see <see cref="CuiVisualEditorViewModel.EnsureUniqueCallbackName"/>),
        /// the method stub is written into .cui.cs right away (without waiting for the .cui to be saved), and the file opens at that line. With a method name filled in, only adds the stub and jumps.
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

            // No stub when the name is not a valid C# method name: writing it into .cui.cs would fail to compile, and the generator would report an error too. Generated names are already sanitized, so only hand-typed names get here.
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

        /// <summary>Finds the callback on the element by callback kind (<see cref="CuiCallbackHook.HookKind"/>); returns null when this element has no such callback.</summary>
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
            // Element names may contain spaces or hyphens ("Save as", "btn-ok"); sanitize into an identifier first, or the resulting method name is invalid.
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

        // View model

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
        /// Ensures the Window has a view model and the class exists: if not set, uses FooViewModel (same namespace as .cui.cs) and writes it into the Window;
        /// if the class is not found, creates one next to the .cui, adds it to the project and nests it under the .cui. Returns the full type name; null when the .cui has never been saved.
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
                    // Picking a property is one complete change: record it as its own undo step, not merged with typing in the box before or after.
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

                // Use a simple property name if one is already filled in; otherwise name it after the element and binding target.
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

                // Commands and lists need more code (what the command does, what the data item is), so open the view model; everything else stays in the designer for more binding.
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

        /// <summary>The "Unbind" button on the callback page: only clears the method name on the element; the method in .cui.cs is left alone.</summary>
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

        // TextChanged without focus is the binding reassigning after selecting another element, not the user typing, so it is not an edit.
        private void Property_Changed(object sender, TextChangedEventArgs e)
        {
            if (sender is TextBox tb && !tb.IsKeyboardFocusWithin) return;
            OnPropertyChanged();
        }

        private void Property_Changed(object sender, RoutedEventArgs e) => OnPropertyChanged();

        // CuiNumberBox.ValueChanged and CuiColorPicker.HexRgbaChanged are plain EventHandlers. These two events fire only on user edits, so focus need not be checked.
        private void Property_Changed(object sender, EventArgs e) => OnPropertyChanged();

        private void Combo_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (sender is ComboBox cb && !cb.IsKeyboardFocusWithin) return;
            OnPropertyChanged();
        }

        // Anchor dropdown: the selected item follows the current element's anchor (the binding is one-way). SetAnchor is called only when the user really changes the value;
        // when switching elements, the binding refreshes the selected item to the new element's anchor, which equals its current anchor, so it is not an edit.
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

        // Navigation dropdowns: the selected item follows the element's NaviUp/Down/Left/Right (the binding is one-way). Only a choice the user makes in the dropdown changes it:
        // when switching elements, both the item list and the selection change while the dropdown has no focus, so it is not an edit.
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

        // Name before the rename: once the rename is done (leaving the name box), navigation pointing to it by the old name follows along.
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
                    // VS has no "duplicate" command for editor panes, so Ctrl+D is handled only here.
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

        // Edit commands for Ctrl+letter (in VS these keys go to VS commands first and do not get here; they arrive only outside VS, or when VS says the command is unsupported).
        private static CradleEditCommand? EditCommandOf(Key key) => key switch
        {
            Key.C => CradleEditCommand.Copy,
            Key.X => CradleEditCommand.Cut,
            Key.V => CradleEditCommand.Paste,
            Key.A => CradleEditCommand.SelectAll,
            _ => null,
        };

        /// <summary>
        /// VS edit commands (Delete, Copy, Cut, Paste, SelectAll). With focus in the connection graph, only deletes manual links;
        /// with focus in the preview, acts on the selected elements; otherwise returns false and leaves it to WPF.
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

        // Writes the selected elements to the system clipboard (XML text). If that fails, shows a message and returns false (so cut does not delete).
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

        // Text on the clipboard; null when there is no text or it cannot be read.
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

        // Pastes XML elements from the clipboard; shows the reason when it fails.
        private void PasteFromClipboard()
        {
            string? text = ClipboardText();
            string? error = text is null ? "The clipboard has no CUI elements to paste." : ViewModel.PasteXml(text);
            if (error != null)
                MessageBox.Show(error, "CUI Editor", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void ApplySource_Click(object sender, RoutedEventArgs e)
        {
            // Clicked from the menu: the source box has not lost focus, so its changes are not yet written back to XmlSource.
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

        // Dragging and resizing in the preview: save an undo step when the drag starts; during the drag each step only changes the element itself (the preview redraws itself),
        // and rows and XML source refresh after the drag ends.
        private void PreviewRenderer_EditStarting(object sender, EventArgs e) => ViewModel.SaveStateBeforePropertyChange();

        private void PreviewRenderer_EditCompleted(object sender, EventArgs e) => ViewModel.MarkDirty();

        // Arrow-key nudge: pressed while the preview has focus; selected canvas elements move together (whole groups when grouped). Ctrl moves only the selected one.
        private void PreviewRenderer_NudgeRequested(object sender, Vector move)
        {
            ViewModel.NudgeSelection(move, single: (Keyboard.Modifiers & ModifierKeys.Control) != 0);
        }

        // Marquee released in the preview: with Ctrl, add to the current selection; otherwise replace it.
        private void PreviewRenderer_SelectionRequested(object sender, CuiSelectionRequestEventArgs e)
        {
            if (e.Additive)
                ViewModel.AddToSelection(e.Elements);
            else
                ViewModel.SelectElements(e.Elements);
        }

        // Ctrl+click an element: add or deselect.
        private void PreviewRenderer_SelectionToggleRequested(object sender, CuiElement element) => ViewModel.ToggleSelection(element);

        // Arrow keys move selected elements in flow layout.
        private void PreviewRenderer_FlowMoveRequested(object sender, CuiFlowMove move) => ViewModel.MoveSelectionInFlow(move);

        // Tab / Shift+Tab: select the next / previous element.
        private void PreviewRenderer_SelectNextRequested(object sender, int step) => ViewModel.SelectNext(step);

        // Padding around the preview: normally 44 left and right (row handles on the left) and 20 top and bottom; enlarged when elements are drawn outside the window so the scroll bars can reach them and anything beyond the left or top edge is visible.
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

        /// <summary>Reads the file. When <paramref name="keepUndo"/> is true (reloading after the file changed outside), the content before loading is recorded as an undo step.</summary>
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
            // End this batch of property edits like Undo and Redo do; otherwise the first change after saving would merge with the undo step before saving.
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
                // The Window's name is always the .cui file name, set by the generator, so the panel does not show this field; canvas and panel ends are only paired markers, with no name or size.
                "ShowName" => value is CuiElementType nt && nt != CuiElementType.Window && !CuiElement.IsListMarker(nt) && !CuiElement.IsRegionEnd(nt) ? Visibility.Visible : Visibility.Collapsed,
                "ShowSize" => IsSizeEditableElement(value) ? Visibility.Visible : Visibility.Collapsed,
                // The search bar's height is fixed (the input box height of the runtime CuiSearchBar); only the width can change.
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
