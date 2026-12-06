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
/// 自定义编辑器打开的文件在 VS 外面被改、被删之后的提示，照 VS 对 .cs 的做法：
/// VS 在前台时才问（在别的程序里改完、切回 VS 时问）；几个文件一起改时逐个问，可以选"全部是 / 全部否"；
/// 选项"工具 &gt; 选项 &gt; 环境 &gt; 文档"里关掉"检测在环境外部何时更改了文件"时不问，
/// 勾了"如果没有未保存的更改，则重新加载已修改的文件"且编辑器里没有没存的改动时直接重新载入。
/// </summary>
internal static class ExternalChangePrompt
{
    private const string Title = "File Modification Detected";

    // 读文件出 IO 错误时每次等 300 毫秒再试，最多 10 次（约 3 秒），之后按"改了"处理。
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

    // 别的程序存一个文件常连着发好几条通知，等 300 毫秒没有新通知再处理。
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

        // 问的时候又来的通知。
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
            // 文件已经不在盘上，编辑器里的内容是唯一的一份。Esc 和 × 也要当成"留着"，
            // 否则误按一下 Esc 就会丢掉全部没存的修改。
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
            // 读不到选项时按 VS 的默认值：检测、问。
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
            // Esc 要触发的是 escapeAnswer 对应的按钮，不能固定让"No"当取消键，否则 Esc 又会变成 No。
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

        /// <summary>按钮的结果；关掉对话框（Esc、标题栏的 ×）时是构造时指定的 escapeAnswer。</summary>
        public Answer Result { get; private set; }

        private Button CreateButton(string label, Answer answer, bool isDefault = false, bool isCancel = false)
        {
            // 和其它对话框一样用 CradleDialogButtonStyle。它的 ContentPresenter 不认下划线，
            // 所以文字放进 AccessText，"_Yes" 照样是 Alt+Y。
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
