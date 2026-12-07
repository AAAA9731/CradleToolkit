using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using CradleToolkit.Localization;

namespace CradleToolkit.Crafting;

/// <summary>Called by VS when a .cct is double-clicked; creates a <see cref="CctEditorPane"/>.</summary>
[Guid(GuidString)]
public sealed class CctEditorFactory : IVsEditorFactory
{
    public const string GuidString = "6b1f0c52-8e3a-4d1b-9a7e-2c5f4e8d3a91";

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

        var pane = new CctEditorPane();
        pane.LoadFile(documentPath);
        docView = Marshal.GetIUnknownForObject(pane);
        docData = Marshal.GetIUnknownForObject(pane);
        editorCaption = Strings.Crafting_CraftTable;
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
