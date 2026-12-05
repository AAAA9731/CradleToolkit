using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CradleToolkit.Map.Assets;

/// <summary>芯片图的懒加载缓存。返回的图像已冻结，可跨线程使用。</summary>
public sealed class MapChipImages
{
    private readonly object _gate = new object();
    private readonly Dictionary<string, BitmapSource?> _cache = new Dictionary<string, BitmapSource?>(StringComparer.OrdinalIgnoreCase);

    public MapChipImages(MapChipCatalog catalog)
    {
        Catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    public MapChipCatalog Catalog { get; }

    /// <summary>取主图；加载失败返回 null（同一路径只记录一次警告）。</summary>
    public ImageSource? Get(MapChipInfo chip)
        => chip == null ? null : Load(chip.Png);

    /// <summary>取附加层图；加载失败返回 null。</summary>
    public ImageSource? GetExtra(MapChipExtra extra)
        => extra == null ? null : Load(extra.Png);

    private ImageSource? Load(string path)
    {
        lock (_gate)
        {
            if (_cache.TryGetValue(path, out BitmapSource? cached)) return cached;

            BitmapSource? bitmap = null;
            try
            {
                bitmap = Decode(path);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("MapChipImages: cannot load " + path + ": " + ex.Message);
            }
            _cache.Add(path, bitmap);
            return bitmap;
        }
    }

    private static BitmapSource Decode(string path)
    {
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
    }
}
