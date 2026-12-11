using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Xml;
using System.Xml.Linq;
#if !CRADLE_VSCODE
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
#endif
using CradleToolkit.Localization;

namespace CradleToolkit.Cui.CuiVisualEditor;

[ComVisible(true)]
[Guid("b82bbc94-2390-42c3-be1c-4e842cd91671")]
[ClassInterface(ClassInterfaceType.None)]
public sealed class CradleCuiGenerator
#if !CRADLE_VSCODE
    : IVsSingleFileGenerator
#endif
{
    public const string GeneratorName = "CradleCuiGenerator";

#if !CRADLE_VSCODE
    public int DefaultExtension(out string pbstrDefaultExtension)
    {
        // Include the source extension: VS strips .cui and appends this value, so Test.clang in the same folder outputs Test.clang.g.cs and does not write to the same file.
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
#endif

    internal static string ComputeClassName(string inputFilePath)
        => CradleToolkit.Cui.CSharpLiteral.SanitizeIdentifierPart(Path.GetFileNameWithoutExtension(inputFilePath)).ToUpperInvariant();

    internal static string ResolveNamespace(string defaultNamespace)
        => string.IsNullOrWhiteSpace(defaultNamespace) ? "Cradle.Generated" : defaultNamespace;

    /// <summary>
    /// Parses the XML content of a .cui file into a CuiElement tree; empty content (just created) is an empty window.
    /// Throws on bad XML, bad values, a root element other than Window, or unknown elements (the caller reports it as a generation error and outputs failure text, rather than generating an empty UI).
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
            // Errors such as bad values are thrown from CuiElement without a location: find the failing element and append its line number to the message, which GeneratorOutput.Locate recognizes.
            int line = FailingLine(doc);
            if (line > 0)
                throw new InvalidDataException(ex.Message + " (line " + line + ")", ex);
            throw;
        }

        if (parsed == null || parsed.ElementType != CuiElementType.Window)
            throw new InvalidDataException(string.Format(Strings.Cui_TheRootElementMustBeWindow, doc.Name.LocalName));
        return parsed;
    }

    /// <summary>Line number of the innermost element that failed to parse: finds the first child that cannot parse itself (throws, or is an unknown element) and recurses into it; when all parse, it is this element itself.</summary>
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

    // Callback parameters, following the game's delegates (FnBtnBindings, FnRadioBindings, aBtnMeter.FnMeterBindings and so on).
    // CollectRequiredHandlers and GetHandlerSignature both use these constants so the signatures match.
    private const string ClickSig = "XX.aBtn _B";
    private const string RadioChangedSig = "XX.BtnContainerRadio<XX.aBtn> container, int previous, int current";
    private const string SliderChangedSig = "XX.aBtnMeter button, float previous, float current";
    private const string InputChangedSig = "XX.LabeledInputField field";
    private const string ColorChangedSig = "XX.aBtnColorCell button, UnityEngine.Color32 previous, UnityEngine.Color32 current";
    private const string BuildCompletedSig = "UiBoxDesigner designer";
    private const string ReturnFalse = "return false;";

    // OnChanged and OnChangedDelay returning false rejects the change (the slider, radio or input value reverts), so stubs accept by default.
    private const string ReturnTrue = "return true;";

    /// <summary>A callback method that must exist in .cui.cs: method name, return type, parameters and stub body. OnBuildCompleted returns void; the rest return bool.</summary>
    internal sealed class HandlerRequirement
    {
        public string MethodName;
        public string ReturnType;
        public string Parameters;
        public string DefaultBody;
    }

    /// <summary>Callback methods filled in this .cui (OnClick, OnChanged, OnChangedDelay, OnColorChanged, OnBuildCompleted) and their signatures.</summary>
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
    /// Signature for an element type plus callback kind (OnClick, OnChanged, OnChangedDelay, OnColorChanged, OnBuildCompleted); the caller fills in the method name.
    /// Used by the "Create" button on the editor's callback page (the method name may still be empty then). Returns null when this element has no such callback.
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
    /// Reports an error when another .cui in the same folder computes the same class name: both generated classes would declare same-named members, and partial would merge them into one class.
    /// Names differing only in punctuation or case count as the same (ComputeClassName sanitizes and uppercases).
    /// </summary>
    private static void CheckClassNameUnique(string inputFilePath, string className)
    {
        string fullPath = Path.GetFullPath(inputFilePath);
        string self = Path.GetFileName(fullPath);
        foreach (string other in Directory.EnumerateFiles(Path.GetDirectoryName(fullPath), "*.cui"))
        {
            // "*.cui" on Windows also matches extensions like .cuix, so filter by extension again.
            string otherName = Path.GetFileName(other);
            if (string.Equals(otherName, self, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetExtension(otherName), ".cui", StringComparison.OrdinalIgnoreCase))
                continue;

            if (ComputeClassName(other) == className)
                throw new InvalidOperationException(string.Format(Strings.Cui_AndBothGenerateTheClassRename, self, otherName, className));
        }
    }

    internal static string GenerateCSharp(
        string inputFilePath,
        string inputFileContents,
        string defaultNamespace)
    {
        // A class name collision depends only on the file name, not the content: report it before parsing so the author does not see some other error first when the content is also wrong.
        GeneratedNameClash.ThrowIfClashing(inputFilePath);

        string name = Path.GetFileNameWithoutExtension(inputFilePath);
        string className = ComputeClassName(inputFilePath);
        CheckClassNameUnique(inputFilePath, className);

        // Use the same namespace as the code-behind (Foo.cui.cs) so the two halves combine into one partial class; without a code-behind yet, use the one VS provides.
        string codeBehindPath = inputFilePath + ".cs";
        int namespaces = CuiViewModelSync.NamespaceCount(codeBehindPath);
        if (namespaces > 1)
            throw new InvalidOperationException(string.Format(Strings.Cui_DeclaresNamespacesSoPartialClassIn, Path.GetFileName(codeBehindPath), namespaces, className));
        string ns = CuiViewModelSync.NamespaceOf(codeBehindPath) ?? ResolveNamespace(defaultNamespace);

        CuiElement root = ParseRoot(inputFileContents, name);
        // The Window's name is the file name; a Name written in the .cui is not used (see CuiElement.ToXml).
        root.Name = name;

        var emitter = new CSharpTextEmitter();
        CuiTreeWalker.Walk(root, emitter, className);
        string getUIWindowBody = emitter.GetUIWindowBody;
        string buildUIBody = emitter.BuildUIBody();
        string members = emitter.ClassMembers;

        // Internal and AutoRegister on Window: the class accessibility, and whether to auto-register by name (the name is registered at startup, created on first get).
        string attributes = root.AutoRegister ? $"[CUIAutoRegistration(\"{Esc(name)}\")]\n" : "";
        string modifier = root.Internal ? "internal" : "public";

        // This class is fully auto-generated; users need not read or change it.
        // It combines with the same-named partial class in {{name}}.cui.cs; interaction logic goes there.
        return $$"""
            {{Header}}

            namespace {{ns}};

            {{attributes}}{{modifier}} partial class {{className}} : ICUI
            {
                private string __name;

                /// <summary>Name used for sharing by name: mod Id/file name.</summary>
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

    /// <summary>Skeleton of .cui.cs, written only once when the file does not exist; missing callback stubs are added later by <see cref="CuiCodeBehindSync"/>.</summary>
    internal static string GenerateCodeBehindSkeleton(string inputFilePath, string defaultNamespace)
    {
        string name = Path.GetFileNameWithoutExtension(inputFilePath);
        string className = ComputeClassName(inputFilePath);
        string ns = ResolveNamespace(defaultNamespace);

        return $$"""
            // Code file for {{name}}.cui.
            // After building the UI in {{name}}.cui, write interaction logic such as button clicks here.
            // This file is created only once; saving {{name}}.cui later never overwrites it, so it is safe to edit.
            // When a callback with a method name filled in the .cui (a button's OnClick, the window's OnBuildCompleted and so on) is not declared, saving the .cui adds a method stub at the end of the class below; existing methods are left alone.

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
