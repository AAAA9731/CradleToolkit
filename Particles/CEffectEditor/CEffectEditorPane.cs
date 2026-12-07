using CradleToolkit.Editors;
using Microsoft.VisualStudio.Shell;
using System.Runtime.InteropServices;
using CradleToolkit.Localization;

namespace CradleToolkit.Particles.CEffectEditor;

[ComVisible(true)]
[Guid("1E1D9DE8-1F93-4B92-9B45-ECD8B4FB8D2A")]
public sealed class CEffectEditorPane : CradleDocumentPane
{
    private readonly CEffectEditorControl _control = new CEffectEditorControl();

    public CEffectEditorPane()
    {
        _control.DirtyChanged += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            OnDocumentDirtyChanged();
        };
        _control.SaveRequested += (_, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            SaveThroughVs();
        };
    }

    public override object Content => _control;

    protected override string EditorFactoryGuid => CEffectEditorFactory.GuidString;

    protected override string EditorName => Strings.Particles_CEffectEditor;

    protected override string FormatList => Strings.Particles_CEffectFileCeffectCeffect;

    protected override bool IsDocumentDirty => _control.IsDirty;

    protected override void LoadDocument(string path, bool isReload)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _control.LoadFile(path);
    }

    protected override void SaveDocument(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _control.SaveFile(path);
    }

    protected override void OnFilePathChanged(string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _control.UpdateFilePath(path);
    }
}
