using System;
using System.Collections.Generic;
using System.Linq;

namespace OptimalWork.Core;

public static class FuelSupplyChainPlanner
{
    public static FuelSupplyChainPlan Plan(
        FuelPowerForecast forecast, IReadOnlyList<TreeCandidateSnapshot> trees,
        IReadOnlyList<RefineryBillCandidate> refineries, IReadOnlyList<FuelWorkerSnapshot> workers,
        bool allowAutoDesignateTrees, double surplusFoodNutrition = 0) =>
        Plan(forecast, trees, refineries, workers, allowAutoDesignateTrees, surplusFoodNutrition, null, null, null, null);

    internal static FuelSupplyChainPlan Plan(
        FuelPowerForecast forecast, IReadOnlyList<TreeCandidateSnapshot> trees,
        IReadOnlyList<RefineryBillCandidate> refineries, IReadOnlyList<FuelWorkerSnapshot> workers,
        bool allowAutoDesignateTrees, double surplusFoodNutrition,
        Func<FuelChainActionKind, int, int, string, bool>? canAssign, IReadOnlySet<string>? woodFuels,
        Func<int, int, FuelRefillSource?>? getRefillSource, Func<int, int, bool>? canCutMarkedTree,
        Func<ConsumerFuelProjection, string, IReadOnlyList<FuelStockStack>>? getReachableStock = null,
        IReadOnlyDictionary<string, double>? inFlightFuelByDef = null,
        IReadOnlyDictionary<int, double>? inFlightRefuelByConsumerId = null,
        Func<FuelChainActionKind, int, int, int, string, string?, PendingWorkerPreference>? workerPreference = null)
    {
        var actions = new List<FuelChainAction>();
        var alerts = new List<ColonyBlockerAlert>();
        var usedWorkers = new HashSet<int>();
        var usedTargets = new HashSet<int>();
        var usedStacks = new HashSet<int>();
        var pendingProducedByFuel = inFlightFuelByDef is null
            ? new Dictionary<string, double>(StringComparer.Ordinal)
            : new Dictionary<string, double>(inFlightFuelByDef, StringComparer.Ordinal);
        var committedByStack = new Dictionary<int, int>();
        var effectiveFuelCommitments = new Dictionary<int, (string FuelDefName, int Units)>();
        var stock = forecast.AvailableStock is { } available
            ? new Dictionary<string, int>(available, StringComparer.Ordinal)
            : forecast.Consumers.GroupBy(static p => p.FuelDefName)
                .ToDictionary(static g => g.Key, static g => g.Sum(p => p.AllocatedStock), StringComparer.Ordinal);
        var consumers = forecast.Consumers
            .OrderByDescending(p => (inFlightRefuelByConsumerId?.GetValueOrDefault(p.ThingId) ?? 0) > 0)
            .ThenByDescending(static p => p.IsCriticalThreat)
            .ThenBy(static p => p.HoursRemaining)
            .ThenBy(static p => p.ThingId);
        var shortages = new List<(ConsumerFuelProjection Consumer, int Units)>();

        // Reserve existing fuel before budgeting production inputs. Vanilla takes a full refill.
        foreach (var consumer in consumers)
        {
            double inFlight = inFlightRefuelByConsumerId?.GetValueOrDefault(consumer.ThingId) ?? 0;
            int demand = consumer.AllocatedStock + consumer.UncoveredShortfall;
            if (!consumer.IsCriticalThreat && consumer.Urgency < DispatchUrgency.High && demand == 0 && inFlight <= 0)
                continue;

            if (consumer.AutoRefuelBlocked)
            {
                if (consumer.IsCriticalThreat || consumer.Urgency >= DispatchUrgency.High)
                    Block(consumer, "auto-refuel", $"{consumer.Label}: auto-refuel disabled",
                        $"Enable auto-refuel on {consumer.Label} or refuel it manually.");
                continue;
            }

            string fuel = consumer.FuelDefName;
            demand = RemainingRefuelDemand(demand, inFlight);
            int remainingFullRefill = RemainingRefuelDemand(consumer.FullRefillItems, inFlight);
            bool reserveInFlightRefill = inFlight > 0 && remainingFullRefill > 0 && consumer.ReadyForRefuelNow;
            if (demand == 0 && !reserveInFlightRefill)
                continue;

            var reachable = getReachableStock?.Invoke(consumer, fuel);
            int availableUnits = stock.GetValueOrDefault(fuel);
            int reachableUnits = ReachableUnits(reachable, availableUnits);
            if (reachableUnits < demand && consumer.CompatibleFuelDefNames is { Count: > 0 } compatible)
            {
                foreach (string candidate in compatible)
                {
                    if (candidate == consumer.FuelDefName)
                        continue;

                    int candidateAvailable = stock.GetValueOrDefault(candidate);
                    var candidateReachable = getReachableStock?.Invoke(consumer, candidate);
                    int candidateUnits = ReachableUnits(candidateReachable, candidateAvailable);
                    if (candidateUnits > reachableUnits ||
                        (candidateUnits == reachableUnits && fuel != consumer.FuelDefName &&
                         StringComparer.Ordinal.Compare(candidate, fuel) < 0))
                    {
                        fuel = candidate;
                        availableUnits = candidateAvailable;
                        reachable = candidateReachable;
                        reachableUnits = candidateUnits;
                    }
                }
            }
            int covered = Math.Min(demand, reachableUnits);
            int debit = reserveInFlightRefill
                ? Math.Max(covered, Math.Min(reachableUnits, remainingFullRefill))
                : covered;
            FuelRefillSource? pickup = null;
            if ((covered > 0 || consumer.CompatibleFuelDefNames is { Count: > 1 }) &&
                inFlight <= 0 && consumer.ReadyForRefuelNow &&
                (consumer.IsCriticalThreat || consumer.Urgency >= DispatchUrgency.High))
            {
                var target = consumer.ThingId;
                foreach (var worker in OrderedWorkers(consumer, FuelChainActionKind.RefuelDevice, target, consumer.CellX,
                    consumer.CellZ, consumer.EnvironmentStress))
                {
                    if (!worker.CanRefuel || !CanAssign(FuelChainActionKind.RefuelDevice, worker.PawnId, target, fuel))
                        continue;

                    var source = getRefillSource?.Invoke(worker.PawnId, target);
                    if (getRefillSource is not null && source is null)
                        continue;

                    string actualFuel = source?.FuelDefName ?? fuel;
                    if (!consumer.AcceptsFuel(actualFuel))
                        continue;

                    bool alternateFuel = actualFuel != fuel;
                    var actualReachable = alternateFuel ? getReachableStock?.Invoke(consumer, actualFuel) : reachable;
                    if (source is not null && source.StackIds.Any(id => usedStacks.Contains(id) ||
                        (actualReachable is not null && !actualReachable.Any(stack =>
                            stack.StackId == id && stack.Units > committedByStack.GetValueOrDefault(id)))))
                        continue;

                    if (source is not null && (alternateFuel || actualFuel != consumer.FuelDefName))
                    {
                        int actualAvailable = stock.GetValueOrDefault(actualFuel);
                        int actualReachableUnits = alternateFuel ? ReachableUnits(actualReachable, actualAvailable) : reachableUnits;
                        int actualCovered = Math.Min(demand, actualReachableUnits);
                        int refill = consumer.FullRefillItems > 0 ? consumer.FullRefillItems : actualCovered;
                        // An alternate pickup must fill the device without a second vanilla search.
                        if (actualCovered == 0 || actualReachableUnits < refill ||
                            (actualReachable is not null && actualReachable
                                .Where(stack => source.StackIds.Contains(stack.StackId))
                                .Sum(stack => stack.Units - committedByStack.GetValueOrDefault(stack.StackId)) < refill))
                            continue;

                        fuel = actualFuel;
                        availableUnits = actualAvailable;
                        reachable = actualReachable;
                        reachableUnits = actualReachableUnits;
                        covered = actualCovered;
                    }
                    else if (covered == 0)
                        continue;

                    debit = Math.Max(covered, Math.Min(reachableUnits, consumer.FullRefillItems));
                    if (source is not null)
                    {
                        usedStacks.UnionWith(source.StackIds);
                        pickup = source;
                    }
                    Add(consumer, FuelChainActionKind.RefuelDevice, worker, target, consumer.CellX, consumer.CellZ,
                        consumer.Label, refillSource: source, refillFuel: fuel);
                    break;
                }
            }

            if (reachable is not null)
                AllocateReachableStock(reachable, committedByStack, debit, reserve: true,
                    firstStackIds: pickup?.StackIds,
                    markTouchedStacks: inFlight > 0 || pickup is not null ? usedStacks : null);
            stock[fuel] = availableUnits - debit;
            if (debit > 0)
                effectiveFuelCommitments.Add(consumer.ThingId, (fuel, debit));
            if (covered < demand)
                shortages.Add((consumer, demand - covered));
        }

        // Production candidates are collected for the projected fuel.
        foreach (var (consumer, units) in shortages
            .OrderByDescending(static s => s.Consumer.IsCriticalThreat)
            .ThenBy(static s => s.Consumer.HoursRemaining)
            .ThenBy(static s => s.Consumer.ThingId))
        {
            string fuel = consumer.FuelDefName;
            double produced = pendingProducedByFuel.GetValueOrDefault(fuel);
            double remaining = units - produced;
            pendingProducedByFuel[fuel] = Math.Max(0, -remaining);
            if (remaining <= 0)
                continue;

            if (fuel == "WoodLog" || woodFuels?.Contains(fuel) == true || trees.Any(t => t.FuelDefName == fuel))
            {
                var candidates = trees.Where(t => t.FuelDefName == fuel && t.EstimatedWoodYield > 0 &&
                        !usedTargets.Contains(t.ThingId))
                    .OrderBy(t => Distance(t.CellX, t.CellZ, consumer.CellX, consumer.CellZ))
                    .ThenBy(static t => t.ThingId).ToArray();
                bool inaccessibleMarkedTree = false;
                long markedSupply = 0;
                foreach (var tree in candidates.Where(static t => t.IsMarkedForCut))
                {
                    var eligible = workers.Where(w => w.CanCutPlants && tree.HasAnyEligibleCutter &&
                        WorkerGuardrailScorer.CanAssignNonMedicalWork(w.Needs) &&
                        (canCutMarkedTree?.Invoke(w.PawnId, tree.ThingId) ??
                            CanAssign(FuelChainActionKind.CutMarkedTree, w.PawnId, tree.ThingId, fuel))).ToArray();
                    if (eligible.Length == 0)
                    {
                        inaccessibleMarkedTree = true;
                        continue;
                    }

                    var worker = OrderedWorkers(consumer, FuelChainActionKind.CutMarkedTree, tree.ThingId,
                        tree.CellX, tree.CellZ, tree.EnvironmentStress, eligible)
                        .FirstOrDefault(w =>
                            CanAssign(FuelChainActionKind.CutMarkedTree, w.PawnId, tree.ThingId, fuel));
                    if (worker is not null)
                        Add(consumer, FuelChainActionKind.CutMarkedTree, worker, tree.ThingId, tree.CellX, tree.CellZ, tree.Label);
                    else
                        usedTargets.Add(tree.ThingId); // An eligible cutter can return for this existing designation.

                    markedSupply += tree.EstimatedWoodYield;
                    remaining -= tree.EstimatedWoodYield;
                    if (remaining <= 0)
                        break;
                }

                if (allowAutoDesignateTrees && consumer.IsCriticalThreat && remaining > 0)
                {
                    foreach (var tree in candidates.Where(static t => !t.IsMarkedForCut))
                    {
                        var worker = OrderedWorkers(consumer, FuelChainActionKind.AutoDesignateTree, tree.ThingId,
                            tree.CellX, tree.CellZ, tree.EnvironmentStress).FirstOrDefault(w => w.CanCutPlants &&
                            CanAssign(FuelChainActionKind.AutoDesignateTree, w.PawnId, tree.ThingId, fuel));
                        if (worker is null)
                            continue;

                        Add(consumer, FuelChainActionKind.AutoDesignateTree, worker, tree.ThingId, tree.CellX, tree.CellZ, tree.Label);
                        remaining -= tree.EstimatedWoodYield;
                        if (remaining <= 0)
                            break;
                    }
                }

                if (remaining <= 0)
                    pendingProducedByFuel[fuel] = -remaining;
                else if (inaccessibleMarkedTree)
                    Block(consumer, "trees", $"{consumer.Label}: marked trees need an eligible cutter",
                        $"Allow a plant cutter to reach and cut the marked trees, or mark reachable trees to supply {remaining} {fuel}.");
                else
                {
                    string cause = markedSupply == 0 ? "no trees marked for cutting" : "too few trees marked for cutting";
                    Block(consumer, "trees", $"{consumer.Label}: {cause}",
                        $"Mark more mature trees for cutting to cover the remaining {remaining} {fuel} needed by {consumer.Label}.");
                }
                continue;
            }

            var matching = refineries.Where(r => r.OutputFuelDefName == fuel && r.OutputPerBatch > 0).ToArray();
            var options = (from batch in matching
                           where batch.IsPowered && batch.BillLoadId is not null
                           from worker in workers
                           where worker.CanRefine && WorkerGuardrailScorer.CanAssignNonMedicalWork(worker.Needs) &&
                               batch.IngredientsByWorker.ContainsKey(worker.PawnId)
                           let preference = Preference(consumer, FuelChainActionKind.RefineChemfuel, worker.PawnId,
                               batch.TableThingId, batch.BillLoadId)
                           orderby (preference == PendingWorkerPreference.Accepted) descending,
                               WorkerGuardrailScorer.ComputeEffectiveTravelCost(
                                   Distance(worker.CellX, worker.CellZ, batch.CellX, batch.CellZ),
                                   worker.MoodRisk, worker.Needs, batch.EnvironmentStress,
                                   preference != PendingWorkerPreference.None),
                               batch.TableThingId, worker.PawnId
                           select (Batch: batch, Worker: worker)).ToArray();
            foreach (var (batch, worker) in options)
            {
                if (usedWorkers.Contains(worker.PawnId) || usedTargets.Contains(batch.TableThingId))
                    continue;

                var ingredients = batch.IngredientsByWorker[worker.PawnId];
                var totals = ingredients.GroupBy(static i => i.DefName)
                    .ToDictionary(static g => g.Key, static g => g.Sum(i => i.Units), StringComparer.Ordinal);
                double nutrition = ingredients.Sum(i => i.NutritionPerUnit * i.Units);
                if (nutrition > surplusFoodNutrition ||
                    ingredients.Any(i => usedStacks.Contains(i.StackId) ||
                        i.Units > i.StackUnits - committedByStack.GetValueOrDefault(i.StackId)) ||
                    totals.Any(pair => stock.TryGetValue(pair.Key, out int availableUnits) && pair.Value > availableUnits))
                    continue;

                surplusFoodNutrition -= nutrition;
                foreach (var ingredient in ingredients)
                    usedStacks.Add(ingredient.StackId);
                foreach (var (def, count) in totals)
                    if (stock.TryGetValue(def, out int availableUnits))
                        stock[def] = availableUnits - count;

                Add(consumer, FuelChainActionKind.RefineChemfuel, worker, batch.TableThingId,
                    batch.CellX, batch.CellZ, batch.TableLabel, batch.BillLoadId, ingredients);
                remaining -= batch.OutputPerBatch;
                if (remaining <= 0)
                    break;
            }

            if (remaining <= 0)
            {
                pendingProducedByFuel[fuel] = -remaining;
                continue;
            }

            var blocker = matching.OrderByDescending(static r => r.IsPowered)
                .ThenByDescending(static r => r.BillLoadId is not null)
                .ThenByDescending(static r => r.HasUncommittedIngredients)
                .ThenBy(r => Distance(r.CellX, r.CellZ, consumer.CellX, consumer.CellZ))
                .ThenBy(static r => r.TableThingId).FirstOrDefault();
            if (blocker is null)
                Block(consumer, "refinery", $"{consumer.Label}: no {fuel} producer", $"Provide a supply of {fuel} for {consumer.Label}.");
            else if (!blocker.IsPowered)
                Block(consumer, "refinery", $"{blocker.TableLabel}: unpowered refinery",
                    $"Restore power to {blocker.TableLabel} to produce {fuel}.", blocker.TableThingId);
            else if (blocker.BillLoadId is null)
                Block(consumer, "refinery", $"{blocker.TableLabel}: no eligible bill",
                    $"Add or enable a bill for {fuel} at {blocker.TableLabel}.", blocker.TableThingId);
            else if (options.Length > 0 || matching.Any(r => r.IsPowered && r.HasEligibleWorker))
                Block(consumer, "refinery", $"{blocker.TableLabel}: insufficient uncommitted ingredients or capacity",
                    $"Supply permitted, unreserved ingredients above the one-day food reserve and keep an eligible worker available at {blocker.TableLabel}.",
                    blocker.TableThingId);
            else
                Block(consumer, "refinery", $"{blocker.TableLabel}: no available refinery worker",
                    $"Assign an eligible colonist to the bill that produces {fuel} at {blocker.TableLabel}.", blocker.TableThingId);
        }

        return new(actions, alerts) { EffectiveFuelCommitments = effectiveFuelCommitments };

        bool CanAssign(FuelChainActionKind kind, int pawn, int target, string fuel) =>
            canAssign?.Invoke(kind, pawn, target, fuel) ?? true;

        PendingWorkerPreference Preference(ConsumerFuelProjection consumer, FuelChainActionKind kind,
            int pawn, int target, string? bill = null) =>
            workerPreference?.Invoke(kind, pawn, target, consumer.ThingId, consumer.FuelDefName, bill) ??
            PendingWorkerPreference.None;

        IEnumerable<FuelWorkerSnapshot> OrderedWorkers(ConsumerFuelProjection consumer, FuelChainActionKind kind,
            int target, int x, int z, TaskEnvironmentStress stress,
            IReadOnlyList<FuelWorkerSnapshot>? candidates = null) =>
            (candidates ?? workers).Where(w => !usedWorkers.Contains(w.PawnId) && WorkerGuardrailScorer.CanAssignNonMedicalWork(w.Needs))
                .Select(w => (Worker: w, Preference: Preference(consumer, kind, w.PawnId, target)))
                .OrderByDescending(entry => entry.Preference == PendingWorkerPreference.Accepted)
                .ThenBy(entry => WorkerGuardrailScorer.ComputeEffectiveTravelCost(
                    Distance(entry.Worker.CellX, entry.Worker.CellZ, x, z), entry.Worker.MoodRisk,
                    entry.Worker.Needs, stress, entry.Preference != PendingWorkerPreference.None))
                .ThenBy(entry => entry.Worker.PawnId)
                .Select(entry => entry.Worker);

        int ReachableUnits(IReadOnlyList<FuelStockStack>? reachable, int availableUnits) =>
            reachable is null ? availableUnits :
                Math.Min(availableUnits, AllocateReachableStock(reachable, committedByStack, availableUnits));

        void Add(ConsumerFuelProjection consumer, FuelChainActionKind kind, FuelWorkerSnapshot worker,
            int target, int x, int z, string label, string? billLoadId = null,
            IReadOnlyList<RefineryIngredient>? ingredients = null, FuelRefillSource? refillSource = null,
            string? refillFuel = null)
        {
            usedWorkers.Add(worker.PawnId);
            usedTargets.Add(target);
            actions.Add(new(kind, worker.PawnId, worker.PawnName, target, x, z, label,
                refillFuel ?? consumer.FuelDefName,
                consumer.Urgency < DispatchUrgency.High ? DispatchUrgency.High : consumer.Urgency,
                $"{consumer.Label}: {consumer.Reason}")
            {
                ConsumerThingId = consumer.ThingId, BillLoadId = billLoadId, Ingredients = ingredients,
                RefillSource = refillSource
            });
        }

        void Block(ConsumerFuelProjection consumer, string kind, string label, string explanation, int? focus = null) =>
            alerts.Add(new($"fuel:{consumer.ThingId}:{kind}", label, explanation,
                consumer.IsCriticalThreat, focus ?? consumer.ThingId));
    }

