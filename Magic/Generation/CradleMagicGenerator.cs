using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
#if !CRADLE_VSCODE
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
#endif
using CradleLoader.Magic.Authoring;
using CradleToolkit.Localization;

namespace CradleToolkit.Magic.Generation;

/// <summary>
/// Single-file generator <c>.cmagic</c> → <c>.cmagic.g.cs</c>.
///
/// A group of three files: <c>ExampleMagic.cmagic</c> (static parameters, written by the editor),
/// <c>ExampleMagic.cmagic.g.cs</c> (written by this generator), <c>ExampleMagic.cmagic.cs</c> (the author's RunAsync).
///
/// Fails the same way as the other generators in this repo: throw → one error in the Error List (with location when available) → failure output
/// (<see cref="GeneratorOutput.Failed"/>, an #error at compile time). There are no error codes
/// because <c>.cmagic</c> has only about ten fields; line-by-line diagnostics are needed for the author's C#, which is the compiler's job.
///
/// Everything is generated in memory before handing it to VS: a string of CS errors from half a generated file is much harder to trace than "cannot read this file".
/// On failure the output is the failure text, so the previous <c>.g.cs</c> does not linger and compile with stale content.
/// </summary>
[ComVisible(true)]
[Guid("f68048c2-8be0-4a86-90e3-ff6cd81ed8be")]
[ClassInterface(ClassInterfaceType.None)]
public sealed class CradleMagicGenerator
#if !CRADLE_VSCODE
    : IVsSingleFileGenerator
#endif
{
    public const string GeneratorName = "CradleMagicGenerator";

#if !CRADLE_VSCODE
    /// <summary>
    /// Visual Studio names the output "source file without its own extension + DefaultExtension",
    /// so this must return <c>.cmagic.g.cs</c> for <c>ExampleMagic.cmagic</c> to produce
    /// <c>ExampleMagic.cmagic.g.cs</c> (not <c>ExampleMagic.g.cs</c>).
    /// </summary>
    public int DefaultExtension(out string pbstrDefaultExtension)
    {
        pbstrDefaultExtension = ".cmagic.g.cs";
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
        ThreadHelper.ThrowIfNotOnUIThread();
        pcbOutput = 0;

        try
        {
            string generated = Build(wszInputFilePath, bstrInputFileContents, wszDefaultNamespace);
            return GeneratorOutput.Write(GeneratorOutput.WithHashLine(bstrInputFileContents, generated), rgbOutputFileContents, out pcbOutput);
        }
        catch (Exception ex)
        {
            return GeneratorOutput.Fail(pGenerateProgress, wszInputFilePath, bstrInputFileContents, ex, rgbOutputFileContents, out pcbOutput);
        }
    }
#endif

    /// <summary>The generation pipeline. Throws when the file is unreadable or the name is unusable; the caller turns it into one Error List line.</summary>
    internal static string Build(string inputFilePath, string inputFileContents, string defaultNamespace)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        // Name clashes in the same folder are reported before parsing: Fire.cmagic and Fire.ceffect generate types with the same name and fail to compile.
        GeneratedNameClash.ThrowIfClashing(inputFilePath);

        string className = MagicFileGroup.ClassNameOf(inputFilePath);
        if (!MagicIdentifier.IsValidName(className))
        {
            throw new MagicFormatException(
                "'" + className + Strings.Magic_CannotBeUsedAsAC);
        }

        string namespaceName = ResolveNamespace(defaultNamespace);
        if (!MagicIdentifier.IsValidNamespace(namespaceName))
        {
            throw new MagicFormatException("'" + namespaceName + Strings.Magic_IsNotAValidCNamespace);
        }

        MagicDefinitionDocument document = MagicDefinitionDocument.Parse(inputFileContents);

        // The Id is the only field that a default cannot cover: it goes into the registry and determines the numeric Id assigned in players' saves.
        // Other invalid fields only give wrong numbers, but magic with an invalid Id cannot register at all, so it is stopped here instead of generating a useless definition.
        if (!MagicIdentifier.IsValidMagicId(document.Id))
        {
            throw new MagicFormatException(
                "'" + document.Id + Strings.Magic_IsNotAUsableMagicId +
                Strings.Magic_ForExampleMymodFireball);
        }

        // Basic float fields must be finite in generated code: NaN and infinity become NaNf and Infinityf, which do not compile.
        RequireFinite(document.CastTime, "CastTime");
        RequireFinite(document.MpCrystalizeRatio, "MpCrystalizeRatio");
        RequireFinite(document.NeutralCrystalizeRatio, "NeutralCrystalizeRatio");
        RequireFinite(document.PrepareTime, "PrepareTime");
        RequireFinite(document.ManaDrainLock, "ManaDrainLock");
        RequireFinite(document.ShotgunRatio, "ShotgunRatio");
        RequireFinite(document.SuperArmorTiredTime, "SuperArmorTiredTime");

        // Custom properties become static members of the generated class: an invalid, duplicate or clashing name, or a value not matching the type, makes the generated code fail to compile or silently become 0.
        // Uses the same rules as the editor; reports the first problem and generates nothing.
        string? propertyProblem = MagicCustomPropertyRules.FirstProblem(document.Properties, className);
        if (propertyProblem != null)
        {
            throw new MagicFormatException(propertyProblem);
        }

        string? iconImage = ResolveIconImage(inputFilePath, document);

        string codeBehindPath = MagicFileGroup.CodeBehindPathOf(inputFilePath);
        if (!File.Exists(codeBehindPath))
        {
            // On the normal path MagicFileCoordinator creates the skeleton first; getting here means the author deleted it.
            // Without it, the generated half of the partial class cannot reference RunAsync.
            throw new MagicFormatException(
                Strings.Magic_Missing + Path.GetFileName(codeBehindPath) + Strings.Magic_ItMustDeclarePartialClass +
                className + Strings.Magic_With + MagicCodeBehindContract.SignatureText + Strings.Magic_Symbol);
        }

        return MagicCSharpEmitter.Emit(document, className, namespaceName, iconImage);
    }

    private static void RequireFinite(float value, string fieldName)
    {
        if (!MagicCustomPropertyRules.IsFinite(value))
        {
            throw new MagicFormatException("'" + fieldName + Strings.Magic_MustBeAFiniteNumberNot);
        }
    }

    internal static string ResolveNamespace(string defaultNamespace) =>
        string.IsNullOrWhiteSpace(defaultNamespace)
            ? MagicCodeBehindContract.FallbackNamespace
            : defaultNamespace;

    /// <summary>
    /// When Icon is the id of an image in Res, returns its full name; generated code hands the image to CradleLoader at runtime.
    /// Returns null when Icon is empty; throws when not found or when several images share the name.
    /// </summary>
    private static string? ResolveIconImage(string inputFilePath, MagicDefinitionDocument document)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        string icon = (document.Icon ?? "").Trim();
        if (icon.Length == 0)
        {
            return null;
        }

        var images = CradleToolkit.Addons.ProjectSystem.AddonIcons.Matches(
            CradleToolkit.Addons.ProjectSystem.AddonIcons.CatalogFor(inputFilePath), icon);
        if (images.Count == 1)
        {
            return images[0].Reference;
        }

        if (images.Count > 1)
        {
            throw new MagicFormatException(
                Strings.Magic_SeveralResImagesAreCalled + icon + " (" + string.Join(Strings.Magic_Symbol2, images.Select(x => x.Reference)) + Strings.Magic_WriteTheFullName2);
        }

        throw new MagicFormatException(
            Strings.Magic_Icon2 + icon + Strings.Magic_NoResImageHasThisId2);
    }
}
