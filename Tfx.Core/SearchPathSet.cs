namespace Tfx;

/// <summary>Indexes paths affected by a move or deletion for search result pruning.</summary>
public sealed class SearchPathSet
{
    private readonly HashSet<string> _exact = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _ancestors = new(StringComparer.OrdinalIgnoreCase);

    public SearchPathSet(IEnumerable<string> roots)
    {
        foreach (var root in roots)
        {
            _exact.Add(Normalize(root));
            _ancestors.Add(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        }
    }

    public bool ContainsOrIsAncestorOf(string path)
    {
        if (_exact.Contains(Normalize(path))) return true;

        // Preserve the original literal prefix check for descendants. Probe
        // only at separator boundaries so "src" never matches "src-old".
        var lookup = _ancestors.GetAlternateLookup<ReadOnlySpan<char>>();
        var remaining = path.AsSpan();
        int slash;
        while ((slash = remaining.LastIndexOf(Path.DirectorySeparatorChar)) >= 0)
        {
            remaining = remaining[..slash];
            if (lookup.Contains(remaining)) return true;
        }
        return false;
    }

    private static string Normalize(string path)
    {
        try
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return path;
        }
    }
}