    internal static int RemainingRefuelDemand(int demand, double inFlight) =>
        (int)Math.Ceiling(Math.Max(0, demand - inFlight));

    internal static int EstimatePendingRefuelUnits(bool isCurrentJob, int carriedUnits, int carriedCapacity,
        int reservedUnits, int pickupCapacity, int jobCount, int fullRefillItems)
    {
        if (!isCurrentJob)
        {
            int requested = jobCount > 0 ? Math.Min(jobCount, fullRefillItems) : fullRefillItems;
            return Math.Min(requested, Math.Min(reservedUnits, pickupCapacity));
        }

        int capacity = carriedCapacity > 0 ? carriedCapacity : pickupCapacity;
        return Math.Min(fullRefillItems, Math.Min(carriedUnits + reservedUnits, capacity));
    }

    internal static int AllocateReachableStock(IReadOnlyList<FuelStockStack> stacks,
        Dictionary<int, int> committedByStack, int demand, bool reserve = false,
        IReadOnlyList<int>? firstStackIds = null, HashSet<int>? markTouchedStacks = null)
    {
        int remaining = demand;
        IEnumerable<FuelStockStack> ordered = firstStackIds is null
            ? stacks : stacks.OrderByDescending(s => firstStackIds.Contains(s.StackId));
        foreach (var stack in ordered)
        {
            int committed = committedByStack.GetValueOrDefault(stack.StackId);
            int units = Math.Min(remaining, Math.Max(0, stack.Units - committed));
            if (reserve && units > 0)
            {
                committedByStack[stack.StackId] = committed + units;
                markTouchedStacks?.Add(stack.StackId);
            }
            remaining -= units;
            if (remaining == 0)
                break;
        }
        return demand - remaining;
    }

    internal static bool PreservesRefuelCommitments(
        IEnumerable<(IReadOnlyList<FuelStockStack> ReachableStock, int Units)> commitments,
        IReadOnlyDictionary<int, int> billInputs)
    {
        var committed = new Dictionary<int, int>();
        var afterBill = new Dictionary<int, int>(billInputs);
        foreach (var (reachable, units) in commitments)
        {
            int before = AllocateReachableStock(reachable, committed, units, reserve: true);
            int after = AllocateReachableStock(reachable, afterBill, units, reserve: true);
            if (after < before)
                return false;
        }
        return true;
    }

    private static long Distance(int ax, int az, int bx, int bz) =>
        Math.Abs((long)ax - bx) + Math.Abs((long)az - bz);
}
