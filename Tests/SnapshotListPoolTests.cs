using System.Collections.Generic;
using System.Linq;
using OptimalWork.Core;

namespace OptimalWork.Tests;

internal static class SnapshotListPoolTests
{
    internal static void ReusedGetterCannotInvalidateSnapshot()
    {
        var source = new ReusedPawnList();
        using var snapshot = SnapshotListPool<int>.RentCopy(source.Read(1));
        var visited = new List<int>();

        foreach (int pawn in snapshot)
        {
            visited.Add(pawn);
            source.Read(10);
        }

        Program.Require(visited.SequenceEqual([1, 2, 3]),
            "Re-reading the shared list must leave the original snapshot order and membership intact.");
    }

    internal static void NestedRentalKeepsOuterIterationIntact()
    {
        var source = new ReusedPawnList();
        using var outer = SnapshotListPool<int>.RentCopy(source.Read(1));
        var visited = new List<int>();

        foreach (int pawn in outer)
        {
            using var inner = SnapshotListPool<int>.RentCopy(source.Read(10));
            Program.Require(!ReferenceEquals(outer.Items, inner.Items),
                "An active rental must have its own buffer.");
            Program.Require(inner.Items.SequenceEqual([10, 11, 12]), "Expected the nested rental to capture its own read.");
            visited.Add(pawn);
        }

        Program.Require(visited.SequenceEqual([1, 2, 3]),
            "Taking and returning nested rentals must leave the outer enumerator intact.");
    }

    internal static void ReturnedBufferClearsAndReusesStorage()
    {
        var pawn = new object();
        List<object> returned;
        using (var snapshot = SnapshotListPool<object>.RentCopy(new[] { pawn }))
            returned = snapshot.Items;

        Program.Require(returned.Count == 0, "Returning a buffer must clear the captured pawns.");
        using var next = SnapshotListPool<object>.RentCopy(null);
        Program.Require(ReferenceEquals(returned, next.Items) && next.Count == 0,
            "The next empty rental must reuse the cleared list.");
    }

    private sealed class ReusedPawnList
    {
        private readonly List<int> pawns = new();

        internal List<int> Read(int first)
        {
            pawns.Clear();
            pawns.Add(first);
            pawns.Add(first + 1);
            pawns.Add(first + 2);
            return pawns;
        }
    }
}
