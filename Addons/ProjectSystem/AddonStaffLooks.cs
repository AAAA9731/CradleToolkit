using System;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Res.Cres;
using EnvDTE;
using Microsoft.VisualStudio.Shell;

namespace CradleToolkit.Addons.ProjectSystem;

/// <summary>
/// 法杖外观图。模板和说明图是嵌入的资源；上传的图放进项目 Res\Staffs 并登记到 Staffs.cres。
/// </summary>
internal static class AddonStaffLooks
{
    private const string FolderName = "Staffs";
    private const string CresName = "Staffs.cres";
    private const string TemplateResource = "CradleToolkit.Addons.Templates.StaffTemplate.png";
    private const string GuideResource = "CradleToolkit.Addons.Templates.StaffTemplate.guide.png";

    /// <summary>把嵌入的模板写到 pngPath，说明图写到同名的 .guide.png。</summary>
    public static void SaveTemplate(string pngPath)
    {
        WriteResource(TemplateResource, pngPath);
        WriteResource(GuideResource, Path.ChangeExtension(pngPath, null) + ".guide.png");
    }

    /// <summary>尺寸合格返回 null；读不了或尺寸不对时返回英文提示。</summary>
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
            // IO 和解码错误都说明文件读不了。
            return "This file can't be read as a picture.";
        }

        if (width == AddonStaffTemplate.Width && height == AddonStaffTemplate.Height)
        {
            return null;
        }

        return $"The picture is {width}x{height}; it must be {AddonStaffTemplate.Width}x{AddonStaffTemplate.Height}, the size of the staff template.";
    }

    /// <summary>定义文件对应的 Res 图：项目根\Res\Staffs\&lt;类名&gt;.png。</summary>
    public static string PictureFor(string definitionPath)
    {
        return Path.Combine(ProjectRootOf(definitionPath), "Res", FolderName, Path.GetFileNameWithoutExtension(definitionPath) + ".png");
    }

    /// <summary>
    /// 把 png 放进定义所在项目的 Res\Staffs，登记到 Staffs.cres 并加进项目，返回 Res 图的 id（类名.字段名，如 Staffs.EmberStaff）。
    /// </summary>
    public static string Import(string definitionPath, string pngPath)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        string picture = PictureFor(definitionPath);
        string folder = Path.GetDirectoryName(picture)!;
        Directory.CreateDirectory(folder);

        // 选的已经是 Res 里的那张图时不再拷贝，免得自己覆盖自己。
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

    /// <summary>把图和 .cres 加进定义所在的项目（已经在项目里的不重复加），并让 .cres 重新生成。</summary>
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
            // 文件已经写好，加进项目失败只记到调试输出。
            ToolkitOutput.Warning("couldn't add " + Path.GetFileName(picturePath) + " to the project: " + ex.Message + ". Add it by hand.");
        }
    }

    /// <summary>把嵌入资源按名字写到 path。</summary>
    private static void WriteResource(string resourceName, string path)
    {
        using Stream source = typeof(AddonStaffLooks).Assembly.GetManifestResourceStream(resourceName) ?? throw new InvalidOperationException("Missing embedded resource " + resourceName + ".");
        using FileStream target = File.Create(path);
        source.CopyTo(target);
    }

    /// <summary>往上找第一个含 .csproj 的目录当项目根，不走 VS 项目模型。</summary>
    internal static string ProjectRootOf(string definitionPath)
    {
        for (string? dir = Path.GetDirectoryName(definitionPath); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
        {
            if (Directory.EnumerateFiles(dir, "*.csproj").Any())
            {
                return dir;
            }
        }

        throw new InvalidOperationException("The .citem isn't inside a project folder.");
    }
}
