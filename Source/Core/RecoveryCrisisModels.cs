using System.Collections.Generic;

namespace OptimalWork.Core;

public enum CrisisActionKind { CutBlightedPlant = 0, HaulSpoilingFood = 1, EmergencyHarvestCrop = 2, HaulExposedItem = 3 }

public sealed record ExposedItemSnapshot(
    int ThingId, string Label, int CellX, int CellZ, double MarketValue, double DeteriorationPerDay,
    double HoursUntilRot, bool IsUnroofed, bool IsInWarmFreezer, bool HasValidStorageDestination, bool IsCriticalSupply,
    TaskEnvironmentStress EnvironmentStress = default)
{
    public ColdStoragePriorities? ColdStoragePriorities { get; init; }
}

public readonly record struct ColdStoragePriorities(int BestColdPriority, int BestCompetingPriority)
{
    public bool HasPriorityConflict => BestColdPriority < BestCompetingPriority;
}

public sealed record CrisisPlantSnapshot(
    int ThingId, string Label, int CellX, int CellZ, bool IsBlighted, bool IsHarvestableNow,
    bool ThreatenedByWeather, double EstimatedYieldValue, TaskEnvironmentStress EnvironmentStress = default);

public sealed record CrisisWorkerSnapshot(
    int PawnId, string PawnName, int CellX, int CellZ, bool CanHaul, bool CanCutBlight, bool CanHarvest,
    MoodRiskLevel MoodRisk = MoodRiskLevel.Stable,
    WorkerNeedState Needs = default);

public sealed record CrisisAction(
    CrisisActionKind ActionKind, int WorkerPawnId, string WorkerName, int TargetThingId, int CellX, int CellZ,
    string TargetLabel, double PriorityScore, DispatchUrgency Urgency, string Reason);

public sealed record RecoveryCrisisPlan(IReadOnlyList<CrisisAction> Actions, IReadOnlyList<ColonyBlockerAlert> Alerts);
