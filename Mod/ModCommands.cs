using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.IO;
using System.Xml;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using CradleToolkit.Localization;
using Task = System.Threading.Tasks.Task;

namespace CradleToolkit.Mod;

/// <summary>
/// The two mod project commands: open the Main.cminfo editor page, and Export .cmod. Each has two entry points: the project context menu (shown only on mod projects)
/// and the CradleToolkit menu on the menu bar (acts on the selected mod project; with nothing selected, uses the only mod project in the solution).
/// Also, a new mod project that does not know where the game is opens its editor page right away.
/// </summary>
internal static class ModCommands
{
    public static readonly Guid CommandSet = new("1ba8fc7a-877c-43a5-8937-e1ed1b2dacea");
    public const int SettingsMenuId = 0x0110;
    public const int ExportMenuId = 0x0111;
    public const int SettingsContextId = 0x0112;
    public const int ExportContextId = 0x0113;

    // Keep references to DTE event objects; once collected, the events stop firing.
    static SolutionEvents? solutionEvents;

    // At most one automatic popup per project per VS session.
    static readonly HashSet<string> prompted = new(StringComparer.OrdinalIgnoreCase);

    public static async Task InitializeAsync(AsyncPackage package)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
        if (await package.GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)
        {
            commands.AddCommand(MainMenuCommand(package, SettingsMenuId, settings: true));
            commands.AddCommand(MainMenuCommand(package, ExportMenuId, settings: false));
            AddContextCommand(commands, package, SettingsContextId, settings: true);
            AddContextCommand(commands, package, ExportContextId, settings: false);
        }

        if (Dte() is { } dte)
        {
            solutionEvents = dte.Events.SolutionEvents;
            solutionEvents.ProjectAdded += project => PromptIfNeeded(package, ModProject.From(project), justAdded: true);

            // When a project is created with no solution open, this package loads only after the solution is created, by which time ProjectAdded has been missed;
            // on load, ask once more for mod projects just created from the template (Main.cminfo created within the last few minutes).
            foreach (ModProject mod in ModProject.All(dte))
            {
                PromptIfNeeded(package, mod, justAdded: false);
            }
        }
    }

    /// <summary>
    /// Main menu command. Menu text follows the UI language through Strings (the buttons have TextChanges); the .vsct text is the English
    /// shown until this package loads, since the VSSDK builds only one command table.
    /// </summary>
    static OleMenuCommand MainMenuCommand(AsyncPackage package, int id, bool settings)
    {
        var command = new OleMenuCommand((_, _) => Run(package, settings, fromContextMenu: false), new CommandID(CommandSet, id));
        command.BeforeQueryStatus += (sender, _) =>
        {
            if (sender is OleMenuCommand menuCommand) menuCommand.Text = settings ? Strings.Mod_MenuModInfo : Strings.Mod_MenuExportCmod;
        };
        return command;
    }

    static void AddContextCommand(OleMenuCommandService commands, AsyncPackage package, int id, bool settings)
    {
        var command = new OleMenuCommand((_, _) => Run(package, settings, fromContextMenu: true), new CommandID(CommandSet, id));
        command.BeforeQueryStatus += (sender, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (sender is OleMenuCommand menuCommand)
            {
                menuCommand.Text = settings ? Strings.Mod_MenuCradleLoaderModInfo : Strings.Mod_MenuExportCmod;
                bool visible = Dte() is { } dte && ModProject.Selected(dte) != null;
                menuCommand.Visible = visible;
                menuCommand.Enabled = visible;
            }
        };
        commands.AddCommand(command);
    }

    static void Run(AsyncPackage package, bool settings, bool fromContextMenu)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (Dte() is not { } dte)
        {
            return;
        }

        ModProject? project = ModProject.Selected(dte);
        if (project == null && !fromContextMenu)
        {
            var all = ModProject.All(dte);
            if (all.Count == 1)
            {
                project = all[0];
            }
            else
            {
                VsShellUtilities.ShowMessageBox(package,
                    all.Count == 0
                        ? Strings.Mod_ThisSolutionHasNoCradleLoaderMod
                        : Strings.Mod_ThisSolutionHasSeveralModProjects,
                    settings ? Strings.Mod_CradleLoaderModInfo : Strings.Mod_ExportCmod,
                    OLEMSGICON.OLEMSGICON_INFO, OLEMSGBUTTON.OLEMSGBUTTON_OK, OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_FIRST);
                return;
            }
        }

        if (project == null)
        {
            return;
        }

        if (settings)
        {
            OpenInfo(package, project);
        }
        else
        {
            CmodExporter.Export(package, project);
        }
    }

    /// <summary>
    /// When a new (or newly added) mod project does not know where the game is, opens its editor page right away so the first build does not fail.
    /// When justAdded is false, only projects just created from the template count; opening an existing project shows nothing.
    /// </summary>
    static void PromptIfNeeded(AsyncPackage package, ModProject? mod, bool justAdded)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (mod == null || prompted.Contains(mod.ProjectFile))
        {
            return;
        }
        if (!justAdded && !(File.Exists(mod.InfoPath) && DateTime.Now - File.GetCreationTime(mod.InfoPath) < TimeSpan.FromMinutes(5)))
        {
            return;
        }

        prompted.Add(mod.ProjectFile);
        // The template's Id comes from the project name; when the name has non-ASCII characters (e.g. Chinese) the Id is invalid and the first build fails;
        // then switch to a valid default Id and always open the editor page so the author sees the new Id, whether or not the game folder was found.
        bool repairedId = RepairFreshId(mod);
        mod.EnsureResFolder();
        if (!repairedId && mod.ResolveGameDir(out _, out _) != null)
        {
            return;
        }

        _ = package.JoinableTaskFactory.RunAsync(async () =>
        {
            try
            {
                // Wait until the template has opened its files and the project has loaded before showing the page.
                await Task.Delay(1000, package.DisposalToken);
                await package.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
                OpenInfo(package, mod);
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    /// <summary>Replaces an invalid Id in Main.cminfo with the result of <see cref="ModRules.SuggestId"/> and saves it; returns true when replaced. Leaves the file alone and returns false when it cannot be read or saved.</summary>
    static bool RepairFreshId(ModProject mod)
    {
        ModAbout? about;
        try
        {
            about = ModAbout.Load(mod.InfoPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or FormatException)
        {
            return false;
        }

        if (about == null || ModRules.CheckId(about.Id) == null)
        {
            return false;
        }

        about.Id = ModRules.SuggestId(mod.Name);
        try
        {
            about.Save(mod.InfoPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        return true;
    }

    /// <summary>Opens the Main.cminfo editor page; when the file is missing (e.g. deleted), asks whether to create it.</summary>
    internal static void OpenInfo(AsyncPackage package, ModProject project)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (File.Exists(project.InfoPath))
        {
            VsShellUtilities.OpenDocument(package, project.InfoPath);
        }
        else
        {
            ModInfoGuard.AskAndCreate(package, project);
        }
    }

    static DTE2? Dte()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        return Package.GetGlobalService(typeof(DTE)) as DTE2;
    }
}
