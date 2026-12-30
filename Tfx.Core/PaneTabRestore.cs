namespace Tfx;

public static class PaneTabRestore
{
    /// <summary>
    /// Keeps available paths in their original order, selecting the closest
    /// surviving tab to the original active index (the earlier tab on a tie).
    /// </summary>
    public static (List<string> Paths, int ActiveIndex) Resolve(
        IReadOnlyList<string>? paths, int activeIndex, string fallbackPath, Func<string, bool> isAvailable)
    {
        var available = new List<string>();
        var selected = 0;
        var closestDistance = int.MaxValue;
        if (paths is { Count: > 0 })
        {
            activeIndex = Math.Clamp(activeIndex, 0, paths.Count - 1);
            for (var i = 0; i < paths.Count; i++)
            {
                var path = paths[i];
                if (string.IsNullOrWhiteSpace(path) || !isAvailable(path)) continue;

                var distance = Math.Abs(i - activeIndex);
                if (distance < closestDistance)
                {
                    closestDistance = distance;
                    selected = available.Count;
                }
                available.Add(path);
            }
        }
        if (available.Count == 0) available.Add(fallbackPath);
        return (available, selected);
    }
}
