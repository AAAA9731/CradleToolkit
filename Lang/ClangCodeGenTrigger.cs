using EnvDTE;
using Microsoft.VisualStudio.Shell;
using VSLangProj;

namespace CradleToolkit.Lang
{
    /// <summary>
    /// 存盘之后自动跑一遍代码生成：等价于在解决方案资源管理器里对这个 .clang 文件点
    /// Run Custom Tool，和 <c>CradleToolkitPackage.RunCustomTool</c> 是同一件事，入口在表格编辑器的保存流程里，
    /// 结果显示在编辑器的状态栏。
    /// </summary>
    internal static class ClangCodeGenTrigger
    {
        /// <summary>
        /// 跑代码生成。返回是否真的跑了：用"文件 &gt; 打开"打开的解决方案外的 .clang 在项目里
        /// 找不到对应的 ProjectItem，也就没有 Custom Tool 可跑（调用方据此给用户不同的提示）。
        /// </summary>
        public static bool RunCustomTool(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return false;

            ThreadHelper.ThrowIfNotOnUIThread();

            if (Package.GetGlobalService(typeof(DTE)) is not DTE dte) return false;

            ProjectItem item = dte.Solution?.FindProjectItem(filePath);
            if (item?.Object is not VSProjectItem vsProjectItem) return false;

            vsProjectItem.RunCustomTool();
            return true;
        }
    }
}
