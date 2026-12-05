using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using CradleLoader.Map.Authoring;
using CradleToolkit.Map.Connections;

namespace CradleToolkit.Map.Assets;

/// <summary>
/// 项目 Res\ 下的模组图片（.png/.jpg/.jpeg）。.cmap 用 <c>res:相对路径</c> 引用，只能当 picture 放；
/// 游戏里从模组包的 Res/ 读同一个文件。列表和尺寸读一次就缓存，文件有变化时调 <see cref="Refresh"/>。
/// </summary>
public sealed class MapModImages
{
    /// <summary>导入的图片放在 Res\ 下的这个子目录。</summary>
    public const string ImportFolder = "MapImages";

    private const double CellPixels = 28;

    private readonly object _gate = new object();
    private readonly Dictionary<string, MapChipInfo> _byPath = new Dictionary<string, MapChipInfo>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<MapChipInfo>? _list;

    public MapModImages(string projectDirectory)
    {
        if (string.IsNullOrEmpty(projectDirectory)) throw new ArgumentException("Project directory is required.", nameof(projectDirectory));
        ProjectDirectory = Path.GetFullPath(projectDirectory);
        ResRoot = Path.Combine(ProjectDirectory, "Res");
    }

    public string ProjectDirectory { get; }

    /// <summary>项目的 Res 目录（可能还不存在）。</summary>
    public string ResRoot { get; }

    /// <summary><paramref name="cmapPath"/> 所在项目的模组图片；不在项目里（或路径为空）时为 null。</summary>
    public static MapModImages? ForFile(string? cmapPath)
    {
        if (cmapPath == null || cmapPath.Length == 0) return null;
        string? project = CmapcProject.FindDirectory(cmapPath);
        return project == null ? null : new MapModImages(project);
    }

    /// <summary>Res 下所有能用的图片，按路径排序。读不出尺寸的文件不列。</summary>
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
    /// 解析 <c>res:</c> image 串。路径不合规、文件不存在或不是图片时返回 null。
    /// 宽高超过 <see cref="CmapImageSource.MaxModImageSize"/> 的也照常返回（游戏里会报错），由调用方提示。
    /// 只缓存找到的图：缺的文件之后放进 Res，下次解析就能找到。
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

    /// <summary>清掉列表和尺寸缓存；下次 <see cref="List"/>/<see cref="Resolve"/> 重新读盘。</summary>
    public void Refresh()
    {
        lock (_gate)
        {
            _byPath.Clear();
            _list = null;
        }
    }

    /// <summary>
    /// 把 <paramref name="sourceFile"/> 复制到 Res\MapImages\，返回 image 串（res:MapImages/文件名）。
    /// 同名文件内容相同就直接用它，不同就在文件名后加 _2、_3……。扩展名不对、读不出尺寸或超过尺寸上限时抛 <see cref="InvalidOperationException"/>。
    /// </summary>
    public string Import(string sourceFile)
    {
        if (string.IsNullOrEmpty(sourceFile)) throw new ArgumentException("Source file is required.", nameof(sourceFile));
        string name = Path.GetFileName(sourceFile);
        if (!CmapImageSource.TryGetModPath(CmapImageSource.ModPrefix + ImportFolder + "/" + name, out _, out string error))
            throw new InvalidOperationException(error);

        (int width, int height) = ReadSize(sourceFile)
            ?? throw new InvalidOperationException("'" + name + "' is not a readable image.");
        if (width > CmapImageSource.MaxModImageSize || height > CmapImageSource.MaxModImageSize)
            throw new InvalidOperationException("'" + name + "' is " + width + "x" + height + " pixels; map images can be at most "
                + CmapImageSource.MaxModImageSize + "x" + CmapImageSource.MaxModImageSize + ".");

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
            // 面板把模组图片列在一个目录行里，目录名统一用前缀。
            Directory = CmapImageSource.ModPrefix,
            Name = Path.GetFileNameWithoutExtension(relative),
            Width = size.Value.Width,
            Height = size.Value.Height,
            Columns = Math.Max(1, (int)Math.Ceiling(size.Value.Width / CellPixels)),
            Rows = Math.Max(1, (int)Math.Ceiling(size.Value.Height / CellPixels)),
            // 游戏里登记成 mesh_type 1（主图画在 B 部分），和原版大多数 picture 一样，由图层 META 决定画在哪一层。
            MeshType = 1,
        };
    }

    /// <summary>只读文件头取像素尺寸；不是图片时返回 null。</summary>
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
