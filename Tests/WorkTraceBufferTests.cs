using System.Collections.Generic;
using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class WorkTraceBufferTests
{
    public static void WraparoundKeepsNewestEntriesFirst()
    {
        var buffer = new WorkTraceBuffer(3);
        var recent = new List<WorkTraceEntry>();
        for (int tick = 1; tick <= 5; tick++)
            buffer.Record(TraceAt(tick));

        buffer.CopyRecentTo(recent);
        Require(buffer.Count == 3 && recent.Count == 3, "The buffer must keep only its three newest selections.");
        Require(recent[0] == TraceAt(5) && recent[1] == TraceAt(4) && recent[2] == TraceAt(3),
            "After wraparound, complete entries must be copied from newest to oldest.");

        buffer.CopyRecentTo(recent);
        Require(recent.Count == 3 && recent[0] == TraceAt(5), "Copying into a reused list must replace its contents.");
    }

    public static void NonPositiveCapacityRetainsOneEntry()
    {
        foreach (int requestedCapacity in new[] { 0, -3 })
        {
            var buffer = new WorkTraceBuffer(requestedCapacity);
            var recent = new List<WorkTraceEntry>();
            buffer.Record(TraceAt(1));
            buffer.Record(TraceAt(2));
            buffer.CopyRecentTo(recent);
            Require(buffer.Capacity == 1 && buffer.Count == 1 && recent.Count == 1 && recent[0] == TraceAt(2),
                "A non-positive capacity must still retain the latest selection.");
        }
    }

    public static void ClearResetsOnlyThisBuffer()
    {
        var buffer = new WorkTraceBuffer(2);
        var otherMapBuffer = new WorkTraceBuffer(2);
        var recent = new List<WorkTraceEntry>();
        buffer.Record(TraceAt(1));
        buffer.Record(TraceAt(2));
        buffer.Record(TraceAt(3));
        otherMapBuffer.Record(TraceAt(2));

        buffer.CopyRecentTo(recent);
        buffer.Clear();
        buffer.CopyRecentTo(recent);
        Require(buffer.Count == 0 && recent.Count == 0, "Clearing must remove every previously recorded selection.");

        buffer.Record(TraceAt(4));
        buffer.Record(TraceAt(5));
        buffer.CopyRecentTo(recent);
        Require(recent.Count == 2 && recent[0] == TraceAt(5) && recent[1] == TraceAt(4),
            "Recording after a clear must start a fresh history at the original capacity.");

        otherMapBuffer.CopyRecentTo(recent);
        Require(recent.Count == 1 && recent[0] == TraceAt(2), "Clearing one map's buffer must preserve another map's history.");
    }

    private static WorkTraceEntry TraceAt(int tick) =>
        new(tick, 42, "Ivy", "Doctor", "DoctorTendEmergency", "TendPatient", "Patient", true, false);
}
