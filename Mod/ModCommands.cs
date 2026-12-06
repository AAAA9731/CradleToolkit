using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.IO;
using System.Xml;
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Task = System.Threading.Tasks.Task;

namespace CradleToolkit.Mod;

/// <summary>
/// 模组项目的两个命令：打开 Main.cminfo 的编辑页，以及 Export .cmod。各有两处入口：项目右键菜单（只在模组项目上显示），
/// 以及菜单栏的 CradleToolkit 菜单（作用于选中的模组项目；没选中时解决方案里只有一个模组项目就用它）。
/// 另外，新建的模组项目还不知道游戏在哪时直接打开它的编辑页。
/// </summary>
internal static class ModCommands
{
    public static readonly Guid CommandSet = new("1ba8fc7a-877c-43a5-8937-e1ed1b2dacea");
    public const int SettingsMenuId = 0x0110;
    public const int ExportMenuId = 0x0111;
    public const int SettingsContextId = 0x0112;
    public const int ExportContextId = 0x0113;

    // DTE 的事件对象要一直留着引用，被回收后事件就不再触发。
    static SolutionEvents? solutionEvents;

    // 每个项目每次启动 VS 最多自动弹一次。
    static readonly HashSet<string> prompted = new(StringComparer.OrdinalIgnoreCase);

    public static async Task InitializeAsync(AsyncPackage package)
    {
        await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
        if (await package.GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)
        {
            commands.AddCommand(new MenuCommand((_, _) => Run(package, settings: true, fromContextMenu: false), new CommandID(CommandSet, SettingsMenuId)));
            commands.AddCommand(new MenuCommand((_, _) => Run(package, settings: false, fromContextMenu: false), new CommandID(CommandSet, ExportMenuId)));
            AddContextCommand(commands, package, SettingsContextId, settings: true);
            AddContextCommand(commands, package, ExportContextId, settings: false);
        }

        if (Dte() is { } dte)
        {
            solutionEvents = dte.Events.SolutionEvents;
            solutionEvents.ProjectAdded += project => PromptIfNeeded(package, ModProject.From(project), justAdded: true);

            // 没开解决方案时新建项目，本包要等解决方案建好才加载，那时 ProjectAdded 已经错过了；
            // 加载时把刚从模板建出来的模组项目（Main.cminfo 是几分钟内创建的）补问一次。
            foreach (ModProject mod in ModProject.All(dte))
            {
                PromptIfNeeded(package, mod, justAdded: false);
            }
        }
    }

    static void AddContextCommand(OleMenuCommandService commands, AsyncPackage package, int id, bool settings)
    {
        var command = new OleMenuCommand((_, _) => Run(package, settings, fromContextMenu: true), new CommandID(CommandSet, id));
        command.BeforeQueryStatus += (sender, _) =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (sender is OleMenuCommand menuCommand)
            {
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
                        ? "This solution has no CradleLoader mod project (a project with Main.cminfo in its root).\n\nCreate one with File > New > Project > CradleLoader Mod."
                        : "This solution has several mod projects. Select one in Solution Explorer first.",
                    settings ? "CradleLoader Mod Info" : "Export .cmod",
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
    /// 新建（或加进解决方案）的模组项目还不知道游戏在哪时，直接打开它的编辑页，免得第一次编译就报错。
    /// justAdded 为 false 时只认刚从模板建出来的项目，打开已有的项目不弹。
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
        // 模板的 Id 取自项目名，项目名带中文等非 ASCII 字符时 Id 不合法，第一次编译就会失败；
        // 这时换成合法的默认 Id，并且一定打开编辑页让作者看到新 Id，不管游戏目录有没有找到。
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
                // 等模板把文件打开、项目加载完再弹。
                await Task.Delay(1000, package.DisposalToken);
                await package.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);
                OpenInfo(package, mod);
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    /// <summary>Main.cminfo 的 Id 不合法时换成 <see cref="ModRules.SuggestId"/> 的结果并存回去；换了返回 true。读不了或存不了时不动文件，返回 false。</summary>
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

    /// <summary>打开 Main.cminfo 的编辑页；文件不在（比如被删了）就问要不要生成。</summary>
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
