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
using CradleToolkit.Lang;
using CradleToolkit.Magic;
using CradleToolkit.Magic.DefinitionEditor;
using CradleToolkit.Magic.Generation;
using CradleToolkit.Map.Editor;
using CradleToolkit.Map.Generation;
using CradleToolkit.Mod;
using CradleToolkit.Particles.Generation;
using CradleToolkit.Particles.CEffectEditor;
using CradleToolkit.Res.Cres;
using CradleToolkit.Cui.CuiVisualEditor;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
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
[ProvideCodeGenerator(typeof(CradleCnpcGenerator), CradleCnpcGenerator.GeneratorName, "CradleToolkit .cnpc Source Generator", true)]
[ProvideCodeGenerator(typeof(CradleCresGenerator), CradleCresGenerator.GeneratorName, "CradleToolkit .cres Source Generator", true)]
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
public sealed class CradleToolkitPackage : AsyncPackage
{
    public const string PackageGuidString =
        "b5bc69d9-3854-4b4a-97b1-9045e0a15d4d"; // 请使用你自己的 GUID

    private DTE2? _dte;
    private Events2? _events2;
    private ProjectItemsEvents? _projectItemsEvents;
    private DocumentEvents? _documentEvents;
    
    protected override async Task InitializeAsync(
    CancellationToken cancellationToken,
    IProgress<ServiceProgressData> progress)
    {
        await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
        RegisterEditorFactory(new CuiEditorFactory());
        RegisterEditorFactory(new ClangEditorFactory());
        RegisterEditorFactory(new CEffectEditorFactory());
        RegisterEditorFactory(new CmagicEditorFactory());
        RegisterEditorFactory(new CmapEditorFactory());
        RegisterEditorFactory(new AddonDefinitionEditorFactory());
        RegisterEditorFactory(new CaiEditorFactory());
        RegisterEditorFactory(new CresEditorFactory());
        await base.InitializeAsync(cancellationToken, progress);
        await ModCommands.InitializeAsync(this);
        try
        {
            _dte = await GetServiceAsync(typeof(DTE)) as DTE2;
            if (_dte is null) return;

            _events2 = _dte.Events as Events2;
            if (_events2 is not null)
            {
                _projectItemsEvents = _events2.ProjectItemsEvents;
                _projectItemsEvents.ItemAdded += OnProjectItemAdded;

                // .cmagic 组和 .citem/.cplugin/.cskill 的回调文件改名时要跟着走，见 MagicFileCoordinator、AddonFileCoordinator 的 OnRenamed。
                _projectItemsEvents.ItemRenamed += OnProjectItemRenamed;
            }

            _documentEvents = _dte.Events.DocumentEvents;
            _documentEvents.DocumentSaved += OnDocumentSaved;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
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
            }

            if (_documentEvents is not null)
                _documentEvents.DocumentSaved -= OnDocumentSaved;
        }

