using OptimalWork.Core;
using RimWorld;
using Verse;

namespace OptimalWork.RimWorld;

internal static class WorkerGuardrailSampler
{
    internal static WorkerNeedState SampleWorkerNeeds(Pawn pawn)
    {
        var mood = pawn.needs?.mood;
        double moodLevel = mood?.CurLevelPercentage ?? 0.5f;
        return new(
            pawn.needs?.rest?.CurLevelPercentage ?? 1f,
            !pawn.Awake(),
            SampleFoodLevel(pawn),
            mood is null ? 0.5 : moodLevel - (pawn.mindState?.mentalBreaker?.BreakThresholdMinor ?? 0f),
            mood is null ? 0 : mood.CurInstantLevelPercentage - moodLevel);
    }

    internal static double SampleFoodLevel(Pawn pawn) => pawn.needs?.food?.CurLevelPercentage ?? 1f;

    internal static bool HasEdibleFoodAvailable(Pawn pawn, Map map) =>
        pawn.Map == map && FoodUtility.TryFindBestFoodSourceFor(pawn, pawn,
            pawn.needs?.food?.Starving == true, out _, out _,
            canRefillDispenser: false, allowForbidden: false, allowCorpse: false,
            allowSociallyImproper: false, allowHarvest: false, ignoreReservations: false,
            calculateWantedStackCount: false, allowVenerated: false);

    internal static MoodRiskLevel SampleMoodRisk(Pawn pawn)
    {
        var breaker = pawn.mindState?.mentalBreaker;
        if (breaker is null || pawn.needs?.mood is null)
            return MoodRiskLevel.Stable;
        if (breaker.BreakExtremeIsImminent)
            return MoodRiskLevel.ExtremeBreakRisk;
        if (breaker.BreakMajorIsImminent)
            return MoodRiskLevel.MajorBreakRisk;
        return breaker.BreakMinorIsImminent ? MoodRiskLevel.MinorBreakRisk : MoodRiskLevel.Stable;
    }

    internal static TaskEnvironmentStress SampleEnvironmentStress(Map map, IntVec3 cell, bool involvesCorpse = false)
    {
        if (!cell.InBounds(map))
            return new(InvolvesCorpse: involvesCorpse);

        bool dark = map.glowGrid.GroundGlowAt(cell) < 0.3f;
        bool bloody = false;
        var things = cell.GetThingList(map);
        for (int i = 0; i < things.Count; i++)
        {
            var thing = things[i];
            if (thing is Corpse)
                return new(dark, IsBloody: true, InvolvesCorpse: true);
            if (thing is Filth && thing.def == ThingDefOf.Filth_Blood)
            {
                bloody = true;
                if (involvesCorpse)
                    break;
            }
        }

        return new(dark, bloody, involvesCorpse);
    }
}
