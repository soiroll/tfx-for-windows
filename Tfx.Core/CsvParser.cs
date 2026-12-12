namespace Tfx;

/// <summary>
/// RFC 4180-flavoured CSV / TSV parser.
///
/// Recognises double-quoted fields (including embedded delimiters, escaped <c>""</c>
/// quotes, and line breaks inside quotes). Recognises <c>\r\n</c>, <c>\n</c>, and a
/// lone <c>\r</c> as record terminators. The number of columns is taken from the
/// first record; later records are padded with empty cells or truncated to match,
/// so consumers can render an aligned table without checking each row's length.
/// </summary>
public static class CsvParser
{
    public static IReadOnlyList<IReadOnlyList<string>> Parse(string text, char delimiter = ',')
    {
        using var _ = PerformanceTrace.Begin($"CsvParser.Parse(len={text.Length})");
        var rows = new List<List<string>>();
        if (string.IsNullOrEmpty(text))
        {
            return rows;
        }

        var row = new List<string>();
        System.Text.StringBuilder? field = null;
        var start = 0;
        var inQuotes = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                field ??= new System.Text.StringBuilder();
                field.Append(text, start, i - start);
                if (inQuotes && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
                start = i + 1;
                continue;
            }

            if (inQuotes || (c != delimiter && c != '\r' && c != '\n')) continue;
            AddField(i);
            if (c != delimiter)
            {
                FinishRow();
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row = new List<string>(rows[0].Count);
            }
            start = i + 1;
        }

        if (start < text.Length || field is { Length: > 0 } || row.Count > 0 || inQuotes)
        {
            AddField(text.Length);
            FinishRow();
        }
        return rows;

        void AddField(int end)
        {
            // Plain cells need only the final substring. Ignore cells past the header width.
            if (rows.Count == 0 || row.Count < rows[0].Count)
            {
                row.Add(field is { Length: > 0 }
                    ? field.Append(text, start, end - start).ToString()
                    : text[start..end]);
            }
            field?.Clear();
        }

        void FinishRow()
        {
            if (rows.Count > 0)
            {
                while (row.Count < rows[0].Count) row.Add("");
            }
            rows.Add(row);
        }
    }

    public static char DetectDelimiter(string extension) =>
        string.Equals(extension, ".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : ',';
}
