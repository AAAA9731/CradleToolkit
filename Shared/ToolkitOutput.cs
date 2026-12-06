using System;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace CradleToolkit;

/// <summary>
/// "CradleToolkit" 输出窗格和 VS 状态栏：Toolkit 自己做的自动改动、出的错都写在这里，作者在 Output 里看得到。
/// 不用 Debug.WriteLine 记录：它在 Release 版里整个被编译掉，作者完全看不到。
/// 任何线程都能调，写的时候切到 UI 线程。
/// </summary>
internal static class ToolkitOutput
{
    private const string PaneTitle = "CradleToolkit";

    private static readonly Guid PaneGuid = new("5f3c2a8e-7d41-4b6a-9e2f-1c0b8d7a6e53");

    /// <summary>纯记录：Toolkit 成功做的自动改动（设 Id、建配套 .cs、改类名、改 .csproj 元数据）。</summary>
    internal static void Info(string message) => Post(string.Empty, message, statusBar: false);

    /// <summary>能自动恢复的问题：之后会再试，或结果不完整但项目还能用。</summary>
    internal static void Warning(string message) => Post("[warning] ", message, statusBar: false);

    /// <summary>要作者动手才能好的问题（比如要把 .cai 的 Build Action 改成 Embedded Resource）。写窗格，并在状态栏提示。</summary>
    internal static void Error(string message) => Post("[error] ", message, statusBar: true);

    private static void Post(string prefix, string message, bool statusBar)
    {
        if (ThreadHelper.CheckAccess())
        {
            WriteOnUiThread(prefix, message, statusBar);
            return;
        }

        // 不在 UI 线程：切到主线程再写，和 CradleToolkitPackage.RunLater 一样用 JoinableTaskFactory。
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
                status.SetText("CradleToolkit: " + firstLine + " (see Output > " + PaneTitle + ")");
            }
        }
        catch (Exception ex)
        {
            // 窗格本身写不出去时只能退回调试输出，这是唯一还留着的 Debug.WriteLine。
            System.Diagnostics.Debug.WriteLine("CradleToolkit: " + line + " (output pane failed: " + ex.Message + ")");
        }
    }
}
