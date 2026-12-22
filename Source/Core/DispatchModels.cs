using System.Collections.Generic;

namespace OptimalWork.Core;

public enum DispatchUrgency { Routine = 0, High = 1, Critical = 2, LifeOrDeath = 3 }

public enum DispatchTargetKind { Thing = 0, Cell = 1 }

public readonly record struct DispatchTargetKey(DispatchTargetKind Kind, int ThingId, int CellX, int CellZ);

public sealed record DispatchOrder(
    string OrderId,
    AutomationCategory Category,
    DispatchUrgency Urgency,
    int PawnId,
    string PawnName,
    string WorkGiverDefName,
    DispatchTargetKey Target,
    string TargetLabel,
    string Reason,
    bool AllowEmergencyPass,
    int CreatedTick,
    int ExpiresTick)
{
    internal FoodActionKind? FoodActionKind { get; init; }
    internal CrisisActionKind? CrisisActionKind { get; init; }
    internal string? FoodBillLoadId { get; init; }
    internal string? FuelDefName { get; init; }
    internal int FuelConsumerThingId { get; init; }
    internal FuelChainActionKind? FuelActionKind { get; init; }
    internal string? FuelBillLoadId { get; init; }
    internal IReadOnlyList<RefineryIngredient>? FuelIngredients { get; init; }
    internal FuelRefillSource? FuelRefillSource { get; init; }
}

public sealed class ActiveDispatchClaim
{
    internal ActiveDispatchClaim(DispatchOrder order, bool autoAccepted, int currentTick)
    {
        Order = order;
        Accepted = autoAccepted;
        AutoAccepted = autoAccepted;
        LastUpdatedTick = currentTick;
    }

    public DispatchOrder Order { get; internal set; }
    public bool Accepted { get; internal set; }
    public bool Dispatched => ActiveJobId.HasValue;
    public int? ActiveJobId { get; internal set; }
    public int? EatingJobId { get; internal set; }
    public int? EatWaitStartedTick { get; internal set; }
    public int LastUpdatedTick { get; internal set; }
    internal bool AutoAccepted { get; }

    internal bool HasEatingDeferral(int tick) =>
        EatWaitStartedTick is int started && Order.ExpiresTick > tick &&
        (long)tick - started < WorkerGuardrailScorer.MaxEatBeforeWorkWaitTicks;

    internal PendingWorkerPreference WorkerPreference =>
        Accepted && !AutoAccepted ? PendingWorkerPreference.Accepted : PendingWorkerPreference.Incumbent;

    internal bool CanExecute(AutomationPolicy policy) =>
        Accepted && (AutoAccepted ? policy.CanAutomate(Order.Category) : policy.CanRecommend(Order.Category));
}

public readonly record struct JobStopProtection(
    bool IsDrafted,
    bool IsInMentalState,
    bool IsPlayerForcedJob,
    bool HasQueuedJobs,
    bool IsProtectedJob);

public readonly record struct InterruptEvaluationInput(
    bool InterruptsEnabled,
    DispatchUrgency OrderUrgency,
    JobStopProtection Protection,
    bool IsResumableJob,
    bool HasCriticalNeed,
    int CurrentTick,
    int LastInterruptTick,
    int CooldownTicks);
