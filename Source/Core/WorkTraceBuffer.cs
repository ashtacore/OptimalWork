using System;
using System.Collections.Generic;

namespace OptimalWork.Core;

public readonly record struct WorkTraceEntry(
    int Tick,
    int PawnId,
    string PawnName,
    string? WorkTypeDefName,
    string? WorkGiverDefName,
    string JobDefName,
    string? TargetLabel,
    bool IsEmergencyPass,
    bool IsPlayerForced);

public sealed class WorkTraceBuffer
{
    private readonly WorkTraceEntry[] entries;
    private int nextIndex;

    public WorkTraceBuffer(int capacity)
    {
        entries = new WorkTraceEntry[Math.Max(1, capacity)];
    }

    public int Count { get; private set; }
    public int Capacity => entries.Length;

    public void Record(WorkTraceEntry entry)
    {
        entries[nextIndex] = entry;
        nextIndex++;
        if (nextIndex == Capacity)
            nextIndex = 0;

        if (Count < Capacity)
            Count++;
    }

    public void CopyRecentTo(List<WorkTraceEntry> destination)
    {
        destination.Clear();
        destination.EnsureCapacity(Count);

        int index = nextIndex;
        for (int i = 0; i < Count; i++)
        {
            if (index == 0)
                index = Capacity;

            destination.Add(entries[--index]);
        }
    }

    public void Clear()
    {
        Array.Clear(entries);
        nextIndex = 0;
        Count = 0;
    }
}
