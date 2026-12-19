namespace Tfx;

/// <summary>
/// Aggregate worktree status badge for a single file as displayed in tfx.
/// Combines the two characters from <c>git status --porcelain=v2</c> XY into
/// one user-visible code: prefers the worktree column over the index column.
/// </summary>
public enum GitFileStatus
{
    Unmodified,
    Modified,    // M
    Added,       // A (staged new file)
    Deleted,     // D
    Renamed,     // R
    Copied,      // C
    Untracked,   // ?
    Ignored,     // !
    Conflicted,  // U
}

public sealed record GitWorkingCopyStatus(
    string Root,
    string? Branch,
    IReadOnlyDictionary<string, GitFileStatus> Files)
{
    private Dictionary<string, string>? _directoryBadges;

    /// <summary>
    /// Badge per directory rel path (every ancestor of a changed file, no
    /// trailing slash): "M" when the directory contains any tracked change,
    /// "?" when it only contains untracked entries. Built lazily once per
    /// status snapshot (O(changed files × depth)) so per-row lookups are O(1)
    /// — scanning all of <see cref="Files"/> for each directory row was
    /// O(rows × changed files) and noticeably janky on large repositories.
    /// </summary>
    public IReadOnlyDictionary<string, string> DirectoryBadges => _directoryBadges ??= BuildDirectoryBadges();

    private Dictionary<string, string> BuildDirectoryBadges()
    {
        var comparer = Files is Dictionary<string, GitFileStatus> files ? files.Comparer :
            WslGitPath.IsWslPath(Root) ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var badges = new Dictionary<string, string>(comparer);
        var lookup = badges.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (var pair in Files)
        {
            if (pair.Value == GitFileStatus.Ignored)
            {
                continue;
            }
            var badge = pair.Value == GitFileStatus.Untracked ? "?" : "M";
            var slash = pair.Key.LastIndexOf('/');
            while (slash > 0)
            {
                var dir = pair.Key.AsSpan(0, slash);
                if (lookup.TryGetValue(dir, out var existing) && (existing == "M" || existing == badge))
                {
                    // This ancestor chain is already stamped at least this
                    // strongly ("M" wins over "?") — the walk that set it also
                    // covered everything above it.
                    break;
                }
                lookup[dir] = badge;
                slash = pair.Key.LastIndexOf('/', slash - 1);
            }
        }
        return badges;
    }
}

/// <summary>
/// Line-oriented parser for <c>git status --porcelain=v2 --untracked-files=normal</c>.
/// </summary>
public static class GitStatusParser
{
    /// <summary>Parse porcelain v2 with -z. Paths are literal Linux paths.</summary>
    public static GitWorkingCopyStatus? ParseNul(string root, string output)
    {
        var files = new Dictionary<string, GitFileStatus>(StringComparer.Ordinal);
        string? branch = null;
        string? oid = null;
        if (output.Length == 0)
            return new GitWorkingCopyStatus(root, null, files);
        if (!output.EndsWith('\0'))
            return null;

        // Directory badges materialize path prefixes. Bound their worst-case
        // allocation even when an untrusted Git index contains very deep paths.
        const int maxPrefixChars = 32 * 1024 * 1024;
        long prefixChars = 0;
        var remaining = output.AsSpan();
        while (!remaining.IsEmpty)
        {
            var end = remaining.IndexOf('\0');
            var line = remaining[..end];
            remaining = remaining[(end + 1)..];
            if (line.IsEmpty)
                return null;

            if (line.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                branch = line["# branch.head ".Length..].ToString();
                if (branch.Length is 0 or > 4096 || branch.Any(c => char.IsControl(c) ||
                    char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format))
                    return null;
                continue;
            }
            if (line.StartsWith("# branch.oid ", StringComparison.Ordinal))
            {
                oid = line["# branch.oid ".Length..].ToString();
                continue;
            }
            if (line.StartsWith("# ", StringComparison.Ordinal))
                continue;
            if (line.Length < 3 || line[1] != ' ')
                return null;

            string? path;
            GitFileStatus status;
            switch (line[0])
            {
                case '?':
                case '!':
                    path = TakePath(line, after: 2);
                    status = line[0] == '?' ? GitFileStatus.Untracked : GitFileStatus.Ignored;
                    break;
                case 'u':
                    path = TakePathFromOrdinaryFormat(line, fieldCountBeforePath: 10);
                    status = GitFileStatus.Conflicted;
                    break;
                case '1':
                case '2':
                    if (line.Length < 5 || line[4] != ' ' || ExtractXy(line) is not { } xy)
                        return null;
                    path = TakePathFromOrdinaryFormat(line, fieldCountBeforePath: line[0] == '1' ? 8 : 9);
                    status = AggregateXy(xy.X, xy.Y);
                    if (line[0] == '2')
                    {
                        // In -z format the original name is a separate NUL record.
                        var originalEnd = remaining.IndexOf('\0');
                        if (originalEnd <= 0)
                            return null;
                        remaining = remaining[(originalEnd + 1)..];
                    }
                    break;
                default:
                    return null;
            }
            if (path is null || path.Length > 4096 || files.Count >= 200_000)
                return null;
            for (var slash = path.IndexOf('/'); slash >= 0; slash = path.IndexOf('/', slash + 1))
                prefixChars += slash;
            if (prefixChars > maxPrefixChars)
                return null;
            files[path] = status;
        }

        if (branch == "(detached)")
            branch = oid is not null && (oid.Length is 40 or 64) && oid.All(char.IsAsciiHexDigit)
                ? "HEAD (" + oid[..7] + ")" : null;

        return new GitWorkingCopyStatus(root, branch, files);
    }