        base.Dispose(disposing);
    }

    private void OnProjectItemAdded(ProjectItem projectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        MagicFileCoordinator.OnAdded(projectItem);
        AddonFileCoordinator.OnAdded(projectItem);
        EnableAndGenerate(projectItem);
    }

    private void OnProjectItemRenamed(ProjectItem projectItem, string oldName)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        MagicFileCoordinator.OnRenamed(projectItem, oldName);
        AddonFileCoordinator.OnRenamed(projectItem, oldName);
        EnableAndGenerate(projectItem);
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
        /// 再拼上 DefaultExtension"，所以 Foo.cui -> Foo.g.cs，不是 Foo.cui.g.cs。</summary>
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

    private static readonly GeneratorBinding[] GeneratorBindings =
    {
        new GeneratorBinding(".cui", CradleCuiGenerator.GeneratorName, ".g.cs", EnsureCodeBehindExists),
        // .clang 生成的类是纯自动内容，没有手写的 code-behind，不用 BeforeGenerate。
        new GeneratorBinding(".clang", CradleLangGenerator.GeneratorName, ".g.cs"),
        new GeneratorBinding(".ceffect", CradleCEffectGenerator.GeneratorName, ".g.cs"),
        new GeneratorBinding(".cmap", CradleCmapGenerator.GeneratorName, ".g.cs"),
        new GeneratorBinding(".cnpc", CradleCnpcGenerator.GeneratorName, ".g.cs"),
        new GeneratorBinding(".cres", CradleCresGenerator.GeneratorName, ".g.cs"),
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

    /// <summary>
    /// 项目项是 <see cref="GeneratorBindings"/> 里的格式时，把 CustomTool 设成对应的生成器（原值不同就改掉）
    /// 并触发一次生成，然后在解决方案资源管理器里隐藏生成文件，作者只需要看到自己写的 Foo.cui.cs 这类文件。
    /// 其它项目项直接忽略。
    /// </summary>
    internal static void EnableAndGenerate(ProjectItem projectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        EnsureRuntimeDataEmbeddedResource(projectItem);

        // Foo.cui 的视图模型 FooViewModel.cs（项模板和 .cui 一起建）挂到 Foo.cui 下面。
        CuiViewModelSync.NestIfViewModel(projectItem);

        GeneratorBinding? binding = FindBinding(projectItem);
        if (binding is null)
            return;

        try
        {
            Property customToolProperty = projectItem.Properties.Item("CustomTool");

            if (!string.Equals(customToolProperty.Value as string, binding.GeneratorName, StringComparison.Ordinal))
                customToolProperty.Value = binding.GeneratorName;

            binding.BeforeGenerate?.Invoke(projectItem);

            RunCustomTool(projectItem);

            binding.AfterGenerate?.Invoke(projectItem);

            HideGeneratedFile(projectItem, binding.GeneratedExtension);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"CradleToolkit: {binding.SourceExtension} code generation failed: {ex}");
        }
    }

    /// <summary>
    /// .ceffect 与 .cai 都是游戏侧直接扫描的运行时数据，因此项目项必须是 EmbeddedResource。
    /// </summary>
    private static bool EnsureRuntimeDataEmbeddedResource(ProjectItem projectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string filePath;
        try
        {
            filePath = projectItem.FileNames[1];
        }
        catch
        {
            return false;
        }

        if (!filePath.EndsWith(".ceffect", StringComparison.OrdinalIgnoreCase)
            && !filePath.EndsWith(".cai", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            // SDK 风格项目通常暴露 ItemType；旧项目通常只暴露 BuildAction，两条都尝试。
            try
            {
                Property itemType = projectItem.Properties.Item("ItemType");
                if (itemType != null && !string.Equals(itemType.Value as string, "EmbeddedResource", StringComparison.Ordinal))
                    itemType.Value = "EmbeddedResource";
            }
            catch
            {
                // 继续尝试 BuildAction。
            }

            try
            {
                Property buildAction = projectItem.Properties.Item("BuildAction");
                if (buildAction != null)
                    buildAction.Value = prjBuildAction.prjBuildActionEmbeddedResource;
            }
            catch
            {
                // 某些 CPS 项目只支持 ItemType；上面成功即可。
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CradleToolkit: failed to mark runtime data as EmbeddedResource: {ex}");
        }

        return true;
    }

    /// <summary>按文件扩展名找出该项目项适用的生成器绑定；文件夹、虚拟节点、特殊项目项
    /// 可能不存在 FileNames[1]，一律当成"不适用"。</summary>
    private static GeneratorBinding? FindBinding(ProjectItem projectItem)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        string filePath;
        try
        {
            // DTE 的 FileNames 下标从 1 开始。
            filePath = projectItem.FileNames[1];
        }
        catch
        {
            return null;
        }

        foreach (GeneratorBinding binding in GeneratorBindings)
        {
            if (filePath.EndsWith(binding.SourceExtension, StringComparison.OrdinalIgnoreCase))
                return binding;
        }
        return null;
    }

    /// <summary>在解决方案资源管理器中隐藏 sourceItem 生成出来的样板文件。</summary>
    private static void HideGeneratedFile(ProjectItem sourceItem, string generatedExtension)
    {
        ThreadHelper.ThrowIfNotOnUIThread();

        try
        {
            string sourceFileName = Path.GetFileName(sourceItem.FileNames[1]);
            string generatedName = Path.GetFileNameWithoutExtension(sourceFileName) + generatedExtension;

            foreach (ProjectItem child in sourceItem.ProjectItems)
            {
                if (!string.Equals(child.Name, generatedName, StringComparison.OrdinalIgnoreCase))
                    continue;

                var visibleProperty = child.Properties?.Item("Visible");
                if (visibleProperty != null)
                    visibleProperty.Value = false;
                break;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"CradleToolkit: failed to hide the generated {generatedExtension}: {ex}");
        }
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
            System.Diagnostics.Debug.WriteLine(
                $"CradleToolkit: failed to create the .cui.cs code-behind file: {ex}");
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
            System.Diagnostics.Debug.WriteLine(
                $"CradleToolkit: could not cast the ProjectItem to VSProjectItem, " +
                $"so Custom Tool cannot run. File: {projectItem.Name}");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(
                $"CradleToolkit: failed to Run Custom Tool: {ex}");
        }
    }
}
