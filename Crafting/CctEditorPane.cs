using System.IO;
using System.Runtime.InteropServices;
using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Crafting;

/// <summary>.cct 的文档窗格：保存、脏标记、撤销重做和外部改动提示都由 <see cref="CradleDocumentPane"/> 处理。</summary>
[ComVisible(true)]
[Guid("a3d8f1e6-5b2c-4e7a-8d90-14c6b7f2e5a8")]
public sealed class CctEditorPane : CradleDocumentPane
{
    private readonly CctEditorControl control = new CctEditorControl();

    public CctEditorPane()
    {
        control.ViewModel.PropertyChanged += (_, args) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (args.PropertyName == nameof(CctEditorViewModel.IsDirty))
            {
                OnDocumentDirtyChanged();
            }
        };
        control.SaveRequested += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            SaveThroughVs();
        };
    }

    public override object Content => control;

    protected override string EditorFactoryGuid => CctEditorFactory.GuidString;

    protected override string EditorName => "合成配方表编辑器";

    protected override string FormatList => "CradleLoader 合成配方表 (*.cct)\n*.cct\n";

    protected override bool IsDocumentDirty => control.ViewModel.IsDirty;

    protected override void LoadDocument(string path, bool isReload) => control.LoadFromFile(path, isReload);

    protected override void SaveDocument(string path) => control.SaveToFile(path);

    protected override void OnFilePathChanged(string path) => control.UpdateFilePath(path);

    // 打开时读不懂的文件只读，不存，免得覆盖原文。
    protected override string? SaveBlockedReason() => control.ViewModel.IsReadOnly
        ? $"{Path.GetFileName(FilePath)} 无法读取（{control.ViewModel.StatusMessage}），因此不会保存覆盖它。"
        : null;

    protected override bool CanUndo => control.ViewModel.CanUndo;

    protected override bool CanRedo => control.ViewModel.CanRedo;

    protected override void Undo() => control.ViewModel.Undo();

    protected override void Redo() => control.ViewModel.Redo();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            control.Close();
        }

        base.Dispose(disposing);
    }
}
