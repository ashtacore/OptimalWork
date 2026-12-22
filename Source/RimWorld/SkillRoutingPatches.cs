using System;
using OptimalWork.Core;
using RimWorld;
using Verse;

namespace OptimalWork.RimWorld;

internal static class SkillRoutingPatches
{
    internal readonly record struct BillScan(WorkGiver_DoBill? Scanner, IBillGiver? Giver, Pawn? Pawn);

    [ThreadStatic]
    private static BillScan currentBillScan;
    [ThreadStatic]
    private static bool checkingBillCandidates;

    internal static void AfterFrameEligibility(WorkGiver_Scanner __instance, Pawn __0, Thing __1, bool __2,
        bool __runOriginal, ref bool __result)
    {
        if (!__runOriginal || !__result)
            return;

        if (IsHeldForMeal(__instance, __0, __1, __2))
        {
            __result = false;
            return;
        }

        if (!__2 && __instance is WorkGiver_ConstructFinishFrames scanner &&
            __1 is Frame frame && SkillRoutingAdapter.ShouldDeferFrame(__0, frame, scanner))
        {
            __result = false;
        }
    }

    internal static void AfterHarvestEligibility(WorkGiver_Scanner __instance, Pawn __0, IntVec3 __1, bool __2,
        bool __runOriginal, ref bool __result)
    {
        if (__runOriginal && __result && !__2 && IsHeldForMeal(__instance, __0, __1.GetPlant(__0.Map), __2))
            __result = false;
    }

    private static bool IsHeldForMeal(WorkGiver_Scanner scanner, Pawn pawn, Thing? thing, bool forced) =>
        thing is { Map: { } map } &&
        map.GetComponent<OptimalWorkMapComponent>() is { } component &&
        component.Claims.IsTargetHeldByAnotherPawnForMeal(pawn.thingIDNumber,
            new(DispatchTargetKind.Thing, thing.thingIDNumber, 0, 0), Find.TickManager.TicksGame,
            component.ProbeLiveMeal, forced, scanner.def.emergency);

    internal static void AfterTendEligibility(WorkGiver_TendOther_Humanlike __instance, Pawn __0, Thing __1,
        bool __2, bool __runOriginal, ref bool __result)
    {
        if (__runOriginal && __result && __1 is Pawn patient &&
            SkillRoutingAdapter.ShouldDeferTend(__0, patient, __instance, __2 || FloatMenuMakerMap.makingFor == __0))
        {
            __result = false;
        }
    }

    internal static void BeforeBillScan(WorkGiver_DoBill __instance, Pawn __0, IBillGiver __1, bool __2,
        out BillScan __state)
    {
        __state = currentBillScan;
        currentBillScan = __2 || FloatMenuMakerMap.makingFor == __0 ? default : new(__instance, __1, __0);
    }

    internal static void RestoreBillScan(BillScan __state) => currentBillScan = __state;

    internal static void AfterBillEligibility(Bill __instance, Pawn p, bool __runOriginal, ref bool __result)
    {
        if (!__runOriginal || !__result || checkingBillCandidates ||
            currentBillScan.Scanner is not { } scanner || currentBillScan.Pawn != p ||
            currentBillScan.Giver is not Thing giver || __instance.billStack?.billGiver != currentBillScan.Giver)
        {
            return;
        }

        checkingBillCandidates = true;
        try
        {
            if (SkillRoutingAdapter.ShouldDeferBill(p, __instance, giver, scanner))
                __result = false;
        }
        finally
        {
            checkingBillCandidates = false;
        }
    }
}
