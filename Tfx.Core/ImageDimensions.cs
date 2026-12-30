namespace Tfx;

public readonly record struct ImageDimensions(int Width, int Height)
{
    public long PixelCount => (long)Width * Height;

    public override string ToString() => $"{Width} × {Height}";

    /// <summary>Unknown dimensions sort after known dimensions in either direction.</summary>
    public static int ComparePixelCounts(long? a, long? b, bool descending)
    {
        if (a.HasValue != b.HasValue) return a.HasValue ? -1 : 1;
        var comparison = Nullable.Compare(a, b);
        return descending ? -comparison : comparison;
    }
}
