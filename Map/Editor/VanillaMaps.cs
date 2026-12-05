using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AicTmapToCmap;
using CradleLoader.Map.Authoring;

namespace CradleToolkit.Map.Editor;

/// <summary>原版地图的列表、key 校验和转换（"New from vanilla map"）。转换器源码链接自 CradleLoader/tools/AicTmapToCmap。</summary>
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

    /// <summary>游戏目录下的全部原版地图；不含 *.old.tmap 备份，以 _ 开头的排在最后。</summary>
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

    /// <summary>不合法时返回原因（英文，显示在对话框里）；合法返回 null。</summary>
    internal static string? CheckKey(string key, IReadOnlyCollection<string> vanillaKeys)
    {
        if (string.IsNullOrEmpty(key)) return "The map key can't be empty.";
        if (Encoding.UTF8.GetByteCount(key) > 255) return "The map key is longer than 255 bytes.";
        if (!KeyPattern.IsMatch(key)) return "Use letters, digits, '_', '-' and '.' only; don't start with '.'.";
        if (vanillaKeys.Contains(key, StringComparer.OrdinalIgnoreCase)) return "A vanilla map already uses this key.";
        return null;
    }

    /// <summary>建议的 key：当前文件名（不重名时），否则 cl_ + 原版 key。</summary>
    internal static string SuggestKey(string? documentPath, string vanillaKey, IReadOnlyCollection<string> vanillaKeys)
    {
        string? fileKey = documentPath == null ? null : System.IO.Path.GetFileNameWithoutExtension(documentPath);
        if (fileKey != null && CheckKey(fileKey, vanillaKeys) == null) return fileKey;
        return "cl_" + vanillaKey;
    }

    /// <summary>用游戏的芯片表转换一张原版地图，key 换成 newKey。warnings 收集转换器的警告文字。</summary>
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
