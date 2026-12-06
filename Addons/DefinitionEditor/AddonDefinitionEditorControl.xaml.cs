using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CradleToolkit.Addons.ProjectSystem;
using CradleToolkit.Editors;
using CradleToolkit.Cui.CuiVisualEditor;
using EnvDTE;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Addons.DefinitionEditor;

public partial class AddonDefinitionEditorControl : UserControl
{
    public AddonDefinitionEditorControl()
    {
        InitializeComponent();
        DataContext = ViewModel;

        // 显示着才订阅 Res 图片清单，关掉就退订：清单是按项目缓存的静态对象，不退订会留住关掉的编辑器。
        Loaded += (_, _) => ViewModel.AttachImageCatalog();
        Unloaded += (_, _) => ViewModel.DetachImageCatalog();

        // 编辑器重新拿到焦点时重扫项目里的 .citem；.clang 由 ClangKeyCatalog 的 watcher 更新。
        IsKeyboardFocusWithinChanged += (_, args) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (args.NewValue is true && ViewModel.FilePath.Length > 0)
            {
                ViewModel.RefreshProject();
            }
        };
    }

    public AddonDefinitionEditorViewModel ViewModel { get; } = new AddonDefinitionEditorViewModel();

    /// <summary>读文件；<paramref name="isReload"/> 的含义见 <see cref="AddonDefinitionEditorViewModel.LoadFromFile"/>。</summary>
    public void LoadFromFile(string path, bool isReload)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.LoadFromFile(path, isReload);
    }

    public void SaveToFile(string path) => ViewModel.SaveToFile(path);

    public void UpdateFilePath(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.SetPath(path);
    }

    /// <summary>"Add OnUse"（手雷是 OnExplode）：打开开关，补回调文件和方法；"Go to OnUse"：只跳过去。</summary>
    private void OnCallbackClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        GoToCallback(null);
    }

    /// <summary>"Go to OnTrigger"：方法不存在就补上，然后跳过去；不动回调开关。</summary>
    private void OnTriggerClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        GoToCallback(CradleLoader.Addons.Authoring.SkillDefinitionDocument.TriggerCallbackName);
    }

    private void GoToCallback(string? callback)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string path = ViewModel.FilePath;
        if (path.Length == 0 || ViewModel.IsReadOnly)
        {
            return;
        }

        if (!AddonCodeBehind.HasUsableClassName(path))
        {
            MessageBox.Show(
                "\"" + AddonCodeBehind.ClassNameOf(path) + "\" can't be used as a C# class name. Rename the file first.",
                "Addon Definition Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            ProjectItem? item = dte?.Solution?.FindProjectItem(path);
            string namespaceName = item != null ? CuiCodeBehindSync.NamespaceFor(item) : string.Empty;
            (string codePath, int line) = AddonCodeBehind.Ensure(path, namespaceName, ViewModel.Kind, item, callback ?? ViewModel.CallbackName);
            if (callback == null)
            {
                ViewModel.SetCallback(true);
            }

            if (dte != null)
            {
                dte.ItemOperations.OpenFile(codePath);
                if (line > 0 && dte.ActiveDocument?.Selection is TextSelection selection)
                {
                    selection.GotoLine(line, true);
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("Couldn't add " + (callback ?? ViewModel.CallbackName) + ": " + ex.Message,
                "Addon Definition Editor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnRemoveCallbackClick(object sender, RoutedEventArgs e) => ViewModel.SetCallback(false);

    private void OnTriggerRecorderMouseDown(object sender, MouseButtonEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        TriggerRecorder.Focus();
        ViewModel.BeginRecording();
        e.Handled = true;
    }

    // WPF 键盘事件作后备：VS 没把键交给 pane 的 PreProcessMessage 时由这里处理。两路调的是同一组 ViewModel 方法，同一个键收到两次无妨。
    private void OnTriggerRecorderKeyDown(object sender, KeyEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Key key = CradleKeys.Of(e);
        if (!ViewModel.IsRecordingTrigger)
        {
            // 其它键照常处理（Tab 切焦点），只有 Enter 和空格开始录。
            if (key is Key.Enter or Key.Space)
            {
                ViewModel.BeginRecording();
                e.Handled = true;
            }

            return;
        }

        if (key == Key.Escape)
        {
            ViewModel.CancelRecording();
        }
        else
        {
            string? name = AddonKeyRecorder.FromWpfKey(key);
            if (name != null)
            {
                ViewModel.RecordKey(name, true);
            }
        }

        e.Handled = true;
    }

    private void OnTriggerRecorderKeyUp(object sender, KeyEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!ViewModel.IsRecordingTrigger)
        {
            return;
        }

        Key key = CradleKeys.Of(e);
        string? name = AddonKeyRecorder.FromWpfKey(key);
        if (name != null)
        {
            ViewModel.RecordKey(name, false);
        }

        e.Handled = true;
    }

    private void OnTriggerRecorderLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.CancelRecording();
    }

    private void OnClearTriggerClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.ClearTrigger();
    }

    private void OnAddEffectClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.AddEffect();
    }

    private void OnRemoveEffectClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (sender is FrameworkElement { DataContext: AddonEffectRow row })
        {
            ViewModel.RemoveEffect(row);
        }
    }

    private void OnAddFoodEffectClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.AddFoodEffect();
    }

    private void OnRemoveFoodEffectClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (sender is FrameworkElement { DataContext: AddonEffectRow row })
        {
            ViewModel.RemoveFoodEffect(row);
        }
    }

    private void OnAddPrizeClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.AddChestPrize();
    }

    private void OnRemovePrizeClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (sender is FrameworkElement { DataContext: AddonChestPrizeRow row })
        {
            ViewModel.RemoveChestPrize(row);
        }
    }

    private void OnOpenOwnerClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        AddonProjectItem? owner = ViewModel.SelectedOwner;
        if (owner == null || owner.Path.Length == 0)
        {
            return;
        }

        try
        {
            VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, owner.Path);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Couldn't open " + owner.RelativePath + ": " + ex.Message,
                "Addon Definition Editor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // 把模板 PNG 存到用户选的位置。
    private void OnDownloadStaffTemplateClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "StaffTemplate.png", Filter = "PNG picture (*.png)|*.png" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        try
        {
            AddonStaffLooks.SaveTemplate(dialog.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Couldn't save the template: " + ex.Message,
                "Addon Definition Editor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // 检查尺寸后把选中的图片导入为 Staffs 资源，并把 Look 指向它。
    private void OnUploadStaffLookClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string definitionPath = ViewModel.FilePath;
        if (definitionPath.Length == 0 || ViewModel.IsReadOnly)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "PNG picture (*.png)|*.png" };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        string picturePath = dialog.FileName;
        try
        {
            string? problem = AddonStaffLooks.SizeProblem(picturePath);
            if (problem != null)
            {
                MessageBox.Show(problem, "Addon Definition Editor", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string target = AddonStaffLooks.PictureFor(definitionPath);
            bool samePicture = string.Equals(
                Path.GetFullPath(target), Path.GetFullPath(picturePath), StringComparison.OrdinalIgnoreCase);
            if (File.Exists(target) && !samePicture)
            {
                MessageBoxResult answer = MessageBox.Show("Replace Res\\Staffs\\" + Path.GetFileName(target) + "?",
                    "Addon Definition Editor", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            ViewModel.StaffLook = AddonStaffLooks.Import(definitionPath, picturePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show("Couldn't add the picture: " + ex.Message,
                "Addon Definition Editor", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
