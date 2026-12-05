#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using CradleLoader.AI.Authoring;
using CradleToolkit.Map.Connections;

namespace CradleToolkit.AI.BehaviorEditor;

/// <summary>SubTree 下拉里的一项：行为 id 和来源（"built-in" 或项目里的文件名）。</summary>
public sealed class CaiBehaviorOption
{
    public CaiBehaviorOption(string id, string source)
    {
        Id = id;
        Source = source;
    }

    public string Id { get; }
    public string Source { get; }

    /// <summary>可编辑下拉里显示的文本就是 id。</summary>
    public override string ToString() => Id;
}

/// <summary>
/// 当前 .cai 所在项目（最近的含 *.csproj 的目录，没有则为文件所在目录）里的行为表，加上内置行为。
/// 项目文件按修改时间和大小缓存，只重解析变了的文件；内置行为从 Toolkit 的嵌入资源解析一次。
/// 当前文件本身不进表：编辑器里的内容用当前文档，不用磁盘上的旧版本。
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

    /// <summary>当前文件的完整路径；未保存的新文件为 null。</summary>
    public string? SelfPath => selfPath;

    /// <summary>项目目录里解析失败的 .cai（文件名加原因），上次 <see cref="Refresh"/> 时的结果。</summary>
    public IReadOnlyList<string> Unreadable => unreadable;

    /// <summary>设定当前文件。换了项目目录时清空缓存。</summary>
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

    /// <summary>按文件修改时间和大小更新项目里的行为表；没有项目目录时什么也不做。</summary>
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
                if (string.IsNullOrEmpty(document.Id)) entry.Error = "no id";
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

    /// <summary>按行为 id 找行为：先项目里的其它文件，再内置。找不到返回 null。</summary>
    public CaiDocument? Resolve(string id)
    {
        foreach (KeyValuePair<string, Entry> pair in SortedProjectEntries())
            if (pair.Value.Document != null && string.Equals(pair.Value.Document.Id, id, StringComparison.Ordinal))
                return pair.Value.Document;
        return BuiltIn().FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.Ordinal));
    }

    /// <summary>下拉的选项：项目里其它文件的 id，再内置的 id；去掉 <paramref name="selfId"/> 和重复的 id。</summary>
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

    /// <summary>项目里 id 为 <paramref name="id"/> 的 .cai 的完整路径；内置或找不到时为 null。</summary>
    public string? PathOf(string id)
    {
        foreach (KeyValuePair<string, Entry> pair in SortedProjectEntries())
            if (pair.Value.Document != null && string.Equals(pair.Value.Document.Id, id, StringComparison.Ordinal))
                return pair.Key;
        return null;
    }

    /// <summary>项目里与 <paramref name="id"/> 同 id 的其它 .cai，路径相对项目目录（不同文件夹里可能同名）。</summary>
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

    /// <summary>从嵌入资源解析内置行为，只做一次。解析失败的资源跳过。</summary>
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
                // 内置资源是随 Toolkit 发布的，解析失败说明打包有问题，跳过这一个。
            }
        }
        return builtIn;
    }
}
