using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;

namespace Tfx;

/// <summary>
/// All parsed command settings that affect its behavior or how it can be invoked.
/// Line numbers are deliberately excluded; comments and formatting don't change a command.
/// </summary>
internal sealed record CommandApprovalDefinition(
    string Name, string Run, string? Shell, string Target, string Selection,
    IReadOnlyList<string> Extensions, bool RequireGit, bool Terminal, string? Shortcut);

/// <summary>
/// Captures the exact command template (after environment expansion) and executable
/// choice that the runner will use. Selection tokens are substituted at execution time.
/// </summary>
internal sealed record CommandApprovalSnapshot(
    string Key, string Fingerprint, string Name, string Run, string ExpandedRun,
    string Executable, string ScriptsDirectory, bool Terminal, bool IsMultiline)
{
    public static CommandApprovalSnapshot Capture(string configPath, int occurrence,
        CommandApprovalDefinition definition, string scriptsDirectory, string defaultShell)
    {
        var expandedRun = Environment.ExpandEnvironmentVariables(definition.Run);
        var multiline = expandedRun.Contains('\n');
        var shell = multiline ? definition.Shell ?? defaultShell : null;
        var executable = SplitCommandLine(shell ?? expandedRun).Executable;
        if (multiline && executable.Length == 0)
            executable = "powershell.exe";
        if (!multiline)
            executable = executable.Replace("{scripts}", scriptsDirectory, StringComparison.Ordinal);

        var key = ComputeKey(configPath, definition.Name, occurrence);
        var fingerprint = Hash(new
        {
            Version = 1,
            Key = key,
            Definition = definition,
            ExpandedRun = expandedRun,
            Shell = shell,
            Executable = executable,
            ScriptsDirectory = scriptsDirectory
        });
        return new(key, fingerprint, definition.Name, definition.Run, expandedRun,
            executable, scriptsDirectory, definition.Terminal, multiline);
    }

    private static string Hash<T>(T value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    internal static string ComputeKey(string configPath, string name, int occurrence) =>
        Hash(new { configPath, Name = name, occurrence });

    internal static (string Executable, string Arguments) SplitCommandLine(string commandLine)
    {
        var s = commandLine.TrimStart();
        if (s.Length == 0)
            return ("", "");

        if (s[0] == '"')
        {
            var end = s.IndexOf('"', 1);
            if (end > 0)
                return (s[1..end], s[(end + 1)..].TrimStart());
            return (s.Trim('"'), "");
        }

        var space = s.IndexOfAny([' ', '\t']);
        return space < 0 ? (s, "") : (s[..space], s[(space + 1)..].TrimStart());
    }
}

/// <summary>Manages session and persistent approvals on the UI thread.</summary>
[SupportedOSPlatform("windows")]
internal sealed class CommandApprovals
{
    private readonly ApprovalFingerprintStore _store;
    private readonly Dictionary<string, string> _session = new(StringComparer.Ordinal);
    private readonly HashSet<string> _blocked = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _generations = new(StringComparer.Ordinal);
    private bool _allBlocked;
    private long _sequence;
    private long _allGeneration;

    public long Generation(string key) => Math.Max(_generations.GetValueOrDefault(key), _allGeneration);

    private void Advance(string key) => _generations[key] = ++_sequence;

    private void Block(string key)
    {
        _session.Remove(key);
        _blocked.Add(key);
        Advance(key);
    }

    public CommandApprovals(string local)
    {
        _store = new ApprovalFingerprintStore(local, "CommandTrust");
    }

    /// <summary>False means storage could not be safely checked or stale approval removed.</summary>
    public bool TryCheck(CommandApprovalSnapshot snapshot, out bool approved)
    {
        approved = false;
        if (_allBlocked)
            return false;
        if (!_store.TryRead(snapshot.Key, out var remembered))
        {
            Block(snapshot.Key);
            return false;
        }
        if (_session.TryGetValue(snapshot.Key, out var session) && session != snapshot.Fingerprint)
        {
            _session.Remove(snapshot.Key);
            Advance(snapshot.Key);
        }
        if (remembered is not null && remembered != snapshot.Fingerprint)
        {
            if (!Revoke(snapshot.Key))
                return false;
            remembered = null;
        }
        approved = !_blocked.Contains(snapshot.Key) &&
            (remembered == snapshot.Fingerprint || _session.ContainsKey(snapshot.Key));
        return true;
    }

    public bool Grant(CommandApprovalSnapshot snapshot, bool remember)
    {
        if (_allBlocked)
            return false;
        // Session grants must never leave an earlier persistent grant behind.
        var stored = remember
            ? _store.TryRemember(snapshot.Key, snapshot.Fingerprint)
            : _store.TryForget(snapshot.Key);
        _session.Remove(snapshot.Key);
        if (!stored)
        {
            Block(snapshot.Key);
            return false;
        }
        Advance(snapshot.Key);
        _blocked.Remove(snapshot.Key);
        if (!remember)
            _session[snapshot.Key] = snapshot.Fingerprint;
        return true;
    }

    public bool Revoke(string key)
    {
        _session.Remove(key);
        if (!_store.TryForget(key))
        {
            Block(key);
            return false;
        }
        Advance(key);
        _blocked.Remove(key);
        return true;
    }

    public bool RevokeAll()
    {
        _session.Clear();
        _allGeneration = ++_sequence;
        _generations.Clear();
        _allBlocked = !_store.TryForgetAll();
        if (!_allBlocked)
            _blocked.Clear();
        return !_allBlocked;
    }
}