    public static GitWorkingCopyStatus Parse(string root, string output)
    {
        var files = new Dictionary<string, GitFileStatus>(StringComparer.OrdinalIgnoreCase);
        string? branch = null;

        if (string.IsNullOrEmpty(output))
        {
            return new GitWorkingCopyStatus(root, null, files);
        }

        var input = output.AsSpan();
        foreach (var range in input.Split('\n'))
        {
            var line = input[range].TrimEnd('\r');
            if (line.Length == 0) continue;

            // Branch header lines: "# branch.head main"
            if (line.StartsWith("# branch.head ", StringComparison.Ordinal))
            {
                var name = line["# branch.head ".Length..].Trim();
                if (!name.IsEmpty && !name.Equals("(detached)", StringComparison.OrdinalIgnoreCase))
                {
                    branch = name.ToString();
                }
                continue;
            }

            if (line[0] == '#') continue;

            // Ordinary changed:    "1 XY sub mH mI mW hH hI path"
            // Renamed / copied:    "2 XY sub mH mI mW hH hI Xnnn path\torig"
            // Unmerged:            "u XY sub m1 m2 m3 mW h1 h2 h3 path"
            // Untracked:           "? path"
            // Ignored:             "! path"
            var type = line[0];
            switch (type)
            {
                case '?':
                {
                    var p = TakePath(line, after: 2);
                    if (p is not null) files[p] = GitFileStatus.Untracked;
                    break;
                }
                case '!':
                {
                    var p = TakePath(line, after: 2);
                    if (p is not null) files[p] = GitFileStatus.Ignored;
                    break;
                }
                case 'u':
                {
                    var p = TakePathFromOrdinaryFormat(line, fieldCountBeforePath: 10);
                    if (p is not null) files[p] = GitFileStatus.Conflicted;
                    break;
                }
                case '1':
                {
                    var xy = ExtractXy(line);
                    var path = TakePathFromOrdinaryFormat(line, fieldCountBeforePath: 8);
                    if (path is not null && xy is { } pair)
                    {
                        files[path] = AggregateXy(pair.X, pair.Y);
                    }
                    break;
                }
                case '2':
                {
                    var xy = ExtractXy(line);
                    // Type 2 has one extra field (Xnnn = R100 etc.) before path,
                    // and the path is "<path>\t<orig>" separated by a TAB.
                    var pathField = TakePathFromOrdinaryFormat(line, fieldCountBeforePath: 9);
                    if (pathField is null || xy is null) break;
                    var tab = pathField.IndexOf('\t');
                    var newPath = tab < 0 ? pathField : pathField[..tab];
                    if (!string.IsNullOrEmpty(newPath))
                    {
                        files[newPath] = AggregateXy(xy.Value.X, xy.Value.Y);
                    }
                    break;
                }
            }
        }

        return new GitWorkingCopyStatus(root, branch, files);
    }

    private static (char X, char Y)? ExtractXy(ReadOnlySpan<char> line)
    {
        // "1 XY sub ..." or "u XY sub ..." — characters at positions 2 and 3.
        if (line.Length < 4) return null;
        return (line[2], line[3]);
    }

    private static string? TakePath(ReadOnlySpan<char> line, int after)
    {
        if (line.Length <= after) return null;
        return line[after..].ToString();
    }

    private static string? TakePathFromOrdinaryFormat(ReadOnlySpan<char> line, int fieldCountBeforePath)
    {
        // Skip `fieldCountBeforePath` space-separated tokens, then return the
        // remainder (which is the path; may contain spaces).
        var pos = 0;
        for (var i = 0; i < fieldCountBeforePath; i++)
        {
            var sp = line[pos..].IndexOf(' ');
            if (sp < 0) return null;
            pos += sp + 1;
        }
        if (pos >= line.Length) return null;
        return line[pos..].ToString();
    }

    private static GitFileStatus AggregateXy(char x, char y)
    {
        // Prefer worktree status; fall back to index status.
        var pick = y != '.' && y != ' ' ? y : x;
        return pick switch
        {
            'M' => GitFileStatus.Modified,
            'A' => GitFileStatus.Added,
            'D' => GitFileStatus.Deleted,
            'R' => GitFileStatus.Renamed,
            'C' => GitFileStatus.Copied,
            'U' => GitFileStatus.Conflicted,
            _ => GitFileStatus.Unmodified,
        };
    }

    public static string Badge(GitFileStatus status) => status switch
    {
        GitFileStatus.Modified => "M",
        GitFileStatus.Added => "A",
        GitFileStatus.Deleted => "D",
        GitFileStatus.Renamed => "R",
        GitFileStatus.Copied => "C",
        GitFileStatus.Untracked => "?",
        GitFileStatus.Ignored => "!",
        GitFileStatus.Conflicted => "U",
        _ => "",
    };
}
