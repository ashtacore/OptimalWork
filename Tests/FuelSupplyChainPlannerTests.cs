using System;
using System.Collections.Generic;
using System.Linq;
using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class FuelSupplyChainPlannerTests
{
    internal static void AvailableWoodSchedulesDirectRefuelWithoutCuttingTrees()
    {
        var plan = FuelSupplyChainPlanner.Plan(Forecast(allocated: 20),
            [new(10, "Oak", 1, 0, 25, true)], [],
            [Worker(1, 7), Worker(2, 2)], false);

        Require(plan.Actions.Single() is
            { ActionKind: FuelChainActionKind.RefuelDevice, TargetThingId: 50, WorkerPawnId: 2 },
            "The closest refuel worker should refill the generator without cutting a tree.");
        Require(plan.Alerts.Count == 0, "Covered fuel demand should produce no blocker.");
    }

    internal static void ShortfallCutsMinimalMarkedTreesNeededForHospitalGenerator()
    {
        var plan = FuelSupplyChainPlanner.Plan(Forecast(shortfall: 20),
            [new(12, "Far pine", 8, 0, 12, true), new(10, "Oak", 1, 0, 12, true),
             new(13, "Unmarked pine", 0, 0, 30, false), new(11, "Pine", 3, 0, 10, true)], [],
            [Worker(1, 1), Worker(2, 3), Worker(3, 8)], false);

        Require(plan.Actions.Select(a => a.TargetThingId).SequenceEqual([10, 11]) &&
            plan.Actions.All(a => a.ActionKind == FuelChainActionKind.CutMarkedTree &&
                a.Urgency == DispatchUrgency.Critical) &&
            plan.Actions.Select(a => a.WorkerPawnId).Distinct().Count() == 2 && plan.Alerts.Count == 0,
            "Cut only the closest marked trees needed to sustain the hospital, with one assignment per cutter.");
    }

    internal static void ZeroMarkedTreesEmitsBlockerAlertWithoutAutoDesignatingByDefault()
    {
        var plan = FuelSupplyChainPlanner.Plan(Forecast(shortfall: 10),
            [new(10, "Oak", 1, 0, 25, false)], [], [Worker(1, 1)], false);

        Require(plan.Actions.Count == 0, "Unmarked trees must be left alone by default.");
        var alert = plan.Alerts.Single();
        Require(alert.IsCritical && alert.FocusThingId == 50 &&
            alert.Label.Contains("no trees marked", StringComparison.OrdinalIgnoreCase) &&
            alert.Explanation.Contains("Mark more mature trees", StringComparison.Ordinal),
            "The critical blocker should focus the generator and tell the player to mark trees.");
    }

    internal static void OptInAutoDesignateTreesSelectsOnlyMinimalMatureTrees()
    {
        var plan = FuelSupplyChainPlanner.Plan(Forecast(shortfall: 20),
            [new(10, "Marked oak", 1, 0, 10, true), new(11, "Mature pine", 3, 0, 10, false),
             new(12, "Mature oak", 7, 0, 15, false)], [],
            [Worker(1, 1), Worker(2, 3), Worker(3, 7)], true);

        Require(plan.Actions.Select(a => (a.ActionKind, a.TargetThingId)).SequenceEqual(
            [(FuelChainActionKind.CutMarkedTree, 10), (FuelChainActionKind.AutoDesignateTree, 11)]) &&
            plan.Alerts.Count == 0,
            "Opt-in should mark only enough mature trees to supplement the existing designations.");
    }

    internal static void ChemfuelShortfallSchedulesRefineryBatchOrEmitsUnpoweredBlockerAlert()
    {
        var forecast = Forecast("Chemfuel", shortfall: 20);
        var refinery = new RefineryCandidateSnapshot(60, "Refinery", 10, 0, "Chemfuel", 35, 70, true, true, true, null);
        FuelWorkerSnapshot[] workers = [Worker(1, 2), Worker(2, 9)];
        var plan = FuelSupplyChainPlanner.Plan(forecast, [], [refinery], workers, false);
        Require(plan.Actions.Single() is
            { ActionKind: FuelChainActionKind.RefineChemfuel, TargetThingId: 60, WorkerPawnId: 2 } &&
            plan.Alerts.Count == 0, "A powered, supplied refinery should dispatch the closest qualified worker.");

        foreach (var (blocked, reason) in new[]
        {
            (refinery with { IsPowered = false }, "unpowered"),
            (refinery with { HasEligibleBill = false }, "no eligible bill"),
            (refinery with { HasUncommittedIngredients = false }, "insufficient uncommitted ingredients")
        })
        {
            plan = FuelSupplyChainPlanner.Plan(forecast, [], [blocked], workers, false);
            Require(plan.Actions.Count == 0 && plan.Alerts.Single() is { FocusThingId: 60, IsCritical: true } alert &&
                alert.Label.Contains(reason, StringComparison.OrdinalIgnoreCase),
                $"A blocked refinery must report {reason} and remain out of the dispatch plan.");
        }
    }

    internal static void DisabledAutoRefuelEmitsWarningWithoutBypassingPlayerSetting()
    {
        var plan = FuelSupplyChainPlanner.Plan(Forecast(allocated: 10, shortfall: 10, blocked: true),
            [new(10, "Oak", 1, 0, 15, true)], [], [Worker(1, 2), Worker(2, 3)], true);

        Require(plan.Actions.Count == 0 && plan.Alerts.Single().Label.Contains("auto-refuel disabled", StringComparison.Ordinal),
            "The planner should warn about disabled auto-refuel without assigning fuel work to that device.");
    }

    private static FuelWorkerSnapshot Worker(int id, int x) => new(id, $"Colonist {id}", x, 0, true, true, true);

    private static FuelPowerForecast Forecast(string fuel = "WoodLog", int allocated = 0, int shortfall = 0, bool blocked = false)
    {
        var projection = new ConsumerFuelProjection(50, "Hospital generator", fuel, 0, 0, 4, 24,
            allocated + shortfall, allocated, shortfall, true, blocked, allocated > 0,
            DispatchUrgency.Critical, "Critical service has four hours of fuel.");
        var totals = new Dictionary<string, int> { [fuel] = shortfall };
        return new([projection], totals, totals);
    }
}
