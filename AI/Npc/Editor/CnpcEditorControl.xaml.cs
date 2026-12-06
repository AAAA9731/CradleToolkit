using System;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.AI.Npc.Editor;

/// <summary>.cnpc 的表单：顶部预览，下面 Basics、Character、Body、Behavior 四张卡片。</summary>
public partial class CnpcEditorControl : UserControl
{
    public CnpcEditorControl()
    {
        InitializeComponent();
        DataContext = ViewModel;

        // 显示着才订阅资源清单，关掉就退订（见 CnpcEditorViewModel.Attach）。
        Loaded += (_, _) => ViewModel.Attach();
        Unloaded += (_, _) => ViewModel.Detach();

        // 编辑器重新拿到焦点时重扫项目里的 .cai（行为表没有变化通知）。
        IsKeyboardFocusWithinChanged += (_, args) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (args.NewValue is true && ViewModel.FilePath.Length > 0)
            {
                ViewModel.RefreshLists();
            }
        };
    }

    public CnpcEditorViewModel ViewModel { get; } = new CnpcEditorViewModel();

    public void LoadFromFile(string path, bool isReload)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.LoadFromFile(path, isReload);
    }

    public void SaveToFile(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.SaveToFile(path);
    }

    public void UpdateFilePath(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ViewModel.SetPath(path);
    }
}
