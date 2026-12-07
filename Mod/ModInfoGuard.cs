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
/// Guard for Main.cminfo at the project root. It holds the mod's Id, name and version, and a mod cannot be packed without it, so the solution does not allow deleting, renaming or moving it
/// (VS asks here before deleting or renaming); mod projects missing it are offered to create one. Only works inside VS; deleting the file in Explorer cannot be stopped,
/// and the build then reports "Main.cminfo not found".
/// </summary>
internal static class ModInfoGuard
{
    const string Title = "CradleLoader Mod Info";
    const string KeepReason = "Main.cminfo holds the mod's Id, name and version; a CradleLoader mod project needs exactly this one file at its root.";

    // Ask "create it?" only once per project per VS session, so it does not pop up every time the solution opens.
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

        // Keep a reference to the subscriber, otherwise the object may already be collected when VS calls back.
        var listener = new ProjectDocumentsSink();
        sink = listener;
        if (ErrorHandler.Succeeded(tracker.AdviseTrackProjectDocumentsEvents(listener, out uint adviseCookie)))
        {
            cookie = adviseCookie;
        }
    }

    /// <summary>Unsubscribes when the package closes.</summary>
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
    /// Called when a solution opens or a project is added: asks whether to create Main.cminfo for mod projects missing it at the root, once per project per session.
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
    /// Asks whether to create Main.cminfo. If yes, writes a default one (Id from the project name, version 1.0.0), adds it to the project and opens it in the editor page. Returns whether it was created.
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

    // In SDK projects None items are included automatically, so do not add it again when already there; failing to add (unsupported project) does not affect the file itself, it just has to be added by hand later.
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

    /// <summary>Whether a file VS wants to delete or rename is a Main.cminfo to block (shows a dialog explaining why when blocked).</summary>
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

    /// <summary>Only delete and rename queries matter; all other events pass through.</summary>
    sealed class ProjectDocumentsSink : IVsTrackProjectDocumentsEvents2
    {
        public int OnQueryRemoveFiles(IVsProject pProject, int cFiles, string[] rgpszMkDocuments, VSQUERYREMOVEFILEFLAGS[] rgFlags,
            VSQUERYREMOVEFILERESULTS[] pSummaryResult, VSQUERYREMOVEFILERESULTS[] rgResults)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            bool blocked = false;
            // VS sometimes passes no result array (query only), and the list itself may be empty: both are treated as optional.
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
            // VS sometimes passes no result array (query only), and the list itself may be empty: both are treated as optional.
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
