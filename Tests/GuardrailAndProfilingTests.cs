using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class GuardrailAndProfilingTests
{
    private static readonly TaskEnvironmentStress Stress = new(IsDark: true, IsBloody: true, InvolvesCorpse: true);
    private static readonly FoodSupplySnapshot HungryColony = new(24, 6, 0, 12, 0, true, true, false, null, true, true, true);

    internal static void StressShiftsTravelCostWithoutDisqualifyingWorkers()
    {
        Require(WorkerGuardrailScorer.ComputeMoodDistancePenalty(MoodRiskLevel.Stable, Stress) == 0 &&
            WorkerGuardrailScorer.ComputeEffectiveTravelCost(4, MoodRiskLevel.ExtremeBreakRisk, default) == 4,
            "Stable workers and unstressful jobs should incur no mood penalty.");
        Require(WorkerGuardrailScorer.ComputeEffectiveTravelCost(-5, MoodRiskLevel.MinorBreakRisk, new(IsDark: true)) == 40 &&
            WorkerGuardrailScorer.ComputeMoodDistancePenalty(MoodRiskLevel.MajorBreakRisk, Stress) == 720 &&
            WorkerGuardrailScorer.ComputeMoodDistancePenalty(MoodRiskLevel.ExtremeBreakRisk, Stress) == 1800,
            "Mental-break risk should compound environmental stress and clamp negative distance.");

        ExposedItemSnapshot item = new(100, "Spoiling stock", 0, 0, 60, 0, 2, false, true, true, false, Stress);
        CrisisWorkerSnapshot atRisk = new(1, "Nearby hauler", 1, 0, true, true, true, MoodRiskLevel.MajorBreakRisk);
        CrisisWorkerSnapshot stable = new(2, "Stable hauler", 25, 0, true, true, true);
        Require(RecoveryCrisisPlanner.Plan([item], [], [atRisk, stable], false).Actions.Single() is
            { WorkerPawnId: 2, ActionKind: CrisisActionKind.HaulSpoilingFood } &&
            RecoveryCrisisPlanner.Plan([item], [], [atRisk], false).Actions.Single().WorkerPawnId == 1 &&
            RecoveryCrisisPlanner.Plan([item with { EnvironmentStress = default }], [], [atRisk, stable], false)
                .Actions.Single().WorkerPawnId == 1,
            "Urgent hauling should favor the stable worker in stressful conditions and keep the at-risk worker as fallback.");

        var tree = new TreeCandidateSnapshot(101, "Marked tree", 0, 0, 25, true, new(IsDark: true));
        FuelWorkerSnapshot riskyCutter = new(1, "Nearby cutter", 1, 0, true, true, false, MoodRiskLevel.ExtremeBreakRisk);
        FuelWorkerSnapshot stableCutter = new(2, "Stable cutter", 25, 0, true, true, false);
        var shortage = WoodForecast(0, 20);
        Require(FuelSupplyChainPlanner.Plan(shortage, [tree], [], [riskyCutter, stableCutter], false).Actions.Single() is
            { WorkerPawnId: 2, ActionKind: FuelChainActionKind.CutMarkedTree } &&
            FuelSupplyChainPlanner.Plan(shortage, [tree], [], [riskyCutter], false).Actions.Single().WorkerPawnId == 1,
            "A dark woodcutting job should prefer a stable cutter and still supply fuel with only an at-risk cutter.");
        var ready = WoodForecast(20, 0);
        ready = ready with { Consumers = [ready.Consumers[0] with { EnvironmentStress = Stress }] };
        Require(FuelSupplyChainPlanner.Plan(ready, [], [], [riskyCutter, stableCutter], false).Actions.Single() is
            { WorkerPawnId: 2, ActionKind: FuelChainActionKind.RefuelDevice },
            "Refueling should account for environmental stress at the consumer.");

        FoodWorkerSnapshot riskyButcher = new(1, "Nearby butcher", 1, 0, false, true, true, false, MoodRiskLevel.MajorBreakRisk);
        FoodWorkerSnapshot stableButcher = new(2, "Stable butcher", 25, 0, false, true, true, false);
        FoodTargetSnapshot table = new(102, "Butcher table", 0, 0, FoodActionKind.ButcherCorpse, 0, false, false);
        Require(FoodSupplyChainPlanner.Plan(HungryColony, [table], [riskyButcher, stableButcher], false, false)
                .Actions.Single() is { WorkerPawnId: 2, ActionKind: FoodActionKind.ButcherCorpse } &&
            FoodSupplyChainPlanner.Plan(HungryColony, [table], [riskyButcher], false, false).Actions.Single().WorkerPawnId == 1,
            "Butchering should count as corpse work even without sampled stress and keep a fallback.");
        var prey = new FoodTargetSnapshot(103, "Marked prey", 0, 0, FoodActionKind.HuntMarkedPrey, 24, true, false);
        Require(FoodSupplyChainPlanner.Plan(HungryColony, [prey], [riskyButcher, stableButcher], false, false)
                .Actions.Single() is { WorkerPawnId: 2, ActionKind: FoodActionKind.HuntMarkedPrey },
            "Marked hunting should carry the implicit corpse penalty.");
    }

    internal static void LocalWorkersWinWithAdequateRoleCoverage()
    {
        CrisisPlantSnapshot blight = new(100, "Blighted rice", 0, 0, true, false, false, 0);
        Require(RecoveryCrisisPlanner.Plan([], [blight],
            [new(1, "Distant", 95, 0, true, true, true), new(2, "Local", 3, 2, true, true, true)], false)
            .Actions.Single() is { WorkerPawnId: 2, ActionKind: CrisisActionKind.CutBlightedPlant },
            "A local worker should contain the blight before one crosses the map.");

        Require(FuelSupplyChainPlanner.Plan(WoodForecast(20, 0), [], [],
            [new(1, "Distant", 95, 0, true, true, false), new(2, "Local", 3, 2, true, true, false)], false)
            .Actions.Single() is { WorkerPawnId: 2, ActionKind: FuelChainActionKind.RefuelDevice },
            "A local refueler should beat a cross-map worker.");

        Require(FoodSupplyChainPlanner.Plan(HungryColony with { RawCookableNutrition = 24 },
            [new(101, "Stove", 0, 0, FoodActionKind.CookMeal, 0, false, false),
             new(102, "Table", 0, 0, FoodActionKind.ButcherCorpse, 0, false, false)],
            [new(1, "Distant cook", 95, 0, true, false, false, false),
             new(2, "Local cook", 3, 2, true, true, false, false),
             new(3, "Backup butcher", 5, 0, false, true, false, false)], false, false)
            .Actions.Single() is { WorkerPawnId: 2, ActionKind: FoodActionKind.CookMeal },
            "A local cook can take the stove when a second eligible butcher covers the other role.");

        SkillWorkerSnapshot distant = new(1, "Distant", 12, PassionTier.Major, 1, true, true, 95 * 95);
        SkillWorkerSnapshot local = new(2, "Local", 10, PassionTier.Minor, 0.8, true, true, 25);
        ManagedSkillTask task = new("wall", "Construction", TaskStakes.LowStakes, true, 0, 20, 8, 2);
        Require(SkillRoutingPlanner.SelectWorker(task, [distant, local], 0) is
            { PreferredPawnId: 2, IsApprenticeRoute: false } &&
            SkillRoutingPlanner.SelectWorker(task with { EnvironmentStress = Stress },
                [distant, local with { MoodRisk = MoodRiskLevel.MajorBreakRisk }], 0) is
            { PreferredPawnId: 1, IsApprenticeRoute: false },
            "Routine skill work should stay local when safe and favor the stable worker on stressful tasks.");

        distant = distant with { SkillLevel = 7, Passion = PassionTier.Minor };
        local = local with { SkillLevel = 6 };
        Require(SkillRoutingPlanner.SelectWorker(task, [distant, local], 0) is
            { PreferredPawnId: 2, IsApprenticeRoute: true } &&
            SkillRoutingPlanner.SelectWorker(task, [distant with { Passion = PassionTier.Major }, local], 0) is
            { PreferredPawnId: 1, IsApprenticeRoute: true },
            "Locality should break a one-level apprentice gap while preserving passion precedence.");
    }

    internal static void ProfilerEvictsOldSamplesAndResetsBothCycles()
    {
        var profiler = new TickBudgetProfiler();
        profiler.RecordUrgent(9600);
        profiler.RecordForecast(6000);
        profiler.RecordForecast(12000);
        for (int i = 1; i <= TickBudgetProfiler.WindowSize; i++)
            profiler.RecordUrgent(i * 120);

        Require(profiler.Urgent == new TickCycleStatistics(16, 1020, 1920) &&
            profiler.Forecast == new TickCycleStatistics(2, 9000, 12000) &&
            profiler.AmortizedMicrosecondsPerTick == 23.5,
            "The urgent window should evict the old maximum and amortize both averages by their cadences.");
        profiler.Reset();
        Require(profiler.Urgent == default && profiler.Forecast == default &&
            profiler.AmortizedMicrosecondsPerTick == 0, "Reset should clear both rolling windows.");
        profiler.RecordUrgent(120);
        Require(profiler.Urgent == new TickCycleStatistics(1, 120, 120),
            "Samples recorded after a reset should start a fresh window.");
    }

    internal static void FortyColonistsProduceDeterministicPlansWithinTickBudget()
    {
        int[] ids = Enumerable.Range(1, 40).ToArray();
        int X(int id) => id * 17 % 135;
        int Z(int id) => id * 13 % 95;
        MoodRiskLevel Mood(int id) => id % 7 == 0 ? MoodRiskLevel.MajorBreakRisk : MoodRiskLevel.Stable;
        var crisisWorkers = ids.Select(i => new CrisisWorkerSnapshot(i, $"Colonist {i}", X(i), Z(i), true, i % 3 != 0, true, Mood(i))).ToArray();
        var fuelWorkers = ids.Select(i => new FuelWorkerSnapshot(i, $"Colonist {i}", X(i), Z(i), true, i % 3 != 0, i % 2 == 0, Mood(i))).ToArray();
        var foodWorkers = ids.Select(i => new FoodWorkerSnapshot(i, $"Colonist {i}", X(i), Z(i), i % 3 == 0, i % 4 == 0, i % 5 == 0, true, Mood(i))).ToArray();
        var skillWorkers = ids.Select(i => new SkillWorkerSnapshot(i, $"Colonist {i}", 4 + i % 13, PassionTier.Minor,
            i % 13, true, i % 4 != 0, X(i) * X(i) + Z(i) * Z(i), MoodRisk: Mood(i))).ToArray();
        var items = Enumerable.Range(100, 80).Select(i => new ExposedItemSnapshot(i, "Exposed stack", X(i), Z(i), 100 + i, 6,
            2 + i % 30, true, i % 5 == 0, true, false, i % 4 == 0 ? Stress : default)).ToArray();
        var plants = Enumerable.Range(200, 40).Select(i => new CrisisPlantSnapshot(i, "Crop", X(i), Z(i), i % 10 == 0,
            true, i % 3 == 0, 18)).ToArray();
        var consumers = Enumerable.Range(300, 20).Select(i => new FuelConsumerSnapshot(i, "Fuel device",
            i < 310 ? "WoodLog" : "Chemfuel", X(i), Z(i), 0, 30, 12, 15, true, true,
            FuelConsumptionKind.Continuous, 1, false, 0, i % 3 == 0, -1, 0)).ToArray();
        var trees = Enumerable.Range(400, 15).Select(i => new TreeCandidateSnapshot(i, "Marked tree", X(i), Z(i), 20, true)).ToArray();
        var refineries = Enumerable.Range(500, 10).Select(i => new RefineryBillCandidate(i, "Refinery", X(i), Z(i),
            "Chemfuel", 35, true, $"bill-{i}", ids.Where(id => id % 2 == 0).ToDictionary(id => id,
                _ => (IReadOnlyList<RefineryIngredient>)[new(i + 1000, "RawFungus", 70, 70, 0.05)]), true)).ToArray();
        var patients = ids.TakeLast(10).Select(i => new PatientTriageSnapshot(i, $"Patient {i}", X(i), Z(i), 1800 + 20 * i,
            true, false, true, false, false, true)).ToArray();
        var doctors = ids.Take(12).Select(i => new DoctorCandidateSnapshot(i, $"Doctor {i}", 0.5 + i * 0.05,
            true, true, false, false, true, false)).ToArray();
        var edges = (from doctor in doctors from patient in patients select new DoctorPatientEdge(doctor.PawnId,
            patient.PatientId, true, (int)WorkerGuardrailScorer.ManhattanDistance(X(doctor.PawnId), Z(doctor.PawnId),
                patient.CellX, patient.CellZ) * 8, 60, 180)).ToArray();
        string[] workTypes = ["Doctor", "Cooking", "Growing", "Construction", "Hauling"];
        var pawns = ids.Select(i => new PawnWorkSnapshot(i, $"Colonist {i}", workTypes.ToDictionary(work => work,
            _ => new WorkTypeAptitude(false, 0, new(true, 4 + i % 13, PassionTier.Minor), 1)))).ToArray();
        var demands = workTypes.Select(work => new WorkTypeDemandSnapshot(work, work, false, true, 2, 4, true)).ToArray();
        FoodTargetSnapshot[] foodTargets =
        [
            new(600, "Stove", 4, 5, FoodActionKind.CookMeal, 0, false, false),
            new(601, "Butcher table", 6, 4, FoodActionKind.ButcherCorpse, 0, false, false),
            new(602, "Marked prey", 25, 50, FoodActionKind.HuntMarkedPrey, 20, true, false)
        ];
        FuelStockSnapshot[] stocks = [new("WoodLog", 36)];
        var task = new ManagedSkillTask("wall", "Construction", TaskStakes.LowStakes, true, 0, 20, 8, 3);
        var locks = new PriorityLockStore();
        var lastChange = new Dictionary<(int, string), int>();
        var profiler = new TickBudgetProfiler();

        var expected = Run(); // Warm up before measuring to reduce first-call JIT noise.
        Require(expected.Medical.Count == 10 && expected.Medical.All(a => a.EstimatedSlackTicks > 0) &&
            expected.Medical.Select(a => a.PatientId).Distinct().Count() == 10 &&
            expected.Medical.Select(a => a.DoctorId).Distinct().Count() == 10,
            "Each urgent patient should receive a distinct doctor with time to tend.");
        Require(expected.Forecast.Consumers.Count == 20 && expected.Forecast.CriticalShortfallByFuel.Count == 2 &&
            expected.Fuel.Actions.Select(a => a.ActionKind).Distinct().Count() == 3 &&
            expected.Fuel.Actions.Select(a => a.WorkerPawnId).Distinct().Count() == expected.Fuel.Actions.Count &&
            expected.Fuel.Actions.Select(a => a.TargetThingId).Distinct().Count() == expected.Fuel.Actions.Count,
            "The fuel plan should forecast both shortages and assign refills, trees and refinery bills without duplicate work.");
        Require(expected.Food.Actions.Select(a => a.ActionKind).SequenceEqual(
            [FoodActionKind.CookMeal, FoodActionKind.ButcherCorpse, FoodActionKind.HuntMarkedPrey]) &&
            expected.Food.Actions.Select(a => a.WorkerPawnId).Distinct().Count() == 3 &&
            expected.Recovery.Actions.Count == 8 &&
            expected.Recovery.Actions.Select(a => a.TargetThingId).Distinct().Count() == 8 &&
            expected.Recovery.Actions.Select(a => a.WorkerPawnId).Distinct().Count() == 8 &&
            expected.Skill is { IsApprenticeRoute: false } &&
            expected.Baseline.Count == workTypes.Length * 2 &&
            expected.Baseline.All(p => p.ProposedPriority is >= 1 and <= 4),
            "The colony should cover all three food roles, cap recovery, route routine work and staff baseline coverage.");

        for (int i = 0; i < TickBudgetProfiler.WindowSize; i++)
        {
            var actual = Run();
            Require(expected.Medical.SequenceEqual(actual.Medical) &&
                expected.Forecast.Consumers.SequenceEqual(actual.Forecast.Consumers) &&
                SameTotals(expected.Forecast.TotalShortfallByFuel, actual.Forecast.TotalShortfallByFuel) &&
                SameTotals(expected.Forecast.CriticalShortfallByFuel, actual.Forecast.CriticalShortfallByFuel) &&
                expected.Fuel.Actions.SequenceEqual(actual.Fuel.Actions) && expected.Fuel.Alerts.SequenceEqual(actual.Fuel.Alerts) &&
                expected.Food.Actions.SequenceEqual(actual.Food.Actions) && expected.Food.Alerts.SequenceEqual(actual.Food.Alerts) &&
                expected.Recovery.Actions.SequenceEqual(actual.Recovery.Actions) &&
                expected.Recovery.Alerts.SequenceEqual(actual.Recovery.Alerts) &&
                expected.Skill == actual.Skill && expected.Baseline.SequenceEqual(actual.Baseline),
                "Repeating identical colony snapshots should give identical plans.");
        }

        double overhead = profiler.AmortizedMicrosecondsPerTick;
        Require(overhead < 500, $"Synthetic planner overhead was {overhead:0.##} microseconds per tick.");

        (IReadOnlyList<TriageAssignment> Medical, FuelPowerForecast Forecast, FuelSupplyChainPlan Fuel,
            FoodSupplyChainPlan Food, RecoveryCrisisPlan Recovery, SkillRoutingDecision? Skill,
            IReadOnlyList<WorkPriorityProposal> Baseline) Run()
        {
            long start = Stopwatch.GetTimestamp();
            var medical = MedicalTriagePlanner.Plan(patients, doctors, edges);
            profiler.RecordUrgent(TickBudgetProfiler.ToMicroseconds(Stopwatch.GetTimestamp() - start));

            long forecastStart = Stopwatch.GetTimestamp();
            var forecast = FuelPowerForecaster.Evaluate(consumers, [], stocks);
            var fuel = FuelSupplyChainPlanner.Plan(forecast, trees, refineries, fuelWorkers, false, surplusFoodNutrition: 100);
            var food = FoodSupplyChainPlanner.Plan(HungryColony with { DailyNutritionDemand = 64, RawCookableNutrition = 32 },
                foodTargets, foodWorkers, false, false);
            var recovery = RecoveryCrisisPlanner.Plan(items, plants, crisisWorkers, true);
            var skill = SkillRoutingPlanner.SelectWorker(task, skillWorkers, 600);
            var baseline = BaselinePriorityOptimizer.Evaluate(pawns, demands, locks, lastChange, 600);
            profiler.RecordForecast(TickBudgetProfiler.ToMicroseconds(Stopwatch.GetTimestamp() - forecastStart));
            return (medical, forecast, fuel, food, recovery, skill, baseline);
        }
    }

    private static bool SameTotals(IReadOnlyDictionary<string, int> expected, IReadOnlyDictionary<string, int> actual) =>
        expected.Count == actual.Count && expected.All(pair => actual.TryGetValue(pair.Key, out int units) && units == pair.Value);

    private static FuelPowerForecast WoodForecast(int allocated, int shortfall)
    {
        ConsumerFuelProjection consumer = new(99, "Hospital generator", "WoodLog", 0, 0, 4, 24,
            allocated + shortfall, allocated, shortfall, true, false, allocated > 0, DispatchUrgency.Critical, "Low fuel");
        var shortfalls = new Dictionary<string, int> { ["WoodLog"] = shortfall };
        return new([consumer], shortfalls, shortfalls);
    }
}
