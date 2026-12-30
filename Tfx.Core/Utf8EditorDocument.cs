using System.Text;

namespace Tfx;

/// <summary>Lossless UTF-8 decoding for the inline editor's supported file formats.</summary>
public sealed class Utf8EditorDocument
{
    public const int MaxInputBytes = 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private Utf8EditorDocument(string text, bool hasBom, string newline)
    {
        Text = text;
        HasBom = hasBom;
        Newline = newline;
    }

    public string Text { get; }
    public bool HasBom { get; }
    public string Newline { get; }

    public static Utf8EditorDocument? TryDecode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxInputBytes) return null;
        var hasBom = bytes.StartsWith(Encoding.UTF8.Preamble);
        string text;
        try
        {
            text = StrictUtf8.GetString(hasBom ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        if (text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'))) return null;
        var normalized = Normalize(text);
        // Bare CR and mixed line endings would be changed by editing in a WPF TextBox.
        // Keep such files in the existing read-only preview rather than losing information.
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        if (text != normalized.Replace("\n", newline, StringComparison.Ordinal)) return null;
        return new Utf8EditorDocument(normalized, hasBom, newline);
    }

    public static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    /// <summary>Compares LF-normalized text with editor input without creating a normalized copy.</summary>
    public static bool EqualsNormalized(string normalized, string text)
    {
        if (text.Length < normalized.Length) return false;
        var firstCr = text.IndexOf('\r');
        if (firstCr < 0) return normalized == text;

        if (firstCr >= normalized.Length || !text.AsSpan(0, firstCr).SequenceEqual(normalized.AsSpan(0, firstCr)))
            return false;

        var index = firstCr;
        for (var i = firstCr; i < text.Length; i++)
        {
            var character = text[i];
            if (character == '\r')
            {
                character = '\n';
                if (i + 1 < text.Length && text[i + 1] == '\n') i++;
            }

            if (index >= normalized.Length || normalized[index++] != character) return false;
        }
        return index == normalized.Length;
    }

    public byte[] Encode(string text)
    {
        // WPF supplies CRLF for newly inserted line breaks. Save in the original style.
        var content = StrictUtf8.GetBytes(Normalize(text).Replace("\n", Newline, StringComparison.Ordinal));
        if (!HasBom) return content;
        var preamble = Encoding.UTF8.Preamble;
        var bytes = new byte[preamble.Length + content.Length];
        preamble.CopyTo(bytes);
        content.AsSpan().CopyTo(bytes.AsSpan(preamble.Length));
        return bytes;
    }
}
