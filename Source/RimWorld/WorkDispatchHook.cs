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
        var scanner = GetScannerInPass(pawn, component.Claims, claim, __instance.emergency, tick);
        if (scanner is null)
            return true;

        var job = claim.CanExecute(component.EffectivePolicy)
            ? TryGetDispatchJob(pawn, component, order, scanner)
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

    internal static WorkGiver_Scanner? GetScannerInPass(
        Pawn pawn, DispatchClaimCoordinator claims, ActiveDispatchClaim claim, bool isEmergencyPass, int tick)
    {
        WorkGiver_Scanner? scanner = null;
        if (pawn.workSettings is { EverWork: true, Initialized: true } settings)
        {
            var workGivers = isEmergencyPass ? settings.WorkGiversInOrderEmergency : settings.WorkGiversInOrderNormal;
            foreach (var worker in workGivers)
            {
                if (worker is WorkGiver_Scanner candidate && worker.def.defName == claim.Order.WorkGiverDefName)
                {
                    scanner = candidate;
                    break;
                }
            }
        }

        return claims.ValidatePassMembership(claim, scanner is not null, tick) ? scanner : null;
    }

    private static Job? TryGetDispatchJob(
        Pawn pawn, OptimalWorkMapComponent component, DispatchOrder order, WorkGiver_Scanner scanner)
    {
        try
        {
            if (!TryGetEligibleTarget(pawn, component, order.Target, scanner, out var target))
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

    internal static bool HasReadyReplacement(
        Pawn pawn, OptimalWorkMapComponent component, DispatchOrder order, WorkGiver_Scanner scanner)
    {
        try
        {
            // RimWorld 1.7.5041's base predicates create jobs. Only use reviewed overrides here.
            var type = scanner.GetType();
            bool isRescue = type == typeof(WorkGiver_RescueDowned);
            bool isSelfTend = type == typeof(WorkGiver_TendSelf);
            if (!isRescue && !isSelfTend && type != typeof(WorkGiver_Tend) && type != typeof(WorkGiver_TendOther) &&
                type != typeof(WorkGiver_TendOtherUrgent) && type != typeof(WorkGiver_TendOther_Humanlike) &&
                type != typeof(WorkGiver_TendOther_Animal))
            {
                return false;
            }

            if (!TryGetEligibleTarget(pawn, component, order.Target, scanner, out var target) ||
                target.Thing is not Pawn patient)
            {
                return false;
            }

            if (isRescue)
                return IsRescueReady(pawn, patient);

            // Self-tend can set a global job failure reason when the player's setting is disabled.
            if (isSelfTend && pawn.playerSettings?.selfTend != true)
                return false;

            return scanner.HasJobOnThing(pawn, patient, forced: false);
        }
        catch (Exception exception)
        {
            Log.Warning($"[OptimalWork] Dispatch eligibility check failed for {order.WorkGiverDefName}: {exception}");
            return false;
        }
    }

    private static bool IsRescueReady(Pawn rescuer, Pawn patient)
    {
        // Infant rescue uses a separate childcare destination check. Leave it to normal selection.
        if (ChildcareUtility.CanSuckle(patient, out _) ||
            !HealthAIUtility.CanRescueNow(rescuer, patient, forced: false))
        {
            return false;
        }

        // Match the bed selection in JobOnThing and check the reservation made by its job driver.
        var bed = RestUtility.FindBedFor(patient, rescuer, checkSocialProperness: false,
            ignoreOtherReservations: false, guestStatus: patient.GuestStatus);
        return bed is { Spawned: true } && bed.Map == rescuer.Map && !bed.IsForbidden(rescuer) &&
            patient.CanReserve(bed) && rescuer.CanReserve(bed, maxPawns: bed.SleepingSlotsCount, stackCount: 0);
    }

    private static bool TryGetEligibleTarget(
        Pawn pawn, OptimalWorkMapComponent component, DispatchTargetKey key,
        WorkGiver_Scanner worker, out LocalTargetInfo target)
    {
        target = LocalTargetInfo.Invalid;
        var giver = worker.def;
        if (giver.workType is not WorkTypeDef workType ||
            pawn.workSettings is not { EverWork: true, Initialized: true } settings ||
            pawn.WorkTypeIsDisabled(workType) || pawn.WorkTagIsDisabled(giver.workTags) ||
            settings.GetPriority(workType) <= 0 ||
            worker.ShouldSkip(pawn, forced: false) || worker.MissingRequiredCapacity(pawn) is not null)
        {
            return false;
        }

        target = component.ResolveDispatchTarget(key);
        if (!target.IsValid || target.Cell.IsForbidden(pawn) || !pawn.CanReserve(target) ||
            (!worker.AllowUnreachable && !pawn.CanReach(target, worker.PathEndMode, worker.MaxPathDanger(pawn))))
        {
            return false;
        }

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
}
