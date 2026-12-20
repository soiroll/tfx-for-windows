using System.Text;
using System.Text.RegularExpressions;

namespace Tfx;

/// <summary>Matches a shell cwd reply to the request that prompted it.</summary>
public sealed class TerminalCwdMarker
{
    public string Start { get; }
    public string End { get; }

    public TerminalCwdMarker()
    {
        var id = Guid.NewGuid().ToString("N");
        Start = $"[tfx:cwd:{id}]";
        End = $"[tfx:end:{id}]";
    }

    public string? Extract(ReadOnlySpan<byte> bytes)
    {
        // A multiplexer can insert cursor sequences or line wraps anywhere in
        // the reply, including within a marker. Decode the accumulated bytes
        // so UTF-8 characters split across PTY reads are still intact.
        var text = Encoding.UTF8.GetString(bytes);
        if (text.Contains('\x1b'))
            text = Regex.Replace(text, "\x1b\\[[0-9;?]*[ -/]*[@-~]", "");
        text = text.Replace("\r", "").Replace("\n", "");

        var index = 0;
        while ((index = text.IndexOf(Start, index, StringComparison.Ordinal)) >= 0)
        {
            index += Start.Length;
            var end = text.IndexOf(End, index, StringComparison.Ordinal);
            if (end < 0) return null;

            var candidate = text[index..end].Trim().Trim('"');
            // A command echo contains a placeholder (%CD%, %s, or a
            // PowerShell expression), never a rooted directory path.
            if (Path.IsPathRooted(candidate) && !ArchivePath.Contains(candidate))
                return candidate;
        }
        return null;
    }
}
