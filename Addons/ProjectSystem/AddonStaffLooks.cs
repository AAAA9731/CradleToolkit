using System;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Res.Cres;
#if !CRADLE_VSCODE
using EnvDTE;
using Microsoft.VisualStudio.Shell;
#endif
using CradleToolkit.Localization;

namespace CradleToolkit.Addons.ProjectSystem;

/// <summary>
/// Staff look images. The template and guide image are embedded resources; uploaded images go into the project's Res\Staffs and are registered in Staffs.cres.
/// </summary>
internal static class AddonStaffLooks
{
    private const string FolderName = "Staffs";
    private const string CresName = "Staffs.cres";
    private const string TemplateResource = "CradleToolkit.Addons.Templates.StaffTemplate.png";
    private const string GuideResource = "CradleToolkit.Addons.Templates.StaffTemplate.guide.png";

    /// <summary>Writes the embedded template to pngPath and the guide image to the matching .guide.png.</summary>
    public static void SaveTemplate(string pngPath)
    {
        WriteResource(TemplateResource, pngPath);
        WriteResource(GuideResource, Path.ChangeExtension(pngPath, null) + ".guide.png");
    }

    /// <summary>Returns null when the size is valid; an English message when unreadable or the wrong size.</summary>
    public static string? SizeProblem(string pngPath)
    {
        int width, height;
        try
        {
            using FileStream stream = File.OpenRead(pngPath);
            BitmapFrame frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            width = frame.PixelWidth;
            height = frame.PixelHeight;
        }
        catch (Exception)
        {
            // IO and decoding errors both mean the file cannot be read.
            return Strings.Addons_ThisFileCanTBeRead;
        }

        if (width == AddonStaffTemplate.Width && height == AddonStaffTemplate.Height)
        {
            return null;
        }

        return string.Format(Strings.Addons_ThePictureIsXItMust, width, height, AddonStaffTemplate.Width, AddonStaffTemplate.Height);
    }

#if !CRADLE_VSCODE
    /// <summary>The Res image for a definition file: ProjectRoot\Res\Staffs\&lt;ClassName&gt;.png.</summary>
    public static string PictureFor(string definitionPath)
    {
        return Path.Combine(ProjectRootOf(definitionPath), "Res", FolderName, Path.GetFileNameWithoutExtension(definitionPath) + ".png");
    }

    /// <summary>
    /// Puts the png into Res\Staffs of the definition's project, registers it in Staffs.cres, adds it to the project, and returns the Res image id (Class.Field, such as Staffs.EmberStaff).
    /// </summary>
    public static string Import(string definitionPath, string pngPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string picture = PictureFor(definitionPath);
        string folder = Path.GetDirectoryName(picture)!;
        Directory.CreateDirectory(folder);

        // If the chosen file is already that Res image, do not copy it onto itself.
        if (!string.Equals(Path.GetFullPath(pngPath), Path.GetFullPath(picture), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(pngPath, picture, true);
        }

        string cresPath = Path.Combine(folder, CresName);
        CresDocument doc = ProjectFileText.Exists(cresPath) ? CresDocument.Parse(ProjectFileText.Read(cresPath)) : new CresDocument();
        string className = Path.GetFileNameWithoutExtension(definitionPath);
        var entry = new CresEntry { Name = className, File = className + ".png", Kind = CresKind.Image };
        int index = doc.Entries.FindIndex(e => string.Equals(e.Name, className, StringComparison.Ordinal));
        if (index >= 0)
        {
            doc.Entries[index] = entry;
        }
        else
        {
            doc.Entries.Add(entry);
        }

        ProjectFileText.Write(cresPath, doc.ToXmlString());
        AddToProject(definitionPath, picture, cresPath);
        return "Staffs." + className;
    }

    /// <summary>Adds the image and .cres to the definition's project (skipping ones already there) and regenerates the .cres.</summary>
    internal static void AddToProject(string definitionPath, string picturePath, string cresPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        try
        {
            var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
            if (dte == null)
            {
                return;
            }

            if (dte.Solution.FindProjectItem(definitionPath)?.ContainingProject is not EnvDTE.Project project)
            {
                return;
            }

            _ = dte.Solution.FindProjectItem(picturePath) ?? project.ProjectItems.AddFromFile(picturePath);
            ProjectItem cresItem = dte.Solution.FindProjectItem(cresPath) ?? project.ProjectItems.AddFromFile(cresPath);
            CradleToolkitPackage.EnableAndGenerate(cresItem);
        }
        catch (Exception ex)
        {
            // The files are already written; a failure to add them to the project is only logged to debug output.
            ToolkitOutput.Warning(Strings.Addons_CouldnTAdd2 + Path.GetFileName(picturePath) + Strings.Addons_ToTheProject + ex.Message + Strings.Addons_AddItByHand);
        }
    }

#endif
    /// <summary>Writes an embedded resource to path by name.</summary>
    private static void WriteResource(string resourceName, string path)
    {
        using Stream source = typeof(AddonStaffLooks).Assembly.GetManifestResourceStream(resourceName) ?? throw new InvalidOperationException(Strings.Addons_MissingEmbeddedResource + resourceName + Strings.Addons_Symbol5);
        using FileStream target = File.Create(path);
        source.CopyTo(target);
    }

    /// <summary>Walks up to the first folder containing a .csproj as the project root; the VS project model is not used.</summary>
    internal static string ProjectRootOf(string definitionPath)
    {
        for (string? dir = Path.GetDirectoryName(definitionPath); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
        {
            if (Directory.EnumerateFiles(dir, "*.csproj").Any())
            {
                return dir;
            }
        }

        throw new InvalidOperationException(Strings.Addons_TheCitemIsnTInsideA);
    }
}
