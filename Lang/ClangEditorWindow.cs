using Microsoft.VisualStudio.Shell;
using System.Runtime.InteropServices;

namespace CradleToolkit.Lang
{
    /// <summary>
    /// .clang 表格编辑器的工具窗口入口（菜单栏 CradleToolkit &gt; CLang Localization Tool Window）。
    /// 和双击 .clang 打开的 <see cref="ClangEditorPane"/> 用的是同一个控件，区别只在于
    /// 工具窗口没有 VS 的文档持久化，要自己选文件、自己按"保存"。
    /// </summary>
    [Guid("D4E5F6A7-B8C9-4D5E-9F0A-2B3C4D5E6F7A")]
    public class ClangEditorWindow : ToolWindowPane
    {
        public ClangEditorWindow() : base(null)
        {
            this.Caption = "CLang Localization Editor";
            this.Content = new ClangEditorControl(isToolWindowHost: true);
        }

        public ClangEditorControl Control => Content as ClangEditorControl;

        /// <summary>每次显示工具窗口时恢复启动覆盖层</summary>
        public void OnShown()
        {
            Control?.ShowStartOverlay();
        }
    }
}
