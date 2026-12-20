namespace Tfx;

/// <summary>Coalesces refresh requests on the UI thread while work is blocked or running.</summary>
public sealed class RefreshRequests
{
    public bool Pending { get; private set; }
    public bool Running { get; private set; }

    public void Request() => Pending = true;

    public bool TryBegin(bool blocked)
    {
        if (blocked || Running || !Pending) return false;
        Pending = false;
        Running = true;
        return true;
    }

    public void Complete() => Running = false;
}
