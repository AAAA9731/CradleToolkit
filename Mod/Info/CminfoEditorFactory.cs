using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using CradleToolkit.Localization;

namespace CradleToolkit.Mod.Info;

/// <summary>Editor factory for opening .cminfo (Main.cminfo at the project root, and others elsewhere, which are read-only).</summary>
[Guid(GuidString)]
public sealed class CminfoEditorFactory : IVsEditorFactory
{
    public const string GuidString = "45cc9bd4-4191-466f-bbb2-abe321127343";

    public int SetSite(Microsoft.VisualStudio.OLE.Interop.IServiceProvider serviceProvider) => VSConstants.S_OK;

    public int Close() => VSConstants.S_OK;

    public int CreateEditorInstance(
        uint createFlags,
        string documentPath,
        string physicalView,
        IVsHierarchy hierarchy,
        uint itemId,
        IntPtr existingDocData,
        out IntPtr docView,
        out IntPtr docData,
        out string editorCaption,
        out Guid commandUi,
        out int createDocumentWindowFlags)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        docView = IntPtr.Zero;
        docData = IntPtr.Zero;
        editorCaption = string.Empty;
        commandUi = Guid.Empty;
        createDocumentWindowFlags = 0;

        if (existingDocData != IntPtr.Zero)
        {
            return VSConstants.VS_E_INCOMPATIBLEDOCDATA;
        }

        var pane = new CminfoEditorPane();
        pane.LoadFile(documentPath);
        docView = Marshal.GetIUnknownForObject(pane);
        docData = Marshal.GetIUnknownForObject(pane);
        editorCaption = Strings.Mod_ModInfo2;
        return VSConstants.S_OK;
    }

    public int MapLogicalView(ref Guid logicalView, out string physicalView)
    {
        physicalView = string.Empty;
        return logicalView == VSConstants.LOGVIEWID_Primary || logicalView == VSConstants.LOGVIEWID_Designer
            ? VSConstants.S_OK
            : VSConstants.E_NOTIMPL;
    }
}
