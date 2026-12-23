using System.Collections.Generic;

namespace OptimalWork.Core;

public enum FuelChainActionKind { RefuelDevice = 0, CutMarkedTree = 1, RefineChemfuel = 2, AutoDesignateTree = 3 }

public sealed record TreeCandidateSnapshot(
    int ThingId, string Label, int CellX, int CellZ, int EstimatedWoodYield, bool IsMarkedForCut,
    TaskEnvironmentStress EnvironmentStress = default)
{
    public bool HasAnyEligibleCutter { get; init; } = true;
    public string FuelDefName { get; init; } = "WoodLog";
}

public sealed record RefineryBillCandidate(
    int TableThingId, string TableLabel, int CellX, int CellZ, string OutputFuelDefName,
    int OutputPerBatch, bool IsPowered, string? BillLoadId,
    IReadOnlyDictionary<int, IReadOnlyList<RefineryIngredient>> IngredientsByWorker,
    bool HasEligibleWorker, TaskEnvironmentStress EnvironmentStress = default)
{
    public bool HasUncommittedIngredients => IngredientsByWorker.Count > 0;
}

public sealed record RefineryIngredient(
    int StackId, string DefName, int Units, int StackUnits, double NutritionPerUnit);

internal sealed record FuelRefillSource(IReadOnlyList<int> StackIds, string? FuelDefName = null);
internal readonly record struct FuelStockStack(int StackId, int Units);

public sealed record FuelWorkerSnapshot(
    int PawnId, string PawnName, int CellX, int CellZ, bool CanRefuel, bool CanCutPlants, bool CanRefine,
    MoodRiskLevel MoodRisk = MoodRiskLevel.Stable,
    WorkerNeedState Needs = default);

public sealed record FuelChainAction(
    FuelChainActionKind ActionKind, int WorkerPawnId, string WorkerName, int TargetThingId,
    int CellX, int CellZ, string TargetLabel, string FuelDefName, DispatchUrgency Urgency, string Reason)
{
    internal int ConsumerThingId { get; init; }
    internal FuelRefillSource? RefillSource { get; init; }
    internal string? BillLoadId { get; init; }
    internal IReadOnlyList<RefineryIngredient>? Ingredients { get; init; }
}

public sealed record ColonyBlockerAlert(string Key, string Label, string Explanation, bool IsCritical, int? FocusThingId);

public sealed record FuelSupplyChainPlan(IReadOnlyList<FuelChainAction> Actions, IReadOnlyList<ColonyBlockerAlert> Alerts)
{
    public IReadOnlyDictionary<int, (string FuelDefName, int Units)>? EffectiveFuelCommitments { get; init; }
}
