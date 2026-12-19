using System;
using System.Linq;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class WorkDispatchHook
{
    internal static bool Prefix(JobGiver_Work __instance, Pawn pawn, ref ThinkResult __result)
    {
        // Think-tree override checks can run while a job is active. Only claim idle job selection.
        if (pawn?.Map is not Map map || !CanSelectWork(pawn) || pawn.CurJob is not null)
            return true;

        var component = map.GetComponent<OptimalWorkMapComponent>();
        int tick = Find.TickManager.TicksGame;
        var claim = component?.Claims.GetReadyClaimForPawn(pawn.thingIDNumber, __instance.emergency, tick);
        if (component is null || claim is null)
            return true;

        var order = claim.Order;
        var job = claim.CanExecute(component.EffectivePolicy)
            ? TryGetDispatchJob(pawn, map, order)
            : null;
        if (job is null)
        {
            component.Claims.ReleaseClaim(order.OrderId, false, tick);
            return true;
        }

        __result = new ThinkResult(job, __instance, job.workGiverDef.tagToGive);
        component.Claims.MarkDispatched(order.OrderId, job.loadID, tick);
        return false;
    }

    internal static bool CanSelectWork(Pawn pawn) =>
        pawn.IsFreeColonist && pawn.Spawned && !pawn.Dead && !pawn.Downed &&
        !pawn.Drafted && !pawn.InMentalState && !pawn.health.hediffSet.InLabor() &&
        pawn.jobs.jobQueue.Count == 0 && !pawn.mindState.priorityWork.IsPrioritized;

    private static Job? TryGetDispatchJob(Pawn pawn, Map map, DispatchOrder order)
    {
        try
        {
            if (!TryGetEligibleScanner(pawn, map, order, out var scanner, out var target))
                return null;

            Job? job;
            if (target.Thing is Thing thing)
                job = scanner.HasJobOnThing(pawn, thing, forced: false) ? scanner.JobOnThing(pawn, thing, forced: false) : null;
            else
                job = scanner.HasJobOnCell(pawn, target.Cell, forced: false) ? scanner.JobOnCell(pawn, target.Cell, forced: false) : null;

            if (job is not null)
                job.workGiverDef = scanner.def;
            return job;
        }
        catch (Exception exception)
        {
            Log.Warning($"[OptimalWork] Dispatch job creation failed for {order.WorkGiverDefName}: {exception}");
            return null;
        }
    }

    internal static bool HasEligibleTarget(Pawn pawn, Map map, DispatchOrder order)
    {
        try
        {
            // Base HasJobOnThing/Cell can create a job. Defer those calls to actual job selection.
            return TryGetEligibleScanner(pawn, map, order, out _, out _);
        }
        catch (Exception exception)
        {
            Log.Warning($"[OptimalWork] Dispatch eligibility check failed for {order.WorkGiverDefName}: {exception}");
            return false;
        }
    }

    private static bool TryGetEligibleScanner(
        Pawn pawn, Map map, DispatchOrder order, out WorkGiver_Scanner scanner, out LocalTargetInfo target)
    {
        scanner = null!;
        target = LocalTargetInfo.Invalid;
        var giver = DefDatabase<WorkGiverDef>.GetNamedSilentFail(order.WorkGiverDefName);
        if (giver?.workType is not WorkTypeDef workType ||
            pawn.workSettings is not { EverWork: true, Initialized: true } settings ||
            pawn.WorkTypeIsDisabled(workType) || pawn.WorkTagIsDisabled(giver.workTags) ||
            settings.GetPriority(workType) <= 0 || giver.Worker is not WorkGiver_Scanner worker ||
            worker.ShouldSkip(pawn, forced: false) || worker.MissingRequiredCapacity(pawn) is not null)
        {
            return false;
        }

        target = ResolveTarget(map, order.Target);
        if (!target.IsValid || target.Cell.IsForbidden(pawn) || !pawn.CanReserve(target) ||
            (!worker.AllowUnreachable && !pawn.CanReach(target, worker.PathEndMode, worker.MaxPathDanger(pawn))))
        {
            return false;
        }

        scanner = worker;
        if (target.Thing is Thing thing)
        {
            if (!giver.scanThings || thing.IsForbidden(pawn))
                return false;

            // Global work lists can encode designations and other scanner-specific constraints.
            var candidates = worker.PotentialWorkThingsGlobal(pawn);
            return candidates?.Contains(thing) ?? worker.PotentialWorkThingRequest.Accepts(thing);
        }

        return giver.scanCells && worker.PotentialWorkCellsGlobal(pawn)?.Contains(target.Cell) == true;
    }

    internal static LocalTargetInfo ResolveTarget(Map map, DispatchTargetKey target)
    {
        var cell = new IntVec3(target.CellX, 0, target.CellZ);
        if (target.Kind == DispatchTargetKind.Cell)
            return cell.InBounds(map) ? cell : LocalTargetInfo.Invalid;

        if (target.Kind == DispatchTargetKind.Thing)
        {
            if (cell.InBounds(map))
                foreach (var thing in map.thingGrid.ThingsAt(cell))
                    if (thing.thingIDNumber == target.ThingId && thing.Spawned)
                        return thing;

            foreach (var thing in map.listerThings.AllThings)
                if (thing.thingIDNumber == target.ThingId && thing.Spawned && thing.Map == map)
                    return thing;
        }

        return LocalTargetInfo.Invalid;
    }
}
