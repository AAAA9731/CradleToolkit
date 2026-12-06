using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CradleToolkit.Tools.MapAssetExtractor;

namespace CradleToolkit.Map.Editor.Elements;

/// <summary>
/// 模组原件的预览图：<c>PreviewPxls</c> 指向的 .pxls 里，<c>PreviewPose</c>（没写则第一个姿势）的层合成一张位图。
/// 贴图按 CradleLoader 的命名（PxlsNaming）在 .pxls 旁边找：<c>X.pxls.texture_0.png</c> 或 <c>X.pxls.bytes.texture_0.png</c>。
/// 取不到贴图、解析失败时返回 null，由面板画色块。
/// </summary>
public static class ModElementPreview
{
    /// <summary>位图最长边上限（像素）。</summary>
    private const double MaxSide = 256;

    private static readonly Dictionary<string, ImageSource?> Cache = new Dictionary<string, ImageSource?>(StringComparer.Ordinal);

    /// <summary>贴图的两种命名（PxlsNaming）：<c>X.pxls.texture_N.png</c> 和 <c>X.pxls.bytes.texture_N.png</c>。LoadTexture 和缓存键共用。</summary>
    private static readonly string[] TextureSuffixes = { ".texture_", ".bytes.texture_" };

    /// <summary>
    /// 把项目里的相对路径（同 CLResource 写法，可不带扩展名）解析成 .pxls 的绝对路径；找不到返回 null。
    /// 依次试原名、加 .pxls、加 .pxl。
    /// </summary>
    public static string? ResolvePxls(string projectDirectory, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative)) return null;
        try
        {
            string basePath = Path.Combine(projectDirectory, relative!.Trim().Replace('/', Path.DirectorySeparatorChar));
            if (IsPxl(basePath) && File.Exists(basePath)) return basePath;
            foreach (string extension in new[] { ".pxls", ".pxl" })
            {
                string candidate = basePath + extension;
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch (ArgumentException)
        {
            // 路径里有非法字符。
        }
        return null;
    }

    /// <summary>
    /// 原件的预览图（已冻结）。kind 没有预览路径时返回 null。结果按路径、姿势和修改时间缓存。
    /// 只换贴图时 .pxls 的时间不变，所以键里还要带上贴图的最新修改时间，否则预览会一直是旧图。
    /// </summary>
    public static ImageSource? Load(MapElementKind kind)
    {
        string? path = kind.PreviewPxlsPath;
        if (path == null || !File.Exists(path)) return null;

        string key = path + "|" + (kind.PreviewPose ?? "") + "|" + File.GetLastWriteTimeUtc(path).Ticks.ToString(CultureInfo.InvariantCulture)
            + "|" + NewestTextureTicks(path).ToString(CultureInfo.InvariantCulture);
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out ImageSource? cached)) return cached;
        }

        ImageSource? image = Render(path, kind.PreviewPose);
        lock (Cache)
        {
            Cache[key] = image;
        }
        return image;
    }

    /// <summary>
    /// 清空预览缓存。刷新按钮用：复制贴图时可能保留旧的修改时间，只靠时间戳比对发现不了变化。
    /// </summary>
    public static void ClearCache()
    {
        lock (Cache) Cache.Clear();
    }

    internal static ImageSource? RenderPose(string pxlsPath, string? poseName) => Render(pxlsPath, poseName);

    /// <summary>
    /// 和 LoadTexture 认的两种贴图命名下，最新的修改时间（UTC ticks）；没有贴图或目录不可用时为 0。
    /// </summary>
    private static long NewestTextureTicks(string pxlsPath)
    {
        try
        {
            string directory = Path.GetDirectoryName(pxlsPath) ?? "";
            string name = Path.GetFileName(pxlsPath);
            long newest = 0;
            foreach (string suffix in TextureSuffixes)
            {
                foreach (string file in Directory.GetFiles(directory, name + suffix + "*.png"))
                    newest = Math.Max(newest, File.GetLastWriteTimeUtc(file).Ticks);
            }
            return newest;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
        {
            // 路径非法或目录读不了：当作没有贴图，Render 之后照常返回 null。
            return 0;
        }
    }

    private static bool IsPxl(string path)
        => path.EndsWith(".pxls", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".pxl", StringComparison.OrdinalIgnoreCase);

    /// <summary>解析失败、找不到姿势、没有可画的层或缺贴图时返回 null。</summary>
    private static ImageSource? Render(string pxlsPath, string? poseName)
    {
        try
        {
            PxlPackage package = PxlFile.Parse(File.ReadAllBytes(pxlsPath));
            PxlPose? pose = poseName == null
                ? package.Poses.FirstOrDefault()
                : package.Poses.FirstOrDefault(p => string.Equals(p.Title, poseName, StringComparison.OrdinalIgnoreCase));
            if (pose == null) return null;

            var textures = new Dictionary<int, BitmapSource?>();
            var root = new DrawingGroup();
            RenderOptions.SetBitmapScalingMode(root, BitmapScalingMode.NearestNeighbor);
            // 只画第一帧：姿势里所有帧叠在一起就花了。
            IEnumerable<PxlLayer> firstFrame = pose.Frames.Count > 0 ? pose.Frames[0] : pose.Layers;
            foreach (PxlLayer layer in firstFrame)
            {
                if (layer.Image is not ImageRect rect || layer.IsGroup) continue;
                if (rect.Atlas < 0 || rect.Atlas >= package.Atlases.Count) continue;
                if (!textures.TryGetValue(rect.Atlas, out BitmapSource? texture))
                {
                    texture = LoadTexture(pxlsPath, rect.Atlas);
                    textures[rect.Atlas] = texture;
                }
                if (texture == null) continue;
                AddLayer(root, texture, package.Atlases[rect.Atlas], layer, rect);
            }

            if (root.Children.Count == 0) return null;
            return Flatten(root);
        }
        catch (Exception)
        {
            // 解析或读图失败：面板改画色块，不报错。
            return null;
        }
    }

    /// <summary>层的图像按 atlas 矩形从贴图裁出，再按缩放、翻转和旋转放到以 (CenterX, CenterY) 为中心的位置。</summary>
    private static void AddLayer(DrawingGroup root, BitmapSource texture, PxlAtlas atlas, PxlLayer layer, ImageRect rect)
    {
        double scale = atlas.TexWidth > 0 ? texture.PixelWidth / (double)atlas.TexWidth : 1.0;
        int x0 = (int)Math.Round(rect.X * scale);
        int y0 = (int)Math.Round(rect.Y * scale);
        int x1 = (int)Math.Round((rect.X + rect.W) * scale);
        int y1 = (int)Math.Round((rect.Y + rect.H) * scale);
        x0 = Math.Max(0, Math.Min(x0, texture.PixelWidth));
        y0 = Math.Max(0, Math.Min(y0, texture.PixelHeight));
        x1 = Math.Max(x0, Math.Min(x1, texture.PixelWidth));
        y1 = Math.Max(y0, Math.Min(y1, texture.PixelHeight));
        if (x1 == x0 || y1 == y0) return;

        var piece = new CroppedBitmap(texture, new Int32Rect(x0, y0, x1 - x0, y1 - y0));
        double cx = layer.CenterX;
        double cy = layer.CenterY;
        double w = rect.W;
        double h = rect.H;

        var transform = new TransformGroup();
        transform.Children.Add(new ScaleTransform(layer.ZoomX, layer.ZoomY, cx, cy));
        // 游戏里的角度是 -rot（弧度转角度）；WPF 的正角度是顺时针。方向是否一致待 VS 里核对。
        transform.Children.Add(new RotateTransform(-layer.Rotation * 180.0 / Math.PI, cx, cy));

        var group = new DrawingGroup { Transform = transform };
        group.Children.Add(new ImageDrawing(piece, new Rect(cx - w / 2, cy - h / 2, w, h)));
        root.Children.Add(group);
    }

    /// <summary>把所有层画到一张位图上：先算包围盒，超过 MaxSide 时等比缩小。</summary>
    private static ImageSource? Flatten(DrawingGroup root)
    {
        Rect bounds = root.Bounds;
        if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return null;

        double scale = Math.Min(1.0, MaxSide / Math.Max(bounds.Width, bounds.Height));
        int width = Math.Max(1, (int)Math.Ceiling(bounds.Width * scale));
        int height = Math.Max(1, (int)Math.Ceiling(bounds.Height * scale));

        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            context.PushTransform(new ScaleTransform(scale, scale));
            context.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
            context.DrawDrawing(root);
            context.Pop();
            context.Pop();
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>贴图：<c>X.pxls.texture_N.png</c> 或 <c>X.pxls.bytes.texture_N.png</c>（PxlsNaming 的两种写法）。</summary>
    private static BitmapSource? LoadTexture(string pxlsPath, int atlasIndex)
    {
        foreach (string suffix in TextureSuffixes)
        {
            string candidate = pxlsPath + suffix + atlasIndex.ToString(CultureInfo.InvariantCulture) + ".png";
            if (!File.Exists(candidate)) continue;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(candidate);
            image.EndInit();
            image.Freeze();
            return image;
        }
        return null;
    }
}
