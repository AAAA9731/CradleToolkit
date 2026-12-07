using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using CradleToolkit.Localization;

namespace CradleToolkit.Magic.DefinitionEditor;

/// <summary>
/// Editor factory for <c>.cmagic</c>. Double-clicking the file opens the definition editor instead of the XML text editor.
///
/// The editor has its own document buffer (<see cref="CmagicEditorPane"/> implements <c>IVsPersistDocData</c> /
/// <c>IPersistFileFormat</c>) instead of using a text editor buffer: the canonical <c>.cmagic</c> layout comes from the shared
/// <c>MagicDefinitionDocument.ToXml</c>, and a text buffer would only introduce a second layout.
/// To see the raw XML, use "Open With → XML Editor".
/// </summary>
[Guid(GuidString)]
public sealed class CmagicEditorFactory : IVsEditorFactory
{
    public const string GuidString = "ea93f7b3-cd65-4d74-b40f-d01b7e872b15";

    private ServiceProvider? serviceProvider;

    public int SetSite(Microsoft.VisualStudio.OLE.Interop.IServiceProvider psp)
    {
        serviceProvider = new ServiceProvider(psp);
        return VSConstants.S_OK;
    }

    public int Close() => VSConstants.S_OK;

    public int CreateEditorInstance(
        uint grfCreateDoc,
        string pszMkDocument,
        string pszPhysicalView,
        IVsHierarchy pvHier,
        uint itemid,
        IntPtr punkDocDataExisting,
        out IntPtr ppunkDocView,
        out IntPtr ppunkDocData,
        out string pbstrEditorCaption,
        out Guid pguidCmdUI,
        out int pgrfCDW)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        ppunkDocView = IntPtr.Zero;
        ppunkDocData = IntPtr.Zero;
        pbstrEditorCaption = string.Empty;
        pguidCmdUI = Guid.Empty;
        pgrfCDW = 0;

        // Don't take over when another editor already has the same document data open: the result of two buffers both writing is unpredictable.
        if (punkDocDataExisting != IntPtr.Zero)
        {
            return VSConstants.VS_E_INCOMPATIBLEDOCDATA;
        }

        var pane = new CmagicEditorPane();
        pane.LoadFile(pszMkDocument);

        ppunkDocView = Marshal.GetIUnknownForObject(pane);
        ppunkDocData = Marshal.GetIUnknownForObject(pane);
        pbstrEditorCaption = Strings.Magic_CradleLoaderMagicDefinition;

        return VSConstants.S_OK;
    }

    public int MapLogicalView(ref Guid rguidLogicalView, out string pbstrPhysicalView)
    {
        pbstrPhysicalView = string.Empty;

        if (rguidLogicalView == VSConstants.LOGVIEWID_Primary
            || rguidLogicalView == VSConstants.LOGVIEWID_Designer)
        {
            return VSConstants.S_OK;
        }

        return VSConstants.E_NOTIMPL;
    }
}
