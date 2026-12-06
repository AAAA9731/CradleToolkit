using CradleToolkit.Lang;
using System;
using System.Collections.Generic;
using System.IO;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    /// <summary>
    /// 预览用的"键 → 文案"表：<c>.cui</c> 所在项目里的全部 <c>.clang</c>，让 <c>&amp;&amp;mymod_hello</c> 预览成文案。
    /// <para>
    /// 游戏里生成代码调 <c>CLAPI.Localization.Text</c>：先查原版文本表、再查 .clang，按当前语言取。预览只查 .clang 的中性值。
    /// </para>
    /// <para>
    /// 解析用 <see cref="ClangDocument"/>，和 .clang 编辑器、<see cref="CradleLangGenerator"/> 是同一份实现。
    /// </para>
    /// </summary>
    internal sealed class ClangKeyCatalog
    {
        // 按项目根目录缓存，同一个项目的编辑器共用一份扫描结果和一个监视器，VS 关掉前一直留着。
        private static readonly Dictionary<string, ClangKeyCatalog> Cache =
            new Dictionary<string, ClangKeyCatalog>(StringComparer.OrdinalIgnoreCase);

        private static readonly ClangKeyCatalog Empty = new ClangKeyCatalog(null);

        private readonly string _rootDir;
        private readonly object _gate = new object();
        private Dictionary<string, string> _entries;
        private FileSystemWatcher _watcher;

        /// <summary>扫描结果失效（有 .clang 被增删改）时触发，在线程池线程上。</summary>
        public event EventHandler Changed;

        private ClangKeyCatalog(string rootDir)
        {
            _rootDir = rootDir;
        }

        /// <summary><c>.cui</c> 所在项目的表；路径为空或找不到项目目录时返回空表（预览原样显示 <c>&amp;&amp;键</c>）。</summary>
        public static ClangKeyCatalog ForCuiFile(string cuiFilePath)
        {
            string root = CuiProjectLocator.ResolveProjectDir(cuiFilePath);
            if (string.IsNullOrEmpty(root))
            {
                return Empty;
            }

            lock (Cache)
            {
                if (!Cache.TryGetValue(root, out ClangKeyCatalog catalog))
                {
                    catalog = new ClangKeyCatalog(root);
                    Cache[root] = catalog;
                }
                return catalog;
            }
        }

        /// <summary>查表；查不到、扫描失败、没有项目目录时返回 false。</summary>
        public bool TryGet(string key, out string text)
        {
            text = null;
            if (string.IsNullOrEmpty(key) || _rootDir == null)
            {
                return false;
            }

            Dictionary<string, string> entries;
            lock (_gate)
            {
                if (_entries == null)
                {
                    _entries = Scan();
                    EnsureWatcher();
                }
                entries = _entries;
            }

            return entries.TryGetValue(key, out text);
        }

        /// <summary>递归扫根目录下的 <c>.clang</c>，跳过 bin、obj。同一个键出现在几个文件里时留先扫到的。</summary>
        private Dictionary<string, string> Scan()
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);

            string[] files;
            try
            {
                files = Directory.GetFiles(_rootDir, "*.clang", SearchOption.AllDirectories);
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

                Merge(result, file);
            }

            return result;
        }

        private static void Merge(Dictionary<string, string> target, string file)
        {
            try
            {
                foreach (ClangEntry entry in ClangDocument.Load(file).Entries)
                {
                    if (!string.IsNullOrEmpty(entry.Key) && !target.ContainsKey(entry.Key))
                    {
                        // 预览用中性值，不按语言选（CuiLocalization.md 里这么写）。
                        target[entry.Key] = entry.NeutralValue ?? "";
                    }
                }
            }
            catch
            {
                // 坏掉或打不开的文件跳过，里面的键预览时原样显示。
            }
        }

        /// <summary>挂文件监视器：回调在线程池线程上，只清掉扫描结果、发 <see cref="Changed"/>，下次 <see cref="TryGet"/> 时重扫。</summary>
        private void EnsureWatcher()
        {
            if (_watcher != null)
            {
                return;
            }

            try
            {
                _watcher = new FileSystemWatcher(_rootDir, "*.clang")
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                };
                _watcher.Changed += OnClangFileChanged;
                _watcher.Created += OnClangFileChanged;
                _watcher.Deleted += OnClangFileChanged;
                _watcher.Renamed += OnClangFileChanged;
                _watcher.EnableRaisingEvents = true;
            }
            catch
            {
                // 挂不上（路径太长、没权限）时不自动刷新：表缓存着，这个项目的 .clang 要重启 VS 才重扫。
                _watcher = null;
            }
        }

        private void OnClangFileChanged(object sender, FileSystemEventArgs e)
        {
            lock (_gate)
            {
                _entries = null;
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
