using Xunit;

namespace Tfx.Tests;

public sealed class SearchResultOrderingTests
{
    private sealed record Row(int Key, string Name);

    private static readonly IComparer<Row> Ascending = Comparer<Row>.Create((a, b) => a.Key.CompareTo(b.Key));
    private static readonly IComparer<Row> Descending = Comparer<Row>.Create((a, b) => b.Key.CompareTo(a.Key));

    [Fact]
    public void MergesNewRowsIntoSortedResultsAndKeepsEqualKeyOrder()
    {
        Row[] existing = [new(1, "old first"), new(2, "old equal"), new(4, "old last")];
        Row[] incoming = [new(3, "new middle"), new(0, "new first"), new(2, "new equal 1"), new(2, "new equal 2")];

        var merged = SearchResultOrdering.Combine(existing, incoming, Ascending, existingIsSorted: true);

        Assert.Equal(new[] { incoming[1], existing[0], existing[1], incoming[2], incoming[3], incoming[0], existing[2] }, merged);
        Assert.Same(existing[1], merged[2]);
    }

    [Fact]
    public void ChangedSortReordersPreviouslyPublishedRows()
    {
        Row[] existing = [new(1, "old first"), new(2, "old equal"), new(4, "old last")];
        Row[] incoming = [new(3, "new middle"), new(2, "new equal")];

        var sorted = SearchResultOrdering.Combine(existing, incoming, Descending, existingIsSorted: false);

        Assert.Equal(new[] { existing[2], incoming[0], existing[1], incoming[1], existing[0] }, sorted);
    }

    [Fact]
    public void NoColumnSortPreservesEncounterOrder()
    {
        Row[] existing = [new(2, "first"), new(1, "second")];
        Row[] incoming = [new(0, "third")];

        Assert.Equal(new[] { existing[0], existing[1], incoming[0] },
            SearchResultOrdering.Combine(existing, incoming, comparer: null, existingIsSorted: true));
    }

    [Fact]
    public void EmptyOldOrNewBatchesAreHandled()
    {
        Row[] rows = [new(2, "first"), new(1, "second")];

        Assert.Equal(new[] { rows[1], rows[0] }, SearchResultOrdering.Combine([], rows, Ascending, true));
        Assert.Equal(rows, SearchResultOrdering.Combine(rows, [], Descending, true));
    }
}
