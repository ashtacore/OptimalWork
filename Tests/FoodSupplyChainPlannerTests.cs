using System;
using System.Linq;
using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class FoodSupplyChainPlannerTests
{
    private static readonly FoodSupplySnapshot Supply = new(24, 6, 0, 0, 0, true, true, false, null, true, true, true);
    private static readonly FoodWorkerSnapshot Cook = new(1, "Cook", 0, 0, true, true, true, true);
    private static readonly FoodWorkerSnapshot Butcher = new(2, "Butcher", 5, 0, false, true, false, false);
    private static readonly FoodWorkerSnapshot Hunter = new(3, "Hunter", 8, 0, false, false, true, false);

    public static void RawFoodAvailablePrioritizesCookingWithoutUnnecessaryHunting()
    {
        var plan = FoodSupplyChainPlanner.Plan(Supply with { RawCookableNutrition = 24 },
            [Target(1, FoodActionKind.CookMeal), Target(2, FoodActionKind.HuntMarkedPrey, 18, marked: true)],
            [Cook, Hunter], false, false);
        Require(plan.Actions.Single().ActionKind == FoodActionKind.CookMeal && plan.Alerts.Count == 0,
            "A day's ingredients should trigger cooking without hunting or a hunt alert.");
        Require(plan.MealRunwayHours == 6 && plan.UsableFoodRunwayHours == 30 && plan.NutritionShortfall == 0,
            "Ingredients extend usable runway without extending ready-meal runway.");

        var calm = FoodSupplyChainPlanner.Plan(Supply with { ReadyMealNutrition = 24, HasActiveCookBill = false },
            [], [], true, false);
        Require(!calm.IsCriticalShortage && calm.Actions.Count == 0 && calm.Alerts.Count == 0,
            "A full day of meals is calm even when cooking is unavailable.");
    }

    public static void LowRawFoodCoordinatesHuntButcherAndCookWithoutDoubleCounting()
    {
        var plan = FoodSupplyChainPlanner.Plan(
            Supply with { RawCookableNutrition = 3, UnbutcheredCorpseNutrition = 4, StandingCropNutritionReadyWithinHorizon = 2 },
            [Target(1, FoodActionKind.CookMeal), Target(5, FoodActionKind.ButcherCorpse),
             Target(8, FoodActionKind.HuntMarkedPrey, 9, marked: true),
             Target(9, FoodActionKind.HuntMarkedPrey, 8, marked: true)],
            [Cook, Butcher, Hunter], false, false);

        Require(plan.MealRunwayHours == 6 && plan.UsableFoodRunwayHours == 9 && plan.NutritionShortfall == 15,
            "Corpses and crops cover the hunting gap while remaining outside current usable nutrition.");
        Require(plan.Actions.Select(a => a.ActionKind).SequenceEqual(
            [FoodActionKind.CookMeal, FoodActionKind.ButcherCorpse, FoodActionKind.HuntMarkedPrey]),
            "Cook, butcher, and hunt should proceed in parallel with only one hunt needed.");
        Require(plan.Actions.Select(a => a.WorkerPawnId).Distinct().Count() == 3 &&
            plan.Actions.Select(a => a.TargetThingId).Distinct().Count() == 3,
            "No worker or target can be assigned twice across the chain.");
    }

    public static void BlockedCookingBillEmitsActionableAlert()
    {
        var plan = FoodSupplyChainPlanner.Plan(Supply with { RawCookableNutrition = 20, HasActiveCookBill = false },
            [Target(1, FoodActionKind.CookMeal)], [Cook], false, false);
        var alert = plan.Alerts.Single();
        Require(plan.Actions.Count == 0 && alert.Label.Contains("no active cooking bill", StringComparison.Ordinal) &&
            alert.Explanation.Contains("Enable a cooking bill", StringComparison.Ordinal) && alert.IsCritical,
            "Raw food and fewer than twelve hours of meals should produce a critical cooking bill alert.");
    }

    public static void ZeroMarkedPreyEmitsBlockerAlertWithoutAutoDesignatingByDefault()
    {
        var plan = FoodSupplyChainPlanner.Plan(Supply, [Target(1, FoodActionKind.HuntMarkedPrey, 20, safe: true)],
            [Hunter], false, false);
        Require(plan.Actions.Count == 0 &&
            plan.Alerts.Single().Label == "Food < 24h: no huntable animals marked",
            "Even safe prey needs player permission before the planner can designate it.");
    }

    public static void OptInAutoDesignateHuntSelectsOnlySafeNonRetaliatoryPrey()
    {
        var plan = FoodSupplyChainPlanner.Plan(Supply,
            [Target(1, FoodActionKind.HuntMarkedPrey, 40), Target(2, FoodActionKind.HuntMarkedPrey, 3, safe: true),
             Target(3, FoodActionKind.HuntMarkedPrey, 8, safe: true), Target(4, FoodActionKind.HuntMarkedPrey, 12, safe: true)],
            [], true, false);
        Require(plan.Actions.Select(a => a.TargetThingId).SequenceEqual([4, 3]) &&
            plan.Actions.All(a => a.ActionKind == FoodActionKind.AutoDesignateHunt) && plan.Alerts.Count == 0,
            "Two safe animals cover the gap with the fewest designations, even without an available worker.");
    }

    public static void OptimalHuntingActiveDefersMarkedHuntExecutionWhileKeepingCookAndButcher()
    {
        var plan = FoodSupplyChainPlanner.Plan(Supply with { RawCookableNutrition = 2, UnbutcheredCorpseNutrition = 3 },
            [Target(1, FoodActionKind.CookMeal), Target(5, FoodActionKind.ButcherCorpse),
             Target(8, FoodActionKind.HuntMarkedPrey, 13, marked: true)],
            [Cook, Butcher, Hunter], false, true);
        Require(plan.Actions.Select(a => a.ActionKind).SequenceEqual([FoodActionKind.CookMeal, FoodActionKind.ButcherCorpse]) &&
            plan.Alerts.Count == 0, "Marked prey covers the remaining gap while OptimalHunting owns the hunting jobs.");
    }

    public static void UnfueledStoveElevatesStoveRefuelBeforeStarvation()
    {
        var supply = Supply with
        {
            RawCookableNutrition = 20, HasOperationalStove = false, HasUnfueledStove = true, UnfueledStoveThingId = 4
        };
        var plan = FoodSupplyChainPlanner.Plan(supply,
            [Target(4, FoodActionKind.RefuelStove), Target(4, FoodActionKind.CookMeal)],
            [Cook, Cook with { PawnId = 2, CellX = 4 }], false, false);
        var action = plan.Actions.Single();
        Require(action.ActionKind == FoodActionKind.RefuelStove && action.WorkerPawnId == 2 &&
            action.Urgency == DispatchUrgency.Critical, "The closest eligible worker restores fuel before cooking.");

        var blocked = FoodSupplyChainPlanner.Plan(supply, [], [Cook], false, false);
        Require(blocked.Alerts.Single().Label == "Food < 24h: stove out of fuel or power",
            "A stove without a feasible refill needs an actionable alert.");
    }

    public static void DisallowedMealsStillTriggerShortage()
    {
        double meals = FoodDietBudget.ComputePermittedNutrition([12, 12], [(30, [])]);
        var plan = FoodSupplyChainPlanner.Plan(Supply with { ReadyMealNutrition = meals }, [], [], false, false);
        Require(plan.IsCriticalShortage && plan.NutritionShortfall == 24 && plan.Alerts.Count == 1,
            "A stockpile of meals excluded by every eater's diet must not hide a shortage.");
    }

    public static void MixedDietsShareStacksWithoutDoubleSpending()
    {
        double sharedOnly = FoodDietBudget.ComputePermittedNutrition([10, 10], [(10, [0, 1])]);
        double withRestrictedMeals = FoodDietBudget.ComputePermittedNutrition([10, 10], [(10, [0, 1]), (15, [0])]);
        double restrictedOnly = FoodDietBudget.ComputePermittedNutrition([10, 10], [(15, [0])]);
        Require(sharedOnly == 10 && withRestrictedMeals == 20 && restrictedOnly == 10,
            "Share the flexible stack once and assign restricted food only up to its compatible eater's demand.");
    }

    public static void ActiveBillsThatExcludeAvailableIngredientsEmitBlockers()
    {
        var plan = FoodSupplyChainPlanner.Plan(Supply with
        {
            RawCookableNutrition = 4,
            UnbutcheredCorpseNutrition = 14,
            HasFeasibleCookBill = false,
            HasFeasibleButcherBill = false
        }, [Target(1, FoodActionKind.CookMeal), Target(5, FoodActionKind.ButcherCorpse)],
            [Cook, Butcher], false, false);
        Require(plan.Actions.Count == 0 &&
            plan.Alerts.Select(alert => alert.Label).SequenceEqual(
                ["Food < 24h: no cooking bill can use the available ingredients",
                 "Food < 24h: no butcher bill can use the available carcasses"]) &&
            plan.Alerts.All(alert => alert.Explanation.Contains("ingredient filters and radius", StringComparison.Ordinal)),
            "An active bill that cannot use the available rice or carcass must tell the player how to unblock it.");
    }

    public static void MarkedPreyWithoutAnEligibleHunterBlocksNewDesignations()
    {
        var plan = FoodSupplyChainPlanner.Plan(Supply,
            [Target(1, FoodActionKind.HuntMarkedPrey, 12, marked: true), Target(2, FoodActionKind.AutoDesignateHunt, 20, safe: true)],
            [Hunter], true, false, 24, (_, _, _) => false);
        Require(plan.Actions.Count == 0 && plan.Alerts.Single().Label == "Food < 24h: marked prey cannot be hunted" &&
            plan.Alerts.Single().Explanation.Contains("hunting weapon", StringComparison.Ordinal),
            "An inaccessible or unstaffed hunt should explain the staffing problem and never add more designations.");
    }

    public static void InProgressHuntCountsWithoutASecondHunter()
    {
        var plan = FoodSupplyChainPlanner.Plan(Supply,
            [Target(1, FoodActionKind.HuntMarkedPrey, 18, marked: true) with { HuntInProgress = true }],
            [], false, false);
        Require(plan.Actions.Count == 0 && plan.Alerts.Count == 0,
            "A marked animal already being hunted covers its part of the gap without another hunter.");
    }

    public static void CoveredHuntingGapDoesNotChangeCookSelection()
    {
        var supply = Supply with { RawCookableNutrition = 3 };
        var stove = Target(1, FoodActionKind.CookMeal);
        var activeHunt = Target(8, FoodActionKind.HuntMarkedPrey, 15, marked: true) with { HuntInProgress = true };
        FoodWorkerSnapshot[] cooks = [Cook with { CellX = 1 }, Cook with { PawnId = 4, CellX = 3, CanHunt = false }];

        var baseline = FoodSupplyChainPlanner.Plan(supply, [stove, activeHunt], cooks, false, false);
        var withExtraPrey = FoodSupplyChainPlanner.Plan(supply,
            [stove, activeHunt, Target(9, FoodActionKind.HuntMarkedPrey, 10, marked: true)], cooks, false, false);

        Require(baseline.Actions.Single() is { ActionKind: FoodActionKind.CookMeal, WorkerPawnId: 1 } &&
            withExtraPrey.Actions.SequenceEqual(baseline.Actions) && withExtraPrey.Alerts.Count == 0,
            "Extra marked prey should neither displace the closer cook nor schedule another hunt.");
    }

    public static void PartiallyCoveredHuntingGapAsksForMoreMarkedPrey()
    {
        var plan = FoodSupplyChainPlanner.Plan(Supply,
            [Target(1, FoodActionKind.HuntMarkedPrey, 10, marked: true)], [Hunter], false, false);
        Require(plan.Actions.Single().TargetThingId == 1 &&
            plan.Alerts.Single().Label == "Food < 24h: more marked prey needed",
            "A partial hunting supply should request more marks while still scheduling the existing hunt.");
    }

    public static void NearMatureOutdoorCropForecastSurvivesMidnight()
    {
        var supply = Supply with { ReadyMealNutrition = 6 };
        FoodSupplyChainPlan PlanWithLight(double localLight, bool roofed, double temperature)
        {
            bool ready = CropGrowthForecast.ReachesMaturityWithinDay(0.94, 5, 1, temperature, roofed, localLight, 1);
            return FoodSupplyChainPlanner.Plan(supply with { StandingCropNutritionReadyWithinHorizon = ready ? 18 : 0 },
                [], [], false, false);
        }

        Require(PlanWithLight(1, false, 1).Alerts.Count == 0 && PlanWithLight(0, false, 1).Alerts.Count == 0 &&
            PlanWithLight(0, true, 1).Alerts.Count == 1 && PlanWithLight(0, false, 0).Alerts.Count == 1,
            "The same field covers tomorrow's gap at noon and midnight, but darkness under a roof and freezing halt growth.");
    }

    public static void CookingLeavesTheOnlyHunterAvailableForParallelWork()
    {
        var plan = FoodSupplyChainPlanner.Plan(
            Supply with { RawCookableNutrition = 3, UnbutcheredCorpseNutrition = 4 },
            [Target(1, FoodActionKind.CookMeal), Target(5, FoodActionKind.ButcherCorpse),
             Target(8, FoodActionKind.HuntMarkedPrey, 11, marked: true)],
            [Cook with { CellX = 1, CanButcher = false, CanRefuel = false },
             Cook with { PawnId = 4, CellX = 3, CanButcher = false, CanHunt = false, CanRefuel = false },
             Butcher], false, false);
        Require(plan.Actions.Select(action => (action.ActionKind, action.WorkerPawnId)).SequenceEqual(
            [(FoodActionKind.CookMeal, 4), (FoodActionKind.ButcherCorpse, 2), (FoodActionKind.HuntMarkedPrey, 1)]),
            "A farther cook-only pawn frees the closer cross-trained cook to hunt while a third pawn butchers.");
    }

    public static void SpareUnfueledStoveDoesNotChangeCookOrDelayHunt()
    {
        var supply = Supply with { RawCookableNutrition = 3 };
        var cookTarget = Target(1, FoodActionKind.CookMeal);
        var prey = Target(8, FoodActionKind.HuntMarkedPrey, 15, marked: true);
        var firstCook = Cook with { CanButcher = false };
        var secondCook = firstCook with { PawnId = 4, CanRefuel = false };
        FoodWorkerSnapshot[] workers = [firstCook, secondCook];

        var baseline = FoodSupplyChainPlanner.Plan(supply, [cookTarget, prey], workers, false, false);
        var withSpareStove = FoodSupplyChainPlanner.Plan(supply,
            [cookTarget, prey, Target(5, FoodActionKind.RefuelStove)], workers, false, false);

        Require(baseline.Actions.Select(action => (action.ActionKind, action.WorkerPawnId)).SequenceEqual(
            [(FoodActionKind.CookMeal, firstCook.PawnId), (FoodActionKind.HuntMarkedPrey, secondCook.PawnId)]),
            "Equally ranked cooks should break the tie by pawn ID and still staff the hunt in the same pass.");
        Require(withSpareStove.Actions.SequenceEqual(baseline.Actions),
            "An unused spare stove should neither change which pawn cooks nor delay the hunt.");
    }

    private static FoodTargetSnapshot Target(int id, FoodActionKind kind, double nutrition = 0,
        bool marked = false, bool safe = false) => new(id, $"Target {id}", id, 0, kind, nutrition, marked, safe);
}
