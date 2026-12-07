using System;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using CradleToolkit.Localization;

namespace CradleToolkit;

/// <summary>
/// The "CradleToolkit" Output pane and the VS status bar: automatic changes the Toolkit makes and its errors are written here, where the author sees them in Output.
/// Not logged with Debug.WriteLine: it is compiled out of Release builds and the author never sees it.
/// Callable from any thread; switches to the UI thread to write.
/// </summary>
internal static class ToolkitOutput
{
    private const string PaneTitle = "CradleToolkit";

    private static readonly Guid PaneGuid = new("5f3c2a8e-7d41-4b6a-9e2f-1c0b8d7a6e53");

    /// <summary>Plain record: automatic changes the Toolkit made successfully (setting Id, creating the companion .cs, renaming classes, changing .csproj metadata).</summary>
    internal static void Info(string message) => Post(string.Empty, message, statusBar: false);

    /// <summary>Problems that recover on their own: retried later, or the result is incomplete but the project still works.</summary>
    internal static void Warning(string message) => Post("[warning] ", message, statusBar: false);

    /// <summary>Problems the author must fix (e.g. setting the Build Action of a .cai to Embedded Resource). Written to the pane, with a hint in the status bar.</summary>
    internal static void Error(string message) => Post("[error] ", message, statusBar: true);

    private static void Post(string prefix, string message, bool statusBar)
    {
        if (ThreadHelper.CheckAccess())
        {
            WriteOnUiThread(prefix, message, statusBar);
            return;
        }

        // Not on the UI thread: switch to the main thread before writing, using JoinableTaskFactory like CradleToolkitPackage.RunLater.
        ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
            WriteOnUiThread(prefix, message, statusBar);
        });
    }

    private static void WriteOnUiThread(string prefix, string message, bool statusBar)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string line = prefix + message;
        try
        {
            if (Package.GetGlobalService(typeof(SVsOutputWindow)) is IVsOutputWindow output)
            {
                Guid guid = PaneGuid;
                if (ErrorHandler.Failed(output.GetPane(ref guid, out IVsOutputWindowPane pane)) || pane == null)
                {
                    output.CreatePane(ref guid, PaneTitle, 1, 1);
                    output.GetPane(ref guid, out pane);
                }

                pane?.OutputStringThreadSafe(line + Environment.NewLine);
            }

            if (statusBar && Package.GetGlobalService(typeof(SVsStatusbar)) is IVsStatusbar status)
            {
                string firstLine = message.Split('\n')[0].Trim();
                status.SetText(Strings.Shared_CradleToolkit + firstLine + Strings.Shared_SeeOutput + PaneTitle + Strings.Shared_Symbol2);
            }
        }
        catch (Exception ex)
        {
            // When the pane itself cannot be written, fall back to debug output; this is the only remaining Debug.WriteLine.
            System.Diagnostics.Debug.WriteLine("CradleToolkit: " + line + " (output pane failed: " + ex.Message + ")");
        }
    }
}
