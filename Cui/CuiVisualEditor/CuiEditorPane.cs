using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using System.Runtime.InteropServices;
using CradleToolkit.Localization;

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

        protected override string EditorName => Strings.Cui_CUIEditor;

        protected override string FormatList => Strings.Cui_CUIFileCuiCui;

        protected override bool IsDocumentDirty => _control.ViewModel.IsDirty;

        protected override void LoadDocument(string path, bool isReload)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _control.LoadFromFile(path, isReload);
        }

        protected override void SaveDocument(string path) => _control.SaveToFile(path);

        protected override void SaveDocumentCopy(string path) => _control.ViewModel.SaveCopyToFile(path);

        // Files that could not be read on open are not saved (see CuiVisualEditorViewModel.SaveBlockedReason).
        protected override string? SaveBlockedReason() => _control.ViewModel.SaveBlockedReason(FilePath);

        // From now on the code file and view model are found by the new path.
        protected override void OnFilePathChanged(string path) => _control.ViewModel.FilePath = path;

        protected override bool CanUndo => _control.ViewModel.CanUndo;

        protected override bool CanRedo => _control.ViewModel.CanRedo;

        protected override void Undo() => _control.Undo();

        protected override void Redo() => _control.Redo();

        protected override bool EditCommand(CradleEditCommand command, bool execute) => _control.EditCommand(command, execute);
    }
}
