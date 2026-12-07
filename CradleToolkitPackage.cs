using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.TextTemplating.VSHost;
using CradleToolkit.Addons.DefinitionEditor;
using CradleToolkit.Addons.Generation;
using CradleToolkit.Addons.ProjectSystem;
using CradleToolkit.AI.BehaviorEditor;
using CradleToolkit.AI.Npc;
using CradleToolkit.AI.Generation;
using CradleToolkit.Lang;
using CradleToolkit.Magic;
using CradleToolkit.Magic.DefinitionEditor;
using CradleToolkit.Magic.Generation;
using CradleToolkit.Map.Connections;
using CradleToolkit.Map.Editor;
using CradleToolkit.Map.Generation;
using CradleToolkit.Mod;
using CradleToolkit.Mod.Info;
using CradleToolkit.Crafting;
using CradleToolkit.Particles.Generation;
using CradleToolkit.Particles.CEffectEditor;
using CradleToolkit.AI.Npc.Editor;
using CradleToolkit.Res.Cres;
using CradleToolkit.Cui.CuiVisualEditor;
using CradleToolkit.Map.ProjectSystem;
using CradleToolkit.Particles.ProjectSystem;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Threading;
using VSLangProj;

namespace CradleToolkit;

[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[ProvideAutoLoad(VSConstants.UICONTEXT.SolutionExists_string, PackageAutoLoadFlags.BackgroundLoad)]
[ProvideCodeGenerator(typeof(CradleCuiGenerator), CradleCuiGenerator.GeneratorName, "CradleToolkit .cui Source Generator", true)]
[ProvideCodeGenerator(typeof(CradleLangGenerator), CradleLangGenerator.GeneratorName, "CradleToolkit .clang Source Generator", true)]
[ProvideCodeGenerator(typeof(CradleMagicGenerator), CradleMagicGenerator.GeneratorName, "CradleToolkit Magic Source Generator", true)]
[ProvideCodeGenerator(typeof(CradleItemGenerator), CradleItemGenerator.GeneratorName, "CradleToolkit .citem Source Generator", true)]
[ProvideCodeGenerator(typeof(CradlePluginGenerator), CradlePluginGenerator.GeneratorName, "CradleToolkit .cplugin Source Generator", true)]
[ProvideCodeGenerator(typeof(CradleSkillGenerator), CradleSkillGenerator.GeneratorName, "CradleToolkit .cskill Source Generator", true)]
[ProvideCodeGenerator(typeof(CradleCEffectGenerator), CradleCEffectGenerator.GeneratorName, "CradleToolkit .ceffect Source Generator", true)]
[ProvideCodeGenerator(typeof(CradleCmapGenerator), CradleCmapGenerator.GeneratorName, "CradleToolkit .cmap Source Generator", true)]
[ProvideCodeGenerator(typeof(CradleCmapcGenerator), CradleCmapcGenerator.GeneratorName, "CradleToolkit .cmapc Source Generator", true)]
[ProvideCodeGenerator(typeof(CradleCnpcGenerator), CradleCnpcGenerator.GeneratorName, "CradleToolkit .cnpc Source Generator", true)]
[ProvideCodeGenerator(typeof(CradleCaiGenerator), CradleCaiGenerator.GeneratorName, "CradleToolkit .cai Source Generator", true)]
[ProvideCodeGenerator(typeof(CradleCresGenerator), CradleCresGenerator.GeneratorName, "CradleToolkit .cres Source Generator", true)]
[ProvideCodeGenerator(typeof(CradleCctGenerator), CradleCctGenerator.GeneratorName, "CradleToolkit .cct Source Generator", true)]
[Guid(PackageGuidString)]
[ProvideMenuResource("Menus.ctmenu", 1)]
[ProvideBindingPath]
[ProvideEditorFactory(typeof(CuiEditorFactory), 111)]
[ProvideEditorExtension(typeof(CuiEditorFactory), ".cui", 60)]
[ProvideEditorLogicalView(typeof(CuiEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
[ProvideEditorFactory(typeof(ClangEditorFactory), 112)]
[ProvideEditorExtension(typeof(ClangEditorFactory), ".clang", 60)]
[ProvideEditorLogicalView(typeof(ClangEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
[ProvideEditorFactory(typeof(CEffectEditorFactory), 113)]
[ProvideEditorExtension(typeof(CEffectEditorFactory), ".ceffect", 60)]
[ProvideEditorLogicalView(typeof(CEffectEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
[ProvideEditorFactory(typeof(CmagicEditorFactory), 114)]
[ProvideEditorExtension(typeof(CmagicEditorFactory), ".cmagic", 61)]
[ProvideEditorLogicalView(typeof(CmagicEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
[ProvideEditorFactory(typeof(CmapEditorFactory), 115)]
[ProvideEditorExtension(typeof(CmapEditorFactory), ".cmap", 70)]
[ProvideEditorLogicalView(typeof(CmapEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
[ProvideEditorFactory(typeof(CmapcEditorFactory), 119)]
[ProvideEditorExtension(typeof(CmapcEditorFactory), ".cmapc", 70)]
[ProvideEditorLogicalView(typeof(CmapcEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
[ProvideEditorFactory(typeof(AddonDefinitionEditorFactory), 116)]
[ProvideEditorExtension(typeof(AddonDefinitionEditorFactory), ".citem", 71)]
[ProvideEditorExtension(typeof(AddonDefinitionEditorFactory), ".cplugin", 71)]
[ProvideEditorExtension(typeof(AddonDefinitionEditorFactory), ".cskill", 71)]
[ProvideEditorLogicalView(typeof(AddonDefinitionEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
[ProvideEditorFactory(typeof(CaiEditorFactory), 117)]
[ProvideEditorExtension(typeof(CaiEditorFactory), ".cai", 70)]
[ProvideEditorLogicalView(typeof(CaiEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
[ProvideEditorFactory(typeof(CresEditorFactory), 118)]
[ProvideEditorExtension(typeof(CresEditorFactory), ".cres", 70)]
[ProvideEditorLogicalView(typeof(CresEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
[ProvideEditorFactory(typeof(CnpcEditorFactory), 120)]
[ProvideEditorExtension(typeof(CnpcEditorFactory), ".cnpc", 70)]
[ProvideEditorLogicalView(typeof(CnpcEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
[ProvideEditorFactory(typeof(CminfoEditorFactory), 121)]
[ProvideEditorExtension(typeof(CminfoEditorFactory), ".cminfo", 70)]
[ProvideEditorLogicalView(typeof(CminfoEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
[ProvideEditorFactory(typeof(CctEditorFactory), 122)]
[ProvideEditorExtension(typeof(CctEditorFactory), ".cct", 70)]
[ProvideEditorLogicalView(typeof(CctEditorFactory), VSConstants.LOGVIEWID.Designer_string)]
public sealed class CradleToolkitPackage : AsyncPackage
{
    public const string PackageGuidString =
        "b5bc69d9-3854-4b4a-97b1-9045e0a15d4d";

    private DTE2? _dte;
    private Events2? _events2;
    private ProjectItemsEvents? _projectItemsEvents;
    private DocumentEvents? _documentEvents;
    private SolutionEvents? _solutionEvents;

    // Static generation code uses this package's JoinableTaskFactory to queue delayed tasks: on shutdown VS waits for them to finish or cancel.
    private static CradleToolkitPackage? s_instance;

    protected override async Task InitializeAsync(
    CancellationToken cancellationToken,
    IProgress<ServiceProgressData> progress)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        s_instance = this;
        RegisterEditorFactory(new CuiEditorFactory());
        RegisterEditorFactory(new ClangEditorFactory());
        RegisterEditorFactory(new CEffectEditorFactory());
        RegisterEditorFactory(new CmagicEditorFactory());
        RegisterEditorFactory(new CmapEditorFactory());
        RegisterEditorFactory(new CmapcEditorFactory());
        RegisterEditorFactory(new AddonDefinitionEditorFactory());
        RegisterEditorFactory(new CaiEditorFactory());
        RegisterEditorFactory(new CresEditorFactory());
        RegisterEditorFactory(new CnpcEditorFactory());
        RegisterEditorFactory(new CminfoEditorFactory());
        RegisterEditorFactory(new CctEditorFactory());
        await base.InitializeAsync(cancellationToken, progress);
        await ModCommands.InitializeAsync(this);
        await ModInfoGuard.InitializeAsync(this);
        try
        {
            _dte = await GetServiceAsync(typeof(DTE)) as DTE2;
            if (_dte is null) return;

            _events2 = _dte.Events as Events2;
            if (_events2 is not null)
            {
                _projectItemsEvents = _events2.ProjectItemsEvents;
                _projectItemsEvents.ItemAdded += OnProjectItemAdded;

                // Renaming a .cmagic group, the callback files of .citem/.cplugin/.cskill and the C# event file of .cmap must follow along; see OnRenamed in MagicFileCoordinator, AddonFileCoordinator and MapCodeBehind.
                _projectItemsEvents.ItemRenamed += OnProjectItemRenamed;
                _projectItemsEvents.ItemRemoved += OnProjectItemRemoved;
            }

            _documentEvents = _dte.Events.DocumentEvents;
            _documentEvents.DocumentSaved += OnDocumentSaved;

            // Tidy mod projects when a solution opens or a project is added (see ScheduleHeal). This package loads only after the solution opens, so the solution already open is tidied once too.
            _solutionEvents = _dte.Events.SolutionEvents;
            _solutionEvents.Opened += OnSolutionOpened;
            _solutionEvents.ProjectAdded += OnProjectAdded;
            ScheduleHeal(null);
        }
        catch (Exception ex)
        {
            ToolkitOutput.Error("CradleToolkit couldn't start, so its generators and project tidying are off: " + ex.Message);
        }
    }

    protected override void Dispose(bool disposing)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (disposing)
        {
            if (_projectItemsEvents is not null)
            {
                _projectItemsEvents.ItemAdded -= OnProjectItemAdded;
                _projectItemsEvents.ItemRenamed -= OnProjectItemRenamed;
                _projectItemsEvents.ItemRemoved -= OnProjectItemRemoved;
            }

            if (_documentEvents is not null)
                _documentEvents.DocumentSaved -= OnDocumentSaved;

            if (_solutionEvents is not null)
            {
                _solutionEvents.Opened -= OnSolutionOpened;
                _solutionEvents.ProjectAdded -= OnProjectAdded;
            }

            ModInfoGuard.Shutdown();
        }

        base.Dispose(disposing);
    }

    private void OnProjectItemAdded(ProjectItem projectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        MagicFileCoordinator.OnAdded(projectItem);
        AddonFileCoordinator.OnAdded(projectItem);
        CmapFileCoordinator.OnItemAdded(projectItem);
        CEffectFileCoordinator.OnItemAdded(projectItem);
        EnableAndGenerate(projectItem);
    }

    private void OnProjectItemRenamed(ProjectItem projectItem, string oldName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        MagicFileCoordinator.OnRenamed(projectItem, oldName);
        AddonFileCoordinator.OnRenamed(projectItem, oldName);
        MapCodeBehind.OnRenamed(projectItem, oldName);
        CuiCodeBehindRename.OnRenamed(projectItem, oldName);
        ForgetOldOutput(projectItem, oldName);
        EnableAndGenerate(projectItem);
    }

    // Source file deleted: a leftover generated file would still be compiled into the mod (for example still registering a map that no longer exists), so delete it shortly. Do nothing if it was only excluded from the project and the file still exists.
    private void OnProjectItemRemoved(ProjectItem projectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? path = ProjectItemNesting.TryGetPath(projectItem);
        if (path is not null && FindBinding(path) is GeneratorBinding binding)
            ScheduleOrphanCleanup(_dte?.Solution, path, GeneratedPathOf(path, binding));
    }

    private void OnSolutionOpened()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ScheduleHeal(null);
    }

    private void OnProjectAdded(Project project)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        ScheduleHeal(project);
    }

    /// <summary>Source file renamed: a generated file left under the old name would duplicate the definitions of the newly generated one, so delete it shortly.</summary>
    private static void ForgetOldOutput(ProjectItem projectItem, string oldName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? newPath = ProjectItemNesting.TryGetPath(projectItem);
        string? directory = newPath is null ? null : Path.GetDirectoryName(newPath);
        if (newPath is null || string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(directory))
            return;

        string oldPath = Path.Combine(directory, oldName);
        if (FindBinding(oldPath) is not GeneratorBinding oldBinding)
            return;

        string oldOutput = GeneratedPathOf(oldPath, oldBinding);
        string? newOutput = FindBinding(newPath) is GeneratorBinding newBinding ? GeneratedPathOf(newPath, newBinding) : null;
        if (!string.Equals(oldOutput, newOutput, StringComparison.OrdinalIgnoreCase))
            ScheduleOrphanCleanup(SolutionOf(projectItem), oldPath, oldOutput);
    }

    /// <summary>Checks again after one second (once the project system finishes deleting or renaming): if the source file is really gone and the generated file still exists and was written by the generator, deletes the generated file.</summary>
    private static void ScheduleOrphanCleanup(Solution? solution, string sourcePath, string outputPath)
    {
        RunLater(1000, () =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (File.Exists(sourcePath) || !File.Exists(outputPath) || !ProjectItemNesting.LooksGenerated(outputPath))
                return;
            if (ProjectItemNesting.Delete(solution, outputPath))
                ToolkitOutput.Info($"Deleted {Path.GetFileName(outputPath)}: it was generated from {Path.GetFileName(sourcePath)}, which is gone.");
        });
    }

    /// <summary>Waits <paramref name="delayMilliseconds"/> milliseconds, then runs <paramref name="action"/> on the main thread; errors only go to debug output.</summary>
    private static void RunLater(int delayMilliseconds, Action action)
    {
        JoinableTaskFactory factory = s_instance?.JoinableTaskFactory ?? ThreadHelper.JoinableTaskFactory;
        CancellationToken token = s_instance?.DisposalToken ?? CancellationToken.None;
        _ = factory.RunAsync(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(delayMilliseconds, token);
                await factory.SwitchToMainThreadAsync(token);
                action();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                ToolkitOutput.Warning("a delayed project update failed: " + ex.Message);
            }
        });
    }

    /// <summary>
    /// Tidies a mod project (3 seconds after a solution opens or a project is added, once the project system has loaded the project items):
    /// .ceffect and .cai become EmbeddedResource; source files get their generator; missing generated files are generated once; generated files are nested under their source and hidden, and companion files are nested;
    /// generated files whose source no longer exists are deleted. This fills in metadata missed by older versions, by adds/deletes/renames outside VS, or not saved by the project system.
    /// </summary>
    private void ScheduleHeal(Project? project)
    {
        RunLater(3000, () =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_dte is null)
                return;

            var mods = new List<ModProject>();
            if (project is null)
                mods.AddRange(ModProject.All(_dte));
            else if (ModProject.From(project) is ModProject mod)
                mods.Add(mod);

            foreach (ModProject mod in mods)
                HealProject(_dte.Solution, mod);

            // Ask whether to create Main.cminfo for mod projects missing it (only once per project per session).
            ModInfoGuard.CheckProjects(this, mods);
        });
    }

    private static void HealProject(Solution solution, ModProject mod)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        foreach (string path in ProjectFiles(mod.Directory))
        {
            GeneratorBinding? binding = FindBinding(path);
            bool runtimeData = path.EndsWith(".ceffect", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cai", StringComparison.OrdinalIgnoreCase);
            if (binding is null && !runtimeData)
            {
                if (path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase))
                    DeleteIfOrphan(solution, path);
                continue;
            }

            // Ignore items not in the project (excluded).
            if (ProjectItemNesting.Find(solution, path) is not ProjectItem item)
                continue;

            if (binding is null)
            {
                EnsureRuntimeDataEmbeddedResource(item);
                continue;
            }

            if (!File.Exists(GeneratedPathOf(path, binding)))
            {
                // Missing generated file (for example pulled from source control without generated files committed): run the full process to generate and nest it.
                EnableAndGenerate(item);
                continue;
            }

            if (EnsureRuntimeDataEmbeddedResource(item))
                item = ProjectItemNesting.Find(solution, path) ?? item;
            ProjectItemNesting.SetIfDifferent(item, "CustomTool", binding.GeneratorName);
            if (!NestOutputs(solution, path))
                ScheduleNest(solution, path, 0);
        }
    }

    /// <summary>Files in the project folder, skipping bin, obj and folders starting with a dot.</summary>
    private static IEnumerable<string> ProjectFiles(string directory)
    {
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            string[] files, subdirectories;
            try
            {
                files = Directory.GetFiles(current);
                subdirectories = Directory.GetDirectories(current);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string file in files)
                yield return file;

            foreach (string subdirectory in subdirectories)
            {
                string name = Path.GetFileName(subdirectory);
                if (name.StartsWith(".", StringComparison.Ordinal)
                    || string.Equals(name, "bin", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, "obj", StringComparison.OrdinalIgnoreCase))
                    continue;
                pending.Push(subdirectory);
            }
        }
    }

    /// <summary>
    /// Deletes a generated file whose source no longer exists (left in place, it would still be compiled into the mod). Only files like this count: its DependentUpon in the project is a source file in our format in the same folder,
    /// it is exactly that source file's output under the single-file generator naming rule, and the file starts with the auto-generated marker.
    /// </summary>
    private static void DeleteIfOrphan(Solution solution, string generatedPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (ProjectItemNesting.Find(solution, generatedPath) is not ProjectItem item)
            return;

        string? parent = ProjectItemNesting.GetString(item, "DependentUpon");
        if (string.IsNullOrEmpty(parent) || parent!.IndexOfAny(new[] { '\\', '/' }) >= 0)
            return;

        string sourcePath = Path.Combine(Path.GetDirectoryName(generatedPath) ?? "", parent);
        if (File.Exists(sourcePath) || FindBinding(sourcePath) is not GeneratorBinding binding
            || !string.Equals(GeneratedPathOf(sourcePath, binding), generatedPath, StringComparison.OrdinalIgnoreCase)
            || !ProjectItemNesting.LooksGenerated(generatedPath))
            return;

        if (ProjectItemNesting.Delete(solution, generatedPath))
            ToolkitOutput.Info($"Deleted {Path.GetFileName(generatedPath)}: it was generated from {parent}, which no longer exists.");
    }

    private void OnDocumentSaved(Document document)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (document.ProjectItem is null)
            return;

        EnableAndGenerate(document.ProjectItem);
    }

    /// <summary>
    /// Auto-generation settings for one source file format: which single-file generator to attach, the generated file's extension, and extra steps before and after generation.
    /// All formats share the <see cref="EnableAndGenerate"/> process; generation runs on add, rename and save, and changes take effect after a rebuild.
    /// </summary>
    private sealed class GeneratorBinding
    {
        public string SourceExtension { get; }
        public string GeneratorName { get; }

        /// <summary>Extension of the generated output. The single-file generator names its output by "removing the source file's own extension,
        /// then appending DefaultExtension", so each format's DefaultExtension includes the source extension (Foo.cui outputs Foo.cui.g.cs);
        /// that way same-named source files of different formats do not write to the same file.</summary>
        public string GeneratedExtension { get; }

        /// <summary>When not null, runs before the generator (.cui fills in callback stubs, .cmagic creates the code-behind).</summary>
        public Action<ProjectItem>? BeforeGenerate { get; }

        /// <summary>When not null, runs after the generator (currently only .cmagic uses it: nests the generated file as an AutoGen child).</summary>
        public Action<ProjectItem>? AfterGenerate { get; }

        public GeneratorBinding(string sourceExtension, string generatorName, string generatedExtension,
            Action<ProjectItem>? beforeGenerate = null,
            Action<ProjectItem>? afterGenerate = null)
        {
            SourceExtension = sourceExtension;
            GeneratorName = generatorName;
            GeneratedExtension = generatedExtension;
            BeforeGenerate = beforeGenerate;
            AfterGenerate = afterGenerate;
        }
    }

    // The extensions and output rules in this table must change together with GeneratedNameClash.OutputNameOf and TypeNameOf, which check for name clashes in the same folder before generating.
    private static readonly GeneratorBinding[] GeneratorBindings =
    {
        new GeneratorBinding(".cui", CradleCuiGenerator.GeneratorName, ".cui.g.cs", EnsureCodeBehindExists),
        // The class generated from .clang is entirely automatic with no hand-written code-behind, so no BeforeGenerate.
        new GeneratorBinding(".clang", CradleLangGenerator.GeneratorName, ".clang.g.cs"),
        new GeneratorBinding(".ceffect", CradleCEffectGenerator.GeneratorName, ".ceffect.g.cs"),
        new GeneratorBinding(".cmap", CradleCmapGenerator.GeneratorName, ".cmap.g.cs"),
        new GeneratorBinding(".cmapc", CradleCmapcGenerator.GeneratorName, ".cmapc.g.cs"),
        new GeneratorBinding(".cnpc", CradleCnpcGenerator.GeneratorName, ".cnpc.g.cs"),
        new GeneratorBinding(".cai", CradleCaiGenerator.GeneratorName, ".cai.g.cs"),
        new GeneratorBinding(".cres", CradleCresGenerator.GeneratorName, ".cres.g.cs"),
        new GeneratorBinding(".cct", CradleCctGenerator.GeneratorName, ".cct.g.cs"),
        // .cmagic is the root file of a three-file group: the author's hand-written .cmagic.cs is created by MagicFileCoordinator,
        // added to the project, and given RunAsync; GeneratedExtension is ".cmagic.g.cs" rather than ".g.cs"
        // because the single-file generator's output rule is "remove the source extension, then append DefaultExtension".
        new GeneratorBinding(".cmagic", CradleMagicGenerator.GeneratorName, ".cmagic.g.cs",
            MagicFileCoordinator.Prepare, MagicFileCoordinator.AfterGenerate),
        // For definitions with callbacks on, add the author's X.citem.cs and callback methods before saving.
        new GeneratorBinding(".citem", CradleItemGenerator.GeneratorName, ".citem.g.cs", AddonFileCoordinator.Prepare),
        new GeneratorBinding(".cplugin", CradlePluginGenerator.GeneratorName, ".cplugin.g.cs", AddonFileCoordinator.Prepare),
        new GeneratorBinding(".cskill", CradleSkillGenerator.GeneratorName, ".cskill.g.cs", AddonFileCoordinator.Prepare),
    };

    // Changing ItemType makes CPS remove and re-add the item, firing ItemAdded again: do not re-enter while the same file is being processed.
    private static readonly HashSet<string> Generating = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// When a project item is in a format from <see cref="GeneratorBindings"/>, sets CustomTool to the matching generator (replacing a different value) and triggers one generation,
    /// then nests the generated file under the source and hides it in Solution Explorer, so the author only sees their own files such as Foo.cui.cs (see <see cref="NestOutputs"/>).
    /// Other project items are ignored.
    /// </summary>
    internal static void EnableAndGenerate(ProjectItem projectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? path = ProjectItemNesting.TryGetPath(projectItem);
        if (path is null || !Generating.Add(path))
            return;

        try
        {
            Solution? solution = SolutionOf(projectItem);

            // After changing to EmbeddedResource the old item may be invalid; get it again by path.
            if (EnsureRuntimeDataEmbeddedResource(projectItem))
                projectItem = ProjectItemNesting.Find(solution, path) ?? projectItem;

            // Foo.cui's view model FooViewModel.cs (created with the .cui by the item template) is nested under Foo.cui.
            CuiViewModelSync.NestIfViewModel(projectItem);

            GeneratorBinding? binding = FindBinding(path);
            if (binding is null)
                return;

            try
            {
                Property customToolProperty = projectItem.Properties.Item("CustomTool");

                if (!string.Equals(customToolProperty.Value as string, binding.GeneratorName, StringComparison.Ordinal))
                {
                    customToolProperty.Value = binding.GeneratorName;
                    ToolkitOutput.Info($"Set the Custom Tool of {Path.GetFileName(path)} to {binding.GeneratorName}.");
                }

                binding.BeforeGenerate?.Invoke(projectItem);

                RunCustomTool(projectItem);

                binding.AfterGenerate?.Invoke(projectItem);
            }
            catch (Exception ex)
            {
                ToolkitOutput.Error($"{Path.GetFileName(path)}: {binding.SourceExtension} code generation failed: {ex.Message}");
            }

            if (!NestOutputs(solution, path))
                ScheduleNest(solution, path, 0);
        }
        finally
        {
            Generating.Remove(path);
        }
    }

    private static Solution? SolutionOf(ProjectItem projectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            return projectItem.DTE.Solution;
        }
        catch
        {
            return (Package.GetGlobalService(typeof(DTE)) as DTE)?.Solution;
        }
    }

    /// <summary>
    /// .ceffect and .cai are both runtime data scanned directly by the game, so the project item must be EmbeddedResource.
    /// Returns true when the type was changed: CPS may have swapped in a different project item, and the one passed in can no longer be used.
    /// </summary>
    private static bool EnsureRuntimeDataEmbeddedResource(ProjectItem projectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string? filePath = ProjectItemNesting.TryGetPath(projectItem);
        if (filePath is null
            || (!filePath.EndsWith(".ceffect", StringComparison.OrdinalIgnoreCase)
                && !filePath.EndsWith(".cai", StringComparison.OrdinalIgnoreCase)))
            return false;

        try
        {
            // SDK-style projects expose ItemType; older projects only have BuildAction.
            string? itemType = ProjectItemNesting.GetString(projectItem, "ItemType");
            if (itemType is not null)
            {
                if (string.Equals(itemType, "EmbeddedResource", StringComparison.Ordinal))
                    return false;
                projectItem.Properties.Item("ItemType").Value = "EmbeddedResource";
                ToolkitOutput.Info($"Set {Path.GetFileName(filePath)} to Embedded Resource.");
                return true;
            }

            Property? buildAction = projectItem.Properties.Item("BuildAction");
            if (buildAction is null || Convert.ToInt32(buildAction.Value, CultureInfo.InvariantCulture) == (int)prjBuildAction.prjBuildActionEmbeddedResource)
                return false;
            buildAction.Value = prjBuildAction.prjBuildActionEmbeddedResource;
            ToolkitOutput.Info($"Set {Path.GetFileName(filePath)} to Embedded Resource.");
            return true;
        }
        catch (Exception ex)
        {
            ToolkitOutput.Error($"{Path.GetFileName(filePath)} is not an Embedded Resource, so the game won't read it. Set its Build Action to Embedded Resource by hand ({ex.Message}).");
            return false;
        }
    }

    /// <summary>Finds the generator binding for a file extension; null when the path is null (folders, virtual nodes).</summary>
    private static GeneratorBinding? FindBinding(string? filePath)
    {
        if (filePath is null)
            return null;

        foreach (GeneratorBinding binding in GeneratorBindings)
        {
            if (filePath.EndsWith(binding.SourceExtension, StringComparison.OrdinalIgnoreCase))
                return binding;
        }
        return null;
    }

    /// <summary>Output of the single-file generator: in the same folder as the source, with the source extension removed and GeneratedExtension appended.</summary>
    private static string GeneratedPathOf(string sourcePath, GeneratorBinding binding)
        => Path.Combine(Path.GetDirectoryName(sourcePath) ?? "", Path.GetFileNameWithoutExtension(sourcePath) + binding.GeneratedExtension);

    /// <summary>Companion files the author writes, nested under the source file: Foo.cui.cs and FooViewModel.cs, Foo.cmagic.cs, Foo.citem.cs (likewise .cplugin, .cskill), Foo.cmap.cs.</summary>
    private static IEnumerable<string> CompanionPathsOf(string sourcePath)
    {
        string extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (extension is ".cui" or ".cmagic" or ".citem" or ".cplugin" or ".cskill" or ".cmap")
            yield return sourcePath + ".cs";
        if (extension == ".cui")
            yield return Path.Combine(Path.GetDirectoryName(sourcePath) ?? "", Path.GetFileNameWithoutExtension(sourcePath) + CuiViewModelSync.Suffix + ".cs");
    }

    /// <summary>
    /// Nests generated files under the source and hides them, and nests companion files under the source (project items are found by path, so unnested ones under the project root are found too).
    /// Returns true when everything is nested or there is nothing to nest; false when some file is not in the project yet.
    /// </summary>
    private static bool NestOutputs(Solution? solution, string sourcePath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        if (FindBinding(sourcePath) is not GeneratorBinding binding || !File.Exists(sourcePath))
            return true;

        bool ok = ProjectItemNesting.Nest(solution, sourcePath, GeneratedPathOf(sourcePath, binding), generated: true);
        foreach (string companion in CompanionPathsOf(sourcePath))
            ok &= ProjectItemNesting.Nest(solution, sourcePath, companion, generated: false);
        return ok;
    }

    // A freshly written generated file may not be in the project yet (not found by path): nest it again later, up to three more tries.
    private static readonly int[] NestRetryDelays = { 500, 2000, 6000 };

    private static void ScheduleNest(Solution? solution, string sourcePath, int attempt)
    {
        if (attempt >= NestRetryDelays.Length)
            return;

        RunLater(NestRetryDelays[attempt], () =>
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!NestOutputs(solution, sourcePath))
                ScheduleNest(solution, sourcePath, attempt + 1);
        });
    }

    /// <summary>Called right after an editor creates a companion file (such as X.cmap.cs): nests it under the source, or later if the project system has not picked it up yet.</summary>
    internal static void NestCompanionsSoon(Solution? solution, string sourcePath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!NestOutputs(solution, sourcePath))
            ScheduleNest(solution, sourcePath, 0);
    }

    /// <summary>
    /// Ensures the Foo.cui.cs code-behind file for Foo.cui exists (creates the skeleton once, only when the file does not exist,
    /// never overwriting existing content), and fills in the callback method stubs needed by new controls or properties.
    /// The actual file creation and append logic is in <see cref="CuiCodeBehindSync"/>,
    /// shared with the visual editor's one-click "create callback" button.
    /// </summary>
    private static void EnsureCodeBehindExists(ProjectItem projectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            string cuiPath = projectItem.FileNames[1];
            string codeBehindPath = CuiCodeBehindSync.EnsureCodeBehindFile(cuiPath, CuiCodeBehindSync.NamespaceFor(projectItem), projectItem);
            CuiCodeBehindSync.EnsureAllHandlerStubs(cuiPath, codeBehindPath);

            // The item template adds the .cui before the view model file; if the view model arrives first, nest it here once more.
            string viewModelPath = Path.Combine(Path.GetDirectoryName(cuiPath) ?? "", Path.GetFileNameWithoutExtension(cuiPath) + CuiViewModelSync.Suffix + ".cs");
            if (File.Exists(viewModelPath) && projectItem.DTE.Solution.FindProjectItem(viewModelPath) is ProjectItem viewModelItem)
                CuiViewModelSync.NestIfViewModel(viewModelItem);
        }
        catch (Exception ex)
        {
            ToolkitOutput.Error($"couldn't set up {projectItem.Name}.cs, its code-behind file: {ex.Message}");
        }
    }

    private static void RunCustomTool(ProjectItem projectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            if (projectItem.Object is VSProjectItem vsProjectItem)
            {
                vsProjectItem.RunCustomTool();
                return;
            }
            ToolkitOutput.Error($"{projectItem.Name}: Custom Tool can't run (the project item isn't a VSProjectItem), so its generated file wasn't updated.");
        }
        catch (Exception ex)
        {
            ToolkitOutput.Error($"{projectItem.Name}: Run Custom Tool failed, so its generated file wasn't updated: {ex.Message}");
        }
    }
}
