using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CradleToolkit.Res;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    /// <summary>
    /// CUI <c>Image</c> 能引用的图片资源：项目里打了 <c>[CLResourceFolder]</c> 的 static 类中、打了 <c>[CLResource]</c> 的 <c>MImage</c> static 字段。
    /// <para>
    /// <see cref="Reference"/> 存进 <c>.cui</c>，生成代码原样写出（加 <c>global::</c>）。运行时 CradleLoader.Res 的 <c>AutoBindScanner</c>
    /// 已经把图片填进这个字段，CUI 读出来交给 <c>DsnDataImg.MI</c>。
    /// </para>
    /// </summary>
    public sealed class CradleImageResource
    {
        private bool _thumbnailLoaded;
        private ImageSource _thumbnail;
        private bool _fullImageLoaded;
        private BitmapSource _fullImage;

        /// <summary>C# 字段引用，如 <c>MyMod.Res.testImage</c>（没有命名空间时是 <c>Res.testImage</c>）。</summary>
        public string Reference { get; }

        /// <summary>下拉里显示的短名，如 <c>Res.testImage</c>（去掉命名空间）。</summary>
        public string DisplayName { get; }

        /// <summary><c>[CLResourceFolder]</c> 里写的文件夹（相对 dll 目录；编辑器按项目目录找）。</summary>
        public string Folder { get; }

        /// <summary><c>[CLResource]</c> 里写的挂载相对路径（通常不带扩展名）。</summary>
        public string ResourcePath { get; }

        /// <summary>磁盘上找到的图片文件的绝对路径；找不到时为 null（引用照样能用，只是没有预览）。</summary>
        public string FilePath { get; }

        /// <summary>下拉里的副标题：<c>文件夹/路径</c>，找不到文件时加一句说明。</summary>
        public string Detail { get; }

        private readonly string _searchText;

        internal CradleImageResource(string reference, string displayName, string folder, string resourcePath, string filePath)
        {
            Reference = reference;
            DisplayName = displayName;
            Folder = folder ?? "";
            ResourcePath = resourcePath ?? "";
            FilePath = filePath;

            // 特性里 "sub\inner" 和 "sub/inner" 都行，显示时统一成 '/'。
            string displayPath = ResourcePath.Replace('\\', '/');
            string mountPath = string.IsNullOrEmpty(Folder)
                ? displayPath
                : Folder.Replace('\\', '/').TrimEnd('/') + "/" + displayPath;
            Detail = filePath == null ? mountPath + "  (file not found)" : mountPath;
            _searchText = (reference + " " + mountPath).ToLowerInvariant();
        }

        /// <summary>下拉里的小图（按 32px 解码）；文件不存在或解码失败时为 null。</summary>
        public ImageSource Thumbnail
        {
            get
            {
                if (!_thumbnailLoaded)
                {
                    _thumbnailLoaded = true;
                    _thumbnail = Load(32);
                }
                return _thumbnail;
            }
        }

        /// <summary>预览用的原尺寸图（<see cref="BitmapSource"/>，按 Uv 裁剪要用 <see cref="CroppedBitmap"/>）；文件不存在或解码失败时为 null。</summary>
        public BitmapSource FullImage
        {
            get
            {
                if (!_fullImageLoaded)
                {
                    _fullImageLoaded = true;
                    _fullImage = Load(0);
                }
                return _fullImage;
            }
        }

        /// <summary>搜索：每个词都要出现在字段引用或挂载路径里（不分顺序）；没有词时都算匹配。</summary>
        public bool Matches(string[] terms)
        {
            if (terms == null)
            {
                return true;
            }

            foreach (string term in terms)
            {
                if (_searchText.IndexOf(term, StringComparison.Ordinal) < 0)
                {
                    return false;
                }
            }
            return true;
        }

        // OnLoad：解码完就放开文件，不锁住项目里的图片；Freeze 后可以跨线程用、长期缓存。
        private BitmapSource Load(int decodePixelWidth)
        {
            if (string.IsNullOrEmpty(FilePath) || !File.Exists(FilePath))
            {
                return null;
            }

            try
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bitmap.UriSource = new Uri(FilePath, UriKind.Absolute);
                if (decodePixelWidth > 0)
                {
                    bitmap.DecodePixelWidth = decodePixelWidth;
                }
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                // 图片坏了或格式不认（比如 0 字节的占位文件）时没有预览，引用照样能用。
                return null;
            }
        }
    }

    /// <summary>
    /// 项目里的图片资源清单（编辑器用）：扫 <c>.cui</c> 所在项目的全部 <c>.cs</c>，找出 <see cref="CradleImageResource"/> 那样的字段，
    /// 给 Image 的资源下拉框和预览用。
    /// <para>
    /// 用文本扫描，不用 Roslyn：只要找特性和字段，不值得把 Microsoft.CodeAnalysis 打进 VSIX。解析失败时只是没有预览，不影响编辑。
    /// 图片在运行时由 <c>AutoBindScanner</c> 填进字段，这里找文件夹只影响预览。
    /// </para>
    /// </summary>
    internal sealed class CradleResourceCatalog
    {
        // 按项目根目录缓存，同一个项目的编辑器共用一份扫描结果和一个监视器，VS 关掉前一直留着。
        private static readonly Dictionary<string, CradleResourceCatalog> Cache =
            new Dictionary<string, CradleResourceCatalog>(StringComparer.OrdinalIgnoreCase);

        private static readonly CradleResourceCatalog EmptyCatalog = new CradleResourceCatalog(null);

        // 和运行时 ResourceKindExtensions.TextureExtensions 同样的顺序，同名的 png、jpg 都在时预览和游戏里用的是同一个。
        private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg" };

        private readonly string _rootDir;
        private readonly object _gate = new object();
        private List<CradleImageResource> _images;
        private Dictionary<string, CradleImageResource> _byReference;
        private string[] _directoryCache;
        private FileSystemWatcher _watcher;

        /// <summary>扫描结果失效（项目里的 <c>.cs</c> 或图片有增删改）时触发，在线程池线程上。</summary>
        public event EventHandler Changed;

        private CradleResourceCatalog(string rootDir)
        {
            _rootDir = rootDir;
        }

        /// <summary><c>.cui</c> 所在项目的资源清单；路径为空或找不到项目目录时返回空清单。</summary>
        public static CradleResourceCatalog ForCuiFile(string cuiFilePath)
        {
            string root = CuiProjectLocator.ResolveProjectDir(cuiFilePath);
            if (string.IsNullOrEmpty(root))
            {
                return EmptyCatalog;
            }

            lock (Cache)
            {
                if (!Cache.TryGetValue(root, out CradleResourceCatalog catalog))
                {
                    catalog = new CradleResourceCatalog(root);
                    Cache[root] = catalog;
                }
                return catalog;
            }
        }

        /// <summary>按 <see cref="CradleImageResource.DisplayName"/> 排好序的全部图片资源。</summary>
        public IReadOnlyList<CradleImageResource> Images => EnsureScanned().Images;

        /// <summary>按字段引用（<c>.cui</c> 里存的字符串）找条目。找不到（字段改名或删了）时返回 false，调用方提示出来，不清掉填的值。</summary>
        public bool TryGet(string reference, out CradleImageResource resource)
        {
            resource = null;
            if (string.IsNullOrEmpty(reference))
            {
                return false;
            }

            return EnsureScanned().ByReference.TryGetValue(reference, out resource);
        }

        private (IReadOnlyList<CradleImageResource> Images, Dictionary<string, CradleImageResource> ByReference) EnsureScanned()
        {
            lock (_gate)
            {
                if (_images == null)
                {
                    _images = _rootDir == null ? new List<CradleImageResource>() : Scan();
                    _byReference = new Dictionary<string, CradleImageResource>(StringComparer.Ordinal);
                    foreach (CradleImageResource image in _images)
                    {
                        // 同一个引用出现两次（比如 #if 两个分支各写一份）时留先扫到的。
                        if (!_byReference.ContainsKey(image.Reference))
                        {
                            _byReference[image.Reference] = image;
                        }
                    }
                    EnsureWatcher();
                }
                return (_images, _byReference);
            }
        }

        private List<CradleImageResource> Scan()
        {
            var result = new List<CradleImageResource>();
            // 资源目录可能刚建或挪过，每次重扫都重新列目录。
            _directoryCache = null;

            string[] files;
            try
            {
                files = Directory.GetFiles(_rootDir, "*.cs", SearchOption.AllDirectories);
            }
            catch
            {
                return result;
            }

            foreach (string file in files)
            {
                if (CuiProjectLocator.IsBuildOutput(_rootDir, file))
                {
                    continue;
                }

                try
                {
                    ScanFile(File.ReadAllText(file), result);
                }
                catch
                {
                    // 读不了或解析出错的文件跳过。
                }
            }

            result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        /// <summary>
        /// 扫一个 <c>.cs</c>，挑出 CUI <c>Image</c> 能引用的字段（解析用 <see cref="CSharpResourceScanner"/>）：
        /// 类型是 <c>MImage</c>，同程序集的生成代码能访问，所在类打了文件夹特性（没打时 AutoBindScanner 不会填）。
        /// </summary>
        private void ScanFile(string text, List<CradleImageResource> result)
        {
            foreach (ResourceFieldDeclaration declaration in CSharpResourceScanner.Scan(text))
            {
                if (!declaration.IsTypeNamed("MImage"))
                {
                    continue;
                }

                if (!declaration.IsStatic || !declaration.IsAccessible || !declaration.DeclaringTypeHasFolderAttribute)
                {
                    continue;
                }

                result.Add(new CradleImageResource(
                    declaration.Reference,
                    declaration.DisplayName,
                    declaration.Folder,
                    declaration.ResourcePath,
                    ResolveImageFile(declaration.Folder, declaration.ResourcePath)));
            }
        }


        /// <summary>
        /// 找预览用的图片文件：先找"项目目录\文件夹"（插件：生成时拷到 dll 旁边），再找"项目目录\Res\文件夹"（模组包），
        /// 再在项目里找末尾同名的目录。都没有时返回 null。
        /// </summary>
        private string ResolveImageFile(string folder, string resourcePath)
        {
            if (string.IsNullOrEmpty(resourcePath))
            {
                return null;
            }

            string relative = string.IsNullOrEmpty(folder)
                ? resourcePath
                : Path.Combine(folder.Replace('/', '\\'), resourcePath.Replace('/', '\\'));

            string direct = ProbeExtensions(SafeCombine(_rootDir, relative));
            if (direct != null)
            {
                return direct;
            }

            // 模组项目（CradleLoader Mod 模板）的素材放在 Res\ 下：[CLResourceFolder("pics")] 指 Res\pics。
            string inRes = ProbeExtensions(SafeCombine(_rootDir, Path.Combine("Res", relative)));
            if (inRes != null)
            {
                return inRes;
            }

            if (string.IsNullOrEmpty(folder))
            {
                return null;
            }

            string folderTail = folder.Replace('/', '\\').Trim('\\');
            foreach (string dir in AllDirectories())
            {
                if (CuiProjectLocator.IsBuildOutput(_rootDir, dir))
                {
                    continue;
                }
                if (!dir.EndsWith("\\" + folderTail, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string hit = ProbeExtensions(SafeCombine(dir, resourcePath.Replace('/', '\\')));
                if (hit != null)
                {
                    return hit;
                }
            }

            return null;
        }

        /// <summary>
        /// 最后一步用的项目目录列表，一次扫描只列一遍（好几个资源都找不到时，每个都递归列一遍会慢好几秒）。
        /// 只在 <see cref="Scan"/> 里用，已经在 <see cref="_gate"/> 里。
        /// </summary>
        private IReadOnlyList<string> AllDirectories()
        {
            if (_directoryCache == null)
            {
                try
                {
                    _directoryCache = Directory.GetDirectories(_rootDir, "*", SearchOption.AllDirectories);
                }
                catch
                {
                    _directoryCache = new string[0];
                }
            }
            return _directoryCache;
        }

        private static string SafeCombine(string root, string relative)
        {
            try
            {
                return Path.GetFullPath(Path.Combine(root, relative));
            }
            catch
            {
                return null;
            }
        }

        /// <summary>路径带扩展名时就找那个文件，否则按候选扩展名依次找，同运行时 <c>DirectoryMount</c>（<c>[CLResource("test")]</c> 对应 test.png）。</summary>
        private static string ProbeExtensions(string pathWithoutExtension)
        {
            if (string.IsNullOrEmpty(pathWithoutExtension))
            {
                return null;
            }

            try
            {
                if (Path.HasExtension(pathWithoutExtension))
                {
                    return File.Exists(pathWithoutExtension) ? pathWithoutExtension : null;
                }

                foreach (string ext in ImageExtensions)
                {
                    string candidate = pathWithoutExtension + ext;
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }
            catch
            {
                // 路径非法（超长、含非法字符）当作找不到。
            }

            return null;
        }

        private static bool Watched(string path)
        {
            string ext = Path.GetExtension(path);
            return string.Equals(ext, ".cs", StringComparison.OrdinalIgnoreCase)
                || Array.Exists(ImageExtensions, e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// 挂文件监视器：回调在线程池线程上，只清掉扫描结果、发 <see cref="Changed"/>，下次取用时重扫。
        /// 每个项目根目录一个，随缓存留到 VS 关掉（同 <see cref="ClangKeyCatalog"/>）。
        /// </summary>
        private void EnsureWatcher()
        {
            if (_watcher != null || _rootDir == null)
            {
                return;
            }

            try
            {
                // 代码（[CLResource] 声明）和图片文件都要看：FileSystemWatcher 只能设一个通配，在回调里按扩展名筛。
                _watcher = new FileSystemWatcher(_rootDir)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                };
                _watcher.Changed += OnSourceFileChanged;
                _watcher.Created += OnSourceFileChanged;
                _watcher.Deleted += OnSourceFileChanged;
                _watcher.Renamed += OnSourceFileChanged;
                _watcher.EnableRaisingEvents = true;
            }
            catch
            {
                // 挂不上（路径太长、没权限）时不自动刷新：清单缓存着，这个项目的资源要重启 VS 才重扫。
                _watcher = null;
            }
        }

        private void OnSourceFileChanged(object sender, FileSystemEventArgs e)
        {
            if (!Watched(e.FullPath) && !(e is RenamedEventArgs renamed && Watched(renamed.OldFullPath)))
            {
                return;
            }

            if (CuiProjectLocator.IsBuildOutput(_rootDir, e.FullPath))
            {
                // obj\、bin\ 下的文件不参与扫描，改了不用重扫。
                return;
            }

            lock (_gate)
            {
                _images = null;
                _byReference = null;
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
