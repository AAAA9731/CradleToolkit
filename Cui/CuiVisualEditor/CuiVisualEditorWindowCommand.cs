using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.ComponentModel.Design;
using Task = System.Threading.Tasks.Task;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    /// <summary>
    /// Command handler for opening the CUI Visual Editor tool window.
    /// </summary>
    internal sealed class CuiVisualEditorWindowCommand
    {
        public const int CommandId = 0x0101;

        public static readonly Guid CommandSet = new Guid("1ba8fc7a-877c-43a5-8937-e1ed1b2dacea");

        private readonly AsyncPackage _package;

        private CuiVisualEditorWindowCommand(AsyncPackage package, OleMenuCommandService commandService)
        {
            _package = package ?? throw new ArgumentNullException(nameof(package));
            if (commandService is null) throw new ArgumentNullException(nameof(commandService));

            commandService.AddCommand(new MenuCommand(Execute, new CommandID(CommandSet, CommandId)));
        }

        public static CuiVisualEditorWindowCommand Instance { get; private set; }

        public static async Task InitializeAsync(AsyncPackage package)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);

            OleMenuCommandService commandService = await package.GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
            Instance = new CuiVisualEditorWindowCommand(package, commandService);
        }

        private void Execute(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ToolWindowPane window = _package.FindToolWindow(typeof(CuiVisualEditorWindow), 0, true);
            if (window?.Frame is null)
                throw new NotSupportedException("Cannot create tool window");

            // 每次打开工具窗口都重新显示覆盖层（ToolWindow 实例是缓存的，必须手动恢复）
            if (window is CuiVisualEditorWindow cuiWindow)
                cuiWindow.OnShown();

            Microsoft.VisualStudio.ErrorHandler.ThrowOnFailure(((IVsWindowFrame)window.Frame).Show());
        }
    }
}
