using System;
using System.Windows;
using System.Windows.Controls;
using CradleLoader.Magic.Authoring;
using CradleToolkit.Addons.ProjectSystem;
using CradleToolkit.Magic.CodeBehind;
using EnvDTE;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Magic.DefinitionEditor;

/// <summary>
/// <c>.cmagic</c> 定义编辑器的界面：单列卡片。字段和校验都在 ViewModel 上，这里只做要碰 VS 的事，
/// 即打开文件、跳到 RunAsync，以及把表格里选中的行交给 ViewModel 移动。
/// </summary>
public partial class CmagicEditorControl : UserControl
{
    private const string Caption = "Magic Definition Editor";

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

    /// <summary>文件改名、另存为之后调用，让 ViewModel 重新找 .clang 和 Res 图片。</summary>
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

    /// <summary>补上缺的代码文件和 RunAsync，然后跳过去。</summary>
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
                "\"" + MagicFileGroup.ClassNameOf(path) + "\" can't be used as a C# class name. Rename the file first.",
                Caption, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        try
        {
            var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            ProjectItem? item = dte?.Solution?.FindProjectItem(path);
            string codePath = MagicFileGroup.CodeBehindPathOf(path);
            string className = MagicFileGroup.ClassNameOf(path);

            // 在项目里时走协调器（同时挂好项目项）；不在项目里只补文件和方法。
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
            MessageBox.Show("Couldn't open RunAsync: " + ex.Message, Caption, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
