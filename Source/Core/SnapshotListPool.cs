using System;
using System.Collections.Generic;

namespace OptimalWork.Core;

internal static class SnapshotListPool<T>
{
    private const int MaxRetainedLists = 8;

    [ThreadStatic]
    private static Stack<List<T>>? available;

    internal static Snapshot RentCopy(IReadOnlyList<T>? source)
    {
        var pool = available ??= new Stack<List<T>>(MaxRetainedLists);
        var items = pool.TryPop(out var buffer) ? buffer : new List<T>();
        try
        {
            if (source is not null)
            {
                int count = source.Count;
                items.EnsureCapacity(count);
                for (int i = 0; i < count; i++)
                    items.Add(source[i]);
            }

            return new Snapshot(items);
        }
        catch
        {
            Return(items);
            throw;
        }
    }

    private static void Return(List<T> items)
    {
        items.Clear();
        var pool = available;
        if (pool is not null && pool.Count < MaxRetainedLists)
            pool.Push(items);
    }

    // Use one owning using declaration per rental. Copies and Items are borrowed
    // only until that rental is disposed on the renting thread.
    internal readonly struct Snapshot(List<T> items) : IDisposable
    {
        internal List<T> Items { get; } = items;
        internal int Count => Items.Count;
        internal T this[int index] => Items[index];
        public List<T>.Enumerator GetEnumerator() => Items.GetEnumerator();

        public void Dispose()
        {
            if (Items is not null)
                Return(Items);
        }
    }
}
