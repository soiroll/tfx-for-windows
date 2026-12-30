using System.ComponentModel;
using System.IO;

namespace Tfx;

/// <summary>Tracks the exact file version loaded by the inline editor.</summary>
internal sealed class EditorFileSession
{
    private FileObjectId _identity;
    private byte[] _original;
    private string _savedText;

    private EditorFileSession(string path, FileObjectId identity, byte[] original, Utf8EditorDocument document)
    {
        Path = path;
        _identity = identity;
        _original = original;
        _savedText = document.Text;
        Document = document;
    }

    public string Path { get; }
    public Utf8EditorDocument Document { get; }

    public bool IsDirty(string text) => !Utf8EditorDocument.EqualsNormalized(_savedText, text);

    public static EditorFileSession? TryOpen(string path, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            using var stream = OpenOrdinaryFile(path, FileShare.Read);
            if (stream.Length > Utf8EditorDocument.MaxInputBytes) return null;
            var original = new byte[(int)stream.Length];
            stream.ReadExactly(original);
            if (stream.ReadByte() != -1) return null;
            token.ThrowIfCancellationRequested();
            var document = Utf8EditorDocument.TryDecode(original);
            return document is null ? null : new EditorFileSession(path,
                WindowsFileIdentity.ReadId(stream.SafeFileHandle), original, document);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return null;
        }
    }

    // Keep the intended destination unchanged until the new version is completely written.
    // File.Replace preserves destination metadata. No in-place truncation fallback is used.
    public string? Save(string text)
    {
        var normalized = Utf8EditorDocument.Normalize(text);
        if (_savedText == normalized) return null;
        var bytes = Document.Encode(normalized);
        var folder = System.IO.Path.GetDirectoryName(Path) ?? throw new IOException("Missing file directory.");
        var temporary = System.IO.Path.Combine(folder, $".tfx-editor-{Guid.NewGuid():N}.tmp");
        var backup = System.IO.Path.Combine(folder, $".tfx-editor-{Guid.NewGuid():N}.bak");
        var createdTemporary = false;
        try
        {
            FileObjectId newIdentity;
            using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                createdTemporary = true;
                target.Write(bytes);
                target.Flush(flushToDisk: true);
                newIdentity = WindowsFileIdentity.ReadId(target.SafeFileHandle);
            }

            // Deny concurrent writes while validating and replacing. Delete sharing is
            // required by ReplaceFile, so retain a backup of the actual replaced version.
            // This also preserves external changes if another process replaces the path
            // in the narrow interval between our validation and the atomic replacement.
            using (var source = OpenOrdinaryFile(Path, FileShare.Read | FileShare.Delete))
            {
                if (WindowsFileIdentity.ReadId(source.SafeFileHandle) != _identity || !Matches(source, _original))
                    throw new IOException("The file changed outside the editor. Save was cancelled.");
                try
                {
                    File.Replace(temporary, Path, backup, ignoreMetadataErrors: false);
                }
                catch (Exception ex) when (File.Exists(backup) && (ex is IOException or UnauthorizedAccessException))
                {
                    throw new IOException($"{ex.Message} The previous version is preserved at {backup}.", ex);
                }
            }

            createdTemporary = false;
            try
            {
                using var replaced = OpenOrdinaryFile(backup, FileShare.Read);
                if (WindowsFileIdentity.ReadId(replaced.SafeFileHandle) != _identity || !Matches(replaced, _original))
                    throw new IOException("The file was replaced concurrently during save.");
                using var current = OpenOrdinaryFile(Path, FileShare.Read);
                if (WindowsFileIdentity.ReadId(current.SafeFileHandle) != newIdentity || !Matches(current, bytes))
                    throw new IOException("The saved file was replaced concurrently.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
            {
                throw new IOException($"{ex.Message} The previous version is preserved at {backup}.", ex);
            }

            _identity = newIdentity;
            _original = bytes;
            _savedText = normalized;
            try
            {
                File.Delete(backup);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return $"Saved. Previous version remains at {backup}.";
            }
        }
        finally
        {
            if (createdTemporary)
            {
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private static FileStream OpenOrdinaryFile(string path, FileShare share)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException("The editor requires an ordinary file.");
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, share);
        try
        {
            if (!WindowsFileIdentity.IsOrdinarySingleLinkFile(stream.SafeFileHandle))
                throw new IOException("The editor requires a file with a single link.");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static bool Matches(Stream stream, byte[] expected)
    {
        if (stream.Length != expected.Length) return false;
        Span<byte> buffer = stackalloc byte[8192];
        var offset = 0;
        while (offset < expected.Length)
        {
            var count = Math.Min(buffer.Length, expected.Length - offset);
            stream.ReadExactly(buffer[..count]);
            if (!buffer[..count].SequenceEqual(expected.AsSpan(offset, count))) return false;
            offset += count;
        }
        return stream.ReadByte() == -1;
    }
}
