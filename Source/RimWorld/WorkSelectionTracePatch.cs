using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class WorkSelectionTracePatch
{
    internal static void Postfix(JobGiver_Work __instance, Pawn pawn, ThinkResult __result, bool __runOriginal)
    {
        if (!__runOriginal || __result.Job is not Job job ||
            pawn is null || pawn.Map is not Map map || !pawn.IsFreeColonist)
        {
            return;
        }

        var component = map.GetComponent<OptimalWorkMapComponent>();
        if (component is null)
            return;

        if (job.def == JobDefOf.Rescue && job.targetA.Thing is Pawn patient)
            component.TrackRescuePatient(patient, pawn);

        var workGiver = job.workGiverDef;
        LocalTargetInfo target = job.targetA;
        string? targetLabel = null;
        if (target.Thing is Thing thing)
        {
            targetLabel = thing.def?.defName is string defName
                ? $"{defName}#{thing.thingIDNumber}"
                : $"#{thing.thingIDNumber}";
        }
        else if (target.IsValid)
        {
            targetLabel = target.Cell.ToString();
        }

        component.TraceBuffer.Record(new WorkTraceEntry(
            Find.TickManager.TicksGame,
            pawn.thingIDNumber,
            pawn.LabelShort,
            workGiver?.workType?.defName,
            workGiver?.defName,
            job.def.defName,
            targetLabel,
            __instance.emergency,
            job.playerForced));
    }
}
