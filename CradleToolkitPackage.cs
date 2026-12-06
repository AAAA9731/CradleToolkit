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

    // 静态的生成流程排延迟任务时用本包的 JoinableTaskFactory：VS 关闭时会等这些任务结束或取消。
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

                // .cmagic 组、.citem/.cplugin/.cskill 的回调文件和 .cmap 的 C# 事件文件改名时要跟着走，见 MagicFileCoordinator、AddonFileCoordinator、MapCodeBehind 的 OnRenamed。
                _projectItemsEvents.ItemRenamed += OnProjectItemRenamed;
                _projectItemsEvents.ItemRemoved += OnProjectItemRemoved;
            }

            _documentEvents = _dte.Events.DocumentEvents;
            _documentEvents.DocumentSaved += OnDocumentSaved;

            // 打开解决方案、加进项目时整理模组项目（见 ScheduleHeal）。本包在解决方案打开之后才载入，已经打开的这个也整理一次。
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

    // 源文件删掉了：生成物留着会照样编进模组（比如还在登记一张已经不存在的地图），稍后删掉。只从项目里排除、文件还在时不动。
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

    /// <summary>源文件改了名：旧名字的生成物没跟着改名的话，留着会和新生成的重复定义，稍后删掉。</summary>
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

    /// <summary>过一秒（等项目系统删完、改完名）再看：源文件确实不在了、生成物还在而且是生成器写的，就删掉生成物。</summary>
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

    /// <summary>等 <paramref name="delayMilliseconds"/> 毫秒后在主线程做 <paramref name="action"/>；出错只写调试输出。</summary>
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
    /// 整理模组项目（打开解决方案、加进项目后等 3 秒，项目系统把项目项载好再做）：
    /// .ceffect、.cai 改成 EmbeddedResource；源文件挂上生成器；缺生成物的生成一次；生成物挂到源文件下面并藏起来，配套文件挂好；
    /// 删掉源文件已经不在的生成物。补齐旧版本、VS 外面增删改名、项目系统没存下来的元数据。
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

            // 缺 Main.cminfo 的模组项目问一句要不要生成（每个项目一次会话只问一次）。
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

            // 不在项目里的（排除掉的）不管。
            if (ProjectItemNesting.Find(solution, path) is not ProjectItem item)
                continue;

            if (binding is null)
            {
                EnsureRuntimeDataEmbeddedResource(item);
                continue;
            }

            if (!File.Exists(GeneratedPathOf(path, binding)))
            {
                // 缺生成物（比如从版本库拉下来、生成物没提交）：完整走一遍，生成并挂好。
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

    /// <summary>项目文件夹里的文件，不进 bin、obj 和点开头的文件夹。</summary>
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
    /// 生成物的源文件已经不在了就删掉它（留着会照样编进模组）。只认这样的：项目里它的 DependentUpon 是同一文件夹里我们格式的源文件、
    /// 按单文件生成器的命名规则正好是那个源文件的输出、文件开头带 auto-generated 标记。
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
    /// 一种源文件格式的自动生成配置：挂哪个单文件生成器、生成文件的扩展名，以及生成前后的额外步骤。
    /// 各格式共用 <see cref="EnableAndGenerate"/> 这一段流程；生成在添加、重命名、保存时触发，改完要重新编译才生效。
    /// </summary>
    private sealed class GeneratorBinding
    {
        public string SourceExtension { get; }
        public string GeneratorName { get; }

        /// <summary>生成结果的扩展名。单文件生成器的输出命名规则是"去掉源文件自身的扩展名，
        /// 再拼上 DefaultExtension"，所以各格式的 DefaultExtension 都带上源扩展名（Foo.cui 输出 Foo.cui.g.cs），
        /// 不同格式的同名源文件才不会写到同一个文件。</summary>
        public string GeneratedExtension { get; }

        /// <summary>非空时在跑生成器之前执行（.cui 补回调桩，.cmagic 建 code-behind）。</summary>
        public Action<ProjectItem>? BeforeGenerate { get; }

        /// <summary>非空时在生成器跑完之后执行（目前只有 .cmagic 用得上：把生成物挂成 AutoGen 子项）。</summary>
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

    // 这张表的扩展名和输出规则要和 GeneratedNameClash.OutputNameOf、TypeNameOf 一起改，那边在生成前查同目录撞名。
    private static readonly GeneratorBinding[] GeneratorBindings =
    {
        new GeneratorBinding(".cui", CradleCuiGenerator.GeneratorName, ".cui.g.cs", EnsureCodeBehindExists),
        // .clang 生成的类是纯自动内容，没有手写的 code-behind，不用 BeforeGenerate。
        new GeneratorBinding(".clang", CradleLangGenerator.GeneratorName, ".clang.g.cs"),
        new GeneratorBinding(".ceffect", CradleCEffectGenerator.GeneratorName, ".ceffect.g.cs"),
        new GeneratorBinding(".cmap", CradleCmapGenerator.GeneratorName, ".cmap.g.cs"),
        new GeneratorBinding(".cmapc", CradleCmapcGenerator.GeneratorName, ".cmapc.g.cs"),
        new GeneratorBinding(".cnpc", CradleCnpcGenerator.GeneratorName, ".cnpc.g.cs"),
        new GeneratorBinding(".cai", CradleCaiGenerator.GeneratorName, ".cai.g.cs"),
        new GeneratorBinding(".cres", CradleCresGenerator.GeneratorName, ".cres.g.cs"),
        new GeneratorBinding(".cct", CradleCctGenerator.GeneratorName, ".cct.g.cs"),
        // .cmagic 是三文件一组里的根文件：作者手写的 .cmagic.cs 由 MagicFileCoordinator 负责创建、
        // 挂进项目并补齐 RunAsync；GeneratedExtension 写 ".cmagic.g.cs" 而不是 ".g.cs"，
        // 因为单文件生成器的输出规则是"去掉源扩展名再拼 DefaultExtension"。
        new GeneratorBinding(".cmagic", CradleMagicGenerator.GeneratorName, ".cmagic.g.cs",
            MagicFileCoordinator.Prepare, MagicFileCoordinator.AfterGenerate),
        // 开了回调的定义保存前补上作者的 X.citem.cs 和回调方法。
        new GeneratorBinding(".citem", CradleItemGenerator.GeneratorName, ".citem.g.cs", AddonFileCoordinator.Prepare),
        new GeneratorBinding(".cplugin", CradlePluginGenerator.GeneratorName, ".cplugin.g.cs", AddonFileCoordinator.Prepare),
        new GeneratorBinding(".cskill", CradleSkillGenerator.GeneratorName, ".cskill.g.cs", AddonFileCoordinator.Prepare),
    };

    // 改 ItemType 时 CPS 会把项拿掉再加回来、又触发一次 ItemAdded：同一个文件正在处理时不重入。
    private static readonly HashSet<string> Generating = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 项目项是 <see cref="GeneratorBindings"/> 里的格式时，把 CustomTool 设成对应的生成器（原值不同就改掉）并触发一次生成，
    /// 然后把生成文件挂到源文件下面、在解决方案资源管理器里藏起来，作者只看到自己写的 Foo.cui.cs 这类文件（见 <see cref="NestOutputs"/>）。
    /// 其它项目项直接忽略。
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

            // 改成 EmbeddedResource 后旧的项可能已经作废，按路径重新取。
            if (EnsureRuntimeDataEmbeddedResource(projectItem))
                projectItem = ProjectItemNesting.Find(solution, path) ?? projectItem;

            // Foo.cui 的视图模型 FooViewModel.cs（项模板和 .cui 一起建）挂到 Foo.cui 下面。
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
    /// .ceffect 与 .cai 都是游戏侧直接扫描的运行时数据，因此项目项必须是 EmbeddedResource。
    /// 改了类型时返回 true：CPS 这时可能换了一个项目项，传进来的这个不能再用。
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
            // SDK 风格项目暴露 ItemType；旧项目只有 BuildAction。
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

    /// <summary>按文件扩展名找出适用的生成器绑定；路径为 null（文件夹、虚拟节点）时为 null。</summary>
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

    /// <summary>单文件生成器的输出：和源文件同一个文件夹，去掉源文件的扩展名再拼 GeneratedExtension。</summary>
    private static string GeneratedPathOf(string sourcePath, GeneratorBinding binding)
        => Path.Combine(Path.GetDirectoryName(sourcePath) ?? "", Path.GetFileNameWithoutExtension(sourcePath) + binding.GeneratedExtension);

    /// <summary>作者自己写、挂在源文件下面的配套文件：Foo.cui.cs 和 FooViewModel.cs，Foo.cmagic.cs，Foo.citem.cs（.cplugin、.cskill 同理），Foo.cmap.cs。</summary>
    private static IEnumerable<string> CompanionPathsOf(string sourcePath)
    {
        string extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (extension is ".cui" or ".cmagic" or ".citem" or ".cplugin" or ".cskill" or ".cmap")
            yield return sourcePath + ".cs";
        if (extension == ".cui")
            yield return Path.Combine(Path.GetDirectoryName(sourcePath) ?? "", Path.GetFileNameWithoutExtension(sourcePath) + CuiViewModelSync.Suffix + ".cs");
    }

    /// <summary>
    /// 生成物挂到源文件下面并藏起来，配套文件挂到源文件下面（按路径找项目项，没挂上的在项目根下也找得到）。
    /// 都挂好了、或没有要挂的返回 true；有文件还不在项目里时返回 false。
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

    // 生成物刚写出来时项目系统可能还没把它收进项目（按路径找不到）：隔一会儿再挂，最多再试三次。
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

    /// <summary>编辑器刚建了配套文件（比如 X.cmap.cs）时调：挂到源文件下面，项目系统还没收进来的稍后再挂。</summary>
    internal static void NestCompanionsSoon(Solution? solution, string sourcePath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (!NestOutputs(solution, sourcePath))
            ScheduleNest(solution, sourcePath, 0);
    }

    /// <summary>
    /// 确保 Foo.cui 对应的 Foo.cui.cs code-behind 文件存在（只在文件不存在时创建一次骨架，
    /// 绝不覆盖已有内容），并把新增控件/属性所需的回调方法桩补齐。
    /// 实际的文件创建/追加逻辑在 <see cref="CuiCodeBehindSync"/> 里，
    /// 和可视化编辑器"一键创建回调"按钮共用同一份实现。
    /// </summary>
    private static void EnsureCodeBehindExists(ProjectItem projectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            string cuiPath = projectItem.FileNames[1];
            string codeBehindPath = CuiCodeBehindSync.EnsureCodeBehindFile(cuiPath, CuiCodeBehindSync.NamespaceFor(projectItem), projectItem);
            CuiCodeBehindSync.EnsureAllHandlerStubs(cuiPath, codeBehindPath);

            // 项模板先加 .cui 再加视图模型文件；视图模型先到时这里补挂一次。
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
