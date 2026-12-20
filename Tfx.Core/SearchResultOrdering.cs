namespace Tfx;

public static class SearchResultOrdering
{
    /// <summary>
    /// Adds an incoming batch to the published search rows. A changed sort
    /// requires one full sort; otherwise sort only the new rows and merge.
    /// Preserve encounter order among equal keys, including across batches.
    /// </summary>
    public static T[] Combine<T>(T[] existing, T[] incoming, IComparer<T>? comparer, bool existingIsSorted)
    {
        if (comparer is null)
        {
            return [.. existing, .. incoming];
        }

        if (!existingIsSorted)
        {
            return existing.Concat(incoming).OrderBy(item => item, comparer).ToArray();
        }

        var sortedIncoming = incoming.OrderBy(item => item, comparer).ToArray();
        var result = new T[existing.Length + sortedIncoming.Length];
        var oldIndex = 0;
        var newIndex = 0;
        var resultIndex = 0;
        while (oldIndex < existing.Length && newIndex < sortedIncoming.Length)
        {
            result[resultIndex++] = comparer.Compare(existing[oldIndex], sortedIncoming[newIndex]) <= 0
                ? existing[oldIndex++]
                : sortedIncoming[newIndex++];
        }
        Array.Copy(existing, oldIndex, result, resultIndex, existing.Length - oldIndex);
        resultIndex += existing.Length - oldIndex;
        Array.Copy(sortedIncoming, newIndex, result, resultIndex, sortedIncoming.Length - newIndex);
        return result;
    }
}
