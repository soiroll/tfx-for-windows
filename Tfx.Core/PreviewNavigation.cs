using System.Text;

namespace Tfx;

/// <summary>Authorizes exactly one host-generated opaque HTML document navigation.</summary>
public sealed class PreviewNavigation
{
    private const string DataUriPrefix = "data:text/html;charset=utf-8;base64,";
    private const int MaxUriLength = 2 * 1024 * 1024;
    private string? _pendingUri;
    private ulong? _activeNavigationId;

    public bool IsWaitingForStart => _pendingUri is not null;

    public string? Prepare(string html)
    {
        Reset();
        // A unique suffix distinguishes queued renders of identical content.
        var document = html + $"<!--{Guid.NewGuid():N}-->";
        var byteCount = Encoding.UTF8.GetByteCount(document);
        if (DataUriPrefix.Length + ((long)byteCount + 2) / 3 * 4 > MaxUriLength)
        {
            return null;
        }
        _pendingUri = DataUriPrefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(document));
        return _pendingUri;
    }

    public bool TryStart(string uri, ulong navigationId, bool isRedirected, bool isUserInitiated)
    {
        // WebView2 treats host API navigation as user initiated. The exact
        // pending URI additionally excludes user-clicked document links.
        if (isRedirected || !isUserInitiated || _pendingUri is null ||
            !string.Equals(uri, _pendingUri, StringComparison.Ordinal))
        {
            return false;
        }

        _pendingUri = null;
        _activeNavigationId = navigationId;
        return true;
    }

    public bool TryComplete(ulong navigationId)
    {
        if (_activeNavigationId != navigationId)
        {
            return false;
        }

        _activeNavigationId = null;
        return true;
    }

    public void Reset()
    {
        _pendingUri = null;
        _activeNavigationId = null;
    }
}
