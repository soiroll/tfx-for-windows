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
        var result = ParsePreview(text, delimiter, int.MaxValue, int.MaxValue);
        if (result.Header.Length > 0) result.Rows.Insert(0, result.Header);
        return result.Rows;
    }

    public static (string[] Header, List<string[]> Rows, int TotalRows, int TotalColumns) ParsePreview(
        string text, char delimiter, int maxRows, int maxColumns, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxRows);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxColumns);
        token.ThrowIfCancellationRequested();
        using var _ = PerformanceTrace.Begin($"CsvParser.Parse(len={text.Length})");
        if (delimiter is not ('\r' or '\n') && !text.Contains('"'))
        {
            return ParsePlain(text, delimiter, maxRows, maxColumns, token);
        }

        var rows = new List<string[]>();
        var header = new List<string>();
        var totalColumns = 0;
        var totalRows = 0;
        var readingHeader = true;
        string[]? row = null;
        var column = 0;
        System.Text.StringBuilder? field = null;
        var start = 0;
        var inQuotes = false;
        var hasContent = false;
        for (var i = 0; i < text.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            var c = text[i];
            if (c == '"')
            {
                var escaped = inQuotes && i + 1 < text.Length && text[i + 1] == '"';
                hasContent |= i > start || escaped;
                if (KeepCell())
                {
                    field ??= new System.Text.StringBuilder();
                    field.Append(text, start, i - start);
                    if (escaped) field.Append('"');
                }
                if (escaped) i++;
                else inQuotes = !inQuotes;
                start = i + 1;
                continue;
            }

            if (inQuotes || (c != delimiter && c != '\r' && c != '\n')) continue;
            AddField(i);
            if (c != delimiter)
            {
                FinishRow();
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
            }
            start = i + 1;
        }

        if (start < text.Length || hasContent || column > 0 || inQuotes)
        {
            AddField(text.Length);
            FinishRow();
        }
        return (header.ToArray(), rows, totalRows, totalColumns);

        // Beyond the display limits only track record boundaries, including
        // embedded newlines and escaped quotes, for the exact status message.
        bool KeepCell() => readingHeader ? column < maxColumns : totalRows < maxRows && column < header.Count;

        void AddField(int end)
        {
            if (KeepCell())
            {
                var value = field is { Length: > 0 }
                    ? field.Append(text, start, end - start).ToString()
                    : text[start..end];
                if (readingHeader) header.Add(value);
                else (row ??= new string[header.Count])[column] = value;
            }
            column++;
            field?.Clear();
            hasContent = false;
        }

        void FinishRow()
        {
            if (readingHeader)
            {
                totalColumns = column;
                readingHeader = false;
            }
            else
            {
                if (row is not null)
                {
                    if (column < row.Length) row.AsSpan(column).Fill("");
                    rows.Add(row);
                    row = null;
                }
                totalRows++;
            }
            column = 0;
        }
    }

    private static (string[], List<string[]>, int, int) ParsePlain(ReadOnlySpan<char> text, char delimiter,
        int maxRows, int maxColumns, CancellationToken token)
    {
        var rows = new List<string[]>();
        var header = Array.Empty<string>();
        var totalColumns = 0;
        var totalRows = 0;
        while (!text.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            var end = text.IndexOfAny('\r', '\n');
            var line = end < 0 ? text : text[..end];
            if (totalColumns == 0)
            {
                totalColumns = line.Count(delimiter) + 1;
                header = SplitRow(line, delimiter, Math.Min(maxColumns, totalColumns));
            }
            else
            {
                if (totalRows < maxRows) rows.Add(SplitRow(line, delimiter, header.Length));
                totalRows++;
            }
            if (end < 0) break;
            text = text[(end + (text[end..].StartsWith("\r\n") ? 2 : 1))..];
        }
        return (header, rows, totalRows, totalColumns);
    }

    private static string[] SplitRow(ReadOnlySpan<char> line, char delimiter, int width)
    {
        var row = new string[width];
        var column = 0;
        foreach (var range in line.Split(delimiter))
        {
            row[column++] = line[range].ToString();
            if (column == width) break;
        }
        row.AsSpan(column).Fill("");
        return row;
    }

    public static char DetectDelimiter(string extension) =>
        string.Equals(extension, ".tsv", StringComparison.OrdinalIgnoreCase) ? '\t' : ',';
}
