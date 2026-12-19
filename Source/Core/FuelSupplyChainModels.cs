using System.Collections.Generic;

namespace OptimalWork.Core;

public enum FuelChainActionKind { RefuelDevice = 0, CutMarkedTree = 1, RefineChemfuel = 2, AutoDesignateTree = 3 }

public sealed record TreeCandidateSnapshot(
    int ThingId, string Label, int CellX, int CellZ, int EstimatedWoodYield, bool IsMarkedForCut)
{
    public string FuelDefName { get; init; } = "WoodLog";
}

public sealed record RefineryCandidateSnapshot(
    int TableThingId, string TableLabel, int CellX, int CellZ, string OutputFuelDefName,
    int OutputPerBatch, double RequiredWoodPerBatch, bool IsPowered, bool HasEligibleBill,
    bool HasUncommittedIngredients, string? BlockerReason);

public sealed record FuelWorkerSnapshot(
    int PawnId, string PawnName, int CellX, int CellZ, bool CanRefuel, bool CanCutPlants, bool CanRefine);

public sealed record FuelChainAction(
    FuelChainActionKind ActionKind, int WorkerPawnId, string WorkerName, int TargetThingId,
    int CellX, int CellZ, string TargetLabel, string FuelDefName, DispatchUrgency Urgency, string Reason)
{
    internal int ConsumerThingId { get; init; }
}

public sealed record ColonyBlockerAlert(string Key, string Label, string Explanation, bool IsCritical, int? FocusThingId);

public sealed record FuelSupplyChainPlan(IReadOnlyList<FuelChainAction> Actions, IReadOnlyList<ColonyBlockerAlert> Alerts);
