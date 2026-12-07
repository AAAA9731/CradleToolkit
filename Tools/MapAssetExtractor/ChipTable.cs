using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace CradleToolkit.Tools.MapAssetExtractor;

/// <summary>
/// __m2d_chips.dat (version 11/12). Only concrete chips (type 2) and nested sub-images (each sub-image of an expanded type 6) are kept;
/// other record types are skipped.
/// </summary>
internal sealed class ChipTable
{
    private const int CellSize = 28;

    private ChipTable(int version, string sha1Hex, List<ChipRecord> records)
    {
        Version = version;
        Sha1Hex = sha1Hex;
        Records = records;
    }

    public int Version { get; }

    /// <summary>File SHA1, lowercase hex.</summary>
    public string Sha1Hex { get; }

    public IReadOnlyList<ChipRecord> Records { get; }

    public static ChipTable Load(string path)
    {
        byte[] data = File.ReadAllBytes(path);
        string sha1;
        using (SHA1 sha = SHA1.Create())
        {
            sha1 = BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }
        return Parse(data, sha1);
    }

    private static ChipTable Parse(byte[] data, string sha1)
    {
        var r = new BigEndianReader(data);
        int version = r.U8();
        if (version != 11 && version != 12)
        {
            throw new InvalidDataException("unsupported chip table version " + version);
        }
        uint capacity = r.U32();
        r.U32();

        int familyCount = r.U16();
        var families = new List<string>(familyCount);
        for (int i = 0; i < familyCount; i++)
        {
            families.Add(r.Pascal());
        }

        int dirCount = r.U16();
        var dirs = new List<DirEntry>(dirCount);
        for (int i = 0; i < dirCount; i++)
        {
            string name = r.Pascal();
            r.U32();
            uint pos = r.U32();
            uint len = r.U32();
            dirs.Add(new DirEntry(name, pos, len));
        }

        int metaCount = r.U16();
        var metaFlags = new List<uint>(metaCount);
        for (int i = 0; i < metaCount; i++)
        {
            metaFlags.Add(ReadMetaFlags(r));
        }

        var ctx = new ParseContext(version, capacity, families, metaFlags);
        var records = new List<ChipRecord>();
        foreach (DirEntry dir in dirs)
        {
            if (dir.Len == 0)
            {
                continue;
            }
            int end = (int)(dir.Pos + dir.Len);
            r.Position = (int)dir.Pos;
            while (r.Position < end)
            {
                int type = r.U8();
                switch (type)
                {
                    case 0:
                        break;
                    case 2:
                        records.Add(ReadConcrete(r, ctx, dir.Name));
                        break;
                    case 6:
                        records.AddRange(ReadNested(r, ctx, dir.Name));
                        break;
                    case 3:
                        SkipPattern(r, version);
                        break;
                    case 4:
                        SkipSmart(r, version);
                        break;
                    case 5:
                        SkipStamp(r, builtin: false);
                        break;
                    case 7:
                        SkipStamp(r, builtin: true);
                        break;
                    default:
                        throw new InvalidDataException(
                            "unknown chip record type " + type + " in " + dir.Name + " at 0x" + (r.Position - 1).ToString("X"));
                }
            }
            if (r.Position != end)
            {
                throw new InvalidDataException("chip directory " + dir.Name + " ends at unexpected offset");
            }
        }
        return new ChipTable(version, sha1, records);
    }

    private static uint ReadMetaFlags(BigEndianReader r)
    {
        uint flags = r.U32();
        r.Pascal();
        int n = r.U8();
        for (int i = 0; i < n; i++)
        {
            r.Pascal();
            int m = r.U8();
            for (int j = 0; j < m; j++)
            {
                r.Pascal();
            }
        }
        return flags;
    }

    private static ChipRecord ReadConcrete(BigEndianReader r, ParseContext ctx, string dir)
    {
        string name = r.Pascal();
        int width = r.U16();
        int height = r.U16();
        int shiftX = r.U8();
        int shiftY = r.U8();
        r.I16();
        uint id = r.U32();
        int cfgLen = r.U16();
        byte[] config = r.Bytes(cfgLen);
        int familyIndex = r.U16();
        uint basicFlags = ctx.Version <= 8 ? r.U16() : r.U32();
        int metaIndex = r.U16();
        r.U8();

        return new ChipRecord
        {
            IsNested = false,
            Dir = dir,
            Name = name,
            LayerName = name,
            Id = id,
            Width = width,
            Height = height,
            ShiftX = shiftX,
            ShiftY = shiftY,
            Columns = CeilDiv(width + shiftX, CellSize),
            Rows = CeilDiv(height + shiftY, CellSize),
            Config = config,
            Family = ctx.FamilyAt(familyIndex),
            BasicFlags = basicFlags,
            MetaFlags = ctx.MetaFlagsAt(metaIndex),
        };
    }

