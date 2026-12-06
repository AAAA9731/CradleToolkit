using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace CradleToolkit.Map.Editor.Elements;

/// <summary>标记点（LP）的一种。key 前缀决定种类；说明、META 键和用量来自 lp-catalog.json。</summary>
public sealed class MapElementKind
{
    private readonly IReadOnlyList<MapKeyHead> _heads;

    /// <summary>目录里的原版种类。</summary>
    internal MapElementKind(string name, string description, IReadOnlyList<string> prefixes,
        IReadOnlyList<MapElementMetaKey> metaKeys, IReadOnlyList<string> requirements,
        IReadOnlyList<MapElementExample> examples, int lpCount, int mapCount)
        : this(name, description, prefixes, metaKeys, requirements, examples, lpCount, mapCount,
            group: "", isMod: false, previewPxlsPath: null, previewPose: null)
    {
    }

    /// <summary>模组登记的原件（<see cref="ModElementScanner"/> 读出）。没有目录数据，LP 用量为 0。</summary>
    internal MapElementKind(string name, string description, IReadOnlyList<string> prefixes,
        IReadOnlyList<MapElementMetaKey> metaKeys, string group, string? previewPxlsPath, string? previewPose)
        : this(name, description, prefixes, metaKeys, Array.Empty<string>(), Array.Empty<MapElementExample>(), 0, 0,
            group, isMod: true, previewPxlsPath, previewPose)
    {
    }

    private MapElementKind(string name, string description, IReadOnlyList<string> prefixes,
        IReadOnlyList<MapElementMetaKey> metaKeys, IReadOnlyList<string> requirements,
        IReadOnlyList<MapElementExample> examples, int lpCount, int mapCount,
        string group, bool isMod, string? previewPxlsPath, string? previewPose)
    {
        // 目录里没有专用类的普通标记点写成 "(plain)start"、"(plain)Ev"，显示时去掉这个记号。
        Name = name.StartsWith("(plain)", StringComparison.Ordinal) && name.Length > 7 ? name.Substring(7) : name;
        Description = description;
        Prefixes = prefixes;
        MetaKeys = metaKeys;
        Requirements = requirements;
        Examples = examples;
        LpCount = lpCount;
        MapCount = mapCount;
        Group = group;
        IsMod = isMod;
        PreviewPxlsPath = previewPxlsPath;
        PreviewPose = previewPose;
        _heads = prefixes.Select(MapKeyHead.Parse).OfType<MapKeyHead>().ToList().AsReadOnly();
    }

    /// <summary>种类名，与 lp-catalog.json 的 kind 相同，如 Breakable、Exit[LTRB]、(plain)Ev。</summary>
    public string Name { get; }

    /// <summary>中文说明，原样显示。</summary>
    public string Description { get; }

    /// <summary>目录里的前缀写法，如 Breakable_*、ExitL_&lt;目标&gt;。</summary>
    public IReadOnlyList<string> Prefixes { get; }

    public IReadOnlyList<MapElementMetaKey> MetaKeys { get; }

    /// <summary>使用这种标记点需要满足的条件。</summary>
    public IReadOnlyList<string> Requirements { get; }

    /// <summary>原版里的例子（原样）。</summary>
    public IReadOnlyList<MapElementExample> Examples { get; }

    /// <summary>原版 489 张地图里的 LP 个数。</summary>
    public int LpCount { get; }

    /// <summary>出现这种 LP 的原版地图数。</summary>
    public int MapCount { get; }

    /// <summary>面板分组名。原版种类为空串（分组由面板按名字决定）；模组原件为 CLMapElement 的 Category，没写时为 "Mod"。</summary>
    public string Group { get; }

    /// <summary>是否模组登记的原件（来自项目 DLL），而不是原版目录里的。</summary>
    public bool IsMod { get; }

    /// <summary>预览用 .pxls 的绝对路径；项目里找不到或没写时为 null。</summary>
    public string? PreviewPxlsPath { get; }

    /// <summary>预览用姿势名；null 表示取第一个姿势。</summary>
    public string? PreviewPose { get; }

    /// <summary>有可用于 key 的前缀。普通 LP（无前缀）为 false，不能用来新建。</summary>
    public bool IsKeyed => _heads.Count > 0;

    /// <summary>前缀写法拼成一行。</summary>
    public string PrefixText => string.Join("  ", Prefixes);

    /// <summary>key 命中的最长前缀长度；不命中返回 -1。</summary>
    internal int MatchLength(string key)
    {
        int best = -1;
        foreach (MapKeyHead head in _heads)
        {
            if (head.Matches(key) && head.Text.Length > best) best = head.Text.Length;
        }
        return best;
    }

    /// <summary>
    /// 新标记点的 key：取第一个前缀。精确匹配的（start、MGFarm）原样返回；其它在前缀后面加 1、2...，
    /// 直到不与 keysInLayer 重复。
    /// </summary>
    public string NewKey(IEnumerable<string> keysInLayer)
    {
        if (!IsKeyed) throw new InvalidOperationException(Name + " has no key prefix.");
        MapKeyHead head = _heads[0];
        if (head.Exact) return head.Text;

        var used = new HashSet<string>(keysInLayer, StringComparer.Ordinal);
        string stem = head.Text.EndsWith("_", StringComparison.Ordinal) ? head.Text : head.Text + "_";
        for (int n = 1; ; n++)
        {
            string key = stem + n.ToString(CultureInfo.InvariantCulture);
            if (!used.Contains(key)) return key;
        }
    }

