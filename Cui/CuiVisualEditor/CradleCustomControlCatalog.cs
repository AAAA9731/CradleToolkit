using System;
using System.Collections.Generic;
using System.IO;
using CradleToolkit.Res;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    /// <summary>
    /// 项目里实现了 <c>CradleLoader.UI.ICuiCustomControl</c> 的类（编辑器用），给 Custom 的 BackendType 下拉框选，
    /// 免得手填时漏了命名空间、生成的 <c>new global::Xxx()</c> 编译不过。扫描同 <see cref="CradleResourceCatalog"/>（<see cref="CSharpResourceScanner"/>）。
    /// </summary>
    internal sealed class CradleCustomControlCatalog
    {
        private const string InterfaceSimpleName = "ICuiCustomControl";

        private static readonly Dictionary<string, CradleCustomControlCatalog> Cache =
            new Dictionary<string, CradleCustomControlCatalog>(StringComparer.OrdinalIgnoreCase);

        private static readonly CradleCustomControlCatalog EmptyCatalog = new CradleCustomControlCatalog(null);

        private readonly string _rootDir;
        private readonly object _gate = new object();
        private List<TypeImplementation> _types;
        private Dictionary<string, TypeImplementation> _byQualifiedName;
        private FileSystemWatcher _watcher;

        /// <summary>扫描结果失效（有 <c>.cs</c> 被增删改）时触发，在线程池线程上。</summary>
        public event EventHandler Changed;

        private CradleCustomControlCatalog(string rootDir)
        {
            _rootDir = rootDir;
        }

        /// <summary><c>.cui</c> 所在项目的类型清单；路径为空或找不到项目目录时返回空清单。</summary>
        public static CradleCustomControlCatalog ForCuiFile(string cuiFilePath)
        {
            string root = CuiProjectLocator.ResolveProjectDir(cuiFilePath);
            if (string.IsNullOrEmpty(root))
            {
                return EmptyCatalog;
            }

            lock (Cache)
            {
                if (!Cache.TryGetValue(root, out CradleCustomControlCatalog catalog))
                {
                    catalog = new CradleCustomControlCatalog(root);
                    Cache[root] = catalog;
                }
                return catalog;
            }
        }

        /// <summary>按 <see cref="TypeImplementation.DisplayName"/> 排好序的全部后端类型。</summary>
        public IReadOnlyList<TypeImplementation> Types => EnsureScanned().Types;

        /// <summary>按全名（<c>.cui</c> 里存的字符串）找条目；找不到时返回 false。</summary>
        public bool TryGet(string qualifiedName, out TypeImplementation type)
        {
            type = null;
            if (string.IsNullOrEmpty(qualifiedName))
            {
                return false;
            }

            return EnsureScanned().ByQualifiedName.TryGetValue(qualifiedName, out type);
        }

        private (IReadOnlyList<TypeImplementation> Types, Dictionary<string, TypeImplementation> ByQualifiedName) EnsureScanned()
        {
            lock (_gate)
            {
                if (_types == null)
                {
                    _types = _rootDir == null ? new List<TypeImplementation>() : Scan();
                    _byQualifiedName = new Dictionary<string, TypeImplementation>(StringComparer.Ordinal);
                    foreach (TypeImplementation type in _types)
                    {
                        if (!_byQualifiedName.ContainsKey(type.QualifiedName))
                        {
                            _byQualifiedName[type.QualifiedName] = type;
                        }
                    }
                    EnsureWatcher();
                }
                return (_types, _byQualifiedName);
            }
        }

        private List<TypeImplementation> Scan()
        {
            var result = new List<TypeImplementation>();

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
                    result.AddRange(CSharpResourceScanner.ScanTypesImplementing(File.ReadAllText(file), InterfaceSimpleName));
                }
                catch
                {
                    // 读不了或解析出错的文件跳过。
                }
            }

            result.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
            return result;
        }

        /// <summary>挂文件监视器，同 <see cref="CradleResourceCatalog"/>。</summary>
        private void EnsureWatcher()
        {
            if (_watcher != null || _rootDir == null)
            {
                return;
            }

            try
            {
                _watcher = new FileSystemWatcher(_rootDir, "*.cs")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = System.IO.NotifyFilters.LastWrite | System.IO.NotifyFilters.FileName | System.IO.NotifyFilters.Size,
                };
                _watcher.Changed += OnSourceFileChanged;
                _watcher.Created += OnSourceFileChanged;
                _watcher.Deleted += OnSourceFileChanged;
                _watcher.Renamed += OnSourceFileChanged;
                _watcher.EnableRaisingEvents = true;
            }
            catch
            {
                _watcher = null;
            }
        }

        private void OnSourceFileChanged(object sender, FileSystemEventArgs e)
        {
            if (CuiProjectLocator.IsBuildOutput(_rootDir, e.FullPath))
            {
                return;
            }

            lock (_gate)
            {
                _types = null;
                _byQualifiedName = null;
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
