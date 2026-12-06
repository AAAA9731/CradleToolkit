#nullable enable
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using CradleLoader.Map.Authoring;

namespace CradleToolkit.Map.Connections;

/// <summary>
/// .cmapc 编辑器的数据。连接图（<see cref="CmapcDocument"/>）是唯一的事实来源，节点、接口、连线都从它和项目里的 .cmap 重建。
/// 每次改动后调 <see cref="Commit"/>：和上一步的快照比，不同就记一步撤销并更新脏标记。
/// </summary>
public sealed class CmapcGraphViewModel : CmapcObservable
{
    // 没有保存的位置时的网格：每行 4 张图。
    private const int GridColumns = 4;
    private const double GridColumnSpacing = 300;
    private const double GridRowSpacing = 200;

    // 自动排版：同一层的节点之间的竖向间距，层与层之间的横向间距，不同连通分量之间的间距。
    private const double ArrangeRowGap = 30;
    private const double ArrangeColumnSpacing = 320;
    private const double ArrangeComponentGap = 80;

    private const int UndoLimit = 200;

    private readonly List<MapFile> files = new List<MapFile>();
    private readonly List<string> undoSteps = new List<string>();
    private readonly List<string> redoSteps = new List<string>();
    private readonly List<string> otherConnectionFiles = new List<string>();

    private CmapcDocument document = new CmapcDocument();

    // 当前状态（和 undo 栈顶对应）和上次读盘、存盘时的状态。两个都是 .cmapc 的 XML 文本。
    private string committed = "";
    private string saved = "";

    private string status = "";

    // 不在任何项目里时只扫 .cmapc 所在的目录，不往下递归。
    private bool inProject;
    private string loadError = "";

    public CmapcGraphViewModel()
    {
        Nodes = new ObservableCollection<CmapcNodeViewModel>();
        Links = new ObservableCollection<CmapcLinkViewModel>();
        SelectedLinks = new ObservableCollection<CmapcLinkViewModel>();
        Diagnostics = new ObservableCollection<CmapcDiagnosticItem>();
        ConnectCommand = new CmapcCommand(p => Connect(p));
    }

    /// <summary>编辑器里的节点，每张 .cmap 一个，加上连接里提到但项目里没有的图。</summary>
    public ObservableCollection<CmapcNodeViewModel> Nodes { get; }

    public ObservableCollection<CmapcLinkViewModel> Links { get; }

    /// <summary>画布上选中的连线（Nodify 的 SelectedConnections 绑这里），Delete 键删的是这里的。</summary>
    public ObservableCollection<CmapcLinkViewModel> SelectedLinks { get; }

    public ObservableCollection<CmapcDiagnosticItem> Diagnostics { get; }

    /// <summary>Nodify 拖出一根线后调用，参数是 <c>Tuple&lt;object, object&gt;</c>（两端接口的 DataContext）。</summary>
    public System.Windows.Input.ICommand ConnectCommand { get; }

    public string FilePath { get; internal set; } = "";

    /// <summary>项目目录（最近的含 *.csproj 的祖先）；找不到时是 .cmapc 所在的目录。</summary>
    public string ProjectDirectory { get; private set; } = "";

    /// <summary>读 .cmapc 失败的原因。非空时不能存盘，否则会覆盖原文件。</summary>
    public string LoadError
    {
        get => loadError;
        private set
        {
            if (Set(ref loadError, value))
                Raise(nameof(HasBanner));
        }
    }

    /// <summary>项目里还有别的 .cmapc 时的横幅文字；没有时为空。</summary>
    public string BannerText
    {
        get
        {
            if (LoadError.Length > 0) return "This file can't be read, so it can't be saved: " + LoadError;
            if (otherConnectionFiles.Count == 0) return "";
            return "This project has more than one .cmapc file: " + string.Join(", ", new[] { Path.GetFileName(FilePath) }.Concat(otherConnectionFiles.Select(f => Path.GetFileName(f))))
                   + ". The generator stops the build until only one is left.";
        }
    }

    public bool HasBanner => BannerText.Length > 0;

    public string Status { get => status; private set => Set(ref status, value); }

    public int ErrorCount => Diagnostics.Count(d => d.Severity == "Error");

    public bool IsDirty => Snapshot() != saved;

    public bool CanUndo => undoSteps.Count > 0;

    public bool CanRedo => redoSteps.Count > 0;

