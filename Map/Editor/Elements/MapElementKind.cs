using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace CradleToolkit.Map.Editor.Elements;

/// <summary>One kind of marker (LP). The key prefix decides the kind; description, META keys and usage come from lp-catalog.json.</summary>
public sealed class MapElementKind
{
    private readonly IReadOnlyList<MapKeyHead> _heads;

    /// <summary>A vanilla kind from the catalog.</summary>
    internal MapElementKind(string name, string description, IReadOnlyList<string> prefixes,
        IReadOnlyList<MapElementMetaKey> metaKeys, IReadOnlyList<string> requirements,
        IReadOnlyList<MapElementExample> examples, int lpCount, int mapCount)
        : this(name, description, prefixes, metaKeys, requirements, examples, lpCount, mapCount,
            group: "", isMod: false, previewPxlsPath: null, previewPose: null)
    {
    }

    /// <summary>An element registered by a mod (read by <see cref="ModElementScanner"/>). No catalog data; LP usage is 0.</summary>
    internal MapElementKind(string name, string description, IReadOnlyList<string> prefixes,
        IReadOnlyList<MapElementMetaKey> metaKeys, string group, string? previewPxlsPath, string? previewPose)
        : this(name, description, prefixes, metaKeys, Array.Empty<string>(), Array.Empty<MapElementExample>(), 0, 0,
            group, isMod: true, previewPxlsPath, previewPose)
    {
    }

    private MapElementKind(string name, string description, IReadOnlyList<string> prefixes,
        IReadOnlyList<MapElementMetaKey> metaKeys, IReadOnlyList<string> requirements,
        IReadOnlyList<MapElementExample> examples, int lpCount, int mapCount,
        string group, bool isMod, string? previewPxlsPath, string? previewPose)
    {
        // Plain markers without a dedicated class are written "(plain)start", "(plain)Ev" in the catalog; the marker is removed for display.
        Name = name.StartsWith("(plain)", StringComparison.Ordinal) && name.Length > 7 ? name.Substring(7) : name;
        Description = description;
        Prefixes = prefixes;
        MetaKeys = metaKeys;
        Requirements = requirements;
        Examples = examples;
        LpCount = lpCount;
        MapCount = mapCount;
        Group = group;
        IsMod = isMod;
        PreviewPxlsPath = previewPxlsPath;
        PreviewPose = previewPose;
        _heads = prefixes.Select(MapKeyHead.Parse).OfType<MapKeyHead>().ToList().AsReadOnly();
    }

    /// <summary>Kind name, same as kind in lp-catalog.json, such as Breakable, Exit[LTRB], (plain)Ev.</summary>
    public string Name { get; }

    /// <summary>Description, shown as is.</summary>
    public string Description { get; }

    /// <summary>Prefix spellings in the catalog, such as Breakable_*, ExitL_&lt;target&gt;.</summary>
    public IReadOnlyList<string> Prefixes { get; }

    public IReadOnlyList<MapElementMetaKey> MetaKeys { get; }

    /// <summary>Conditions for using this kind of marker.</summary>
    public IReadOnlyList<string> Requirements { get; }

    /// <summary>Examples from vanilla (as is).</summary>
    public IReadOnlyList<MapElementExample> Examples { get; }

    /// <summary>Number of these LPs across the 489 vanilla maps.</summary>
    public int LpCount { get; }

    /// <summary>Number of vanilla maps with this kind of LP.</summary>
    public int MapCount { get; }

    /// <summary>Panel group name. Empty for vanilla kinds (the panel groups them by name); for mod elements, the CLMapElement Category, or "Mod" when not set.</summary>
    public string Group { get; }

    /// <summary>Whether this is an element registered by a mod (from the project DLL) rather than from the vanilla catalog.</summary>
    public bool IsMod { get; }

    /// <summary>Absolute path of the .pxls for the preview; null when not found in the project or not set.</summary>
    public string? PreviewPxlsPath { get; }

    /// <summary>Pose name for the preview; null means the first pose.</summary>
    public string? PreviewPose { get; }

    /// <summary>Has a prefix usable for keys. false for plain LP (no prefix), which cannot be used to create new markers.</summary>
    public bool IsKeyed => _heads.Count > 0;

    /// <summary>Prefix spellings joined into one line.</summary>
    public string PrefixText => string.Join("  ", Prefixes);

    /// <summary>Length of the longest prefix the key matches; -1 when none.</summary>
    internal int MatchLength(string key)
    {
        int best = -1;
        foreach (MapKeyHead head in _heads)
        {
            if (head.Matches(key) && head.Text.Length > best) best = head.Text.Length;
        }
        return best;
    }

    /// <summary>
    /// Key for a new marker: uses the first prefix. Exact-match ones (start, MGFarm) are returned as is; others get 1, 2, ... appended to the prefix
    /// until it doesn't duplicate keysInLayer.
    /// </summary>
    public string NewKey(IEnumerable<string> keysInLayer)
    {
        if (!IsKeyed) throw new InvalidOperationException(Name + " has no key prefix.");
        MapKeyHead head = _heads[0];
        if (head.Exact) return head.Text;

        var used = new HashSet<string>(keysInLayer, StringComparer.Ordinal);
        string stem = head.Text.EndsWith("_", StringComparison.Ordinal) ? head.Text : head.Text + "_";
        for (int n = 1; ; n++)
        {
            string key = stem + n.ToString(CultureInfo.InvariantCulture);
            if (!used.Contains(key)) return key;
        }
    }

