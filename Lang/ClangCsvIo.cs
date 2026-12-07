using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace CradleToolkit.Lang
{
    /// <summary>
    /// CSV import and export for the .clang table. The repo has no CSV dependency and row counts are small, so a hand-written
    /// minimal RFC4180 reader/writer is enough; no third-party package for this.
    /// </summary>
    internal static class ClangCsvIo
    {
        const string ColKey = "Key";
        const string ColComment = "Comment";
        const string ColNeutral = "Neutral";

        /// <summary>
        /// The <c>Type</c> column (Short/Long) exported by older versions no longer maps to anything and must be recognized and skipped on import;
        /// otherwise it would be taken as a language code named "Type" and add a spurious column.
        /// </summary>
        const string ColLegacyType = "Type";

        /// <summary>Exports all languages (enabled or not) so import and export round-trip losslessly; the enabled state is an editor concept and does not go into the CSV.</summary>
        public static void Export(ClangEditorViewModel vm, string path)
        {
            List<string> languageCodes = vm.Languages.Select(l => l.Code).Where(c => !string.IsNullOrEmpty(c)).ToList();

            var sb = new StringBuilder();

            var header = new List<string> { ColKey, ColComment, ColNeutral };
            header.AddRange(languageCodes);
            WriteRow(sb, header);

            foreach (ClangRowViewModel row in vm.Rows)
            {
                var fields = new List<string> { row.Key, row.Comment ?? "", row.NeutralValue ?? "" };
                fields.AddRange(languageCodes.Select(code => row[code]));
                WriteRow(sb, fields);
            }

            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }

        /// <summary>
        /// Upserts by Key: existing Keys get their Comment/Neutral/language values updated, missing ones are created.
        /// Language codes in the header that the document does not have are added as new languages (enabled by default).
        /// </summary>
        public static (int Added, int Updated, int NewLanguages) Import(ClangEditorViewModel vm, string path)
        {
            string text = File.ReadAllText(path);

            // Bytes that are invalid in UTF-8 decode to U+FFFD. An ANSI (GBK) file saved by Excel turns entirely into this character,
            // so the imported translations would all be garbage and overwrite existing ones; report an error before changing the editor.
            if (text.IndexOf('�') >= 0)
            {
                throw new InvalidDataException("The CSV is not valid UTF-8 (it may be ANSI, e.g. saved by Excel). Save it again as \"CSV UTF-8\" and import again.");
            }

            List<List<string>> rows = ParseCsv(text);
            if (rows.Count == 0)
            {
                return (0, 0, 0);
            }

            List<string> header = rows[0];
            int idxKey = header.IndexOf(ColKey);
            int idxComment = header.IndexOf(ColComment);
            int idxNeutral = header.IndexOf(ColNeutral);
            int idxLegacyType = header.IndexOf(ColLegacyType);
            if (idxKey < 0)
            {
                throw new InvalidDataException("The CSV has no \"Key\" column; cannot import.");
            }

            var langColumns = new List<(int Index, string Code)>();
            for (int i = 0; i < header.Count; i++)
            {
                if (i == idxKey || i == idxComment || i == idxNeutral || i == idxLegacyType)
                {
                    continue;
                }

                string code = header[i]?.Trim();
                if (!string.IsNullOrEmpty(code))
                {
                    langColumns.Add((i, code));
                }
            }

            vm.BeginBatch();
            int added = 0, updated = 0, newLanguages = 0;
            try
            {
                foreach ((int _, string code) in langColumns)
                {
                    if (vm.AddLanguage(code, code))
                    {
                        newLanguages++;
                    }
                }

                for (int r = 1; r < rows.Count; r++)
                {
                    List<string> cols = rows[r];
                    string key = idxKey < cols.Count ? cols[idxKey]?.Trim() : null;
                    if (string.IsNullOrEmpty(key))
                    {
                        continue;
                    }

                    ClangRowViewModel row = vm.Rows.FirstOrDefault(x => x.Key == key);
                    bool isNew = row == null;
                    if (isNew)
                    {
                        row = new ClangRowViewModel { Key = key };
                        vm.Rows.Add(row);
                    }

                    if (idxComment >= 0 && idxComment < cols.Count)
                    {
                        row.Comment = cols[idxComment];
                    }
                    if (idxNeutral >= 0 && idxNeutral < cols.Count)
                    {
                        row.NeutralValue = cols[idxNeutral];
                    }

                    foreach ((int colIndex, string code) in langColumns)
                    {
                        if (colIndex < cols.Count)
                        {
                            row[code] = cols[colIndex];
                        }
                    }

                    if (isNew) added++; else updated++;
                }
            }
            finally
            {
                vm.EndBatch();
            }

            if (added > 0 || updated > 0 || newLanguages > 0)
            {
                vm.IsDirty = true;
            }

            return (added, updated, newLanguages);
        }

        static void WriteRow(StringBuilder sb, List<string> fields)
        {
            sb.Append(string.Join(",", fields.Select(EscapeField))).Append("\r\n");
        }

        static string EscapeField(string field)
        {
            field ??= "";
            bool needsQuote = field.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0;
            return needsQuote ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;
        }

        /// <summary>Minimal RFC4180 parsing: quoted fields, commas/line breaks inside fields, "" as an escaped quote.</summary>
        static List<List<string>> ParseCsv(string text)
        {
            var rows = new List<List<string>>();
            var current = new List<string>();
            var field = new StringBuilder();
            bool inQuotes = false;
            int i = 0, n = text.Length;

            while (i < n)
            {
                char c = text[i];

                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < n && text[i + 1] == '"')
                        {
                            field.Append('"');
                            i += 2;
                            continue;
                        }

                        inQuotes = false;
                        i++;
                        continue;
                    }

                    field.Append(c);
                    i++;
                    continue;
                }

                switch (c)
                {
                    case '"':
                        inQuotes = true;
                        i++;
                        break;
                    case ',':
                        current.Add(field.ToString());
                        field.Clear();
                        i++;
                        break;
                    case '\r':
                        i++; // Lines always break on \n; the \r of \r\n is skipped
                        break;
                    case '\n':
                        current.Add(field.ToString());
                        field.Clear();
                        rows.Add(current);
                        current = new List<string>();
                        i++;
                        break;
                    default:
                        field.Append(c);
                        i++;
                        break;
                }
            }

            // When the file has no trailing line break, the last line is not finished by the '\n' branch; finish it here.
            if (field.Length > 0 || current.Count > 0)
            {
                current.Add(field.ToString());
                rows.Add(current);
            }

            // Drop blank lines (often an extra line break at the end of the file).
            return rows.Where(r => r.Count > 1 || !string.IsNullOrEmpty(r.FirstOrDefault())).ToList();
        }
    }
}
