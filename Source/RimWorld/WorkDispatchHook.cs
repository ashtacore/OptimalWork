using System;
using System.Linq;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class WorkDispatchHook
{
    private static readonly JobGiver_GetFood MealJobGiver = new();

    internal static bool Prefix(JobGiver_Work __instance, Pawn pawn, ref ThinkResult __result)
    {
        // Think-tree override checks can run while a job is active. Only claim idle job selection.
        if (pawn?.Map is not Map map || !CanSelectWork(pawn, allowQueuedJobs: true) || pawn.CurJob is not null)
            return true;

        var component = map.GetComponent<OptimalWorkMapComponent>();
        if (component is null)
            return true;

        int tick = Find.TickManager.TicksGame;
        if (pawn.jobs.jobQueue.Count == 0)
            component.ReplanAfterBedDelivery(tick);
        var claim = component.Claims.GetReadyClaimForPawn(pawn.thingIDNumber, __instance.emergency, tick);
        if (claim is null || IsTrackedMealRunningOrQueued(pawn, claim) || pawn.jobs.jobQueue.Count != 0)
            return true;

        var order = claim.Order;
        var scanner = GetScannerInPass(pawn, component.Claims, claim, __instance.emergency, tick);
        if (scanner is null)
            return true;

        if (!claim.CanExecute(component.EffectivePolicy) ||
            (order.Category != AutomationCategory.MedicalTriage &&
             WorkerGuardrailSampler.IsSleepingLowRest(pawn)))
        {
            component.Claims.ReleaseClaim(order.OrderId, false, tick);
            return true;
        }

        if (order.Category != AutomationCategory.MedicalTriage)
        {
            double foodLevel = WorkerGuardrailSampler.SampleFoodLevel(pawn);
            if (claim.EatWaitStartedTick.HasValue)
            {
                component.Claims.RevalidateEatingHold(claim, tick, pawnStillValid: true,
                    isCurrentlyEatingSameJob: false, foodLevel);
                if (component.Claims.GetReadyClaimForPawn(order.PawnId, __instance.emergency, tick) != claim)
                    return true;
            }

            // Invoke the vanilla builder directly, bypassing the think tree's 30% priority gate.
            if (WorkerGuardrailScorer.ShouldDeferForEatingFirst(order.Category, foodLevel,
                    hasEdibleFoodAvailable: true, isCurrentlyEating: false, claim.EatWaitStartedTick, tick))
            {
                var mealJob = MealJobGiver.TryIssueJobPackage(pawn, default).Job;
                if (mealJob is not null &&
                    IsVanillaMealIngest(mealJob, foodLevel))
                {
                    component.Claims.MarkEatingDeferral(claim, tick, mealJob.loadID);
                    __result = new ThinkResult(mealJob, __instance);
                    return false;
                }

                if (mealJob is not null)
                    JobMaker.ReturnToPool(mealJob);
            }
            component.Claims.ClearEatingDeferral(claim);
        }

        var job = TryGetDispatchJob(pawn, component, order, scanner);
        if (job is null)
        {
            component.Claims.ReleaseClaim(order.OrderId, false, tick);
            return true;
        }

        __result = new ThinkResult(job, __instance, job.workGiverDef.tagToGive);
        RecordDispatch(pawn, component, claim, job, tick);
        return false;
    }

    internal static bool TryStartRescue(Pawn pawn, OptimalWorkMapComponent component, ActiveDispatchClaim claim,
        WorkGiver_Scanner scanner, int tick)
    {
        if (scanner is not WorkGiver_RescueDowned ||
            TryGetDispatchJob(pawn, component, claim.Order, scanner) is not { } job)
            return false;

        int jobId = job.loadID;
        pawn.jobs.StartJob(job, JobCondition.InterruptForced, tag: scanner.def.tagToGive);
        if (pawn.CurJob?.loadID != jobId)
            return false;

        RecordDispatch(pawn, component, claim, job, tick);
        return true;
    }

    internal static void TryStartHeldWorkAfterMeal(Pawn pawn, OptimalWorkMapComponent component,
        ActiveDispatchClaim claim, int tick)
    {
        var order = claim.Order;
        var scanner = GetScannerInPass(pawn, component.Claims, claim, order.AllowEmergencyPass, tick);
        if (scanner is null)
            return;

        var job = TryGetDispatchJob(pawn, component, order, scanner);
        if (job is not null)
        {
            // StartJob may run a vanilla haul first and queue the dispatch behind it.
            if (component.Claims.MarkDispatched(order.OrderId, job.loadID, tick))
            {
                pawn.jobs.StartJob(job, JobCondition.InterruptForced, tag: scanner.def.tagToGive);
                if (IsDispatchedJobActive(pawn, claim))
                    return;
            }
            else
            {
                JobMaker.ReturnToPool(job);
            }
        }

        component.Claims.ReleaseClaim(order.OrderId, false, tick);
    }

    internal static bool IsDispatchedJobActive(Pawn pawn, ActiveDispatchClaim claim) =>
        GetTrackedDispatchedJob(pawn, claim) is not null;

    internal static Job? GetTrackedDispatchedJob(Pawn pawn, ActiveDispatchClaim claim)
    {
        var current = pawn.CurJob;
        var queue = pawn.jobs.jobQueue;
        int count = queue.Count;
        var first = count == 1 ? queue[0].job : null;
        if (!DispatchClaimCoordinator.IsTrackedDispatchedJobActive(claim, current?.loadID, count,
                first?.loadID, first?.playerForced == true))
            return null;

        return current?.loadID == claim.ActiveJobId ? current : first;
    }

    internal static bool IsVanillaMealIngest(Job job, double foodLevel) =>
        job.def == JobDefOf.Ingest && !job.playerForced && job.targetA.Thing is { def: not null } foodSource &&
        // RimWorld supplies a float. Treat its representation of 35% as the threshold.
        WorkerGuardrailScorer.NeedsFoodBeforeWork(foodLevel) &&
        FoodUtility.GetFinalIngestibleDef(foodSource) is { } food &&
        WorkerGuardrailScorer.IsVanillaMealIngest(foodLevel, food.IsNutritionGivingIngestible, food.IsDrug);

    internal static bool IsTrackedMealRunningOrQueued(Pawn pawn, ActiveDispatchClaim claim)
    {
        var queue = pawn.jobs.jobQueue;
        var first = queue.Count == 1 ? queue[0].job : null;
        var current = pawn.CurJob;
        // With a queue, only the lone tracked meal can exempt it from queue protection.
        return DispatchClaimCoordinator.IsTrackedMealRunningOrQueued(claim, current?.loadID,
            queue.Count == 0 && current?.def == JobDefOf.Ingest, queue.Count, first?.loadID,
            first?.playerForced == true);
    }

    private static void RecordDispatch(Pawn pawn, OptimalWorkMapComponent component, ActiveDispatchClaim claim,
        Job job, int tick)
    {
        component.Claims.MarkDispatched(claim.Order.OrderId, job.loadID, tick);
        if (job.def == JobDefOf.Rescue && job.targetA.Thing is Pawn patient)
            component.TrackRescuePatient(patient, pawn);
    }

    internal static bool CanSelectWork(Pawn pawn, bool allowQueuedJobs = false) =>
        pawn.IsFreeColonist && pawn.Spawned && !pawn.Dead && !pawn.Downed &&
        !pawn.Drafted && !pawn.InMentalState && !pawn.health.hediffSet.InLabor() &&
        (pawn.jobs.jobQueue.Count == 0 || allowQueuedJobs) && !pawn.mindState.priorityWork.IsPrioritized;

    internal static WorkGiver_Scanner? GetScannerInPass(
        Pawn pawn, DispatchClaimCoordinator claims, ActiveDispatchClaim claim, bool isEmergencyPass, int tick)
    {
        var scanner = FindScannerInPass(pawn, claim.Order.WorkGiverDefName, isEmergencyPass);
        return claims.ValidatePassMembership(claim, scanner is not null, tick) ? scanner : null;
    }

    internal static WorkGiver_Scanner? FindScannerInPass(Pawn pawn, string defName, bool isEmergencyPass)
    {
        if (pawn.workSettings is { EverWork: true, Initialized: true } settings)
        {
            var workGivers = isEmergencyPass ? settings.WorkGiversInOrderEmergency : settings.WorkGiversInOrderNormal;
            foreach (var worker in workGivers)
            {
                if (worker is WorkGiver_Scanner candidate && worker.def.defName == defName)
                    return candidate;
            }
        }

        return null;
    }

    private static Job? TryGetDispatchJob(
        Pawn pawn, OptimalWorkMapComponent component, DispatchOrder order, WorkGiver_Scanner scanner)
    {
        try
        {
            var target = component.ResolveDispatchTarget(order.Target);

            Job? job;
            if (order.Category == AutomationCategory.MedicalTriage)
            {
                if (target.Thing is not Pawn patient || !MedicalTriageCollector.IsCurrentAction(patient, scanner) ||
                    !IsMedicalWorkReady(pawn, patient, scanner, out _) ||
                    !MedicalTriageCollector.HasMedicalStaffingCapacity(pawn.Map, pawn.thingIDNumber))
                {
                    return null;
                }

                job = scanner is WorkGiver_TendSelfEmergency
                    ? scanner.NonScanJob(pawn)
                    : scanner.JobOnThing(pawn, patient, forced: false);
            }
            else if (order.Category == AutomationCategory.FuelAndPower)
            {
                if (target.Thing is not Thing fuelTarget ||
                    !FuelSupplyChainDispatcher.IsCurrentFuelOrder(component, order) ||
                    !IsEligibleTarget(pawn, target, scanner, checkShouldSkip: scanner is not WorkGiver_DoBill))
                    return null;

                bool ready = scanner switch
                {
                    WorkGiver_Refuel => FuelSupplyChainDispatcher.IsRefuelReady(pawn, fuelTarget, scanner) &&
                        FuelSupplyChainDispatcher.MatchesRefillSource(pawn, fuelTarget, order),
                    WorkGiver_PlantsCut => FuelSupplyChainDispatcher.CanCutTree(pawn, fuelTarget),
                    WorkGiver_DoBill bills => FuelSupplyChainDispatcher.IsRefineryReady(pawn, fuelTarget, bills, order, component),
                    _ => false
                };
                // PlantsCut and DoBill inherit HasJobOnThing, which itself calls JobOnThing.
                job = ready ? scanner.JobOnThing(pawn, fuelTarget, forced: false) : null;
                if (job is not null && !FuelSupplyChainDispatcher.MatchesFuelJob(job, order))
                {
                    JobMaker.ReturnToPool(job);
                    return null;
                }
            }
            else if (order.Category == AutomationCategory.FoodAndRecovery)
            {
                if (order.AllowEmergencyPass || target.Thing is not Thing foodTarget)
                    return null;

                job = order.CrisisActionKind is { } kind
                    ? RecoveryCrisisDispatcher.TryGetJob(pawn, foodTarget, kind, scanner)
                    : FoodSupplyChainDispatcher.TryGetJob(pawn, foodTarget, order, scanner, component);
            }
            else if (!IsEligibleTarget(pawn, target, scanner))
                return null;
            else if (target.Thing is Thing thing)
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
            return component.ResolveDispatchTarget(order.Target).Thing is Pawn patient &&
                (order.Category != AutomationCategory.MedicalTriage || MedicalTriageCollector.IsCurrentAction(patient, scanner)) &&
                IsMedicalWorkReady(pawn, patient, scanner, out _);
        }
        catch (Exception exception)
        {
            Log.Warning($"[OptimalWork] Dispatch eligibility check failed for {order.WorkGiverDefName}: {exception}");
            return false;
        }
    }

    internal static bool IsMedicalWorkReady(
        Pawn pawn, Pawn patient, WorkGiver_Scanner scanner, out Building_Bed? rescueBed)
    {
        using var suppression = SkillRoutingAdapter.BeginSuppression();
        rescueBed = null;
        // The base scanner predicate can create a job. Only call the reviewed medical predicates.
        var type = scanner.GetType();
        bool isRescue = scanner is WorkGiver_RescueDowned;
        bool isSelfTend = type == typeof(WorkGiver_TendSelf) || type == typeof(WorkGiver_TendSelfEmergency);
        if ((!isRescue && !isSelfTend && type != typeof(WorkGiver_Tend) && type != typeof(WorkGiver_TendOther) &&
             type != typeof(WorkGiver_TendOtherUrgent) && type != typeof(WorkGiver_TendOther_Humanlike) &&
             type != typeof(WorkGiver_TendOther_Animal)) ||
            (isSelfTend && (patient != pawn || pawn.playerSettings?.selfTend != true)) ||
            !IsEligibleTarget(pawn, patient, scanner))
        {
            return false;
        }

        if (!isRescue)
            return scanner.HasJobOnThing(pawn, patient, forced: false);

        rescueBed = FindReadyRescueBed(pawn, patient);
        return rescueBed is not null;
    }

    private static Building_Bed? FindReadyRescueBed(Pawn rescuer, Pawn patient)
    {
        // Infant rescue uses a separate childcare destination check. Leave it to normal selection.
        if (ChildcareUtility.CanSuckle(patient, out _) ||
            !HealthAIUtility.CanRescueNow(rescuer, patient, forced: false))
        {
            return null;
        }

        // Match the bed selection in JobOnThing and check the reservation made by its job driver.
        var bed = RestUtility.FindBedFor(patient, rescuer, checkSocialProperness: false,
            ignoreOtherReservations: false, guestStatus: patient.GuestStatus);
        return bed is { Spawned: true } && bed.Map == rescuer.Map && !bed.IsForbidden(rescuer) &&
            patient.CanReserve(bed) && rescuer.CanReserve(bed) &&
            rescuer.CanReserve(bed, maxPawns: bed.SleepingSlotsCount, stackCount: 0) ? bed : null;
    }

    internal static bool IsAssignedToScanner(Pawn pawn, WorkGiver_Scanner scanner, WorkTypeDef workType) =>
        pawn.workSettings is { EverWork: true, Initialized: true } settings &&
        SkillRoutingPlanner.IsWorkTypeEligible(settings.WorkIsActive(workType) && !pawn.WorkTypeIsDisabled(workType),
            pawn.WorkTagIsDisabled(workType.workTags), pawn.WorkTagIsDisabled(scanner.def.workTags)) &&
        scanner.MissingRequiredCapacity(pawn) is null;

    internal static bool IsEligibleTarget(
        Pawn pawn, LocalTargetInfo target, WorkGiver_Scanner worker,
        bool checkCandidateList = true, bool checkShouldSkip = true)
    {
        var giver = worker.def;
        if (giver.workType is not WorkTypeDef workType ||
            !IsAssignedToScanner(pawn, worker, workType) ||
            (checkShouldSkip && worker.ShouldSkip(pawn, forced: false)))
        {
            return false;
        }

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
            if (!checkCandidateList)
                return true;

            var candidates = worker.PotentialWorkThingsGlobal(pawn);
            return candidates?.Contains(thing) ?? worker.PotentialWorkThingRequest.Accepts(thing);
        }

        return giver.scanCells && worker.PotentialWorkCellsGlobal(pawn)?.Contains(target.Cell) == true;
    }
}
