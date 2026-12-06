using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using EnvDTE;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Task = System.Threading.Tasks.Task;

namespace CradleToolkit.Mod;

/// <summary>
/// 项目根目录的 Main.cminfo 的守卫。它是模组的 Id、名字、版本，模组少了它就没法打包，所以在解决方案里不让删、改名、移走
/// （VS 的删除、重命名先问这里）；缺了的模组项目提示生成。只在 VS 里起作用，资源管理器里直接删文件拦不住，
/// 那时构建会报 "Main.cminfo not found"。
/// </summary>
internal static class ModInfoGuard
{
    const string Title = "CradleLoader Mod Info";
    const string KeepReason = "Main.cminfo holds the mod's Id, name and version; a CradleLoader mod project needs exactly this one file at its root.";

    // 每个项目每次 VS 会话只问一次"要不要生成"，免得每次打开解决方案都弹。
    static readonly HashSet<string> asked = new(StringComparer.OrdinalIgnoreCase);

    static AsyncPackage? package;
    static IVsTrackProjectDocuments2? tracker;
    static ProjectDocumentsSink? sink;
    static uint cookie;

    public static async Task InitializeAsync(AsyncPackage asyncPackage)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(asyncPackage.DisposalToken);
        package = asyncPackage;
        tracker = await asyncPackage.GetServiceAsync(typeof(SVsTrackProjectDocuments)) as IVsTrackProjectDocuments2;
        if (tracker == null)
        {
            return;
        }

