using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace CradleToolkit.Cui.CuiVisualEditor;

[ComVisible(true)]
[Guid("b82bbc94-2390-42c3-be1c-4e842cd91671")]
[ClassInterface(ClassInterfaceType.None)]
public sealed class CradleCuiGenerator : IVsSingleFileGenerator
{
    public const string GeneratorName = "CradleCuiGenerator";

    public int DefaultExtension(out string pbstrDefaultExtension)
    {
        // 带上源扩展名：VS 去掉 .cui 再拼这个值，同目录的 Test.clang 输出的是 Test.clang.g.cs，不会和它写到同一个文件。
        pbstrDefaultExtension = ".cui.g.cs";
        return VSConstants.S_OK;
    }

    public int Generate(
        string wszInputFilePath,
        string bstrInputFileContents,
        string wszDefaultNamespace,
        IntPtr[] rgbOutputFileContents,
        out uint pcbOutput,
        IVsGeneratorProgress pGenerateProgress)
    {
        pcbOutput = 0;

        try
        {
            string generatedCode = GenerateCSharp(
                wszInputFilePath,
                bstrInputFileContents,
                wszDefaultNamespace);

            return GeneratorOutput.Write(GeneratorOutput.WithHashLine(bstrInputFileContents, generatedCode), rgbOutputFileContents, out pcbOutput);
        }
        catch (Exception ex)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return GeneratorOutput.Fail(pGenerateProgress, wszInputFilePath, bstrInputFileContents, ex, rgbOutputFileContents, out pcbOutput);
        }
    }

    internal static string ComputeClassName(string inputFilePath)
        => CradleToolkit.Cui.CSharpLiteral.SanitizeIdentifierPart(Path.GetFileNameWithoutExtension(inputFilePath)).ToUpperInvariant();

    internal static string ResolveNamespace(string defaultNamespace)
        => string.IsNullOrWhiteSpace(defaultNamespace) ? "Cradle.Generated" : defaultNamespace;

    /// <summary>
    /// 把 .cui 的 XML 内容解析成 CuiElement 树；内容为空（刚新建）时是一个空窗口。
    /// XML 写错、数值写错、根元素不是 Window、有不认识的元素时抛异常（由调用方报成生成错误并输出失败文本，不会生成一个空界面）。
    /// </summary>
    internal static CuiElement ParseRoot(string xml, string fallbackName)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return new CuiElement(CuiElementType.Window) { Name = fallbackName };

        XElement doc = XElement.Parse(xml, LoadOptions.SetLineInfo);
        CuiElement parsed;
        try
        {
            parsed = CuiElement.FromXml(doc);
        }
        catch (Exception ex) when (ex is not InvalidDataException)
        {
            // 数值写错之类的错误是 CuiElement 里抛出的，消息里没有位置：找出出错的元素，把行号接在消息后面，GeneratorOutput.Locate 认得出来。
            int line = FailingLine(doc);
            if (line > 0)
                throw new InvalidDataException(ex.Message + " (line " + line + ")", ex);
            throw;
        }

        if (parsed == null || parsed.ElementType != CuiElementType.Window)
            throw new InvalidDataException($"The root element must be <Window>, not <{doc.Name.LocalName}>.");
        return parsed;
    }

    /// <summary>解析失败的最里层元素的行号：先找第一个自己解析不下去（抛异常，或是不认识的元素）的子元素，递归进去；都解析得了时就是这个元素自己。</summary>
    private static int FailingLine(XElement element)
    {
        foreach (XElement child in element.Elements())
        {
            if (ParseFails(child))
                return FailingLine(child);
        }

        return element is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : 0;
    }

    private static bool ParseFails(XElement element)
    {
        try
        {
            return CuiElement.FromXml(element) == null;
        }
        catch (Exception)
        {
            return true;
        }
    }

    // 回调的参数，照原版的委托（FnBtnBindings、FnRadioBindings、aBtnMeter.FnMeterBindings 等）。
    // CollectRequiredHandlers 和 GetHandlerSignature 都用这几个常量，签名才一样。
    private const string ClickSig = "XX.aBtn _B";
    private const string RadioChangedSig = "XX.BtnContainerRadio<XX.aBtn> container, int previous, int current";
    private const string SliderChangedSig = "XX.aBtnMeter button, float previous, float current";
    private const string InputChangedSig = "XX.LabeledInputField field";
    private const string ColorChangedSig = "XX.aBtnColorCell button, UnityEngine.Color32 previous, UnityEngine.Color32 current";
    private const string BuildCompletedSig = "UiBoxDesigner designer";
    private const string ReturnFalse = "return false;";

    // OnChanged、OnChangedDelay 返回 false 是拒绝这次改动（滑条、单选、输入框的值会退回去），所以桩默认接受。
    private const string ReturnTrue = "return true;";

    /// <summary>.cui.cs 里要有的一个回调方法：方法名、返回类型、参数、桩的方法体。OnBuildCompleted 返回 void，其余返回 bool。</summary>
    internal sealed class HandlerRequirement
    {
        public string MethodName;
        public string ReturnType;
        public string Parameters;
        public string DefaultBody;
    }

    /// <summary>这个 .cui 里填了的回调方法（OnClick、OnChanged、OnChangedDelay、OnColorChanged、OnBuildCompleted）和它们的签名。</summary>
    internal static IReadOnlyList<HandlerRequirement> CollectRequiredHandlers(string inputFileContents)
    {
        var result = new List<HandlerRequirement>();
        CuiElement root = ParseRoot(inputFileContents, "Root");

        void Add(string methodName, string returnType, string parameters, string defaultBody)
        {
            if (string.IsNullOrEmpty(methodName)) return;
            result.Add(new HandlerRequirement
            {
                MethodName = methodName,
                ReturnType = returnType,
                Parameters = parameters,
                DefaultBody = defaultBody,
            });
        }

        void Walk(CuiElement e)
        {
            switch (e.ElementType)
            {
                case CuiElementType.Window:
                    Add(e.OnBuildCompleted, "void", BuildCompletedSig, "");
                    break;
                case CuiElementType.Button:
                case CuiElementType.ButtonMulti:
                case CuiElementType.Checks:
                case CuiElementType.NumCounter:
                    Add(e.OnClick, "bool", ClickSig, ReturnFalse);
                    break;
                case CuiElementType.Radio:
                    Add(e.OnClick, "bool", ClickSig, ReturnFalse);
                    Add(e.OnChanged, "bool", RadioChangedSig, ReturnTrue);
                    break;
                case CuiElementType.Slider:
                    Add(e.OnClick, "bool", ClickSig, ReturnFalse);
                    Add(e.OnChanged, "bool", SliderChangedSig, ReturnTrue);
                    break;
                case CuiElementType.Input:
                    Add(e.OnChanged, "bool", InputChangedSig, ReturnTrue);
                    Add(e.OnChangedDelay, "bool", InputChangedSig, ReturnTrue);
                    break;
                case CuiElementType.ColorCell:
                    Add(e.OnColorPromptDone, "bool", ColorChangedSig, ReturnFalse);
                    break;
            }
            foreach (CuiElement child in e.Children)
                Walk(child);
        }

        Walk(root);
        return result;
    }

    /// <summary>
    /// 元素类型加回调种类（OnClick、OnChanged、OnChangedDelay、OnColorChanged、OnBuildCompleted）对应的签名，方法名由调用方填。
    /// 编辑器回调页的"创建"按钮用（那时方法名可能还空着）。这种元素没有这个回调时返回 null。
    /// </summary>
    internal static HandlerRequirement GetHandlerSignature(CuiElementType elementType, string hookKind)
    {
        switch (hookKind)
        {
            case "OnClick":
                switch (elementType)
                {
                    case CuiElementType.Button:
                    case CuiElementType.ButtonMulti:
                    case CuiElementType.Checks:
                    case CuiElementType.Radio:
                    case CuiElementType.Slider:
                    case CuiElementType.NumCounter:
                        return BoolHandler(ClickSig);
                    default:
                        return null;
                }

            case "OnChanged":
                return elementType switch
                {
                    CuiElementType.Radio => BoolHandler(RadioChangedSig, ReturnTrue),
                    CuiElementType.Slider => BoolHandler(SliderChangedSig, ReturnTrue),
                    CuiElementType.Input => BoolHandler(InputChangedSig, ReturnTrue),
                    _ => null,
                };

            case "OnChangedDelay":
                return elementType == CuiElementType.Input ? BoolHandler(InputChangedSig, ReturnTrue) : null;

            case "OnColorChanged":
                return elementType == CuiElementType.ColorCell ? BoolHandler(ColorChangedSig) : null;

            case "OnBuildCompleted":
                return elementType == CuiElementType.Window
                    ? new HandlerRequirement { ReturnType = "void", Parameters = BuildCompletedSig, DefaultBody = "" }
                    : null;

            default:
                return null;
        }
    }

    private static HandlerRequirement BoolHandler(string parameters, string defaultBody = ReturnFalse) =>
        new HandlerRequirement { ReturnType = "bool", Parameters = parameters, DefaultBody = defaultBody };

    /// <summary>
    /// 同目录别的 .cui 算出的类名一样时报错：两份生成的类会声明同名成员，partial 也会合进同一个类。
    /// 名字只差标点或大小写的也算一样（ComputeClassName 会净化、转大写）。
    /// </summary>
    private static void CheckClassNameUnique(string inputFilePath, string className)
    {
        string fullPath = Path.GetFullPath(inputFilePath);
        string self = Path.GetFileName(fullPath);
        foreach (string other in Directory.EnumerateFiles(Path.GetDirectoryName(fullPath), "*.cui"))
        {
            // "*.cui" 在 Windows 上也会匹配 .cuix 这类扩展名，按扩展名再筛一次。
            string otherName = Path.GetFileName(other);
            if (string.Equals(otherName, self, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetExtension(otherName), ".cui", StringComparison.OrdinalIgnoreCase))
                continue;

            if (ComputeClassName(other) == className)
                throw new InvalidOperationException($"{self} and {otherName} both generate the class {className}; rename one of them.");
        }
    }

    private static string GenerateCSharp(
        string inputFilePath,
        string inputFileContents,
        string defaultNamespace)
    {
        // 类名撞车只看文件名、和内容无关：放在解析之前报错，免得内容有错时作者先看到的是别的错误。
        GeneratedNameClash.ThrowIfClashing(inputFilePath);

        string name = Path.GetFileNameWithoutExtension(inputFilePath);
        string className = ComputeClassName(inputFilePath);
        CheckClassNameUnique(inputFilePath, className);

        // 和 code-behind（Foo.cui.cs）用同一个命名空间，两半才拼得成一个 partial 类；还没有 code-behind 时用 VS 给的。
        string codeBehindPath = inputFilePath + ".cs";
        int namespaces = CuiViewModelSync.NamespaceCount(codeBehindPath);
        if (namespaces > 1)
            throw new InvalidOperationException($"{Path.GetFileName(codeBehindPath)} declares {namespaces} namespaces, so partial class {className} in it can't merge with the generated class. Put partial class {className} in one file-scoped namespace (namespace X;).");
        string ns = CuiViewModelSync.NamespaceOf(codeBehindPath) ?? ResolveNamespace(defaultNamespace);

        CuiElement root = ParseRoot(inputFileContents, name);
        // Window 的名字就是文件名，.cui 里写了 Name 也不用（见 CuiElement.ToXml）。
        root.Name = name;

        var emitter = new CSharpTextEmitter();
        CuiTreeWalker.Walk(root, emitter, className);
        string getUIWindowBody = emitter.GetUIWindowBody;
        string buildUIBody = emitter.BuildUIBody();
        string members = emitter.ClassMembers;

        // Window 上的 Internal、AutoRegister：类的可访问性、要不要按名字自动注册（启动时登记名字，第一次取时才创建）。
        string attributes = root.AutoRegister ? $"[CUIAutoRegistration(\"{Esc(name)}\")]\n" : "";
        string modifier = root.Internal ? "internal" : "public";

        // 这个类是完全自动生成的，用户不需要看也不需要改。
        // 它和 {{name}}.cui.cs 里的同名 partial class 拼在一起；交互逻辑写在那边。
        return $$"""
            {{Header}}

            namespace {{ns}};

            {{attributes}}{{modifier}} partial class {{className}} : ICUI
            {
                private string __name;

                /// <summary>按名字共享时的名字：模组 Id/文件名。</summary>
                public string Name => __name ??= global::CradleLoader.UI.UIAPI.Cui.NameFor(typeof({{className}}).Assembly, "{{Esc(name)}}");
            {{members}}
                public UiBoxDesigner GetUIWindow(UiBoxDesignerFamily source)
                {
            {{getUIWindowBody}}
                }

                public void BuildUI(UiBoxDesigner designer)
                {
            {{buildUIBody}}
                }
            }
            """;
    }

    private static string Esc(string value) => CSharpLiteral.Escape(value);

    /// <summary>.cui.cs 的骨架，只在文件不存在时写一次；缺的回调方法桩之后由 <see cref="CuiCodeBehindSync"/> 补。</summary>
    internal static string GenerateCodeBehindSkeleton(string inputFilePath, string defaultNamespace)
    {
        string name = Path.GetFileNameWithoutExtension(inputFilePath);
        string className = ComputeClassName(inputFilePath);
        string ns = ResolveNamespace(defaultNamespace);

        return $$"""
            // {{name}}.cui 的代码文件。
            // 在 {{name}}.cui 里把界面搭好之后，按钮点击等交互逻辑写在这里。
            // 这个文件只会创建一次，以后保存 {{name}}.cui 也不会覆盖它，可以放心修改。
            // .cui 里填了方法名的回调（按钮的 OnClick、窗口的 OnBuildCompleted 等）没有声明时，保存 .cui 会在下面这个类的末尾补一个方法桩，已有的方法不动。

            using CradleLoader;
            using CradleLoader.UI;
            using nel;
            using XX;

            namespace {{ns}};

            partial class {{className}}
            {

            }
            """;
    }

    const string Header = $$"""
        // <auto-generated />
        // Generated by CradleCuiGenerator

        using System;
        using CradleLoader;
        using CradleLoader.UI;
        using nel;
        using XX;
        """;
}
