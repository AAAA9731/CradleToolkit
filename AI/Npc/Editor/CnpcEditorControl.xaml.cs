using System;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.AI.Npc.Editor;

/// <summary>Form for .cnpc: preview at the top, then four cards: Basics, Character, Body, Behavior.</summary>
public partial class CnpcEditorControl : UserControl
{
    public CnpcEditorControl()
    {
        InitializeComponent();
        DataContext = ViewModel;

        // Subscribe to the resource list only while shown, and unsubscribe when closed (see CnpcEditorViewModel.Attach).
        Loaded += (_, _) => ViewModel.Attach();
        Unloaded += (_, _) => ViewModel.Detach();

        // When the editor gets focus back, rescan the project's .cai files (the behavior table has no change notifications).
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
