using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using System.IO;
using System.Runtime.InteropServices;
using CradleToolkit.Localization;

namespace CradleToolkit.Lang
{
    [ComVisible(true)]
    [Guid("4399D066-D29B-4251-B59E-B751404CF6BD")]
    public sealed class ClangEditorPane : CradleDocumentPane
    {
        private readonly ClangEditorControl _control = new ClangEditorControl();

        public ClangEditorPane()
        {
            _control.ViewModel.PropertyChanged += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (e.PropertyName == nameof(ClangEditorViewModel.IsDirty))
                    OnDocumentDirtyChanged();
            };
            _control.SaveRequested += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                SaveThroughVs();
            };
        }

        public override object Content => _control;

        protected override string EditorFactoryGuid => ClangEditorFactory.GuidString;

        protected override string EditorName => Strings.Lang_CLangEditor;

        protected override string FormatList => Strings.Lang_CradleLoaderLocalizationFileClangClang;

        protected override bool IsDocumentDirty => _control.ViewModel.IsDirty;

        protected override void LoadDocument(string path, bool isReload) => _control.LoadFromFile(path, isReload);

        protected override void SaveDocument(string path) => _control.SaveToFile(path);

        // After a rename the control must learn the new path, otherwise the default CSV export file name and code generation keep the old name.
        protected override void OnFilePathChanged(string path) => _control.UpdateFilePath(path);

        protected override bool CanUndo => _control.ViewModel.CanUndo;

        protected override bool CanRedo => _control.ViewModel.CanRedo;

        protected override void Undo() => _control.Undo();

        protected override void Redo() => _control.Redo();

        // Do not save when unreadable (read-only), so the original is not overwritten.
        protected override string? SaveBlockedReason() => _control.ViewModel.IsReadOnly
            ? string.Format(Strings.Lang_CouldnTBeReadSoIt, Path.GetFileName(FilePath), _control.ViewModel.StatusMessage)
            : null;
    }
}
