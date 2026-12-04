using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using System.Runtime.InteropServices;

namespace CradleToolkit.Lang
{
    [ComVisible(true)]
    [Guid("2B3C4D5E-6F7A-4B8C-9D0E-1F2A3B4C5D6E")]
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

        protected override string EditorName => "CLang Editor";

        protected override string FormatList => "CradleLoader Localization File (*.clang)\n*.clang\n";

        protected override bool IsDocumentDirty => _control.ViewModel.IsDirty;

        protected override void LoadDocument(string path, bool isReload) => _control.LoadFromFile(path);

        protected override void SaveDocument(string path) => _control.SaveToFile(path);
    }
}
