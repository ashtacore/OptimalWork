using System;
using OptimalWork.Core;
using RimWorld;
using Verse;

namespace OptimalWork.RimWorld;

internal static class JobInterruptGuard
{
    internal static InterruptEvaluationInput Evaluate(
        Pawn pawn, DispatchOrder order, bool enabled, int tick, int lastInterruptTick, int cooldownTicks)
    {
        var job = pawn.CurJob;
        var def = job?.def;
        bool resumable = def is { playerInterruptible: true } && def != JobDefOf.Equip &&
            !def.defName.Contains("Swap", StringComparison.OrdinalIgnoreCase) &&
            !def.defName.Contains("Equip", StringComparison.OrdinalIgnoreCase) &&
            (def == JobDefOf.Mine || def == JobDefOf.Research || def == JobDefOf.Clean ||
             def == JobDefOf.SmoothFloor || def == JobDefOf.SmoothWall ||
             def == JobDefOf.CutPlant || def == JobDefOf.CutPlantDesignated || def == JobDefOf.Sow);

        return new InterruptEvaluationInput(
            enabled, order.Urgency, pawn.Drafted, pawn.InMentalState, job?.playerForced == true,
            pawn.jobs.jobQueue.Count > 0, resumable,
            pawn.needs?.food?.CurCategory is HungerCategory.UrgentlyHungry or HungerCategory.Starving ||
            pawn.needs?.rest?.CurCategory == RestCategory.Exhausted,
            tick, lastInterruptTick, cooldownTicks);
    }
}