    /// <summary>脏标记或撤销状态变了时发出，由窗格转给 VS。</summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// 读取 .cmapc 和项目里的 .cmap。文件不存在或为空时从空连接图开始。
    /// <paramref name="isReload"/> 为 true 时是外部改动后重新载入：读不了就原样抛出，编辑器里的连线、撤销栈和脏标记都不动，由窗格提示并保留编辑器版本。
    /// </summary>
    public void Load(string path, bool isReload)
    {
        // 先解析到局部变量，解析成功后才替换状态；重新载入失败时这里还没有动过任何东西。
        CmapcDocument loaded;
        string loadError = "";
        try
        {
            loaded = File.Exists(path) && new FileInfo(path).Length > 0
                ? CmapcDocument.Parse(File.ReadAllText(path), Path.GetFileName(path))
                : new CmapcDocument();
        }
        catch (Exception ex) when (!isReload)
        {
            // 首次打开读不了：照常打开空连接图，错误留在 LoadError 里，存盘会被挡住。
            loaded = new CmapcDocument();
            loadError = ex.Message;
        }

        FilePath = path;
        string? project = CmapcProject.FindDirectory(path);
        inProject = project != null;
        ProjectDirectory = project ?? Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        document = loaded;
        LoadError = loadError;

        ScanMaps();
        undoSteps.Clear();
        redoSteps.Clear();
        Rebuild(keepLocations: false);
        committed = saved = Snapshot();
        Status = "";
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>重新扫描项目里的 .cmap（不动连接图）。</summary>
    public void ReloadMaps()
    {
        ScanMaps();
        Rebuild(keepLocations: true);
        Status = "Reloaded " + files.Count + " map file(s).";
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>写盘。写之前先把没记下的改动记一步，这样撤销和存盘的内容一致。</summary>
    public void Save(string path)
    {
        Commit();
        string xml = Snapshot();
        // 先写临时文件再替换：中途失败时原文件还是上一份完整的内容，这里抛出，saved 不动，编辑器保持脏状态。
        SafeFile.WriteAllText(path, xml);
        saved = xml;
        FilePath = path;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>节点拖动结束等"位置变了但没经过命令"的改动，调用后记一步。</summary>
    public void NodesMoved() => Commit();

    public void Undo()
    {
        if (undoSteps.Count == 0) return;
        string previous = undoSteps[undoSteps.Count - 1];
        undoSteps.RemoveAt(undoSteps.Count - 1);
        redoSteps.Add(committed);
        ApplySnapshot(previous);
    }

    public void Redo()
    {
        if (redoSteps.Count == 0) return;
        string next = redoSteps[redoSteps.Count - 1];
        redoSteps.RemoveAt(redoSteps.Count - 1);
        undoSteps.Add(committed);
        ApplySnapshot(next);
    }

    /// <summary>
    /// 把两个接口连起来。从出口出发：两端都是出口时是双向连接；一端是普通标记点时是单向，从出口到落点。
    /// 两端都不是出口时拒绝。
    /// </summary>
    public bool TryConnect(CmapcPortViewModel a, CmapcPortViewModel b, out string message)
    {
        if (a.MapKey == b.MapKey && a.Lp == b.Lp)
        {
            message = "A point can't be linked to itself.";
            return false;
        }

        if (!a.IsExit && !b.IsExit)
        {
            message = "At least one end must be an exit (ExitL/T/R/B_ or ExitD_).";
            return false;
        }

        CmapcLink link;
        if (a.IsExit && b.IsExit)
            link = new CmapcLink { Map = a.MapKey, Lp = a.Lp, ToMap = b.MapKey, ToLp = b.Lp };
        else if (a.IsExit)
            link = new CmapcLink { Map = a.MapKey, Lp = a.Lp, ToMap = b.MapKey, ToLp = b.Lp, OneWay = true };
        else
            link = new CmapcLink { Map = b.MapKey, Lp = b.Lp, ToMap = a.MapKey, ToLp = a.Lp, OneWay = true };

        if (document.Links.Any(l => SameEnds(l, link)))
        {
            message = "These two points are already linked.";
            return false;
        }

        document.Links.Add(link);
        Rebuild(keepLocations: true);
        Commit();
        message = "Linked " + link.Describe() + ".";
        return true;
    }

    /// <summary>一条连线改成单向（从出口出发）或双向（只有两端都是出口时可以）。</summary>
    public void SetOneWay(CmapcLinkViewModel link, bool oneWay)
    {
        CmapcLink model = link.Model;
        if (model.OneWay == oneWay) return;
        if (oneWay)
        {
            if (!link.Source.IsExit && link.Target.IsExit)
                Swap(model);
            model.OneWay = true;
            Status = "Made one-way: " + model.Describe() + ".";
        }
        else
        {
            if (!(link.Source.IsExit && link.Target.IsExit))
            {
                Status = "Only a link between two exits can be two-way.";
                return;
            }
            model.OneWay = false;
            Status = "Made two-way: " + model.Describe() + ".";
        }

        Rebuild(keepLocations: true);
        Commit();
    }

    /// <summary>单向连线掉头：出口和落点互换。落点不是出口时掉头后会报错，所以菜单里只有落点是出口时才可用。</summary>
    public void Reverse(CmapcLinkViewModel link)
    {
        if (!link.Model.OneWay) return;
        Swap(link.Model);
        Rebuild(keepLocations: true);
        Commit();
        Status = "Reversed: " + link.Model.Describe() + ".";
    }

    public void DeleteLinks(IEnumerable<CmapcLinkViewModel> links)
    {
        List<CmapcLink> models = links.Select(l => l.Model).Distinct().ToList();
        if (models.Count == 0) return;
        foreach (CmapcLink model in models)
            document.Links.Remove(model);
        Rebuild(keepLocations: true);
        Commit();
        Status = "Deleted " + models.Count + " link(s).";
    }

    public void RemoveLinksOf(CmapcNodeViewModel node)
        => DeleteLinks(Links.Where(l => l.Source.Node == node || l.Target.Node == node).ToList());

    /// <summary>按连通关系从左到右排版：出口之间的连线让两端分列相邻的两层。没连线的图各占一列。</summary>
    public void AutoArrange()
    {
        var byKey = Nodes.ToDictionary(n => n.MapKey, n => n);
        var neighbours = new Dictionary<string, List<string>>();
        foreach (CmapcNodeViewModel node in Nodes)
            neighbours[node.MapKey] = new List<string>();
        foreach (CmapcLink link in document.Links)
        {
            if (!neighbours.ContainsKey(link.Map) || !neighbours.ContainsKey(link.ToMap)) continue;
            neighbours[link.Map].Add(link.ToMap);
            neighbours[link.ToMap].Add(link.Map);
        }

        var placed = new HashSet<string>(StringComparer.Ordinal);
        double top = 0;
        foreach (CmapcNodeViewModel start in Nodes)
        {
            if (placed.Contains(start.MapKey)) continue;
            var levels = new List<List<string>>();
            var frontier = new List<string> { start.MapKey };
            placed.Add(start.MapKey);
            while (frontier.Count > 0)
            {
                levels.Add(frontier);
                var next = new List<string>();
                foreach (string key in frontier)
                {
                    foreach (string other in neighbours[key])
                    {
                        if (placed.Add(other)) next.Add(other);
                    }
                }
                frontier = next;
            }

            double componentBottom = top;
            for (int column = 0; column < levels.Count; column++)
            {
                double y = top;
                foreach (string key in levels[column])
                {
                    CmapcNodeViewModel node = byKey[key];
                    node.Location = new Point(column * ArrangeColumnSpacing, y);
                    y += EstimatedHeight(node) + ArrangeRowGap;
                }
                componentBottom = Math.Max(componentBottom, y);
            }

            top = componentBottom + ArrangeComponentGap;
        }

        Commit();
        Status = "Arranged " + Nodes.Count + " map(s).";
    }

    /// <summary>编辑器里的一张 .cmap（或者解析失败的 .cmap）。</summary>
    private sealed class MapFile
    {
        public MapFile(string path) => Path = path;

        public string Path { get; }

        public string FileName => System.IO.Path.GetFileName(Path);

        public CmapDocument? Document { get; set; }

        public string? Error { get; set; }
    }

    private static bool SameEnds(CmapcLink a, CmapcLink b)
        => (a.Map == b.Map && a.Lp == b.Lp && a.ToMap == b.ToMap && a.ToLp == b.ToLp)
           || (a.Map == b.ToMap && a.Lp == b.ToLp && a.ToMap == b.Map && a.ToLp == b.Lp);

    private static void Swap(CmapcLink link)
    {
        (link.Map, link.ToMap) = (link.ToMap, link.Map);
        (link.Lp, link.ToLp) = (link.ToLp, link.Lp);
    }

    private static double EstimatedHeight(CmapcNodeViewModel node) => 48 + 24 * node.Ports.Count;

    private void Connect(object? parameter)
    {
        if (parameter is Tuple<object, object> pair && pair.Item1 is CmapcPortViewModel a && pair.Item2 is CmapcPortViewModel b)
        {
            TryConnect(a, b, out string message);
            Status = message;
        }
    }

    private void ScanMaps()
    {
        files.Clear();
        if (ProjectDirectory.Length == 0) return;
        IEnumerable<string> candidates = inProject
            ? CmapcProject.Files(ProjectDirectory, ".cmap")
            : Directory.GetFiles(ProjectDirectory).Where(f => string.Equals(Path.GetExtension(f), ".cmap", StringComparison.OrdinalIgnoreCase));
        foreach (string path in candidates.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var file = new MapFile(path);
            try
            {
                file.Document = CmapDocument.Parse(File.ReadAllText(path), file.FileName);
            }
            catch (Exception ex)
            {
                file.Error = ex.Message;
            }

            files.Add(file);
        }

        otherConnectionFiles.Clear();
        if (FilePath.Length > 0)
            otherConnectionFiles.AddRange(CmapcProject.OtherConnectionFiles(ProjectDirectory, FilePath));
    }

    private MapFile? FileFor(string mapKey)
        => files.FirstOrDefault(f => f.Document != null && f.Document.Key == mapKey);

    private CmapDocument? MapFor(string mapKey) => FileFor(mapKey)?.Document;

    /// <summary>
    /// 按连接图和地图重建节点、接口、连线、诊断。<paramref name="keepLocations"/> 为 true 时节点位置取当前画布上的，
    /// 否则取连接图里保存的位置（读盘、撤销、重做）。
    /// </summary>
    private void Rebuild(bool keepLocations)
    {
        var previous = keepLocations ? Nodes.ToDictionary(n => n.MapKey, n => n.Location) : new Dictionary<string, Point>();
        var savedPositions = new Dictionary<string, Point>();
        foreach (CmapcNodePosition position in document.Positions)
        {
            if (!savedPositions.ContainsKey(position.Map))
                savedPositions[position.Map] = new Point(position.X, position.Y);
        }

        // 节点：项目里的图按文件名排序，连接里提到而项目里没有的图排在后面。
        var keys = new List<string>();
        var paths = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (MapFile file in files)
        {
            if (file.Document == null) continue;
            string key = file.Document.Key;
            if (paths.ContainsKey(key)) continue;
            paths[key] = file.Path;
            keys.Add(key);
        }

        foreach (CmapcLink link in document.Links)
        {
            foreach (string key in new[] { link.Map, link.ToMap })
            {
                if (key.Length == 0 || paths.ContainsKey(key)) continue;
                paths[key] = null;
                keys.Add(key);
            }
        }

        // 连线两端的标记点：地图里有的，加上连线里用到但地图里没有的（红字显示）。
        var referenced = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (CmapcLink link in document.Links)
        {
            AddReference(referenced, link.Map, link.Lp);
            AddReference(referenced, link.ToMap, link.ToLp);
        }

        Nodes.Clear();
        Links.Clear();
        SelectedLinks.Clear();
        var nodeByKey = new Dictionary<string, CmapcNodeViewModel>(StringComparer.Ordinal);
        for (int i = 0; i < keys.Count; i++)
        {
            string key = keys[i];
            Point location = previous.TryGetValue(key, out Point p) ? p
                : savedPositions.TryGetValue(key, out Point s) ? s
                : new Point((i % GridColumns) * GridColumnSpacing, (i / GridColumns) * GridRowSpacing);
            var node = new CmapcNodeViewModel(key, paths[key], location);

            var lps = new List<string>();
            CmapDocument? map = MapFor(key);
            if (map != null)
            {
                foreach (CmapLayer layer in map.Layers)
                {
                    foreach (CmapElement element in layer.Elements)
                    {
                        if (element.Kind == CmapElementKind.LabelPoint && element.Key.Length > 0 && !lps.Contains(element.Key))
                            lps.Add(element.Key);
                    }
                }
            }

            var missing = new HashSet<string>(StringComparer.Ordinal);
            if (referenced.TryGetValue(key, out List<string>? used))
            {
                foreach (string lp in used)
                {
                    if (lp.Length == 0 || lps.Contains(lp)) continue;
                    lps.Add(lp);
                    missing.Add(lp);
                }
            }

            foreach (string lp in lps.OrderBy(lp => KindRank(CmapcEndpoints.Classify(lp))))
                node.Ports.Add(new CmapcPortViewModel(node, lp, CmapcEndpoints.Classify(lp), missing.Contains(lp)));

            nodeByKey[key] = node;
            Nodes.Add(node);
        }

        // 诊断：先是 .cmap 解析失败，再是连接规则。
        var diagnostics = document.Validate(MapFor);
        var badLinks = new HashSet<int>(diagnostics.Where(d => d.Severity == CmapcSeverity.Error).Select(d => d.LinkIndex));

        for (int i = 0; i < document.Links.Count; i++)
        {
            CmapcLink link = document.Links[i];
            if (link.Map.Length == 0 || link.Lp.Length == 0 || link.ToMap.Length == 0 || link.ToLp.Length == 0) continue;
            CmapcPortViewModel? source = nodeByKey[link.Map].Ports.FirstOrDefault(p => p.Lp == link.Lp);
            CmapcPortViewModel? target = nodeByKey[link.ToMap].Ports.FirstOrDefault(p => p.Lp == link.ToLp);
            if (source == null || target == null) continue;
            bool error = badLinks.Contains(i);
            Links.Add(new CmapcLinkViewModel(link, source, target, error));
            if (error)
            {
                source.Node.HasError = true;
                target.Node.HasError = true;
            }
        }

        Diagnostics.Clear();
        foreach (MapFile file in files.Where(f => f.Error != null))
            Diagnostics.Add(new CmapcDiagnosticItem("Error", file.Error!.StartsWith(file.FileName, StringComparison.Ordinal) ? file.Error! : file.FileName + ": " + file.Error, null));
        foreach (IGrouping<string, MapFile> group in files.Where(f => f.Document != null).GroupBy(f => f.Document!.Key).Where(g => g.Count() > 1))
            Diagnostics.Add(new CmapcDiagnosticItem("Error", "Map key '" + group.Key + "' is used by more than one .cmap: " + string.Join(", ", group.Select(f => f.FileName)) + ".", null));
        foreach (CmapcDiagnostic d in diagnostics)
        {
            CmapcLinkViewModel? link = Links.FirstOrDefault(l => ReferenceEquals(l.Model, document.Links[d.LinkIndex]));
            Diagnostics.Add(new CmapcDiagnosticItem(d.Severity.ToString(), d.Message, link));
        }

        Raise(nameof(ErrorCount));
        Raise(nameof(BannerText));
        Raise(nameof(HasBanner));
    }

    private static void AddReference(Dictionary<string, List<string>> referenced, string map, string lp)
    {
        if (map.Length == 0) return;
        if (!referenced.TryGetValue(map, out List<string>? list))
        {
            list = new List<string>();
            referenced[map] = list;
        }

        if (!list.Contains(lp)) list.Add(lp);
    }

    private static int KindRank(CmapcEndpointKind kind) => kind switch
    {
        CmapcEndpointKind.Edge => 0,
        CmapcEndpointKind.Door => 1,
        _ => 2,
    };

    /// <summary>当前状态的 XML：连接图的连线，加上画布上每个节点的位置。</summary>
    private string Snapshot()
    {
        var copy = new CmapcDocument();
        foreach (CmapcLink link in document.Links)
        {
            copy.Links.Add(new CmapcLink { Map = link.Map, Lp = link.Lp, ToMap = link.ToMap, ToLp = link.ToLp, OneWay = link.OneWay });
        }

        foreach (CmapcNodeViewModel node in Nodes)
            copy.Positions.Add(new CmapcNodePosition { Map = node.MapKey, X = node.Location.X, Y = node.Location.Y });
        return copy.ToXml();
    }

    private void Commit()
    {
        string now = Snapshot();
        if (now == committed) return;
        undoSteps.Add(committed);
        if (undoSteps.Count > UndoLimit) undoSteps.RemoveAt(0);
        redoSteps.Clear();
        committed = now;
        Changed();
    }

    private void ApplySnapshot(string xml)
    {
        document = CmapcDocument.Parse(xml, Path.GetFileName(FilePath));
        committed = xml;
        Rebuild(keepLocations: false);
        Changed();
    }

    private void Changed()
    {
        Raise(nameof(IsDirty));
        Raise(nameof(CanUndo));
        Raise(nameof(CanRedo));
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
