using System;
using System.Collections.Generic;
using System.Linq;

namespace OptimalWork.Core;

public static class RecoveryCrisisPlanner
{
    internal const double MinimumRecoveryScore = 10;

    public static double ComputeAvoidableLossScore(ExposedItemSnapshot item)
    {
        if (item.DeteriorationPerDay <= 0 && item.HoursUntilRot >= 36)
            return 0;

        double deterioration = Math.Clamp(item.DeteriorationPerDay * 0.04, 0, 1);
        double rot = item.HoursUntilRot switch { < 6 => 1, < 24 => 0.6, < 36 => 0.2, _ => 0 };
        return Math.Max(0, item.MarketValue) * Math.Min(1, deterioration + rot) *
            (item.IsUnroofed ? 1.15 : 1) * (item.IsCriticalSupply ? 1.5 : 1);
    }

    public static RecoveryCrisisPlan Plan(IReadOnlyList<ExposedItemSnapshot> items, IReadOnlyList<CrisisPlantSnapshot> plants,
        IReadOnlyList<CrisisWorkerSnapshot> workers, bool coldSnapOrToxicFalloutActive,
        Func<CrisisActionKind, int, int, bool>? canAssign = null, int maxActions = 8,
        Func<CrisisActionKind, int, int, PendingWorkerPreference>? workerPreference = null)
    {
        var actions = new List<CrisisAction>();
        var alerts = new List<ColonyBlockerAlert>();
        var usedPawns = new HashSet<int>();
        var usedTargets = new HashSet<int>();

        foreach (var plant in plants.Where(p => p.IsBlighted).OrderBy(p => p.ThingId))
            Assign(CrisisActionKind.CutBlightedPlant, plant.ThingId, plant.Label, plant.CellX, plant.CellZ, plant.EnvironmentStress,
                0, DispatchUrgency.Critical, "Cut blighted plant before infection spreads");

        foreach (var item in items.Where(IsSpoilingInFreezer).OrderBy(i => i.HoursUntilRot).ThenBy(i => i.ThingId))
        {
            bool critical = item.HoursUntilRot < 6;
            if (item.ColdStoragePriorities is { HasPriorityConflict: true })
                alerts.Add(new($"freezer:{item.ThingId}", "Freezer outage: higher-priority warm stockpile blocks cold backup",
                    $"{item.Label} will spoil in {item.HoursUntilRot:0.#} hours. Raise the cold storage priority or restore cooling.",
                    critical, item.ThingId));
            else if (item.HasValidStorageDestination)
                Assign(CrisisActionKind.HaulSpoilingFood, item.ThingId, item.Label, item.CellX, item.CellZ, item.EnvironmentStress,
                    ComputeAvoidableLossScore(item), critical ? DispatchUrgency.Critical : DispatchUrgency.High,
                    "Move spoiling food to cold storage");
            else
                alerts.Add(new($"freezer:{item.ThingId}", "Freezer outage: no valid cold storage for spoiling food",
                    $"{item.Label} will spoil in {item.HoursUntilRot:0.#} hours. Restore cooling or provide cold storage with space for this item.",
                    critical, item.ThingId));
        }

        if (coldSnapOrToxicFalloutActive)
            foreach (var plant in plants.Where(p => p.IsHarvestableNow && p.ThreatenedByWeather && !p.IsBlighted)
                         .OrderByDescending(p => p.EstimatedYieldValue).ThenBy(p => p.ThingId))
                Assign(CrisisActionKind.EmergencyHarvestCrop, plant.ThingId, plant.Label, plant.CellX, plant.CellZ, plant.EnvironmentStress,
                    plant.EstimatedYieldValue, DispatchUrgency.High, "Harvest outdoor crop before weather damages it");

        foreach (var (item, score) in items.Where(i => i.HasValidStorageDestination && !IsSpoilingInFreezer(i))
                     .Select(i => (Item: i, Score: ComputeAvoidableLossScore(i))).Where(pair => pair.Score >= MinimumRecoveryScore)
                     .OrderByDescending(pair => pair.Score).ThenBy(pair => pair.Item.ThingId))
            Assign(CrisisActionKind.HaulExposedItem, item.ThingId, item.Label, item.CellX, item.CellZ, item.EnvironmentStress,
                score, DispatchUrgency.High, "Recover exposed goods before they lose value");

        return new(actions, alerts);

        void Assign(CrisisActionKind kind, int id, string label, int x, int z, TaskEnvironmentStress stress,
            double score, DispatchUrgency urgency, string reason)
        {
            if (actions.Count >= maxActions || usedTargets.Contains(id))
                return;

            foreach (var worker in workers.Where(w => !usedPawns.Contains(w.PawnId) && CanPerform(w, kind) &&
                             WorkerGuardrailScorer.CanAssignNonMedicalWork(w.Needs))
                         .Select(w => (Worker: w, Preference: workerPreference?.Invoke(kind, w.PawnId, id) ??
                             PendingWorkerPreference.None))
                         .OrderByDescending(entry => entry.Preference == PendingWorkerPreference.Accepted)
                         .ThenBy(entry => WorkerGuardrailScorer.ComputeEffectiveTravelCost(
                             WorkerGuardrailScorer.ManhattanDistance(entry.Worker.CellX, entry.Worker.CellZ, x, z),
                             entry.Worker.MoodRisk, entry.Worker.Needs, stress,
                             entry.Preference != PendingWorkerPreference.None))
                         .ThenBy(entry => entry.Worker.PawnId)
                         .Select(entry => entry.Worker))
            {
                if (canAssign?.Invoke(kind, worker.PawnId, id) == false)
                    continue;

                usedPawns.Add(worker.PawnId);
                usedTargets.Add(id);
                actions.Add(new(kind, worker.PawnId, worker.PawnName, id, x, z, label, score, urgency, reason));
                break;
            }
        }
    }

    internal static bool IsSpoilingInFreezer(ExposedItemSnapshot item) =>
        item.IsInWarmFreezer && item.HoursUntilRot < 24;

    private static bool CanPerform(CrisisWorkerSnapshot worker, CrisisActionKind kind) => kind switch
    {
        CrisisActionKind.CutBlightedPlant => worker.CanCutBlight,
        CrisisActionKind.EmergencyHarvestCrop => worker.CanHarvest,
        _ => worker.CanHaul
    };
}
