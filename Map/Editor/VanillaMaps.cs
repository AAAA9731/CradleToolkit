using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AicTmapToCmap;
using CradleLoader.Map.Authoring;

namespace CradleToolkit.Map.Editor;

/// <summary>Vanilla map list, key validation and conversion ("New from vanilla map"). The converter source is linked from CradleLoader/tools/AicTmapToCmap.</summary>
internal static class VanillaMaps
{
    private static readonly Regex KeyPattern = new Regex("^[A-Za-z0-9_-][A-Za-z0-9_.-]*$");

    internal sealed class Entry
    {
        public Entry(string key, string path, long size)
        {
            Key = key;
            Path = path;
            Size = size;
        }

        public string Key { get; }

        public string Path { get; }

        public long Size { get; }

        public override string ToString() => Key;
    }

    internal static string MapDirectory(string gameDirectory)
        => System.IO.Path.Combine(gameDirectory, "AliceInCradle_Data", "StreamingAssets", "m2d");

    /// <summary>All vanilla maps in the game folder; excludes *.old.tmap backups; those starting with _ go last.</summary>
    internal static IReadOnlyList<Entry> List(string gameDirectory)
    {
        string dir = MapDirectory(gameDirectory);
        if (!Directory.Exists(dir)) return Array.Empty<Entry>();
        return Directory.EnumerateFiles(dir, "*.tmap")
            .Where(path => !path.EndsWith(".old.tmap", StringComparison.OrdinalIgnoreCase))
            .Select(path => new Entry(System.IO.Path.GetFileNameWithoutExtension(path), path, new FileInfo(path).Length))
            .OrderBy(entry => entry.Key.StartsWith("_", StringComparison.Ordinal) ? 1 : 0)
            .ThenBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Returns the reason when invalid (in English, shown in the dialog); null when valid.</summary>
    internal static string? CheckKey(string key, IReadOnlyCollection<string> vanillaKeys)
    {
        if (string.IsNullOrEmpty(key)) return "The map key can't be empty.";
        if (Encoding.UTF8.GetByteCount(key) > 255) return "The map key is longer than 255 bytes.";
        if (!KeyPattern.IsMatch(key)) return "Use letters, digits, '_', '-' and '.' only; don't start with '.'.";
        if (vanillaKeys.Contains(key, StringComparer.OrdinalIgnoreCase)) return "A vanilla map already uses this key.";
        return null;
    }

    /// <summary>Suggested key: the current file name (when not taken), otherwise cl_ + the vanilla key.</summary>
    internal static string SuggestKey(string? documentPath, string vanillaKey, IReadOnlyCollection<string> vanillaKeys)
    {
        string? fileKey = documentPath == null ? null : System.IO.Path.GetFileNameWithoutExtension(documentPath);
        if (fileKey != null && CheckKey(fileKey, vanillaKeys) == null) return fileKey;
        return "cl_" + vanillaKey;
    }

    /// <summary>Converts a vanilla map with the game's chip table, replacing the key with newKey. warnings collects the converter's warning text.</summary>
    internal static CmapDocument Convert(string gameDirectory, Entry map, string newKey, List<string> warnings)
    {
        string chips = System.IO.Path.Combine(MapDirectory(gameDirectory), "__m2d_chips.dat");
        ChipCatalog catalog = ChipCatalog.Load(chips);
        var diagnostics = new DiagnosticSink();
        CmapDocument document = new TmapConverter(map.Path, catalog, diagnostics).Convert();
        foreach (ConversionDiagnostic item in diagnostics.Items)
            warnings.Add(item.ToString());
        if (diagnostics.HasErrors)
            throw new InvalidDataException("The vanilla map could not be converted: " + string.Join("; ", warnings));
        document.Key = newKey;
        document.Validate();
        return document;
    }
}
