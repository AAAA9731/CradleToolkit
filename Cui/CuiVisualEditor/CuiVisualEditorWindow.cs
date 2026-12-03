using Microsoft.VisualStudio.Shell;
using System.Runtime.InteropServices;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    [Guid("C3D4E5F6-A7B8-4C5D-9E0F-1A2B3C4D5E6F")]
    public class CuiVisualEditorWindow : ToolWindowPane
    {
        public CuiVisualEditorWindow() : base(null)
        {
            this.Caption = "CUI Visual Editor";
            this.Content = new CuiVisualEditorControl(isToolWindowHost: true);
        }

        public CuiVisualEditorControl Control => Content as CuiVisualEditorControl;

        /// <summary>每次显示工具窗口时恢复启动覆盖层</summary>
        public void OnShown()
        {
            Control?.ShowStartOverlay();
        }
    }
}
