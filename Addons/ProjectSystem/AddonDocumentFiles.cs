using System;
using System.IO;
using CradleLoader.Addons.Authoring;
using CradleToolkit.Localization;

namespace CradleToolkit.Addons.ProjectSystem;

/// <summary>Tells the three definition file kinds apart by extension; all read and write the same shared format (<c>CradleLoader.Addons.Authoring</c>).</summary>
internal static class AddonDocumentFiles
{
    public static bool TryKindOf(string path, out AddonDocumentKind kind)
    {
        string extension = Path.GetExtension(path ?? string.Empty);
        if (string.Equals(extension, ".citem", StringComparison.OrdinalIgnoreCase))
        {
            kind = AddonDocumentKind.Item;
            return true;
        }

        if (string.Equals(extension, ".cplugin", StringComparison.OrdinalIgnoreCase))
        {
            kind = AddonDocumentKind.Plugin;
            return true;
        }

        if (string.Equals(extension, ".cskill", StringComparison.OrdinalIgnoreCase))
        {
            kind = AddonDocumentKind.Skill;
            return true;
        }

        kind = default;
        return false;
    }

    public static AddonDefinitionDocument Parse(AddonDocumentKind kind, string xml) => kind switch
    {
        AddonDocumentKind.Item => ItemDefinitionDocument.Parse(xml),
        AddonDocumentKind.Plugin => PluginDefinitionDocument.Parse(xml),
        _ => SkillDefinitionDocument.Parse(xml),
    };

    public static AddonDefinitionDocument Template(AddonDocumentKind kind) => kind switch
    {
        AddonDocumentKind.Item => ItemDefinitionDocument.CreateTemplate(),
        AddonDocumentKind.Plugin => PluginDefinitionDocument.CreateTemplate(),
        _ => SkillDefinitionDocument.CreateTemplate(),
    };

    public static string ToXml(AddonDefinitionDocument document) => document switch
    {
        ItemDefinitionDocument item => item.ToXml(),
        PluginDefinitionDocument plugin => plugin.ToXml(),
        SkillDefinitionDocument skill => skill.ToXml(),
        _ => throw new AddonFormatException(Strings.Addons_UnsupportedAddonsDocumentType),
    };
}
