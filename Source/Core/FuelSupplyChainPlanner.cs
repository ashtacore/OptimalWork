using System;
using System.Collections.Generic;
using System.Linq;

namespace OptimalWork.Core;

public static class FuelSupplyChainPlanner
{
    public static FuelSupplyChainPlan Plan(
        FuelPowerForecast forecast, IReadOnlyList<TreeCandidateSnapshot> trees,
        IReadOnlyList<RefineryCandidateSnapshot> refineries, IReadOnlyList<FuelWorkerSnapshot> workers,
        bool allowAutoDesignateTrees) =>
        Plan(forecast, trees, refineries, workers, allowAutoDesignateTrees, null, null);

    internal static FuelSupplyChainPlan Plan(
        FuelPowerForecast forecast, IReadOnlyList<TreeCandidateSnapshot> trees,
        IReadOnlyList<RefineryCandidateSnapshot> refineries, IReadOnlyList<FuelWorkerSnapshot> workers,
        bool allowAutoDesignateTrees, Func<FuelChainActionKind, int, int, string, bool>? canAssign,
        IReadOnlySet<string>? woodFuels)
    {
        var actions = new List<FuelChainAction>();
        var alerts = new List<ColonyBlockerAlert>();
        var usedWorkers = new HashSet<int>();
        var usedTargets = new HashSet<int>();

        foreach (var consumer in forecast.Consumers
            .Where(static p => p.IsCriticalThreat || p.Urgency >= DispatchUrgency.High)
            .OrderByDescending(static p => p.IsCriticalThreat)
            .ThenBy(static p => p.HoursRemaining)
            .ThenBy(static p => p.ThingId))
        {
            string fuel = consumer.FuelDefName;
            if (consumer.AutoRefuelBlocked)
            {
                Block("auto-refuel", $"{consumer.Label}: auto-refuel disabled",
                    $"Enable auto-refuel on {consumer.Label} or refuel it manually.");
                continue;
            }

            if (consumer.ReadyForRefuelNow && consumer.AllocatedStock > 0)
                Assign(FuelChainActionKind.RefuelDevice, consumer.ThingId, consumer.CellX, consumer.CellZ, consumer.Label);

            int shortfall = consumer.UncoveredShortfall;
            if (shortfall <= 0)
                continue;

            if (fuel == "WoodLog" || woodFuels?.Contains(fuel) == true || trees.Any(t => t.FuelDefName == fuel))
            {
                long markedSupply = 0;
                var candidates = trees.Where(t => t.FuelDefName == fuel && t.EstimatedWoodYield > 0 &&
                        !usedTargets.Contains(t.ThingId))
                    .OrderBy(t => Distance(t.CellX, t.CellZ, consumer.CellX, consumer.CellZ))
                    .ThenBy(static t => t.ThingId).ToArray();
                foreach (var tree in candidates.Where(static t => t.IsMarkedForCut))
                {
                    markedSupply += tree.EstimatedWoodYield;
                    if (Assign(FuelChainActionKind.CutMarkedTree, tree.ThingId, tree.CellX, tree.CellZ, tree.Label))
                        shortfall -= tree.EstimatedWoodYield;
                    if (shortfall <= 0)
                        break;
                }

                // Existing marked supply still counts when there are fewer cutters than trees this pass.
                long remaining = Math.Min(shortfall, consumer.UncoveredShortfall - markedSupply);
                if (allowAutoDesignateTrees && remaining > 0)
                {
                    foreach (var tree in candidates.Where(static t => !t.IsMarkedForCut))
                    {
                        if (Assign(FuelChainActionKind.AutoDesignateTree, tree.ThingId, tree.CellX, tree.CellZ, tree.Label))
                            remaining -= tree.EstimatedWoodYield;
                        if (remaining <= 0)
                            break;
                    }
                }

                if (remaining > 0)
                {
                    string cause = markedSupply == 0 ? "no trees marked for cutting" : "too few trees marked for cutting";
                    Block("trees", $"{consumer.Label}: {cause}",
                        $"Mark more mature trees for cutting to cover the remaining {remaining} {fuel} needed by {consumer.Label}.");
                }
                continue;
            }

            var matching = refineries.Where(r => r.OutputFuelDefName == fuel && r.OutputPerBatch > 0).ToArray();
            var ready = matching.Where(static r => r.IsPowered && r.HasEligibleBill && r.HasUncommittedIngredients)
                .Where(r => !usedTargets.Contains(r.TableThingId)).ToArray();
            var batch = (from refinery in ready
                         from worker in workers
                         where worker.CanRefine && !usedWorkers.Contains(worker.PawnId) &&
                             (canAssign?.Invoke(FuelChainActionKind.RefineChemfuel, worker.PawnId, refinery.TableThingId, fuel) ?? true)
                         orderby Distance(worker.CellX, worker.CellZ, refinery.CellX, refinery.CellZ),
                             refinery.TableThingId, worker.PawnId
                         select refinery).FirstOrDefault();
            if (batch is not null)
            {
                Assign(FuelChainActionKind.RefineChemfuel, batch.TableThingId, batch.CellX, batch.CellZ, batch.TableLabel);
                continue;
            }

            var blocker = matching.OrderByDescending(static r => r.IsPowered)
                .ThenByDescending(static r => r.HasEligibleBill)
                .ThenBy(r => Distance(r.CellX, r.CellZ, consumer.CellX, consumer.CellZ))
                .ThenBy(static r => r.TableThingId).FirstOrDefault();
            if (blocker is null)
                Block("refinery", $"{consumer.Label}: no {fuel} producer", $"Provide a supply of {fuel} for {consumer.Label}.");
            else if (!blocker.IsPowered)
                Block("refinery", $"{blocker.TableLabel}: unpowered refinery",
                    blocker.BlockerReason ?? $"Restore power to {blocker.TableLabel} to produce {fuel}.", blocker.TableThingId);
            else if (!blocker.HasEligibleBill)
                Block("refinery", $"{blocker.TableLabel}: no eligible bill",
                    blocker.BlockerReason ?? $"Add or enable a bill for {fuel} at {blocker.TableLabel}.", blocker.TableThingId);
            else if (!blocker.HasUncommittedIngredients)
                Block("refinery", $"{blocker.TableLabel}: insufficient uncommitted ingredients",
                    blocker.BlockerReason ?? $"Supply permitted, unreserved ingredients to {blocker.TableLabel}.", blocker.TableThingId);
            else if (ready.Length > 0)
                Block("refinery", $"{blocker.TableLabel}: no available refinery worker",
                    $"Assign an eligible colonist to the work that produces {fuel} at {blocker.TableLabel}.", blocker.TableThingId);

            bool Assign(FuelChainActionKind kind, int target, int x, int z, string label)
            {
                if (usedTargets.Contains(target))
                    return false;

                var worker = workers.Where(w => !usedWorkers.Contains(w.PawnId) && (kind switch
                    {
                        FuelChainActionKind.RefuelDevice => w.CanRefuel,
                        FuelChainActionKind.RefineChemfuel => w.CanRefine,
                        _ => w.CanCutPlants
                    }) && (canAssign?.Invoke(kind, w.PawnId, target, fuel) ?? true))
                    .OrderBy(w => Distance(w.CellX, w.CellZ, x, z)).ThenBy(static w => w.PawnId).FirstOrDefault();
                if (worker is null)
                    return false;

                usedWorkers.Add(worker.PawnId);
                usedTargets.Add(target);
                actions.Add(new(kind, worker.PawnId, worker.PawnName, target, x, z, label, fuel,
                    consumer.Urgency, $"{consumer.Label}: {consumer.Reason}") { ConsumerThingId = consumer.ThingId });
                return true;
            }

            void Block(string kind, string label, string explanation, int? focus = null) =>
                alerts.Add(new($"fuel:{consumer.ThingId}:{kind}", label, explanation,
                    consumer.IsCriticalThreat, focus ?? consumer.ThingId));
        }

        return new(actions, alerts);
    }

    private static long Distance(int ax, int az, int bx, int bz) =>
        Math.Abs((long)ax - bx) + Math.Abs((long)az - bz);
}
