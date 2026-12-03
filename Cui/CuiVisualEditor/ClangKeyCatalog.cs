using CradleToolkit.Lang;
using System;
using System.Collections.Generic;
using System.IO;

namespace CradleToolkit.Cui.CuiVisualEditor
{
    /// <summary>
    /// 编辑器预览专用的"键 → 文案"查表：把某个 <c>.cui</c> 所属项目里的全部
    /// <c>.clang</c> 扫进一个字典，让画布上的 <c>&amp;&amp;mymod_hello</c> 直接显示成"你好"。
    /// <para>
    /// 只服务于预览。游戏里由生成代码调 <c>CLAPI.Localization.Text</c> 取值：先查原版文本表、再查 .clang 注册的文案，
    /// 并跟着游戏当前语言走，编辑器不模拟这些。
    /// </para>
    /// <para>
    /// 解析用 <see cref="ClangDocument"/>，和 .clang 编辑器、<see cref="CradleLangGenerator"/> 是同一份实现。
    /// </para>
    /// </summary>
    internal sealed class ClangKeyCatalog
    {
        // 按项目根缓存：同一个项目下开多个 .cui 编辑器共用一份扫描结果和一个
        // FileSystemWatcher，不会开一个编辑器就多扫一遍磁盘、多挂一个监视器。
        private static readonly Dictionary<string, ClangKeyCatalog> Cache =
            new Dictionary<string, ClangKeyCatalog>(StringComparer.OrdinalIgnoreCase);

        private static readonly ClangKeyCatalog Empty = new ClangKeyCatalog(null);

        private readonly string _rootDir;
        private readonly object _gate = new object();
        private Dictionary<string, string> _entries;
        private FileSystemWatcher _watcher;

        /// <summary>扫描结果变化（有 .clang 被增删改）时触发，供预览重绘。</summary>
        public event EventHandler Changed;

        private ClangKeyCatalog(string rootDir)
        {
            _rootDir = rootDir;
        }

        /// <summary>
        /// 取某个 <c>.cui</c> 对应的查表。路径为空、或定位不到任何目录时返回一个
        /// 永远查不到的空表——预览会因此退回显示 <c>&amp;键</c>，不会报错。
        /// </summary>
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

        /// <summary>查表；查不到（含扫描失败、根目录不存在）一律返回 false。</summary>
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

        /// <summary>
        /// 递归扫描根目录下的 <c>.clang</c>（跟运行时 <c>LangLoader.LoadAll</c> 一样是
        /// 递归的），跳过 bin/obj。一个 key 只应该出现在一个文件里；撞了 key 保留先扫到的。
        /// </summary>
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
                if (CuiProjectLocator.IsBuildOutput(file))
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
                        // 设计时预览用中性值：画布不模拟真实的当前语言解析，只是给作者看排版，
                        // 跟 CuiLocalization.md 里"预览显示的是 .clang 文件里写的原文"一致。
                        target[entry.Key] = entry.NeutralValue ?? "";
                    }
                }
            }
            catch
            {
                // 单个文件坏了（XML 不合法、被独占占用）只跳过它，不影响其它文件。
                // 预览查不到就显示 &键，作者一眼能看出来，不需要在这里弹框。
            }
        }

        /// <summary>
        /// 挂一个只置脏、不做解析的监视器：回调跑在线程池线程上，这里只把缓存清掉再
        /// 抛事件，真正的重扫推迟到下一次 <see cref="TryGet"/>（即下一次重绘）。
        /// 监视器跟着缓存的实例走，一个项目根只有一个，随 VS 进程存活，不需要显式释放。
        /// </summary>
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
                // 挂不上监视器（路径太长、权限不足）就退化成"这次会话内不自动刷新"，
                // 重新打开 .cui 编辑器仍会重扫。不值得为此打断编辑。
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
