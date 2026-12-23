using System;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class JobInterruptGuard
{
    internal static InterruptEvaluationInput Evaluate(
        Pawn pawn, DispatchOrder order, bool enabled, int tick, int lastInterruptTick, int cooldownTicks)
    {
        var job = pawn.CurJob;
        var def = job?.def;
        bool canWakeForTriage = order.Category == AutomationCategory.MedicalTriage &&
            order.Urgency == DispatchUrgency.LifeOrDeath && def == JobDefOf.LayDown &&
            job is { restUntilHealed: false } && !pawn.Awake();
        bool resumable = def is { playerInterruptible: true } &&
            (def == JobDefOf.Mine || def == JobDefOf.Research || def == JobDefOf.Clean ||
             def == JobDefOf.SmoothFloor || def == JobDefOf.SmoothWall ||
             def == JobDefOf.CutPlant || def == JobDefOf.CutPlantDesignated || def == JobDefOf.Sow ||
             canWakeForTriage);

        return new InterruptEvaluationInput(
            enabled, order.Urgency, GetProtection(pawn, job), resumable,
            pawn.needs?.food?.CurCategory is HungerCategory.UrgentlyHungry or HungerCategory.Starving ||
            (!canWakeForTriage && pawn.needs?.rest?.CurCategory == RestCategory.Exhausted) ||
            (order.Category != AutomationCategory.MedicalTriage &&
             WorkerGuardrailSampler.IsSleepingLowRest(pawn)),
            tick, lastInterruptTick, cooldownTicks);
    }

    internal static bool CanManuallyStop(Pawn pawn, ActiveDispatchClaim claim)
    {
        if (pawn.CurJob is not { } current)
            return false;

        var queue = pawn.jobs.jobQueue;
        int count = queue.Count;
        var first = count == 1 ? queue[0].job : null;
        if (current.loadID != claim.ActiveJobId &&
            ((current.def != JobDefOf.HaulToCell && current.def != JobDefOf.HaulToContainer) ||
             first is null || !first.def.allowOpportunisticPrefix || IsProtectedJob(first)))
            return false;

        return EmergencyInterruptPolicy.CanManuallyStop(claim, current.loadID, count, first?.loadID,
            first?.playerForced == true, GetProtection(pawn, current, ignoreQueue: true));
    }

    private static JobStopProtection GetProtection(Pawn pawn, Job? job, bool ignoreQueue = false) =>
        new(pawn.Drafted, pawn.InMentalState, job?.playerForced == true,
            (!ignoreQueue && pawn.jobs.jobQueue.Count > 0) || pawn.mindState.priorityWork.IsPrioritized,
            job is not null && IsProtectedJob(job));

    internal static bool IsProtectedJob(Job job)
    {
        var def = job.def;
        return !def.playerInterruptible ||
            def == JobDefOf.TendPatient || def == JobDefOf.TendEntity || def == JobDefOf.Rescue ||
            def == JobDefOf.TakeWoundedPrisonerToBed || def == JobDefOf.TakeToBedToOperate ||
            def == JobDefOf.BeatFire ||
            def == JobDefOf.ExtinguishSelf || def == JobDefOf.ExtinguishFiresNearby ||
            (def == JobDefOf.DoBill &&
                (job.bill is Bill_Medical || job.bill?.recipe?.IsSurgery == true ||
                 job.targetA.Thing is Pawn)) ||
            def == JobDefOf.Equip ||
            def.defName.Contains("Swap", StringComparison.OrdinalIgnoreCase) ||
            def.defName.Contains("Equip", StringComparison.OrdinalIgnoreCase);
    }
}
