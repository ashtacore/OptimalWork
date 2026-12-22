using System.Collections.Generic;

namespace OptimalWork.Core;

public enum FoodActionKind { CookMeal = 0, ButcherCorpse = 1, HuntMarkedPrey = 2, RefuelStove = 3, AutoDesignateHunt = 4 }

public sealed record FoodSupplySnapshot(
    double DailyNutritionDemand, double ReadyMealNutrition, double RawCookableNutrition,
    double UnbutcheredCorpseNutrition, double StandingCropNutritionReadyWithinHorizon,
    bool HasActiveCookBill, bool HasOperationalStove, bool HasUnfueledStove, int? UnfueledStoveThingId,
    bool HasActiveButcherBill, bool HasFeasibleCookBill, bool HasFeasibleButcherBill);

public sealed record FoodTargetSnapshot(
    int ThingId, string Label, int CellX, int CellZ, FoodActionKind Kind, double EstimatedNutrition,
    bool IsMarked, bool IsSafeNonRetaliatoryPrey, bool HuntInProgress = false,
    TaskEnvironmentStress EnvironmentStress = default);

public sealed record FoodWorkerSnapshot(
    int PawnId, string PawnName, int CellX, int CellZ, bool CanCook, bool CanButcher, bool CanHunt, bool CanRefuel,
    MoodRiskLevel MoodRisk = MoodRiskLevel.Stable,
    WorkerNeedState Needs = default);

public sealed record FoodChainAction(
    FoodActionKind ActionKind, int WorkerPawnId, string WorkerName, int TargetThingId, int CellX, int CellZ,
    string TargetLabel, DispatchUrgency Urgency, string Reason);

public sealed record FoodSupplyChainPlan(
    double MealRunwayHours, double UsableFoodRunwayHours, double NutritionShortfall, bool IsCriticalShortage,
    IReadOnlyList<FoodChainAction> Actions, IReadOnlyList<ColonyBlockerAlert> Alerts);
