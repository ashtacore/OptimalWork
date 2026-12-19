using System;
using System.Linq;
using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class FoodSupplyChainPlannerTests
{
    private static readonly FoodSupplySnapshot Supply = new(24, 6, 0, 0, 0, true, true, false, null, true);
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

    private static FoodTargetSnapshot Target(int id, FoodActionKind kind, double nutrition = 0,
        bool marked = false, bool safe = false) => new(id, $"Target {id}", id, 0, kind, nutrition, marked, safe);
}
