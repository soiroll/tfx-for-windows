using System.Runtime.InteropServices;
using System.Text;

namespace Tfx;

/// <summary>Consumes working-directory notifications on the single PTY reader thread.</summary>
public sealed class TerminalOutputFilter
{
    private volatile string? _terminalTrackedCwd;
    public string? CurrentDirectory => _terminalTrackedCwd;
    public void ClearDirectory() => _terminalTrackedCwd = null;

    private bool _oscInEscape;       // saw ESC, awaiting ]
    private bool _oscCollecting;     // inside an OSC body
    private bool _oscSawEscInBody;   // saw ESC inside body, awaiting \ (ST)
    private readonly List<byte> _oscBytes = new();  // OSC body (no introducer / ST)
    private readonly List<byte> _oscRaw = new();    // full raw OSC, re-emitted if not a cwd one

    public byte[] Filter(byte[] data)
    {
        // ConPty owns a separate array per read. CSI and ordinary text can
        // pass through unless an OSC or a split escape needs the state machine.
        if (!_oscCollecting && !_oscInEscape && data is not [.., 0x1b]
            && data.AsSpan().IndexOf("\u001b]"u8) < 0)
        {
            return data;
        }

        var output = new List<byte>(data.Length);
        foreach (var b in data)
        {
            if (_oscCollecting)
            {
                _oscRaw.Add(b);
                if (_oscSawEscInBody)
                {
                    _oscSawEscInBody = false;
                    // ESC \ terminates the OSC; anything else means it was malformed.
                    EndOscCollect(output, terminated: b == 0x5c);
                    continue;
                }
                if (b is 0x07 or 0x9c) // BEL or C1 ST
                {
                    EndOscCollect(output, terminated: true);
                    continue;
                }
                if (b == 0x1b) // possible start of ESC \
                {
                    _oscSawEscInBody = true;
                    continue;
                }
                _oscBytes.Add(b);
                if (_oscBytes.Count > 4096) // runaway → give up and pass it through
                {
                    EndOscCollect(output, terminated: false);
                }
                continue;
            }

            if (_oscInEscape)
            {
                _oscInEscape = false;
                if (b == 0x5d) // ESC ]  = OSC introducer → start buffering (held back)
                {
                    _oscCollecting = true;
                    _oscBytes.Clear();
                    _oscRaw.Clear();
                    _oscRaw.Add(0x1b);
                    _oscRaw.Add(0x5d);
                }
                else
                {
                    output.Add(0x1b); // a non-OSC escape (CSI, …) → emit the held ESC …
                    if (b == 0x1b)
                    {
                        _oscInEscape = true; // … another ESC: keep holding
                    }
                    else
                    {
                        output.Add(b); // … and this byte
                    }
                }
                continue;
            }

            if (b == 0x1b) // hold the ESC until we know whether it is ESC ]
            {
                _oscInEscape = true;
                continue;
            }
            output.Add(b);
        }
        return output.ToArray();
    }

    /// <summary>
    /// Releases an incomplete non-cwd escape at EOF. Partial cwd reports are
    /// consumed just like completed reports and never exposed as visible data.
    /// </summary>
    public byte[] Finish()
    {
        byte[] remaining = [];
        if (_oscInEscape)
        {
            remaining = [0x1b];
        }
        else if (_oscCollecting)
        {
            var body = Encoding.UTF8.GetString(CollectionsMarshal.AsSpan(_oscBytes));
            // Prefixes of cwd notification codes are ambiguous until the next
            // byte arrives. At EOF suppress them along with incomplete reports.
            if (!body.StartsWith("7;", StringComparison.Ordinal)
                && !body.StartsWith("9;9;", StringComparison.Ordinal)
                && !"7;".StartsWith(body, StringComparison.Ordinal)
                && !"9;9;".StartsWith(body, StringComparison.Ordinal))
            {
                remaining = _oscRaw.ToArray();
            }
        }
        _oscInEscape = false;
        _oscCollecting = false;
        _oscSawEscInBody = false;
        _oscBytes.Clear();
        _oscRaw.Clear();
        return remaining;
    }

    /// <summary>
    /// Ends the current OSC: if it is a cwd notification (OSC 7 / OSC 9;9) it is
    /// consumed (path captured, not forwarded); otherwise the raw sequence is
    /// passed through to the terminal unchanged.
    /// </summary>
    private void EndOscCollect(List<byte> output, bool terminated)
    {
        _oscCollecting = false;
        _oscSawEscInBody = false;

        var body = Encoding.UTF8.GetString(CollectionsMarshal.AsSpan(_oscBytes));
        var isCwd = body.StartsWith("7;", StringComparison.Ordinal)
                 || body.StartsWith("9;9;", StringComparison.Ordinal);
        if (terminated && isCwd)
        {
            var path = ParseOscCwd(body);
            if (!string.IsNullOrEmpty(path))
            {
                _terminalTrackedCwd = path;
            }
            // consumed: not forwarded to the terminal
        }
        else
        {
            output.AddRange(_oscRaw); // not a cwd OSC (or malformed) → forward as-is
        }
        _oscBytes.Clear();
        _oscRaw.Clear();
    }

    /// <summary>Extracts a filesystem path from an OSC 7 or OSC 9;9 body, or null.</summary>
    private static string? ParseOscCwd(string body)
    {
        if (body.StartsWith("7;", StringComparison.Ordinal))
        {
            return PathFromFileUri(body[2..]);
        }
        if (body.StartsWith("9;9;", StringComparison.Ordinal))
        {
            var p = body[4..].Trim().Trim('"');
            if (p.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                return PathFromFileUri(p);
            }
            return p.Length > 0 ? p : null;
        }
        return null;
    }

    private static string? PathFromFileUri(string uri)
    {
        uri = uri.Trim();
        if (uri.Length == 0)
        {
            return null;
        }
        try
        {
            if (uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                var local = new Uri(uri).LocalPath;
                return string.IsNullOrEmpty(local) ? null : local;
            }
            return uri; // some shells emit a bare path after OSC 7
        }
        catch
        {
            return null;
        }
    }

}
