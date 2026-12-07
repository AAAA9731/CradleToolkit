using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Connections;
using CradleToolkit.Localization;

namespace CradleToolkit.Map.Assets;

/// <summary>
/// Mod images (.png/.jpg/.jpeg) under the project's Res\. A .cmap references them as <c>res:relative path</c> and can only place them as pictures;
/// the game reads the same file from the mod package's Res/. The list and sizes are cached after one read; call <see cref="Refresh"/> when files change.
/// </summary>
public sealed class MapModImages
{
    /// <summary>Subfolder of Res\ for imported images.</summary>
    public const string ImportFolder = "MapImages";

    private const double CellPixels = 28;

    private readonly object _gate = new object();
    private readonly Dictionary<string, MapChipInfo> _byPath = new Dictionary<string, MapChipInfo>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<MapChipInfo>? _list;

    public MapModImages(string projectDirectory)
    {
        if (string.IsNullOrEmpty(projectDirectory)) throw new ArgumentException(Strings.Map_ProjectDirectoryIsRequired, nameof(projectDirectory));
        ProjectDirectory = Path.GetFullPath(projectDirectory);
        ResRoot = Path.Combine(ProjectDirectory, "Res");
    }

    public string ProjectDirectory { get; }

    /// <summary>The project's Res folder (may not exist yet).</summary>
    public string ResRoot { get; }

    /// <summary>Mod images of the project <paramref name="cmapPath"/> is in; null when not in a project (or the path is empty).</summary>
    public static MapModImages? ForFile(string? cmapPath)
    {
        if (cmapPath == null || cmapPath.Length == 0) return null;
        string? project = CmapcProject.FindDirectory(cmapPath);
        return project == null ? null : new MapModImages(project);
    }

    /// <summary>All usable images under Res, sorted by path. Files whose size cannot be read are not listed.</summary>
    public IReadOnlyList<MapChipInfo> List()
    {
        lock (_gate)
        {
            if (_list != null) return _list;
        }

        var result = new List<MapChipInfo>();
        if (Directory.Exists(ResRoot))
        {
            foreach (string file in EnumerateImages(ResRoot))
            {
                string relative = file.Substring(ResRoot.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Replace('\\', '/');
                MapChipInfo? info = Resolve(CmapImageSource.ModPrefix + relative);
                if (info != null) result.Add(info);
            }
        }
        result.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Path, b.Path));

        lock (_gate)
        {
            _list = result;
        }
        return result;
    }

    /// <summary>
    /// Resolves a <c>res:</c> image string. Returns null when the path is invalid, the file doesn't exist, or it is not an image.
    /// Images larger than <see cref="CmapImageSource.MaxModImageSize"/> are still returned (the game reports an error); the caller warns.
    /// Only found images are cached: a missing file put into Res later is found on the next resolve.
    /// </summary>
    public MapChipInfo? Resolve(string image)
    {
        if (!CmapImageSource.TryGetModPath(image, out string relative, out _)) return null;

        lock (_gate)
        {
            if (_byPath.TryGetValue(relative, out MapChipInfo? cached)) return cached;
        }

        MapChipInfo? info = Load(relative);
        if (info == null) return null;
        lock (_gate)
        {
            _byPath[relative] = info;
        }
        return info;
    }

    /// <summary>Clears the list and size caches; the next <see cref="List"/>/<see cref="Resolve"/> rereads from disk.</summary>
    public void Refresh()
    {
        lock (_gate)
        {
            _byPath.Clear();
            _list = null;
        }
    }

    /// <summary>
    /// Copies <paramref name="sourceFile"/> to Res\MapImages\ and returns the image string (res:MapImages/file name).
    /// Reuses a file with the same name and content; otherwise appends _2, _3, ... to the file name. Throws <see cref="InvalidOperationException"/> for a wrong extension, unreadable size, or size over the limit.
    /// </summary>
    public string Import(string sourceFile)
    {
        if (string.IsNullOrEmpty(sourceFile)) throw new ArgumentException(Strings.Map_SourceFileIsRequired, nameof(sourceFile));
        string name = Path.GetFileName(sourceFile);
        if (!CmapImageSource.TryGetModPath(CmapImageSource.ModPrefix + ImportFolder + "/" + name, out _, out string error))
            throw new InvalidOperationException(error);

        (int width, int height) = ReadSize(sourceFile)
            ?? throw new InvalidOperationException("'" + name + Strings.Map_IsNotAReadableImage);
        if (width > CmapImageSource.MaxModImageSize || height > CmapImageSource.MaxModImageSize)
            throw new InvalidOperationException("'" + name + Strings.Map_Is + width + "x" + height + Strings.Map_PixelsMapImagesCanBeAt
                + CmapImageSource.MaxModImageSize + "x" + CmapImageSource.MaxModImageSize + Strings.Map_Symbol4);

        string folder = Path.Combine(ResRoot, ImportFolder);
        Directory.CreateDirectory(folder);
        byte[] content = File.ReadAllBytes(sourceFile);
        string stem = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        for (int n = 1; ; n++)
        {
            string candidate = n == 1 ? name : stem + "_" + n + extension;
            string target = Path.Combine(folder, candidate);
            if (File.Exists(target))
            {
                if (!File.ReadAllBytes(target).SequenceEqual(content)) continue;
            }
            else
            {
                File.WriteAllBytes(target, content);
            }
            Refresh();
            return CmapImageSource.ModPrefix + ImportFolder + "/" + candidate;
        }
    }

    private MapChipInfo? Load(string relative)
    {
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(ResRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception)
        {
            return null;
        }
        string root = ResRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full)) return null;

        (int Width, int Height)? size = ReadSize(full);
        if (size == null) return null;

        return new MapChipInfo
        {
            Id = 0,
            Path = CmapImageSource.ModPrefix + relative,
            Png = full,
            // The panel lists mod images in one folder row, using the prefix as the folder name.
            Directory = CmapImageSource.ModPrefix,
            Name = Path.GetFileNameWithoutExtension(relative),
            Width = size.Value.Width,
            Height = size.Value.Height,
            Columns = Math.Max(1, (int)Math.Ceiling(size.Value.Width / CellPixels)),
            Rows = Math.Max(1, (int)Math.Ceiling(size.Value.Height / CellPixels)),
            // Registered in the game as mesh_type 1 (main image drawn in the B part), like most vanilla pictures; the layer META decides which layer it draws on.
            MeshType = 1,
        };
    }

    /// <summary>Reads only the file header for the pixel size; null when not an image.</summary>
    private static (int Width, int Height)? ReadSize(string path)
    {
        try
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                if (decoder.Frames.Count == 0) return null;
                BitmapFrame frame = decoder.Frames[0];
                return (frame.PixelWidth, frame.PixelHeight);
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static IEnumerable<string> EnumerateImages(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            string[] files;
            string[] subdirs;
            try
            {
                files = Directory.GetFiles(dir);
                subdirs = Directory.GetDirectories(dir);
            }
            catch (Exception)
            {
                continue;
            }
            foreach (string file in files)
            {
                string extension = Path.GetExtension(file);
                if (string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase))
                {
                    yield return file;
                }
            }
            foreach (string sub in subdirs)
            {
                string name = Path.GetFileName(sub);
                if (name.Length == 0 || name.StartsWith(".", StringComparison.Ordinal)) continue;
                pending.Push(sub);
            }
        }
    }
}
