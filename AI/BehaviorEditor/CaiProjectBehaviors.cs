#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using CradleLoader.AI.Authoring;
using CradleToolkit.Map.Connections;
using CradleToolkit.Localization;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>An item in the SubTree combo box: behavior id and source ("built-in" or a file name in the project).</summary>
public sealed class CaiBehaviorOption
{
    public CaiBehaviorOption(string id, string source)
    {
        Id = id;
        Source = source;
    }

    public string Id { get; }
    public string Source { get; }

    /// <summary>The text shown in the editable combo box is the id.</summary>
    public override string ToString() => Id;
}

/// <summary>
/// Behavior table of the project holding the current .cai (the nearest folder containing *.csproj, or the file's folder if none), plus built-in behaviors.
/// Project files are cached by modification time and size, and only changed files are reparsed; built-in behaviors are parsed once from the Toolkit's embedded resources.
/// The current file itself is not in the table: the editor's content comes from the current document, not the old version on disk.
/// </summary>
public sealed class CaiProjectBehaviors
{
    const string BuiltInPrefix = "CradleToolkit.BuiltInBehaviors.";
    const string BuiltInSource = "built-in";

    static List<CaiDocument>? builtIn;

    readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
    readonly List<string> unreadable = new List<string>();
    string? directory;
    string? selfPath;

    sealed class Entry
    {
        public DateTime Written;
        public long Length;
        public CaiDocument? Document;
        public string? Error;
    }

    /// <summary>Full path of the current file; null for a new unsaved file.</summary>
    public string? SelfPath => selfPath;

    /// <summary>.cai files in the project folder that failed to parse (file name plus reason), as of the last <see cref="Refresh"/>.</summary>
    public IReadOnlyList<string> Unreadable => unreadable;

    /// <summary>Sets the current file. Clears the cache when the project folder changes.</summary>
    public void Locate(string? filePath)
    {
        string? full = string.IsNullOrEmpty(filePath) ? null : Path.GetFullPath(filePath);
        string? dir = null;
        if (full != null)
            dir = CmapcProject.FindDirectory(full) ?? Path.GetDirectoryName(full);
        if (!string.Equals(dir, directory, StringComparison.OrdinalIgnoreCase)) entries.Clear();
        directory = dir;
        selfPath = full;
    }

    /// <summary>Updates the project's behavior table by file modification time and size; does nothing when there is no project folder.</summary>
    public void Refresh()
    {
        unreadable.Clear();
        if (directory == null)
        {
            entries.Clear();
            return;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in CmapcProject.Files(directory, ".cai"))
        {
            if (selfPath != null && CmapcProject.SamePath(path, selfPath)) continue;
            seen.Add(path);
            FileInfo info = new FileInfo(path);
            if (!info.Exists || info.Length == 0)
            {
                entries.Remove(path);
                continue;
            }

            if (entries.TryGetValue(path, out Entry? cached) && cached.Written == info.LastWriteTimeUtc && cached.Length == info.Length)
                continue;

            var entry = new Entry { Written = info.LastWriteTimeUtc, Length = info.Length };
            try
            {
                CaiDocument document = CaiJson.Parse(File.ReadAllText(path, Encoding.UTF8));
                if (string.IsNullOrEmpty(document.Id)) entry.Error = Strings.AI_NoId;
                else entry.Document = document;
            }
            catch (Exception ex)
            {
                entry.Error = ex.Message;
            }
            entries[path] = entry;
        }

        foreach (string path in entries.Keys.ToList())
            if (!seen.Contains(path)) entries.Remove(path);

        foreach (KeyValuePair<string, Entry> pair in entries.OrderBy(p => Path.GetFileName(p.Key), StringComparer.OrdinalIgnoreCase))
            if (pair.Value.Error != null)
                unreadable.Add(Path.GetFileName(pair.Key) + ": " + pair.Value.Error);
    }

    /// <summary>Finds a behavior by id: other files in the project first, then built-in. Returns null when not found.</summary>
    public CaiDocument? Resolve(string id)
    {
        foreach (KeyValuePair<string, Entry> pair in SortedProjectEntries())
            if (pair.Value.Document != null && string.Equals(pair.Value.Document.Id, id, StringComparison.Ordinal))
                return pair.Value.Document;
        return BuiltIn().FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal));
    }

    /// <summary>Combo box options: ids from other files in the project, then built-in ids; without <paramref name="selfId"/> and duplicate ids.</summary>
    public IReadOnlyList<CaiBehaviorOption> Options(string selfId)
    {
        var result = new List<CaiBehaviorOption>();
        var ids = new HashSet<string>(StringComparer.Ordinal) { selfId };
        foreach (KeyValuePair<string, Entry> pair in SortedProjectEntries())
        {
            CaiDocument? doc = pair.Value.Document;
            if (doc == null || !ids.Add(doc.Id)) continue;
            result.Add(new CaiBehaviorOption(doc.Id, Path.GetFileName(pair.Key)));
        }
        foreach (CaiDocument doc in BuiltIn())
            if (ids.Add(doc.Id)) result.Add(new CaiBehaviorOption(doc.Id, BuiltInSource));
        return result;
    }

    /// <summary>Full path of the .cai in the project with id <paramref name="id"/>; null for built-in or not found.</summary>
    public string? PathOf(string id)
    {
        foreach (KeyValuePair<string, Entry> pair in SortedProjectEntries())
            if (pair.Value.Document != null && string.Equals(pair.Value.Document.Id, id, StringComparison.Ordinal))
                return pair.Key;
        return null;
    }

    /// <summary>Other .cai files in the project with the same id as <paramref name="id"/>, paths relative to the project folder (different folders may have the same name).</summary>
    public IReadOnlyList<string> FilesWithId(string id)
        => SortedProjectEntries()
            .Where(p => p.Value.Document != null && string.Equals(p.Value.Document.Id, id, StringComparison.Ordinal))
            .Select(p => RelativeToProject(p.Key))
            .ToList();

    string RelativeToProject(string path)
    {
        if (directory == null) return Path.GetFileName(path);
        string root = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? path.Substring(root.Length) : Path.GetFileName(path);
    }

    IEnumerable<KeyValuePair<string, Entry>> SortedProjectEntries()
        => entries.OrderBy(p => Path.GetFileName(p.Key), StringComparer.OrdinalIgnoreCase);

    /// <summary>Parses built-in behaviors from embedded resources, once. Resources that fail to parse are skipped.</summary>
    static List<CaiDocument> BuiltIn()
    {
        if (builtIn != null) return builtIn;
        builtIn = new List<CaiDocument>();
        Assembly assembly = typeof(CaiProjectBehaviors).Assembly;
        foreach (string name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(BuiltInPrefix, StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
        {
            try
            {
                using (Stream? stream = assembly.GetManifestResourceStream(name))
                using (var reader = new StreamReader(stream!, Encoding.UTF8))
                    builtIn.Add(CaiJson.Parse(reader.ReadToEnd()));
            }
            catch (Exception)
            {
                // Built-in resources ship with the Toolkit; a parse failure means a packaging problem, so skip this one.
            }
        }
        return builtIn;
    }
}
