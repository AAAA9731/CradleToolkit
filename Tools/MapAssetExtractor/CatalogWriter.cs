using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CradleToolkit.Tools.MapAssetExtractor;

/// <summary>Writes catalog.json: UTF-8 without BOM, single line, fields per section A of phase1-contract.md.</summary>
internal static class CatalogWriter
{
    public static void Write(string path, ChipTable table, IReadOnlyList<ChipOutput> chips)
    {
        using (var writer = new StreamWriter(path, false, new UTF8Encoding(false)))
        {
            writer.Write("{\"format\":1,\"chipTableVersion\":");
            writer.Write(table.Version.ToString(CultureInfo.InvariantCulture));
            writer.Write(",\"chipTableSha1\":\"");
            writer.Write(table.Sha1Hex);
            writer.Write("\",\"chips\":[");
            for (int i = 0; i < chips.Count; i++)
            {
                if (i > 0)
                {
                    writer.Write(',');
                }
                WriteChip(writer, chips[i]);
            }
            writer.Write("]}\n");
        }
    }

    private static void WriteChip(TextWriter w, ChipOutput chip)
    {
        ChipRecord r = chip.Record;
        w.Write("{\"id\":");
        w.Write(r.Id.ToString(CultureInfo.InvariantCulture));
        w.Write(",\"path\":");
        WriteString(w, r.RelativePath);
        w.Write(",\"png\":");
        WriteString(w, "chips/" + r.RelativePath);
        w.Write(",\"package\":");
        WriteString(w, chip.Package);
        w.Write(",\"width\":");
        w.Write(r.Width.ToString(CultureInfo.InvariantCulture));
        w.Write(",\"height\":");
        w.Write(r.Height.ToString(CultureInfo.InvariantCulture));
        w.Write(",\"shiftX\":");
        w.Write(r.ShiftX.ToString(CultureInfo.InvariantCulture));
        w.Write(",\"shiftY\":");
        w.Write(r.ShiftY.ToString(CultureInfo.InvariantCulture));
        w.Write(",\"columns\":");
        w.Write(r.Columns.ToString(CultureInfo.InvariantCulture));
        w.Write(",\"rows\":");
        w.Write(r.Rows.ToString(CultureInfo.InvariantCulture));
        w.Write(",\"config\":[");
        for (int i = 0; i < r.Config.Length; i++)
        {
            if (i > 0)
            {
                w.Write(',');
            }
            w.Write(r.Config[i].ToString(CultureInfo.InvariantCulture));
        }
        w.Write("],\"meshType\":");
        w.Write(((r.BasicFlags >> 8) & 3).ToString(CultureInfo.InvariantCulture));
        w.Write(",\"basicFlags\":");
        w.Write(r.BasicFlags.ToString(CultureInfo.InvariantCulture));
        w.Write(",\"family\":");
        WriteString(w, r.Family);
        w.Write(",\"metaFlags\":");
        w.Write(r.MetaFlags.ToString(CultureInfo.InvariantCulture));
        w.Write(",\"nestedParent\":");
        if (r.Parent == null)
        {
            w.Write("null");
        }
        else
        {
            w.Write(r.Parent.Id.ToString(CultureInfo.InvariantCulture));
        }
        w.Write(",\"extras\":[");
        for (int i = 0; i < chip.Extras.Count; i++)
        {
            if (i > 0)
            {
                w.Write(',');
            }
            WriteExtra(w, chip.Extras[i]);
        }
        w.Write("]}");
    }

    private static void WriteExtra(TextWriter w, ChipExtra extra)
    {
        w.Write("{\"kind\":");
        WriteString(w, extra.Kind);
        w.Write(",\"png\":");
        WriteString(w, extra.Png);
        w.Write(",\"width\":");
        w.Write(extra.Width.ToString(CultureInfo.InvariantCulture));
        w.Write(",\"height\":");
        w.Write(extra.Height.ToString(CultureInfo.InvariantCulture));
        w.Write(",\"dx\":");
        w.Write(FormatDouble(extra.Dx));
        w.Write(",\"dy\":");
        w.Write(FormatDouble(extra.Dy));
        w.Write('}');
    }

    /// <summary>Always writes a decimal point (0 becomes 0.0).</summary>
    private static string FormatDouble(double value)
    {
        string s = value.ToString("R", CultureInfo.InvariantCulture);
        if (s.IndexOf('.') < 0 && s.IndexOf('E') < 0)
        {
            s += ".0";
        }
        return s;
    }

    private static void WriteString(TextWriter w, string value)
    {
        w.Write('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"':
                    w.Write("\\\"");
                    break;
                case '\\':
                    w.Write("\\\\");
                    break;
                case '\n':
                    w.Write("\\n");
                    break;
                case '\r':
                    w.Write("\\r");
                    break;
                case '\t':
                    w.Write("\\t");
                    break;
                default:
                    if (c < 0x20)
                    {
                        w.Write("\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        w.Write(c);
                    }
                    break;
            }
        }
        w.Write('"');
    }
}
