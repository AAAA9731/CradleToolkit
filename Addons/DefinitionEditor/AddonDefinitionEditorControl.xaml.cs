using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CradleToolkit.Addons.ProjectSystem;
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

    public void LoadFromFile(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.LoadFromFile(path);
    }

    public void SaveToFile(string path) => ViewModel.SaveToFile(path);

    public void UpdateFilePath(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.SetPath(path);
    }

    /// <summary>"Add OnUse"：打开开关，补回调文件和方法；"Go to OnUse"：只跳过去。</summary>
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
            (string codePath, int line) = AddonCodeBehind.Ensure(path, namespaceName, ViewModel.Kind, item, callback);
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
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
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

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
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
}
