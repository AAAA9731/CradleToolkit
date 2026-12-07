using Microsoft.VisualStudio;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace CradleToolkit.Editors;

/// <summary>
/// Prompt shown after a file open in a custom editor is changed or deleted outside VS, following what VS does for .cs:
/// asks only while VS is in the foreground (when switching back to VS after editing in another program); when several files change, asks about each one, with "Yes to All / No to All";
/// does not ask when "Detect when file is changed outside the environment" is off in Tools &gt; Options &gt; Environment &gt; Documents,
/// and reloads directly when "Reload modified files unless there are unsaved changes" is checked and the editor has no unsaved changes.
/// </summary>
internal static class ExternalChangePrompt
{
    private const string Title = "File Modification Detected";

    // On an IO error while reading the file, wait 300 ms and retry, up to 10 times (about 3 seconds), then treat it as "changed".
    private const int MaxBusyRetries = 10;

    private static readonly List<CradleDocumentPane> pending = new();
    private static DispatcherTimer? timer;
    private static bool running;
    private static bool waitingForActivation;

    internal static void Queue(CradleDocumentPane pane)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!pending.Contains(pane))
            pending.Add(pane);
        Restart();
    }

    internal static void Forget(CradleDocumentPane pane) => pending.Remove(pane);

    // Another program saving a file often sends several notifications in a row; handle them once 300 ms pass with no new one.
    private static void Restart()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (timer == null)
        {
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(300) };
            timer.Tick += (_, _) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                Run();
            };
        }

        timer.Stop();
        timer.Start();
    }

    private static void Run()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        timer?.Stop();
        if (running || pending.Count == 0)
            return;
        if (!VsIsForeground())
        {
            WaitForActivation();
            return;
        }

        running = true;
        try
        {
            Process();
        }
        finally
        {
            running = false;
        }

        // Notifications that arrive while asking.
        if (pending.Count > 0)
            Restart();
    }

    private static void Process()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ReadOptions(out bool detect, out bool autoload);
        List<CradleDocumentPane> panes = pending.ToList();
        pending.Clear();
        if (!detect)
            return;

        var deleted = new List<CradleDocumentPane>();
        var changed = new List<CradleDocumentPane>();
        foreach (CradleDocumentPane pane in panes.Where(p => !p.IsClosed))
        {
            DiskState state = pane.CompareWithDisk();
            if (state == DiskState.Busy && ++pane.BusyRetries <= MaxBusyRetries)
            {
                pending.Add(pane);
                continue;
            }

            pane.BusyRetries = 0;
            if (state == DiskState.Deleted)
                deleted.Add(pane);
            else if (state == DiskState.Changed || state == DiskState.Busy)
                changed.Add(pane);
        }

        foreach (CradleDocumentPane pane in deleted)
        {
            string message = pane.FilePath + "\n\nThis file has been deleted or moved outside of the editor.\nDo you want to keep it open in the editor?";
            // The file is no longer on disk, so the editor content is the only copy. Esc and × must also count as "keep",
            // otherwise one accidental Esc would discard all unsaved changes.
            if (Ask(message, offerAll: false, escapeAnswer: Answer.Yes) == Answer.Yes)
                pane.KeepEditorVersion();
            else
                pane.CloseWithoutSaving();
        }

        List<CradleDocumentPane> asking = changed.Where(p => p.HasUnsavedChanges || !autoload).ToList();
        foreach (CradleDocumentPane pane in changed.Except(asking))
            pane.ReloadFromDisk();

        bool? all = null;
        for (int i = 0; i < asking.Count; i++)
        {
            CradleDocumentPane pane = asking[i];
            if (pane.IsClosed)
                continue;

            bool reload;
            if (all.HasValue)
            {
                reload = all.Value;
            }
            else
            {
                string message = pane.HasUnsavedChanges
                    ? pane.FilePath + "\n\nThis file has unsaved changes inside this editor and has been changed externally.\nDo you want to reload it and lose the changes made in this editor?"
                    : pane.FilePath + "\n\nThis file has been modified outside of the editor.\nDo you want to reload it?";
                Answer answer = Ask(message, offerAll: asking.Count - i > 1);
                reload = answer == Answer.Yes || answer == Answer.YesToAll;
                if (answer == Answer.YesToAll || answer == Answer.NoToAll)
                    all = reload;
            }

            if (reload)
                pane.ReloadFromDisk();
            else
                pane.KeepEditorVersion();
        }
    }

    private static void ReadOptions(out bool detect, out bool autoload)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        detect = true;
        autoload = false;
        try
        {
            if (Package.GetGlobalService(typeof(EnvDTE.DTE)) is EnvDTE.DTE dte)
            {
                EnvDTE.Properties properties = dte.get_Properties("Environment", "Documents");
                detect = (bool)properties.Item("DetectFileChangesOutsideIDE").Value;
                autoload = (bool)properties.Item("AutoloadExternalChanges").Value;
            }
        }
        catch (Exception ex) when (!ErrorHandler.IsCriticalException(ex))
        {
            // If the options cannot be read, use the VS defaults: detect, and ask.
        }
    }

    private static bool VsIsForeground()
    {
        IntPtr window = GetForegroundWindow();
        return window != IntPtr.Zero
            && GetWindowThreadProcessId(window, out uint processId) != 0
            && processId == (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
    }

    private static void WaitForActivation()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (waitingForActivation)
            return;
        if (Application.Current is not Application app)
        {
            Restart();
            return;
        }

        waitingForActivation = true;
        app.Activated += OnActivated;
    }

    private static void OnActivated(object sender, EventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ((Application)sender).Activated -= OnActivated;
        waitingForActivation = false;
        Restart();
    }

    private static Answer Ask(string message, bool offerAll, Answer escapeAnswer = Answer.No)
    {
        var dialog = new PromptDialog(message, offerAll, escapeAnswer);
        dialog.ShowModal();
        return dialog.Result;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    private enum Answer
    {
        Yes,
        YesToAll,
        No,
        NoToAll,
    }

    private sealed class PromptDialog : DialogWindow
    {
        public PromptDialog(string message, bool offerAll, Answer escapeAnswer)
        {
            Result = escapeAnswer;
            Title = ExternalChangePrompt.Title;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            CradleTheme.Apply(this);
            SetResourceReference(BackgroundProperty, EnvironmentColors.ToolWindowBackgroundBrushKey);

            var text = new TextBlock
            {
                Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 560, Margin = new Thickness(0, 0, 0, 16),
                Style = CradleTheme.Style("CradleTextStyle"),
            };

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            // Esc must trigger the button for escapeAnswer; "No" cannot be fixed as the cancel button, or Esc would become No again.
            buttons.Children.Add(CreateButton("_Yes", Answer.Yes, isDefault: true, isCancel: escapeAnswer == Answer.Yes));
            if (offerAll)
                buttons.Children.Add(CreateButton("Yes to _All", Answer.YesToAll));
            buttons.Children.Add(CreateButton("_No", Answer.No, isCancel: escapeAnswer == Answer.No));
            if (offerAll)
                buttons.Children.Add(CreateButton("N_o to All", Answer.NoToAll));

            var root = new StackPanel { Margin = new Thickness(20, 16, 20, 16) };
            root.Children.Add(text);
            root.Children.Add(buttons);
            Content = root;
        }

        /// <summary>The button result; when the dialog is closed (Esc, the × on the title bar), it is the escapeAnswer given to the constructor.</summary>
        public Answer Result { get; private set; }

        private Button CreateButton(string label, Answer answer, bool isDefault = false, bool isCancel = false)
        {
            // Uses CradleDialogButtonStyle like other dialogs. Its ContentPresenter ignores underscores,
            // so the text goes into an AccessText and "_Yes" is still Alt+Y.
            var button = new Button
            {
                Content = new AccessText { Text = label },
                Margin = new Thickness(8, 0, 0, 0), IsDefault = isDefault, IsCancel = isCancel,
                Style = CradleTheme.Style("CradleDialogButtonStyle"),
            };
            button.Click += (_, _) =>
            {
                Result = answer;
                DialogResult = true;
            };
            return button;
        }
    }
}