    private static List<ChipRecord> ReadNested(BigEndianReader r, ParseContext ctx, string dir)
    {
        string name = r.Pascal();
        int srcL = r.I8();
        int srcT = r.I8();
        int packed = r.U8();
        int iClms = (packed >> 4) & 15;
        int iRows = packed & 15;
        int srcW = r.U16();
        int srcH = r.U16();
        int spliceX = r.U8();
        int spliceY = r.U8();
        int configBaseX = r.U8();
        int configBaseY = r.U8();
        int lc = r.U8();
        int rc = r.U8();

        int nsCols = CeilDiv(CeilDiv(srcL + srcW, CellSize) - FloorDiv(srcL, CellSize), iClms);
        int nsRows = CeilDiv(CeilDiv(srcT + srcH, CellSize) - FloorDiv(srcT, CellSize), iRows);
        int count = nsCols * nsRows;

        uint parentId = r.U32();
        var preload = new uint[count];
        for (int i = 0; i < count; i++)
        {
            preload[i] = r.U32();
        }
        r.U32();
        for (int i = 0; i < count; i++)
        {
            if ((long)preload[i] >= (long)ctx.Capacity + 1000)
            {
                preload[i] = 0;
            }
        }

        int familyIndex = r.U16();
        uint flags = r.U32();
        int metaIndex = r.U16();

        var parent = new NestedParent
        {
            Id = parentId,
            IClms = iClms,
            IRows = iRows,
            NsCols = nsCols,
            NsRows = nsRows,
            ConfigBaseX = configBaseX,
            ConfigBaseY = configBaseY,
            CcalcL = lc & 0x7F,
            ConfigUpper = (lc & 0x80) != 0,
            CcalcR = rc,
        };

        var children = new List<ChipRecord>();
        bool first = true;
        for (int i = 0; i < count; i++)
        {
            if (preload[i] == 0)
            {
                continue;
            }
            GetPosition(i, nsCols, nsRows, spliceX, spliceY, out int x, out int y);
            int shiftX = x == 0 ? srcL : 0;
            int cropX = Math.Max(-srcL + x * CellSize * iClms, 0);
            int width = Math.Min(CellSize * iClms - shiftX, srcW - cropX);
            int shiftY = y == 0 ? srcT : 0;
            int cropY = Math.Max(-srcT + y * CellSize * iRows, 0);
            int height = Math.Min(CellSize * iRows - shiftY, srcH - cropY);

            children.Add(new ChipRecord
            {
                IsNested = true,
                Dir = dir,
                Name = first ? name : name + "." + i,
                LayerName = name,
                Id = first ? parentId : preload[i],
                Width = width,
                Height = height,
                ShiftX = shiftX,
                ShiftY = shiftY,
                Columns = CeilDiv(width + shiftX, CellSize),
                Rows = CeilDiv(height + shiftY, CellSize),
                Config = Array.Empty<byte>(),
                Family = ctx.FamilyAt(familyIndex),
                BasicFlags = flags,
                MetaFlags = ctx.MetaFlagsAt(metaIndex),
                Parent = parent,
                CropX = cropX,
                CropY = cropY,
                IsParentImage = first,
                GridX = x,
                GridY = y,
            });
            first = false;
        }

        ComputeNestedConfig(parent, children);
        return children;
    }

    private static void SkipPattern(BigEndianReader r, int version)
    {
        r.Pascal();
        r.U8();
        r.U32();
        r.U8();
        r.U8();
        if (version >= 5)
        {
            r.U8();
        }
        r.U16();
        int n = r.U16();
        for (int i = 0; i < n; i++)
        {
            r.U32();
            r.U8();
        }
        r.U32();
        if (version >= 8)
        {
            r.U8();
        }
    }

    private static void SkipSmart(BigEndianReader r, int version)
    {
        r.Pascal();
        r.U8();
        r.U32();
        r.U8();
        r.U8();
        int pieceCount = r.U8();
        for (int p = 0; p < pieceCount; p++)
        {
            int n = r.U8();
            for (int i = 0; i < n; i++)
            {
                r.U32();
                r.U8();
            }
        }
        r.U8();
        r.U16();
        r.U32();
        if (version >= 12)
        {
            int nameCount = r.U8();
            for (int i = 0; i < nameCount; i++)
            {
                r.Pascal();
            }
        }
    }

