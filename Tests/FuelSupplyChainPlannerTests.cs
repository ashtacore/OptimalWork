using System;
using System.Collections.Generic;
using System.Linq;
using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class FuelSupplyChainPlannerTests
{
    internal static void QueuedRefuelIgnoresStoneChunkCarryLimit()
    {
        int units = FuelSupplyChainPlanner.EstimatePendingRefuelUnits(isCurrentJob: false,
            carriedUnits: 0, carriedCapacity: 1, reservedUnits: 22, pickupCapacity: 75, jobCount: -1,
            fullRefillItems: 44);

        Require(units == 22, "A hauled stone chunk must not cap a queued refuel's reserved wood pickup.");
    }

    internal static void QueuedRefuelIgnoresSeparatelyHauledLogs()
    {
        int units = FuelSupplyChainPlanner.EstimatePendingRefuelUnits(isCurrentJob: false,
            carriedUnits: 12, carriedCapacity: 75, reservedUnits: 22, pickupCapacity: 75, jobCount: 30,
            fullRefillItems: 44);

        Require(units == 22, "Separately hauled logs must not increase a queued refuel's reserved wood pickup.");
    }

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
        var refinery = Bill(60, "wood", (1, Wood(200, 70)), (2, Wood(200, 70)));
        FuelWorkerSnapshot[] workers = [Worker(1, 2), Worker(2, 9)];
        var plan = FuelSupplyChainPlanner.Plan(forecast, [], [refinery], workers, false);
        Require(plan.Actions.Single() is
            { ActionKind: FuelChainActionKind.RefineChemfuel, TargetThingId: 60, WorkerPawnId: 2 } &&
            plan.Alerts.Count == 0, "A powered, supplied refinery should dispatch the closest qualified worker.");

        foreach (var (blocked, reason) in new[]
        {
            (refinery with { IsPowered = false }, "unpowered"),
            (refinery with { BillLoadId = null }, "no eligible bill"),
            (refinery with { IngredientsByWorker = new Dictionary<int, IReadOnlyList<RefineryIngredient>>() }, "insufficient uncommitted ingredients")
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

    internal static void HighCampfireShortageDoesNotAutoDesignateTrees()
    {
        var forecast = Forecast(shortfall: 5);
        forecast = forecast with { Consumers = [forecast.Consumers[0] with
            { Label = "Campfire", IsCriticalThreat = false, Urgency = DispatchUrgency.High }] };

        var plan = FuelSupplyChainPlanner.Plan(forecast, [new(10, "Oak", 1, 0, 25, false)], [], [Worker(1, 1)], true);

        Require(plan.Actions.Count == 0 && plan.Alerts.Single() is { IsCritical: false },
            "A noncritical campfire must report its shortage without designating an unmarked tree.");
    }

    internal static void ZeroUsableWoodFallsThroughToTreesOrBlocker()
    {
        var consumer = new FuelConsumerSnapshot(50, "Generator", "WoodLog", 0, 0, 0, 75, 22, 20, true, true,
            FuelConsumptionKind.Continuous, 1, false, 0, true, -1, 0);
        var forecast = FuelPowerForecaster.Evaluate([consumer], [], [new("WoodLog", 0)]);

        var withTree = FuelSupplyChainPlanner.Plan(forecast, [new(10, "Oak", 1, 0, 25, true)], [], [Worker(1, 1)], false);
        var withoutTree = FuelSupplyChainPlanner.Plan(forecast, [], [], [Worker(1, 1)], false);

        Require(withTree.Actions.Single().ActionKind == FuelChainActionKind.CutMarkedTree && withTree.Alerts.Count == 0 &&
            withoutTree.Actions.Count == 0 && withoutTree.Alerts.Single().IsCritical,
            "A sealed stockpile contributes zero usable logs and must not suppress cutting or the blocker.");
    }

    internal static void FullRefillDebitsSharedStockBeforeSecondGenerator()
    {
        var forecast = Pair(Forecast(allocated: 22), Forecast(allocated: 22), ("WoodLog", 44));
        forecast = forecast with { Consumers = forecast.Consumers.Select(p => p with { FullRefillItems = 75 }).ToArray() };

        var plan = FuelSupplyChainPlanner.Plan(forecast, [], [], [Worker(1, 1), Worker(2, 2)], false);

        Require(plan.Actions.Single() is { ActionKind: FuelChainActionKind.RefuelDevice, TargetThingId: 50 } &&
            plan.Alerts.Single().FocusThingId == 51,
            "The first empty generator can take the entire 44-log stack, exposing the second generator's shortage.");
    }

    internal static void CompatiblePickupDebitsActualFuelAfterEarlierCommitment()
    {
        var first = new FuelConsumerSnapshot(50, "A-only generator", "A", 0, 0, 5, 10, 10, 4, true, true,
            FuelConsumptionKind.Continuous, 1, false, 0, true, -1, 0, FullRefillItems: 5);
        var second = first with
        {
            ThingId = 51, Label = "Multi-fuel generator", AutoRefuelThresholdFuel = 5, CompatibleFuelDefNames = ["A", "B"]
        };
        var forecast = FuelPowerForecaster.Evaluate([first, second], [], [new("A", 10), new("B", 9)]);
        Require(forecast.Consumers[1].FuelDefName == "B",
            "The forecast should prefer nine B to the five A left after the first commitment.");

        FuelSupplyChainPlan Plan(FuelPowerForecast input, int pickupId) =>
            FuelSupplyChainPlanner.Plan(input, [], [], [Worker(1, 1)], false, 0, null, null,
                (_, target) => target == 51 ? new([pickupId], "A") : null, null,
                (_, fuel) => fuel == "A" ? [new(100, 5), new(101, 5)] : [new(102, 9)]);

        var plan = Plan(forecast, 101);
        Require(plan.Actions.Single() is
            { ActionKind: FuelChainActionKind.RefuelDevice, TargetThingId: 51, WorkerPawnId: 1, FuelDefName: "A" } &&
            plan.Alerts.Count == 0, "The worker should dispatch the remaining five A without a shortage.");
        Require(Plan(forecast, 100).Actions.Count == 0,
            "The nearby pickup cannot use the stack already committed to the first generator.");

        var probes = forecast with
        {
            Consumers = [.. forecast.Consumers,
                Forecast("A", allocated: 1).Consumers[0] with { ThingId = 52, HoursRemaining = 18, ReadyForRefuelNow = false },
                Forecast("B", allocated: 9).Consumers[0] with { ThingId = 53, HoursRemaining = 18, ReadyForRefuelNow = false }]
        };
        var withProbes = Plan(probes, 101);
        Require(withProbes.Actions.Single().FuelDefName == "A" && withProbes.Alerts.Single().FocusThingId == 52,
            "The two generators exhaust A while leaving all nine B available to later consumers.");
    }

    internal static void StaleCompatibleForecastReservesFuelAboveRefillThreshold()
    {
        var first = new FuelConsumerSnapshot(50, "First generator", "A", 0, 0, 5, 10, 10, 5, true, true,
            FuelConsumptionKind.Continuous, 1, false, 0, true, -1, 0, FullRefillItems: 5,
            CompatibleFuelDefNames: ["A", "WoodLog"]);
        var second = first with { ThingId = 51, Label = "Second generator", AutoRefuelThresholdFuel = 4 };
        var forecast = FuelPowerForecaster.Evaluate([first, second], [], [new("A", 10), new("WoodLog", 9)]);
        Require(forecast.Consumers[0] is { FuelDefName: "A", AllocatedStock: 5, ReadyForRefuelNow: true,
                IsCriticalThreat: true } &&
            forecast.Consumers[1] is { FuelDefName: "WoodLog", AllocatedStock: 5, ReadyForRefuelNow: false,
                IsCriticalThreat: true },
            "The forecast should allocate five units to each critical generator, with only the first ready.");

        FuelSupplyChainPlan Plan(FuelPowerForecast input) => FuelSupplyChainPlanner.Plan(input,
            [new(10, "Oak", 1, 0, 25, true), new(11, "Pine", 2, 0, 25, false)], [],
            [Worker(1, 1), Worker(2, 2)], true, 0, null, null,
            (_, target) => target == 50 ? new([102], "WoodLog") : null, null,
            (consumer, fuel) => fuel == "WoodLog" ? [new(102, 5), new(103, 4)] :
                consumer.ThingId == 52 ? [new(100, 5)] : [new(100, 5), new(101, 5)]);

        var plan = Plan(forecast);
        Require(plan.Actions.Single() is
            { ActionKind: FuelChainActionKind.RefuelDevice, TargetThingId: 50, FuelDefName: "WoodLog" } &&
            plan.Alerts.Count == 0,
            "The first generator should refill with wood while the second reserves A without tree work or blockers.");

        var withProbe = Plan(forecast with
        {
            Consumers = [.. forecast.Consumers, Forecast("A", allocated: 5).Consumers[0] with
                { ThingId = 52, HoursRemaining = 18, ReadyForRefuelNow = false }]
        });
        Require(withProbe.Actions.Count == 1 && withProbe.Alerts.Single() is { FocusThingId: 52, Key: "fuel:52:refinery" },
            "A later consumer that can reach only the second generator's reserved stack cannot reuse its five A.");
    }

    internal static void RefuelAndRefineriesShareWoodBudget()
    {
        var mixedDemand = Pair(Forecast(allocated: 22), Forecast("Chemfuel", shortfall: 5), ("WoodLog", 70));
        mixedDemand = mixedDemand with { Consumers = [mixedDemand.Consumers[0] with { FullRefillItems = 44 }, mixedDemand.Consumers[1]] };
        var workers = new[] { Worker(1, 1), Worker(2, 9) };
        var bill = Bill(60, "wood-1", (2, Wood(200, 70)));
        var mixed = FuelSupplyChainPlanner.Plan(mixedDemand, [], [bill], workers, false);

        Require(mixed.Actions.Single().ActionKind == FuelChainActionKind.RefuelDevice && mixed.Alerts.Single().FocusThingId == 60,
            "A wood bill cannot spend logs already committed to a refill.");

        var twoBatches = Pair(Forecast("Chemfuel", shortfall: 35), Forecast("Chemfuel", shortfall: 5), ("WoodLog", 70));
        var competing = FuelSupplyChainPlanner.Plan(twoBatches, [],
            [bill, Bill(61, "wood-2", (1, Wood(200, 70)))], workers, false);

        Require(competing.Actions.Single().ActionKind == FuelChainActionKind.RefineChemfuel && competing.Alerts.Count == 1,
            "Two refineries cannot each promise a batch using the same 70-log stack.");

        var sharedStack = FuelSupplyChainPlanner.Plan(twoBatches with { AvailableStock = null }, [],
            [bill, Bill(61, "wood-2", (1, Wood(200, 70)))], workers, false);
        Require(sharedStack.Actions.Count == 1 && sharedStack.Alerts.Count == 1,
            "The same stack cannot back two refinery jobs even when there is no wood-fueled device on the map.");
    }

    internal static void OrganicBillsRespectSharedColonistFoodReserve()
    {
        var demand = Pair(Forecast("Chemfuel", shortfall: 35), Forecast("Chemfuel", shortfall: 5));
        RefineryBillCandidate[] bills =
        [
            Bill(60, "organics-1", (1, new(200, "Corn", 40, 40, 0.1))),
            Bill(61, "organics-2", (2, new(201, "Corn", 40, 40, 0.1)))
        ];
        var workers = new[] { Worker(1, 9), Worker(2, 8) };

        var blocked = FuelSupplyChainPlanner.Plan(demand, [], bills, workers, false, surplusFoodNutrition: 3);
        var oneBatch = FuelSupplyChainPlanner.Plan(demand, [], bills, workers, false, surplusFoodNutrition: 7);

        Require(blocked.Actions.Count == 0 && blocked.Alerts.Count == 2 &&
            oneBatch.Actions.Single().ActionKind == FuelChainActionKind.RefineChemfuel && oneBatch.Alerts.Count == 1,
            "Only nutrition above the protected reserve may fund bills, and every planned batch spends that surplus.");
    }

    internal static void SurplusTreeYieldCoversNextConsumer()
    {
        var forecast = Pair(Forecast(shortfall: 5), Forecast(shortfall: 5));
        var plan = FuelSupplyChainPlanner.Plan(forecast,
            [new(10, "Oak", 1, 0, 25, true), new(11, "Pine", 2, 0, 25, false)], [],
            [Worker(1, 1), Worker(2, 2)], true);

        Require(plan.Actions.Single() is { ActionKind: FuelChainActionKind.CutMarkedTree, TargetThingId: 10 } &&
            plan.Alerts.Count == 0, "A second device must share the remaining wood from the first cut.");
    }

    internal static void SurplusRefineryOutputCoversNextConsumer()
    {
        var forecast = Pair(Forecast("Chemfuel", shortfall: 5), Forecast("Chemfuel", shortfall: 5));
        var plan = FuelSupplyChainPlanner.Plan(forecast, [],
            [Bill(60, "wood", (1, Wood(200, 70)))], [Worker(1, 9)], false);

        Require(plan.Actions.Single().ActionKind == FuelChainActionKind.RefineChemfuel && plan.Alerts.Count == 0,
            "The 35 chemfuel from one batch covers both 5-unit shortages without another batch or a false blocker.");
    }

    internal static void InaccessibleMarkedTreeDoesNotCoverShortage()
    {
        var tree = new TreeCandidateSnapshot(10, "Oak", 1, 0, 25, true) { HasAnyEligibleCutter = false };
        var plan = FuelSupplyChainPlanner.Plan(Forecast(shortfall: 5), [tree], [], [Worker(1, 1)], false);

        Require(plan.Actions.Count == 0 && plan.Alerts.Single().Explanation.Contains("reach", StringComparison.Ordinal),
            "The blocker should identify access or cutter eligibility when a marked tree cannot be cut.");
    }

    internal static void RefineryCannotBorrowWorkerOrIngredientsFromAnotherBill()
    {
        var stockedBill = Bill(60, "stocked", (2, Wood(200, 70)));
        var workerBill = Bill(60, "assigned");
        var plan = FuelSupplyChainPlanner.Plan(Forecast("Chemfuel", shortfall: 5), [],
            [stockedBill, workerBill], [Worker(1, 9)], false);

        Require(plan.Actions.Count == 0 && plan.Alerts.Single().FocusThingId == 60,
            "A worker eligible only for the unsupplied bill cannot use the stocked bill's ingredients.");

        var staffed = FuelSupplyChainPlanner.Plan(Forecast("Chemfuel", shortfall: 5), [],
            [stockedBill, workerBill], [Worker(1, 9), Worker(2, 3)], false);
        Require(staffed.Actions.Single() is { WorkerPawnId: 2, BillLoadId: "stocked" },
            "The farther worker should receive the specific bill they can run with its available ingredients.");
    }

    private static RefineryIngredient Wood(int id, int count) => new(id, "WoodLog", count, count, 0);

    internal static void SplitStacksCoverRefillWithoutStartingTreeWork()
    {
        var forecast = Forecast(allocated: 22);
        forecast = forecast with
        {
            Consumers = [forecast.Consumers[0] with { FullRefillItems = 75 }],
            AvailableStock = new Dictionary<string, int> { ["WoodLog"] = 75 }
        };
        TreeCandidateSnapshot[] trees = [new(10, "Oak", 1, 0, 25, true), new(11, "Pine", 2, 0, 25, false)];
        FuelStockStack[] stacks = [new(100, 5), new(101, 70)];
        var workers = new[] { Worker(1, 1), Worker(2, 2) };

        var plan = FuelSupplyChainPlanner.Plan(forecast, trees, [], workers, true, 0, null, null,
            (_, _) => new([100]), null, (_, _) => stacks);
        Require(plan.Actions.Single() is { ActionKind: FuelChainActionKind.RefuelDevice } && plan.Alerts.Count == 0,
            "The five-log pickup and seventy additional reachable logs cover the generator without tree work or a blocker.");

        var competing = forecast with
        {
            Consumers = [forecast.Consumers[0], forecast.Consumers[0] with { ThingId = 51 }]
        };
        plan = FuelSupplyChainPlanner.Plan(competing, trees, [], workers, true, 0, null, null,
            (_, target) => target == 50 ? new([100]) : new([101]), null, (_, _) => stacks);
        Require(plan.Actions.Count == 2 && plan.Actions[1] is { ActionKind: FuelChainActionKind.CutMarkedTree },
            "The first generator's full refill reserves both stacks against the competing generator.");
    }

    internal static void DisjointAllowedAreasRequireTreesOrBlocker()
    {
        var forecast = Forecast(allocated: 22);
        var workers = new[] { Worker(1, 1) with { PawnName = "Alice" }, Worker(2, 2) with { PawnName = "Bob" } };
        bool ReachesLogs(int pawn) => pawn == 1;
        bool ReachesGenerator(int pawn) => pawn == 2;
        var reachableStock = workers.Where(w => ReachesLogs(w.PawnId) && ReachesGenerator(w.PawnId))
            .Select(_ => new FuelStockStack(100, 22)).ToArray();

        FuelSupplyChainPlan Plan(TreeCandidateSnapshot[] trees) => FuelSupplyChainPlanner.Plan(
            forecast, trees, [], workers, false, 0,
            (kind, pawn, _, _) => kind == FuelChainActionKind.CutMarkedTree ? ReachesGenerator(pawn) :
                ReachesLogs(pawn) && ReachesGenerator(pawn),
            null, (_, _) => null, null, (_, _) => reachableStock);

        var blocked = Plan([]);
        Require(blocked.Actions.Count == 0 && blocked.Alerts.Single().FocusThingId == 50,
            "Stock Alice can reach must not cover a generator that only Bob can reach.");
        var supplied = Plan([new(10, "Oak", 1, 0, 25, true)]);
        Require(supplied.Actions.Single() is { ActionKind: FuelChainActionKind.CutMarkedTree, WorkerPawnId: 2 } &&
            supplied.Alerts.Count == 0, "Bob can cut a reachable marked tree to cover the shortfall.");

        var busy = FuelSupplyChainPlanner.Plan(forecast, [new(10, "Oak", 1, 0, 25, true)], [], workers, false, 0,
            (_, _, _, _) => false, null, (_, _) => null, null, (_, _) => [new(100, 22)]);
        Require(busy.Actions.Count == 0 && busy.Alerts.Count == 0,
            "When one eligible worker can reach both endpoints, being busy does not create a fuel shortage.");
    }

    internal static void StovePickupPreservesReselectedWoodCommitment()
    {
        var first = new FuelConsumerSnapshot(50, "First generator", "WoodLog", 0, 0, 5, 30, 30, 5, true, true,
            FuelConsumptionKind.Continuous, 1, false, 0, true, -1, 0, FullRefillItems: 25,
            CompatibleFuelDefNames: ["WoodLog", "B"]);
        var second = first with { ThingId = 51, Label = "Second generator", AutoRefuelThresholdFuel = 4 };
        var forecast = FuelPowerForecaster.Evaluate([first, second], [], [new("WoodLog", 50), new("B", 30)]);
        Require(forecast.Consumers[0] is { FuelDefName: "WoodLog", AllocatedStock: 25, ReadyForRefuelNow: true,
                IsCriticalThreat: true } &&
            forecast.Consumers[1] is { FuelDefName: "B", AllocatedStock: 25, ReadyForRefuelNow: false,
                IsCriticalThreat: true },
            "The forecast should allocate wood to the ready generator and B to the generator above threshold.");

        FuelStockStack[] wood = [new(100, 50)];
        var plan = FuelSupplyChainPlanner.Plan(forecast, [], [], [Worker(1, 1)], false, 0, null, null,
            (_, target) => target == 50 ? new([101], "B") : null, null,
            (_, fuel) => fuel == "WoodLog" ? wood : [new(101, 25), new(102, 5)]);
        Require(plan.Actions.Single() is
            { ActionKind: FuelChainActionKind.RefuelDevice, TargetThingId: 50, FuelDefName: "B" },
            "The ready generator should take the nearby 25-unit B stack.");

        var commitments = plan.EffectiveFuelCommitments ?? throw new InvalidOperationException("Missing fuel commitments.");
        Require(commitments.GetValueOrDefault(50) == ("B", 25) &&
            commitments.GetValueOrDefault(51) == ("WoodLog", 25),
            "After the B pickup, the generator above threshold should have 25 wood reserved.");

        var stoveInputs = new Dictionary<int, int> { [100] = 50 };
        bool PreservesCommitments(IReadOnlyList<FuelStockStack> reachableWood) =>
            FuelSupplyChainPlanner.PreservesRefuelCommitments(
                commitments.Values.Where(commitment => commitment.FuelDefName == "WoodLog")
                    .Select(commitment => (reachableWood, commitment.Units)), stoveInputs);

        Require(!PreservesCommitments(wood),
            "The stove cannot take the only wood stack while the second generator needs 25 units.");
        Require(PreservesCommitments([.. wood, new(103, 25)]),
            "The stove can take all 50 wood when a separate reachable stack covers the generator's commitment.");
    }

    internal static void LostStackBlocksPreviouslyAffordableRefineryBill()
    {
        var forecast = Pair(Forecast(allocated: 22), Forecast("Chemfuel", shortfall: 35), ("WoodLog", 145));
        forecast = forecast with { Consumers = [forecast.Consumers[0] with { FullRefillItems = 75 }, forecast.Consumers[1]] };
        var plan = FuelSupplyChainPlanner.Plan(forecast, [], [Bill(60, "wood", (2, Wood(101, 70)))],
            [Worker(1, 1), Worker(2, 9)], false);
        Require(plan.Actions.Any(a => a.ActionKind == FuelChainActionKind.RefineChemfuel),
            "The refinery can plan a batch when the two jobs have enough wood.");

        var inputs = new Dictionary<int, int> { [101] = 70 };
        Require(FuelSupplyChainPlanner.PreservesRefuelCommitments(
                [(new FuelStockStack[] { new(100, 75), new(101, 70) }, 75)], inputs) &&
            !FuelSupplyChainPlanner.PreservesRefuelCommitments(
                [(new FuelStockStack[] { new(101, 70) }, 75)], inputs),
            "Losing the 75-log stack before dispatch leaves the remaining logs committed to the critical generator.");
    }

    internal static void NextRefreshCreditsRunningBatchAndRefuel()
    {
        var forecast = Pair(Forecast(allocated: 22), Forecast("Chemfuel", shortfall: 35), ("WoodLog", 92));
        var workers = new[] { Worker(1, 1), Worker(2, 9), Worker(3, 10) };
        var first = FuelSupplyChainPlanner.Plan(forecast, [], [Bill(60, "wood-1", (2, Wood(200, 70)))],
            workers, false);
        Require(first.Actions.Count == 2 && first.Actions[0].ActionKind == FuelChainActionKind.RefuelDevice &&
            first.Actions[1].ActionKind == FuelChainActionKind.RefineChemfuel && first.Alerts.Count == 0,
            "The first refresh starts a refill and one batch.");

        var nextForecast = forecast with { AvailableStock = new Dictionary<string, int> { ["WoodLog"] = 70 } };
        RefineryBillCandidate[] backup = [Bill(61, "wood-2", (3, Wood(201, 70)))];
        var next = FuelSupplyChainPlanner.Plan(nextForecast, [], backup, [workers[2]], false, 0,
            null, null, null, null, (_, fuel) => fuel == "WoodLog" ? [new(201, 70)] : [],
            new Dictionary<string, double> { ["Chemfuel"] = 35 }, new Dictionary<int, double> { [50] = 22 });
        Require(next.Actions.Count == 0 && next.Alerts.Count == 0,
            "The running batch and delivery cover the next refresh without duplicate work or blockers.");

        var withoutStock = nextForecast with { AvailableStock = new Dictionary<string, int> { ["WoodLog"] = 0 } };
        next = FuelSupplyChainPlanner.Plan(withoutStock, [], [], [], false, 0, null, null, null, null,
            inFlightFuelByDef: new Dictionary<string, double> { ["Chemfuel"] = 35 },
            inFlightRefuelByConsumerId: new Dictionary<int, double> { [50] = 22 });
        Require(next.Actions.Count == 0 && next.Alerts.Count == 0,
            "A refresh with no other fuel or available workers must still account for both jobs in flight.");
    }

    private static RefineryBillCandidate Bill(int table, string bill, params (int Worker, RefineryIngredient Input)[] inputs) =>
        new(table, "Refinery", 10, 0, "Chemfuel", 35, true, bill,
            inputs.ToDictionary(static p => p.Worker, static p => (IReadOnlyList<RefineryIngredient>)new[] { p.Input }), true);

    private static FuelPowerForecast Pair(FuelPowerForecast first, FuelPowerForecast second,
        params (string Fuel, int Units)[] stock) => first with
    {
        Consumers = [first.Consumers[0], second.Consumers[0] with { ThingId = 51 }],
        AvailableStock = stock.ToDictionary(static p => p.Fuel, static p => p.Units, StringComparer.Ordinal)
    };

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
