namespace Tfx;

public static class AssociatedFileIconPolicy
{
    /// <summary>
    /// Returns an extension eligible for a Windows association icon.
    /// The established glyph categories retain their monochrome icons.
    /// </summary>
    public static string? GetExtension(string name)
    {
        // Search and archive rows may carry a relative path with either separator.
        var start = name.AsSpan().LastIndexOfAny('/', '\\') + 1;
        var extension = Path.GetExtension(name.AsSpan(start));
        if (extension.IsEmpty || extension.Length > 255 || extension[^1] == ' ')
        {
            return null;
        }

        // Only pass valid extension hints to the Windows Shell.
        foreach (var character in extension)
        {
            if (char.IsControl(character) || character is '<' or '>' or ':' or '"' or '|' or '?' or '*')
            {
                return null;
            }
        }

        var key = extension.ToString().ToLowerInvariant();
        return key switch
        {
            ".txt" or ".markdown" or ".log" or ".rtf" or ".csv" or ".tsv"
                or ".ini" or ".cfg" or ".conf" or ".toml" or ".yaml" or ".yml"
                or ".json" or ".xml" => null,
            ".cs" or ".js" or ".mjs" or ".ts" or ".jsx" or ".tsx" or ".py" or ".java"
                or ".c" or ".cc" or ".cpp" or ".h" or ".hpp" or ".go" or ".rs" or ".rb"
                or ".php" or ".lua" or ".sh" or ".ps1" or ".psm1" or ".bat" or ".cmd"
                or ".html" or ".htm" or ".css" or ".scss" or ".sql" or ".vb" => null,
            ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg"
                or ".ico" or ".tif" or ".tiff" or ".heic" or ".heif" => null,
            ".mp3" or ".wav" or ".flac" or ".aac" or ".ogg" or ".oga" or ".m4a"
                or ".wma" or ".mid" or ".midi" => null,
            ".mp4" or ".mkv" or ".mov" or ".avi" or ".wmv" or ".webm" or ".flv"
                or ".m4v" or ".mpg" or ".mpeg" => null,
            ".zip" or ".7z" or ".rar" or ".gz" or ".tar" or ".tgz" or ".bz2" or ".xz" => null,
            _ => key
        };
    }
}
