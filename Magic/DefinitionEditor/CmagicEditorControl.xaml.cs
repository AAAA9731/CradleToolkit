using System;
using System.Windows;
using System.Windows.Controls;
using CradleLoader.Magic.Authoring;
using CradleToolkit.Addons.ProjectSystem;
using CradleToolkit.Magic.CodeBehind;
using EnvDTE;
using Microsoft.VisualStudio.Shell;
using CradleToolkit.Localization;

namespace CradleToolkit.Magic.DefinitionEditor;

/// <summary>
/// UI of the <c>.cmagic</c> definition editor: a single column of cards. Fields and validation live on the ViewModel; this only does what needs VS:
/// opening files, jumping to RunAsync, and passing the grid's selected rows to the ViewModel for moving.
/// </summary>
public partial class CmagicEditorControl : UserControl
{
    private static readonly string Caption = Strings.Magic_MagicDefinitionEditor;

    public CmagicEditorControl()
    {
        InitializeComponent();
        DataContext = ViewModel;
    }

    public CmagicEditorViewModel ViewModel { get; } = new CmagicEditorViewModel();

    public void LoadFromFile(string path, bool isReload = false)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.LoadFromFile(path, isReload);
    }

    public void SaveToFile(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.SaveToFile(path);
    }

    /// <summary>Called after a rename or Save As so the ViewModel looks up the .clang and Res images again.</summary>
    public void UpdateFilePath(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.SetPath(path);
    }

    private void OnAdd(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        ViewModel.AddProperty();
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        ViewModel.RemoveProperty((sender as FrameworkElement)?.DataContext as MagicPropertyRowViewModel);
    }

    private void OnMoveUp(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        Move(-1);
    }

    private void OnMoveDown(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        Move(1);
    }

    private void Move(int delta)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (PropertyGrid.SelectedItem is MagicPropertyRowViewModel row)
        {
            ViewModel.MoveProperty(row, delta);
        }
    }

    private void OnGoToRunAsyncClick(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        GoToRunMethod();
    }

    /// <summary>Adds the missing code file and RunAsync, then jumps there.</summary>
    private void GoToRunMethod()
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string path = ViewModel.FilePath;
        if (path.Length == 0 || ViewModel.IsReadOnly)
        {
            return;
        }

        if (!MagicFileGroup.HasUsableClassName(path))
        {
            MessageBox.Show(
                "\"" + MagicFileGroup.ClassNameOf(path) + Strings.Magic_CanTBeUsedAsA,
                Caption, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            ProjectItem? item = dte?.Solution?.FindProjectItem(path);
            string codePath = MagicFileGroup.CodeBehindPathOf(path);
            string className = MagicFileGroup.ClassNameOf(path);

            // In a project, go through the coordinator (which also adds the project item); outside a project, only add the file and method.
            if (item != null)
            {
                MagicFileCoordinator.Prepare(item);
            }
            else
            {
                MagicCodeBehindSync.EnsureFile(codePath, MagicCodeBehindContract.FallbackNamespace, className);
                MagicCodeBehindSync.EnsureRunMethod(codePath, MagicCodeBehindContract.FallbackNamespace, className);
            }

            if (dte != null)
            {
                dte.ItemOperations.OpenFile(codePath);
                int line = AddonCodeBehind.FindMethodLine(
                    AddonCodeBehind.ReadText(codePath) ?? string.Empty, className, MagicCodeBehindContract.RunMethodName);
                if (line > 0 && dte.ActiveDocument?.Selection is TextSelection selection)
                {
                    selection.GotoLine(line, true);
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(Strings.Magic_CouldnTOpenRunAsync + ex.Message, Caption, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