    private static void SkipStamp(BigEndianReader r, bool builtin)
    {
        r.Pascal();
        r.U8();
        r.U32();
        r.U8();
        r.U8();
        int n = r.U8();
        for (int i = 0; i < n; i++)
        {
            if (r.U32() == 0)
            {
                continue;
            }
            r.F32();
            r.F32();
            r.F32();
            r.U8();
            r.U32();
        }
        r.U16();
        r.U8();
        r.U8();
        if (builtin)
        {
            r.F32();
            r.F32();
        }
    }

    /// <summary>M2ChipImageNestedParent.getPosition: sub-image indices expand in spiral order.</summary>
    private static void GetPosition(int i, int cols, int rows, int sx, int sy, out int x, out int y)
    {
        int rc = cols - sx;
        int br = rows - sy;
        if (i < rc * br)
        {
            x = sx + i % rc;
            y = sy + i / rc;
            return;
        }
        i -= rc * br;
        if (i < rc * sy)
        {
            x = sx + i % rc;
            y = sy - 1 - i / rc;
            return;
        }
        i -= rc * sy;
        if (i < sx * br)
        {
            x = sx - 1 - i % sx;
            y = sy + i / sx;
            return;
        }
        i -= sx * br;
        x = sx - 1 - i % sx;
        y = sy - 1 - i / sx;
    }

    /// <summary>
    /// M2ChipImageNestedParent.recalcConfig: computes the config value for each 28x28 cell of each sub-image (row-major, row 0 at the top).
    /// Matches section 6.3 of chip-extraction.md.
    /// </summary>
    private static void ComputeNestedConfig(NestedParent par, List<ChipRecord> children)
    {
        int cbx = Math.Min(par.ConfigBaseX, par.NsCols * par.IClms);
        int cby0 = Math.Min(par.ConfigBaseY, par.NsRows * par.IRows);
        bool up = par.ConfigUpper;
        foreach (ChipRecord ch in children)
        {
            int cols = ch.Columns;
            int rows = ch.Rows;
            var cfg = new byte[cols * rows];
            for (int j = 0; j < par.IClms; j++)
            {
                int ax = j + ch.GridX * par.IClms;
                int cc = ax >= cbx ? par.CcalcR : par.CcalcL;
                int baseRow = cby0;
                if (cc == 10)
                {
                    baseRow += (up ? 1 : -1) * Math.Abs(ax - cbx);
                    cc = 1;
                }
                for (int k = 0; k < par.IRows; k++)
                {
                    int ay = k + ch.GridY * par.IRows;
                    int v;
                    if (ay >= baseRow)
                    {
                        int c2 = up ? 0 : cc;
                        if (c2 == 0)
                        {
                            v = 4;
                        }
                        else if (c2 == 1)
                        {
                            v = 128;
                        }
                        else if (c2 == 7)
                        {
                            v = ay == baseRow ? 120 : 4;
                        }
                        else
                        {
                            int d = SlopeDivisor(c2);
                            int n6 = baseRow + Math.Abs(ax - cbx + (ax < cbx ? 1 : 0)) / d;
                            if (ay < n6)
                            {
                                v = 4;
                            }
                            else if (ay > n6)
                            {
                                v = c2 == 9 || c2 == 8 ? 4 : 128;
                            }
                            else
                            {
                                v = ax < cbx
                                    ? SlopeValue(c2, d - 1 - PyMod(cbx - 1 - ax, d), toLeft: true)
                                    : SlopeValue(c2, PyMod(ax - cbx, d), toLeft: false);
                            }
                        }
                    }
                    else
                    {
                        int c3 = up ? cc : 0;
                        if (c3 == 0)
                        {
                            v = 4;
                        }
                        else if (c3 == 1)
                        {
                            v = 128;
                        }
                        else if (c3 == 7)
                        {
                            v = ay == baseRow - 1 ? 120 : 4;
                        }
                        else
                        {
                            int d = SlopeDivisor(c3);
                            int n9 = baseRow - 1 - Math.Abs(ax - cbx + (ax < cbx ? 1 : 0)) / d;
                            if (ay > n9)
                            {
                                v = 4;
                            }
                            else if (ay < n9)
                            {
                                v = c3 == 9 || c3 == 8 ? 4 : 128;
                            }
                            else
                            {
                                v = ax < cbx
                                    ? SlopeValue(c3, d - 1 - PyMod(cbx - 1 - ax, d), toLeft: false)
                                    : SlopeValue(c3, PyMod(ax - cbx, d), toLeft: true);
                            }
                        }
                    }
                    if (j < cols && k < rows)
                    {
                        cfg[k * cols + j] = (byte)v;
                    }
                }
            }
            ch.Config = cfg;
        }
    }