    /// <summary>新标记点预填的 META：只取 <see cref="MapElementMetaKey.PrefillValue"/> 不为 null 的键，每行 "键 值"。</summary>
    public string DefaultComment()
        => string.Join("\n", MetaKeys.Where(m => m.PrefillValue != null).Select(m => m.Name + " " + m.PrefillValue));
}

/// <summary>一个 META 键，即 comment 里 "键 值" 的一行。</summary>
public sealed class MapElementMetaKey
{
    private static readonly Regex LiteralPattern = new Regex(@"^[A-Za-z0-9_.+\-]+$", RegexOptions.CultureInvariant);

    internal MapElementMetaKey(string name, string type, string defaultValue, string meaning, MapEnumValues? enumValues = null)
    {
        Name = name;
        Type = type;
        Default = defaultValue;
        Meaning = meaning;
        EnumValues = enumValues;
        PrefillValue = IsPrefillable(type, defaultValue) ? defaultValue : null;
    }

    public string Name { get; }

    /// <summary>目录里的类型写法，如 int、flag、layer名、dir(L/T/R/B)。</summary>
    public string Type { get; }

    /// <summary>目录里的默认值写法。"-" 表示没有默认值；"未明(见代码)" 表示目录没查到。</summary>
    public string Default { get; }

    /// <summary>说明（中文）。</summary>
    public string Meaning { get; }

    /// <summary>编辑框按数字校验（int、float、flag、bool、bool(0/1)）。int 和 bool(0/1) 还有各自更严的规则，见下面两个属性。</summary>
    public bool IsNumber => Type == "int" || Type == "float" || Type == "flag" || Type == "bool" || Type == "bool(0/1)";

    /// <summary>整数参数（类型 int）：只收整数，和运行时 MapElementLp.TryConvert 的 int.TryParse 一致；"1.5" 会让游戏保留默认值。</summary>
    public bool IsWholeNumber => Type == "int";

    /// <summary>模组原件的 bool（类型 bool(0/1)）：运行时只收 0、1、true、false。原版目录里的 bool 不是这一类，仍按数字校验。</summary>
    public bool IsZeroOneBool => Type == "bool(0/1)";

    /// <summary>模组原件的枚举参数（类型 enum）：成员名和数字范围；其它参数为 null。原版目录没有枚举类型。</summary>
    public MapEnumValues? EnumValues { get; }

    /// <summary>新建标记点时预填的值；不预填时为 null。</summary>
    public string? PrefillValue { get; }

    /// <summary>
    /// 只有单个字面量（数字、标识符）才预填。"-"、带括号或空格的说明、方向类型（-1 不是合法方向）不预填。
    /// </summary>
    private static bool IsPrefillable(string type, string value)
        => value != "-" && !type.Contains("dir") && LiteralPattern.IsMatch(value);
}

/// <summary>
/// 模组原件枚举参数能填的值。<see cref="Accepts"/> 照运行时 MapElementLp.TryConvert 里的 Enum.Parse(type, raw, ignoreCase: true)：
/// 开头是数字或正负号的按底层类型的整数读（超范围失败）；否则按逗号分开，每段去空白后要是成员名（不分大小写）。
/// </summary>
public sealed class MapEnumValues
{
    internal MapEnumValues(IReadOnlyList<string> members, decimal min, decimal max)
    {
        Members = members;
        Min = min;
        Max = max;
    }

    /// <summary>成员名，按声明顺序。</summary>
    public IReadOnlyList<string> Members { get; }

    public decimal Min { get; }

    public decimal Max { get; }

    public bool Accepts(string text)
    {
        string value = text.Trim();
        if (value.Length == 0) return false;
        char first = value[0];
        if (char.IsDigit(first) || first == '-' || first == '+')
        {
            return decimal.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out decimal number)
                && number >= Min && number <= Max;
        }
        foreach (string part in value.Split(','))
        {
            string name = part.Trim();
            if (!Members.Any(m => string.Equals(m, name, StringComparison.OrdinalIgnoreCase))) return false;
        }
        return true;
    }
}

/// <summary>原版里的一个例子，字段原样保存。</summary>
public sealed class MapElementExample
{
    internal MapElementExample(string map, string layer, string key, string comment, string command)
    {
        Map = map;
        Layer = layer;
        Key = key;
        Comment = comment;
        Command = command;
    }

    public string Map { get; }

    public string Layer { get; }

    public string Key { get; }

    public string Comment { get; }

    public string Command { get; }
}

/// <summary>目录里的一个前缀：Text 是要匹配的开头；Exact 为 true 时 key 必须整个相等。</summary>
internal sealed class MapKeyHead
{
    private MapKeyHead(string text, bool exact)
    {
        Text = text;
        Exact = exact;
    }

    public string Text { get; }

    public bool Exact { get; }

    /// <summary>
    /// 到第一个 * &lt; [ （ 为止是前缀。带 * &lt; [ 的按开头匹配；没有通配符，或后面是全角括号（仅此名）的整体相等。
    /// 没有前缀（普通 LP）时返回 null。
    /// </summary>
    public static MapKeyHead? Parse(string spec)
    {
        int cut = spec.IndexOfAny(new[] { '*', '<', '[', '（' });
        string text = cut < 0 ? spec : spec.Substring(0, cut);
        if (text.Length == 0) return null;
        return new MapKeyHead(text, cut < 0 || spec[cut] == '（');
    }

    public bool Matches(string key) => Exact ? key == Text : key.StartsWith(Text, StringComparison.Ordinal);
}
