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
using CradleToolkit.Localization;

namespace CradleToolkit.Addons.DefinitionEditor;

public partial class AddonDefinitionEditorControl : UserControl
{
    public AddonDefinitionEditorControl()
    {
        InitializeComponent();
        DataContext = ViewModel;

        // Subscribe to the Res image catalog only while shown and unsubscribe on close: the catalog is a static per-project cache, and staying subscribed keeps closed editors alive.
        Loaded += (_, _) => ViewModel.AttachImageCatalog();
        Unloaded += (_, _) => ViewModel.DetachImageCatalog();

        // Rescan the project's .citem files when the editor regains focus; .clang is updated by ClangKeyCatalog's watcher.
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

    /// <summary>Reads the file; see <see cref="AddonDefinitionEditorViewModel.LoadFromFile"/> for what <paramref name="isReload"/> means.</summary>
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

    /// <summary>"Add OnUse" (OnExplode for grenades): turns the switch on and adds the callback file and method; "Go to OnUse": only jumps there.</summary>
    private void OnCallbackClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        GoToCallback(null);
    }

    /// <summary>"Go to OnTrigger": adds the method if missing, then jumps there; leaves the callback switch alone.</summary>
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
                "\"" + AddonCodeBehind.ClassNameOf(path) + Strings.Addons_CanTBeUsedAsA,
                Strings.Addons_AddonDefinitionEditor, MessageBoxButton.OK, MessageBoxImage.Warning);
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
            MessageBox.Show(Strings.Addons_CouldnTAdd + (callback ?? ViewModel.CallbackName) + Strings.Addons_Symbol + ex.Message,
                Strings.Addons_AddonDefinitionEditor, MessageBoxButton.OK, MessageBoxImage.Error);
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

    // WPF key events as a fallback: handle keys here when VS does not pass them to the pane's PreProcessMessage. Both paths call the same ViewModel methods, so receiving a key twice is harmless.
    private void OnTriggerRecorderKeyDown(object sender, KeyEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        Key key = CradleKeys.Of(e);
        if (!ViewModel.IsRecordingTrigger)
        {
            // Other keys behave normally (Tab moves focus); only Enter and Space start recording.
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
            MessageBox.Show(Strings.Addons_CouldnTOpen + owner.RelativePath + Strings.Addons_Symbol + ex.Message,
                Strings.Addons_AddonDefinitionEditor, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // Saves the template PNG to the location the user picked.
    private void OnDownloadStaffTemplateClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = "StaffTemplate.png", Filter = Strings.Addons_PNGPicturePngPng };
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
            MessageBox.Show(Strings.Addons_CouldnTSaveTheTemplate + ex.Message,
                Strings.Addons_AddonDefinitionEditor, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // Checks the size, imports the selected image as a Staffs resource and points Look at it.
    private void OnUploadStaffLookClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string definitionPath = ViewModel.FilePath;
        if (definitionPath.Length == 0 || ViewModel.IsReadOnly)
        {
            return;
        }

        var dialog = new Microsoft.Win32.OpenFileDialog { Filter = Strings.Addons_PNGPicturePngPng };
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
                MessageBox.Show(problem, Strings.Addons_AddonDefinitionEditor, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string target = AddonStaffLooks.PictureFor(definitionPath);
            bool samePicture = string.Equals(
                Path.GetFullPath(target), Path.GetFullPath(picturePath), StringComparison.OrdinalIgnoreCase);
            if (File.Exists(target) && !samePicture)
            {
                MessageBoxResult answer = MessageBox.Show(Strings.Addons_ReplaceResStaffs + Path.GetFileName(target) + Strings.Addons_Symbol2,
                    Strings.Addons_AddonDefinitionEditor, MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes)
                {
                    return;
                }
            }

            ViewModel.StaffLook = AddonStaffLooks.Import(definitionPath, picturePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(Strings.Addons_CouldnTAddThePicture + ex.Message,
                Strings.Addons_AddonDefinitionEditor, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
