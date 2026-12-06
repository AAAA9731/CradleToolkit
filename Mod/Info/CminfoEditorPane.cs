using System;
using System.IO;
using System.Runtime.InteropServices;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Mod.Info;

/// <summary>
/// Main.cminfo 的文档窗格。存盘只能存回原来的文件（另存到别处得到的不是项目根目录下的那一份，而本机设置是写进这个项目的）；
/// 只读（不是项目根目录下的 Main.cminfo，或读不出来）和字段填错时不存，免得覆盖原文或存成旧值。
/// </summary>
[ComVisible(true)]
[Guid("516338d3-008e-4e61-bb64-bf561d905955")]
public sealed class CminfoEditorPane : CradleDocumentPane
{
    private readonly CminfoEditorControl control = new CminfoEditorControl();

    public CminfoEditorPane()
    {
        control.ViewModel.PropertyChanged += (_, args) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (args.PropertyName == nameof(ModSettingsViewModel.IsDirty))
            {
                OnDocumentDirtyChanged();
            }
        };
        control.ExportRequested += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ExportCmod();
        };
    }

    public override object Content => control;

    protected override string EditorFactoryGuid => CminfoEditorFactory.GuidString;

    protected override string EditorName => "Mod Info";

    protected override string FormatList => "CradleLoader Mod Info (Main.cminfo)\n*.cminfo\n";

    protected override bool IsDocumentDirty => control.ViewModel.IsDirty;

    protected override bool CanUndo => control.ViewModel.CanUndo;

    protected override bool CanRedo => control.ViewModel.CanRedo;

    protected override void Undo()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        control.ViewModel.Undo();
    }

    protected override void Redo()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        control.ViewModel.Redo();
    }

    protected override void LoadDocument(string path, bool isReload)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        control.LoadFromFile(path, isReload);
    }

    protected override void SaveDocument(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!string.Equals(path, FilePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Main.cminfo can only be saved in place.");
        }

        control.SaveToFile(path);
    }

    protected override void OnFilePathChanged(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        control.UpdateFilePath(path);
    }

    protected override string? SaveBlockedReason()
    {
        ModSettingsViewModel model = control.ViewModel;
        if (model.IsReadOnly)
        {
            return $"{Path.GetFileName(FilePath)} isn't saved, because this editor is read-only for it. {model.BannerText}";
        }

        return model.SaveProblem.Length > 0
            ? $"{Path.GetFileName(FilePath)} isn't saved. {model.SaveProblem}"
            : null;
    }

    // 导出前先存，和原来的 Export .cmod 一样；存不成（字段有错、只读）就不导出。
    private void ExportCmod()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (control.ViewModel.IsDirty)
        {
            SaveThroughVs();
        }

        ModProject? project = control.ViewModel.OwningProject;
        if (control.ViewModel.IsDirty || project == null)
        {
            return;
        }

        CmodExporter.Export(ServiceProvider.GlobalProvider, project);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            control.Close();
        }

        base.Dispose(disposing);
    }
}