    /// <summary>META prefilled for a new marker: only keys whose <see cref="MapElementMetaKey.PrefillValue"/> is not null, one "key value" per line.</summary>
    public string DefaultComment()
        => string.Join("\n", MetaKeys.Where(m => m.PrefillValue != null).Select(m => m.Name + " " + m.PrefillValue));
}

/// <summary>One META key, i.e. one "key value" line in comment.</summary>
public sealed class MapElementMetaKey
{
    private static readonly Regex LiteralPattern = new Regex(@"^[A-Za-z0-9_.+\-]+$", RegexOptions.CultureInvariant);

    internal MapElementMetaKey(string name, string type, string defaultValue, string meaning, MapEnumValues? enumValues = null)
    {
        Name = name;
        Type = type;
        Default = defaultValue;
        Meaning = meaning;
        EnumValues = enumValues;
        PrefillValue = IsPrefillable(type, defaultValue) ? defaultValue : null;
    }

    public string Name { get; }

    /// <summary>Type spelling in the catalog, such as int, flag, layer name, dir(L/T/R/B).</summary>
    public string Type { get; }

    /// <summary>Default value spelling in the catalog. "-" means no default; "unknown (see code)" means the catalog didn't find it.</summary>
    public string Default { get; }

    /// <summary>Description.</summary>
    public string Meaning { get; }

    /// <summary>The edit box validates as a number (int, float, flag, bool, bool(0/1)). int and bool(0/1) have stricter rules of their own; see the next two properties.</summary>
    public bool IsNumber => Type == "int" || Type == "float" || Type == "flag" || Type == "bool" || Type == "bool(0/1)";

    /// <summary>Integer parameter (type int): accepts only integers, matching int.TryParse in the runtime MapElementLp.TryConvert; "1.5" makes the game keep the default.</summary>
    public bool IsWholeNumber => Type == "int";

    /// <summary>bool of a mod element (type bool(0/1)): the runtime accepts only 0, 1, true, false. bool in the vanilla catalog is not this kind and is still validated as a number.</summary>
    public bool IsZeroOneBool => Type == "bool(0/1)";

    /// <summary>Enum parameter of a mod element (type enum): member names and numeric range; null for other parameters. The vanilla catalog has no enum types.</summary>
    public MapEnumValues? EnumValues { get; }

    /// <summary>Value prefilled when creating a marker; null when not prefilled.</summary>
    public string? PrefillValue { get; }

    /// <summary>
    /// Only a single literal (number, identifier) is prefilled. "-", descriptions with parentheses or spaces, and direction types (-1 is not a valid direction) are not.
    /// </summary>
    private static bool IsPrefillable(string type, string value)
        => value != "-" && !type.Contains("dir") && LiteralPattern.IsMatch(value);
}

/// <summary>
/// Values an enum parameter of a mod element accepts. <see cref="Accepts"/> follows Enum.Parse(type, raw, ignoreCase: true) in the runtime MapElementLp.TryConvert:
/// starting with a digit or sign, it reads an integer of the underlying type (failing when out of range); otherwise splits by commas, and each trimmed part must be a member name (case-insensitive).
/// </summary>
public sealed class MapEnumValues
{
    internal MapEnumValues(IReadOnlyList<string> members, decimal min, decimal max)
    {
        Members = members;
        Min = min;
        Max = max;
    }

    /// <summary>Member names in declaration order.</summary>
    public IReadOnlyList<string> Members { get; }

    public decimal Min { get; }

    public decimal Max { get; }

    public bool Accepts(string text)
    {
        string value = text.Trim();
        if (value.Length == 0) return false;
        char first = value[0];
        if (char.IsDigit(first) || first == '-' || first == '+')
        {
            return decimal.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out decimal number)
                && number >= Min && number <= Max;
        }
        foreach (string part in value.Split(','))
        {
            string name = part.Trim();
            if (!Members.Any(m => string.Equals(m, name, StringComparison.OrdinalIgnoreCase))) return false;
        }
        return true;
    }
}

/// <summary>One example from vanilla, fields kept as is.</summary>
public sealed class MapElementExample
{
    internal MapElementExample(string map, string layer, string key, string comment, string command)
    {
        Map = map;
        Layer = layer;
        Key = key;
        Comment = comment;
        Command = command;
    }

    public string Map { get; }

    public string Layer { get; }

    public string Key { get; }

    public string Comment { get; }

    public string Command { get; }
}

/// <summary>One prefix in the catalog: Text is the start to match; when Exact is true the key must equal it entirely.</summary>
internal sealed class MapKeyHead
{
    private MapKeyHead(string text, bool exact)
    {
        Text = text;
        Exact = exact;
    }

    public string Text { get; }

    public bool Exact { get; }

    /// <summary>
    /// The prefix runs up to the first * &lt; or [, and then matches as a start; with none of them (such as MGFarm or start) the whole key must be equal.
    /// Returns null when there is no prefix.
    /// </summary>
    public static MapKeyHead? Parse(string spec)
    {
        int cut = spec.IndexOfAny(new[] { '*', '<', '[' });
        string text = cut < 0 ? spec : spec.Substring(0, cut);
        if (text.Length == 0) return null;
        return new MapKeyHead(text, cut < 0);
    }

    public bool Matches(string key) => Exact ? key == Text : key.StartsWith(Text, StringComparison.Ordinal);
}
