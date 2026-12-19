using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class BillDemandEvaluatorTests
{
    public static void TargetDemandStopsAtThePauseThreshold()
    {
        Require(BillDemandEvaluator.HasTargetDemand(9, 10, true, false, 4) &&
            !BillDemandEvaluator.HasTargetDemand(10, 10, true, false, 4),
            "An unpaused target bill should stop contributing demand as soon as its target is reached.");
    }

    public static void PausedTargetDemandReturnsAtTheResumeThreshold()
    {
        Require(!BillDemandEvaluator.HasTargetDemand(5, 10, true, true, 4) &&
            BillDemandEvaluator.HasTargetDemand(4, 10, true, true, 4) &&
            BillDemandEvaluator.HasTargetDemand(5, 10, false, true, 4),
            "A paused bill should contribute demand at the inclusive resume threshold or when pausing is disabled.");
    }

    public static void SharedCampfireDemandFollowsLiveRecipeRestrictions()
    {
        var vanillaCampfire = new BillDemandByWorkType();
        vanillaCampfire.Add("Cooking");
        vanillaCampfire.Add("Hauling");
        Require(vanillaCampfire.CountFor("Cooking") == 1 && vanillaCampfire.CountFor("Hauling") == 1 &&
            vanillaCampfire.CountFor("Mortuary") == 0,
            "A meal bill should add only Cooking demand and a burn bill should add only Hauling demand.");

        var remappedCampfire = new BillDemandByWorkType();
        remappedCampfire.Add("Cooking");
        remappedCampfire.Add("Mortuary");
        Require(remappedCampfire.CountFor("Cooking") == 1 && remappedCampfire.CountFor("Mortuary") == 1 &&
            remappedCampfire.CountFor("Hauling") == 0,
            "When the burn giver and recipe are remapped, the burn bill should add demand to its new work type.");
    }

    public static void UnrestrictedBillContributesToEachMatchingWorkType()
    {
        var campfire = new BillDemandByWorkType();
        campfire.Add(null);
        campfire.Add("Cooking");
        Require(campfire.CountFor("Cooking") == 2 && campfire.CountFor("Mortuary") == 1,
            "A bill without a recipe restriction should contribute to each work type that can use the table.");
    }
}
