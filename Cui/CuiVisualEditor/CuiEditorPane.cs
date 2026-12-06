using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using System.Runtime.InteropServices;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    [ComVisible(true)]
    [Guid("AC3B5A44-B754-4797-8A22-BF7442FD45BE")]
    public sealed class CuiEditorPane : CradleDocumentPane
    {
        private readonly CuiVisualEditorControl _control = new CuiVisualEditorControl();

        public CuiEditorPane()
        {
            _control.ViewModel.PropertyChanged += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (e.PropertyName == nameof(CuiVisualEditorViewModel.IsDirty))
                    OnDocumentDirtyChanged();
            };
        }

        public override object Content => _control;

        protected override string EditorFactoryGuid => CuiEditorFactory.GuidString;

        protected override string EditorName => "CUI Editor";

        protected override string FormatList => "CUI File (*.cui)\n*.cui\n";

        protected override bool IsDocumentDirty => _control.ViewModel.IsDirty;

        protected override void LoadDocument(string path, bool isReload)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _control.LoadFromFile(path, isReload);
        }

        protected override void SaveDocument(string path) => _control.SaveToFile(path);

        protected override void SaveDocumentCopy(string path) => _control.ViewModel.SaveCopyToFile(path);

        // 打开时没读出来的文件不存（见 CuiVisualEditorViewModel.SaveBlockedReason）。
        protected override string? SaveBlockedReason() => _control.ViewModel.SaveBlockedReason(FilePath);

        // 之后找代码文件和视图模型都按新路径。
        protected override void OnFilePathChanged(string path) => _control.ViewModel.FilePath = path;

        protected override bool CanUndo => _control.ViewModel.CanUndo;

        protected override bool CanRedo => _control.ViewModel.CanRedo;

        protected override void Undo() => _control.Undo();

        protected override void Redo() => _control.Redo();

        protected override bool EditCommand(CradleEditCommand command, bool execute) => _control.EditCommand(command, execute);
    }
}