    private static int SlopeDivisor(int c)
    {
        switch (c)
        {
            case 6:
            case 9:
                return 1;
            case 5:
            case 8:
                return 2;
            case 4:
                return 3;
            case 3:
                return 4;
            case 2:
                return 5;
            default:
                throw new InvalidDataException("unexpected nested config calc " + c);
        }
    }

    private static int SlopeValue(int c, int mod, bool toLeft)
    {
        switch (c)
        {
            case 6:
                return toLeft ? 95 : 78;
            case 9:
                return toLeft ? 94 : 81;
            case 5:
                return Pick(toLeft ? new[] { 96, 97 } : new[] { 64, 65 }, mod);
            case 8:
                return Pick(toLeft ? new[] { 92, 93 } : new[] { 80, 79 }, mod);
            case 4:
                return Pick(toLeft ? new[] { 98, 99, 100 } : new[] { 66, 67, 68 }, mod);
            case 3:
                return Pick(toLeft ? new[] { 101, 102, 103, 104 } : new[] { 69, 70, 71, 72 }, mod);
            case 2:
                return Pick(toLeft ? new[] { 105, 106, 107, 108, 109 } : new[] { 73, 74, 75, 76, 77 }, mod);
            default:
                return 4;
        }
    }

    private static int Pick(int[] values, int mod) => values[Math.Min(mod, values.Length - 1)];

    private static int PyMod(int a, int m) => ((a % m) + m) % m;

    private static int FloorDiv(int a, int b)
    {
        int q = a / b;
        if (a % b != 0 && (a < 0) != (b < 0))
        {
            q--;
        }
        return q;
    }

    private static int CeilDiv(int a, int b) => -FloorDiv(-a, b);

    private readonly record struct DirEntry(string Name, uint Pos, uint Len);

    private sealed class ParseContext
    {
        private readonly List<string> _families;
        private readonly List<uint> _metaFlags;

        public ParseContext(int version, uint capacity, List<string> families, List<uint> metaFlags)
        {
            Version = version;
            Capacity = capacity;
            _families = families;
            _metaFlags = metaFlags;
        }

        public int Version { get; }

        public uint Capacity { get; }

        public string FamilyAt(int index) => index < _families.Count ? _families[index] : "";

        public uint MetaFlagsAt(int index) => index < _metaFlags.Count ? _metaFlags[index] : 0u;
    }
}

/// <summary>A record in the chip table (a concrete chip, or one sub-image expanded from a nested parent).</summary>
internal sealed class ChipRecord
{
    /// <summary>Name used to look up the layer; the parent's name for nested sub-images.</summary>
    public string LayerName { get; init; } = "";

    public bool IsNested { get; init; }

    /// <summary>Folder, with a trailing '/'.</summary>
    public string Dir { get; init; } = "";

    /// <summary>File name without .png; for nested sub-images (other than the first) &lt;parent name&gt;.&lt;index&gt;.</summary>
    public string Name { get; init; } = "";

    public uint Id { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public int ShiftX { get; init; }

    public int ShiftY { get; init; }

    public int Columns { get; init; }

    public int Rows { get; init; }

    public byte[] Config { get; set; } = Array.Empty<byte>();

    public string Family { get; init; } = "";

    public uint BasicFlags { get; init; }

    public uint MetaFlags { get; init; }

    public NestedParent? Parent { get; init; }

    public int CropX { get; init; }

    public int CropY { get; init; }

    public bool IsParentImage { get; init; }

    public int GridX { get; init; }

    public int GridY { get; init; }

    public string RelativePath => Dir + Name + ".png";
}

/// <summary>Parameters of a nested parent; sub-image configs are derived from them.</summary>
internal sealed class NestedParent
{
    public uint Id { get; init; }

    public int IClms { get; init; }

    public int IRows { get; init; }

    public int NsCols { get; init; }

    public int NsRows { get; init; }

    public int ConfigBaseX { get; init; }

    public int ConfigBaseY { get; init; }

    public int CcalcL { get; init; }

    public bool ConfigUpper { get; init; }

    public int CcalcR { get; init; }
}