        // 订阅者要一直留着引用，否则 VS 回调时对象可能已经被回收。
        var listener = new ProjectDocumentsSink();
        sink = listener;
        if (ErrorHandler.Succeeded(tracker.AdviseTrackProjectDocumentsEvents(listener, out uint adviseCookie)))
        {
            cookie = adviseCookie;
        }
    }

    /// <summary>包关掉时退订。</summary>
    public static void Shutdown()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (tracker != null && cookie != 0)
        {
            tracker.UnadviseTrackProjectDocumentsEvents(cookie);
        }

        cookie = 0;
        tracker = null;
        sink = null;
        package = null;
    }

    /// <summary>
    /// 打开解决方案、加项目时调用：根目录没有 Main.cminfo 的模组项目问一句要不要生成，同一个项目一次会话只问一次。
    /// </summary>
    internal static void CheckProjects(AsyncPackage asyncPackage, IEnumerable<ModProject> projects)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        foreach (ModProject project in projects)
        {
            if (File.Exists(project.InfoPath) || !asked.Add(project.ProjectFile))
            {
                continue;
            }

            AskAndCreate(asyncPackage, project);
        }
    }

    /// <summary>
    /// 问一句要不要生成 Main.cminfo。要的话写一份默认的（Id 取项目名，版本 1.0.0），加进项目，在编辑页里打开。返回是否生成了。
    /// </summary>
    internal static bool AskAndCreate(AsyncPackage asyncPackage, ModProject project)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        int answer = VsShellUtilities.ShowMessageBox(asyncPackage,
            $"{project.Name} has no Main.cminfo (the mod's Id, name and version). Create it now?",
            Title, OLEMSGICON.OLEMSGICON_QUERY, OLEMSGBUTTON.OLEMSGBUTTON_YESNO, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
        if (answer != 6)
        {
            return false;
        }

        var about = new ModAbout { Id = ModRules.SuggestId(project.Name), Version = "1.0.0", Name = project.Name };
        about.Save(project.InfoPath);
        if (project.Project != null)
        {
            AddToProject(project.Project, project.InfoPath);
        }

        VsShellUtilities.OpenDocument(asyncPackage, project.InfoPath);
        return true;
    }

    // SDK 项目里 None 项是自动包含的，已经在里面就不再加；加不进去（项目不支持）也不影响文件本身，只是下次还得手动加。
    static void AddToProject(Project project, string path)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            foreach (ProjectItem item in project.ProjectItems)
            {
                if (string.Equals(item.Name, ModProject.InfoFileName, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            project.ProjectItems.AddFromFile(path);
        }
        catch (COMException)
        {
        }
    }

    /// <summary>VS 要删、要改名的文件是不是要拦下的 Main.cminfo（拦下时弹框说明原因）。</summary>
    internal static bool IsProtected(string path) => ModProject.IsProjectInfoFile(path);

    static void ShowKeepReason()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (package == null)
        {
            return;
        }

        VsShellUtilities.ShowMessageBox(package, KeepReason, Title,
            OLEMSGICON.OLEMSGICON_WARNING, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
    }

    /// <summary>只关心删除、改名的查询，其它事件都直接放行。</summary>
    sealed class ProjectDocumentsSink : IVsTrackProjectDocumentsEvents2
    {
        public int OnQueryRemoveFiles(IVsProject pProject, int cFiles, string[] rgpszMkDocuments, VSQUERYREMOVEFILEFLAGS[] rgFlags,
            VSQUERYREMOVEFILERESULTS[] pSummaryResult, VSQUERYREMOVEFILERESULTS[] rgResults)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            bool blocked = false;
            // VS 有时不给结果数组（只问不收结果），名单本身也可能为空：都按可选处理。
            for (int i = 0; i < cFiles && rgpszMkDocuments != null && i < rgpszMkDocuments.Length; i++)
            {
                bool protectedFile = IsProtected(rgpszMkDocuments[i]);
                if (rgResults != null && i < rgResults.Length)
                {
                    rgResults[i] = protectedFile
                        ? VSQUERYREMOVEFILERESULTS.VSQUERYREMOVEFILERESULTS_RemoveNotOK
                        : VSQUERYREMOVEFILERESULTS.VSQUERYREMOVEFILERESULTS_RemoveOK;
                }

                blocked |= protectedFile;
            }

            if (pSummaryResult != null && pSummaryResult.Length > 0)
            {
                pSummaryResult[0] = blocked
                    ? VSQUERYREMOVEFILERESULTS.VSQUERYREMOVEFILERESULTS_RemoveNotOK
                    : VSQUERYREMOVEFILERESULTS.VSQUERYREMOVEFILERESULTS_RemoveOK;
            }
            if (blocked)
            {
                ShowKeepReason();
            }

            return VSConstants.S_OK;
        }

        public int OnQueryRenameFiles(IVsProject pProject, int cFiles, string[] rgszMkOldNames, string[] rgszMkNewNames, VSQUERYRENAMEFILEFLAGS[] rgflags,
            VSQUERYRENAMEFILERESULTS[] pSummaryResult, VSQUERYRENAMEFILERESULTS[] rgResults)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            bool blocked = false;
            // VS 有时不给结果数组（只问不收结果），名单本身也可能为空：都按可选处理。
            for (int i = 0; i < cFiles && rgszMkOldNames != null && i < rgszMkOldNames.Length; i++)
            {
                bool protectedFile = IsProtected(rgszMkOldNames[i]);
                if (rgResults != null && i < rgResults.Length)
                {
                    rgResults[i] = protectedFile
                        ? VSQUERYRENAMEFILERESULTS.VSQUERYRENAMEFILERESULTS_RenameNotOK
                        : VSQUERYRENAMEFILERESULTS.VSQUERYRENAMEFILERESULTS_RenameOK;
                }

                blocked |= protectedFile;
            }

            if (pSummaryResult != null && pSummaryResult.Length > 0)
            {
                pSummaryResult[0] = blocked
                    ? VSQUERYRENAMEFILERESULTS.VSQUERYRENAMEFILERESULTS_RenameNotOK
                    : VSQUERYRENAMEFILERESULTS.VSQUERYRENAMEFILERESULTS_RenameOK;
            }
            if (blocked)
            {
                ShowKeepReason();
            }

            return VSConstants.S_OK;
        }

        public int OnQueryAddFiles(IVsProject pProject, int cFiles, string[] rgpszMkDocuments, VSQUERYADDFILEFLAGS[] rgFlags,
            VSQUERYADDFILERESULTS[] pSummaryResult, VSQUERYADDFILERESULTS[] rgResults) => VSConstants.S_OK;

        public int OnAfterAddFilesEx(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSADDFILEFLAGS[] rgFlags) => VSConstants.S_OK;

        public int OnAfterAddDirectoriesEx(int cProjects, int cDirectories, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSADDDIRECTORYFLAGS[] rgFlags) => VSConstants.S_OK;

        public int OnAfterRemoveFiles(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSREMOVEFILEFLAGS[] rgFlags) => VSConstants.S_OK;

        public int OnAfterRemoveDirectories(int cProjects, int cDirectories, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, VSREMOVEDIRECTORYFLAGS[] rgFlags) => VSConstants.S_OK;

        public int OnAfterRenameFiles(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgszMkOldNames, string[] rgszMkNewNames, VSRENAMEFILEFLAGS[] rgFlags) => VSConstants.S_OK;

        public int OnQueryRenameDirectories(IVsProject pProject, int cDirs, string[] rgszMkOldNames, string[] rgszMkNewNames, VSQUERYRENAMEDIRECTORYFLAGS[] rgflags,
            VSQUERYRENAMEDIRECTORYRESULTS[] pSummaryResult, VSQUERYRENAMEDIRECTORYRESULTS[] rgResults) => VSConstants.S_OK;

        public int OnAfterRenameDirectories(int cProjects, int cDirs, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgszMkOldNames, string[] rgszMkNewNames, VSRENAMEDIRECTORYFLAGS[] rgflags) => VSConstants.S_OK;

        public int OnQueryAddDirectories(IVsProject pProject, int cDirectories, string[] rgpszMkDocuments, VSQUERYADDDIRECTORYFLAGS[] rgFlags,
            VSQUERYADDDIRECTORYRESULTS[] pSummaryResult, VSQUERYADDDIRECTORYRESULTS[] rgResults) => VSConstants.S_OK;

        public int OnQueryRemoveDirectories(IVsProject pProject, int cDirectories, string[] rgpszMkDocuments, VSQUERYREMOVEDIRECTORYFLAGS[] rgFlags,
            VSQUERYREMOVEDIRECTORYRESULTS[] pSummaryResult, VSQUERYREMOVEDIRECTORYRESULTS[] rgResults) => VSConstants.S_OK;

        public int OnAfterSccStatusChanged(int cProjects, int cFiles, IVsProject[] rgpProjects, int[] rgFirstIndices, string[] rgpszMkDocuments, uint[] rgdwSccStatus) => VSConstants.S_OK;
    }
}
