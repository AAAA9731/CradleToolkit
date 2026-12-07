using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;

namespace CradleToolkit.Map.Editor.Elements;

/// <summary>
/// Catalog of marker kinds. Data is the embedded lp-catalog.json (statistics from the decompiled 0.30i), parsed once on first access.
/// </summary>
public static class MapElementCatalog
{
    private const string ResourceName = "CradleToolkit.Map.Editor.Elements.lp-catalog.json";

    private static readonly Lazy<IReadOnlyList<MapElementKind>> Cache = new Lazy<IReadOnlyList<MapElementKind>>(Load);

    /// <summary>All kinds (the 53 entries in the catalog, including plain LP; plain LP has <see cref="MapElementKind.IsKeyed"/> false).</summary>
    public static IReadOnlyList<MapElementKind> Kinds => Cache.Value;

    /// <summary>
    /// Vanilla plus the mod elements of the project the current cmap is in (mod first). Only vanilla when there is no project or it isn't built.
    /// </summary>
    public static IReadOnlyList<MapElementKind> ForFile(string? cmapPath)
    {
        IReadOnlyList<MapElementKind> mods = ModElementScanner.Scan(cmapPath).Kinds;
        if (mods.Count == 0) return Kinds;
        return mods.Concat(Kinds).ToList().AsReadOnly();
    }

    /// <summary>The kind for a key; when several prefixes match, the longest wins. null for plain LP.</summary>
    public static MapElementKind? Find(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        return Longest(key, Kinds);
    }

    /// <summary>Same as <see cref="Find(string)"/>, but looks in mod elements first (mod element prefixes take precedence over vanilla).</summary>
    public static MapElementKind? Find(string key, string? cmapPath)
    {
        if (string.IsNullOrEmpty(key)) return null;
        return Longest(key, ModElementScanner.Scan(cmapPath).Kinds) ?? Find(key);
    }

    private static MapElementKind? Longest(string key, IEnumerable<MapElementKind> kinds)
    {
        MapElementKind? best = null;
        int bestLength = -1;
        foreach (MapElementKind kind in kinds)
        {
            int length = kind.MatchLength(key);
            if (length > bestLength)
            {
                best = kind;
                bestLength = length;
            }
        }
        return best;
    }

    private static IReadOnlyList<MapElementKind> Load()
    {
        using Stream stream = typeof(MapElementCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Embedded resource not found: " + ResourceName);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        JObject root = JObject.Parse(reader.ReadToEnd());

        var kinds = new List<MapElementKind>();
        if (root["kinds"] is JArray array)
        {
            foreach (JToken token in array)
            {
                var o = (JObject)token;
                kinds.Add(new MapElementKind(
                    Text(o, "kind"),
                    Text(o, "description"),
                    Texts(o["prefix"]),
                    MetaKeys(o["metaKeys"]),
                    Texts(o["requirements"]),
                    Examples(o["examples"]),
                    Int(o, "lpCount"),
                    Int(o, "mapCount")));
            }
        }
        return kinds.AsReadOnly();
    }

    private static string Text(JObject o, string name) => o[name]?.ToString() ?? "";

    private static int Int(JObject o, string name)
        => int.TryParse(o[name]?.ToString() ?? "", NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;

    private static IReadOnlyList<string> Texts(JToken? token)
    {
        if (token is JArray array) return array.Select(t => t.ToString()).ToList();
        return Array.Empty<string>();
    }

    private static IReadOnlyList<MapElementMetaKey> MetaKeys(JToken? token)
    {
        var list = new List<MapElementMetaKey>();
        if (token is JArray array)
        {
            foreach (JToken item in array)
            {
                var o = (JObject)item;
                list.Add(new MapElementMetaKey(Text(o, "name"), Text(o, "type"), Text(o, "default"), Text(o, "meaning")));
            }
        }
        return list;
    }

    private static IReadOnlyList<MapElementExample> Examples(JToken? token)
    {
        var list = new List<MapElementExample>();
        if (token is JArray array)
        {
            foreach (JToken item in array)
            {
                var o = (JObject)item;
                list.Add(new MapElementExample(Text(o, "map"), Text(o, "layer"), Text(o, "key"), Text(o, "comment"), Text(o, "command")));
            }
        }
        return list;
    }
}
