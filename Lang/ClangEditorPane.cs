using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using System.IO;
using System.Runtime.InteropServices;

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

        protected override string EditorName => "CLang Editor";

        protected override string FormatList => "CradleLoader Localization File (*.clang)\n*.clang\n";

        protected override bool IsDocumentDirty => _control.ViewModel.IsDirty;

        protected override void LoadDocument(string path, bool isReload) => _control.LoadFromFile(path, isReload);

        protected override void SaveDocument(string path) => _control.SaveToFile(path);

        // 改名后要让控件知道新路径，否则导出 CSV 的默认文件名和代码生成还用旧名字。
        protected override void OnFilePathChanged(string path) => _control.UpdateFilePath(path);

        protected override bool CanUndo => _control.ViewModel.CanUndo;

        protected override bool CanRedo => _control.ViewModel.CanRedo;

        protected override void Undo() => _control.Undo();

        protected override void Redo() => _control.Redo();

        // 读不出来（只读）时不保存，免得覆盖原文。
        protected override string? SaveBlockedReason() => _control.ViewModel.IsReadOnly
            ? $"{Path.GetFileName(FilePath)} couldn't be read ({_control.ViewModel.StatusMessage}), so it isn't saved over."
            : null;
    }
}
