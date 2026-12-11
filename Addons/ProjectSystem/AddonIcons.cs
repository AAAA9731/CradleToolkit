using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Cui.CuiVisualEditor;
using CradleToolkit.Res.Cres;
#if !CRADLE_VSCODE
using Microsoft.VisualStudio.Shell;
#endif

namespace CradleToolkit.Addons.ProjectSystem;

/// <summary>
/// Icon in a definition can be the id of an image in the mod's Res: an MImage field marked <c>[CLResource]</c> in the project, written as <c>Icons.Potion</c>
/// (Class.Field, as shown in the CUI Image dropdown) or as the full name with namespace. Entries read as Image in .cres are such fields.
/// Both the editor and the generator resolve ids here.
/// </summary>
internal static class AddonIcons
{
    /// <summary>Image catalog of the project containing the definition file. The project root is the first parent folder containing a .csproj; the VS project model is not used.</summary>
    public static CradleResourceCatalog CatalogFor(string definitionPath)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        string probe = definitionPath ?? string.Empty;
        try
        {
            for (string? dir = Path.GetDirectoryName(probe); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                if (Directory.EnumerateFiles(dir, "*.csproj").Any())
                {
                    probe = Path.Combine(dir, Path.GetFileName(probe));
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
        {
            // Without a project root, use the definition file's own path.
        }

        return CradleResourceCatalog.ForCuiFile(probe);
    }

    /// <summary>Finds an image by id: returns it when exactly one matches; null when none match or several share the name (different namespaces), see <see cref="Matches"/>.</summary>
    public static CradleImageResource? Find(CradleResourceCatalog catalog, string? text)
    {
        IReadOnlyList<CradleImageResource> matches = Matches(catalog, text);
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>Finds all images matching the id: the full name first (only that one), then <c>Class.Field</c> (several may share it, deduplicated by full name).</summary>
    public static IReadOnlyList<CradleImageResource> Matches(CradleResourceCatalog catalog, string? text)
    {
        string id = (text ?? string.Empty).Trim();
        if (id.Length == 0)
        {
            return Array.Empty<CradleImageResource>();
        }

        if (catalog.TryGet(id, out CradleImageResource exact))
        {
            return new[] { exact };
        }

        return catalog.Images
            .Where(image => string.Equals(image.DisplayName, id, StringComparison.Ordinal))
            .GroupBy(image => image.Reference, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToList();
    }

    /// <summary>Icon for items and skill books can be a vanilla item icon index; for plugins, a vanilla plugin icon frame name.</summary>
    public static bool IsGameIconNumber(string? text) =>
        int.TryParse((text ?? string.Empty).Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _);

#if !CRADLE_VSCODE
    /// <summary>The Res image for a definition file: ProjectRoot\Res\Icons\&lt;ClassName&gt;.png.</summary>
    public static string PictureFor(string definitionPath)
    {
        return Path.Combine(AddonStaffLooks.ProjectRootOf(definitionPath), "Res", "Icons", Path.GetFileNameWithoutExtension(definitionPath) + ".png");
    }

    /// <summary>
    /// Puts the png into Res\Icons of the definition's project, registers it in Icons.cres, adds it to the project, and returns the Res image id (Class.Field, such as Icons.Potion).
    /// </summary>
    public static string Import(string definitionPath, string pngPath)
    {
#if !CRADLE_VSCODE
        ThreadHelper.ThrowIfNotOnUIThread();
#endif
        string picture = PictureFor(definitionPath);
        string folder = Path.GetDirectoryName(picture)!;
        Directory.CreateDirectory(folder);

        // If the chosen file is already that Res image, do not copy it onto itself.
        if (!string.Equals(Path.GetFullPath(pngPath), Path.GetFullPath(picture), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(pngPath, picture, true);
        }

        string cresPath = Path.Combine(folder, "Icons.cres");
        CresDocument doc = ProjectFileText.Exists(cresPath) ? CresDocument.Parse(ProjectFileText.Read(cresPath)) : new CresDocument();
        string fileName = Path.GetFileName(picture);
        CresEntry? entry = doc.Entries.FirstOrDefault(e => string.Equals(e.File, fileName, StringComparison.OrdinalIgnoreCase));
        if (entry != null)
        {
            // The image is already registered: keep its field name; the kind follows the image.
            entry.Kind = CresKind.Image;
        }
        else
        {
            var taken = new HashSet<string>(doc.Entries.Select(e => e.Name), StringComparer.Ordinal);
            entry = new CresEntry { Name = CresNames.MakeUnique(CresNames.FromFileName(fileName), taken, "Icons"), File = fileName, Kind = CresKind.Image };
            doc.Entries.Add(entry);
        }

        ProjectFileText.Write(cresPath, doc.ToXmlString());
        AddonStaffLooks.AddToProject(definitionPath, picture, cresPath);
        return "Icons." + entry.Name;
    }

#endif
    public static string? IconOf(AddonDefinitionDocument document) => document switch
    {
        ItemDefinitionDocument item => item.Icon,
        PluginDefinitionDocument plugin => plugin.Icon,
        SkillDefinitionDocument skill => skill.Icon,
        _ => null,
    };
}
