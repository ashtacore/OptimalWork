using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace OptimalWork.Core;

public sealed class DispatchClaimCoordinator
{
    private readonly Dictionary<string, ActiveDispatchClaim> claims = new(StringComparer.Ordinal);
    private readonly Dictionary<int, ActiveDispatchClaim> byPawn = new();
    private readonly Dictionary<int, ActiveDispatchClaim> eatingHoldsByPawn = new();
    private readonly Dictionary<DispatchTargetKey, ActiveDispatchClaim> byTarget = new();
    private readonly Dictionary<DispatchTargetKey, long> snoozedUntil = new();
    private readonly Dictionary<int, int> lastInterrupts = new();

    public bool HasActiveEatingHolds => eatingHoldsByPawn.Count != 0;

    public bool TryCreateClaim(DispatchOrder order, bool autoAccepted, int currentTick)
    {
        PruneExpired(currentTick);
        var target = TargetIdentity(order.Target);
        if (order.ExpiresTick <= currentTick || claims.ContainsKey(order.OrderId) ||
            byTarget.ContainsKey(target) ||
            IsTargetSnoozed(target, currentTick))
        {
            return false;
        }

        if (byPawn.TryGetValue(order.PawnId, out var previous))
        {
            if (order.Category != AutomationCategory.MedicalTriage ||
                order.Urgency < DispatchUrgency.Critical || !CanYieldToMedicalTriage(previous))
                return false;

            Remove(previous);
        }

        var claim = new ActiveDispatchClaim(order, autoAccepted, currentTick);
        claims.Add(order.OrderId, claim);
        byPawn.Add(order.PawnId, claim);
        byTarget.Add(target, claim);
        return true;
    }

    internal static bool CanYieldToMedicalTriage(ActiveDispatchClaim claim) =>
        !claim.Dispatched && claim.Order.Category is AutomationCategory.FuelAndPower or AutomationCategory.FoodAndRecovery;

    internal bool RefreshFuelClaim(ActiveDispatchClaim claim, DispatchOrder replacement, int tick)
    {
        if (!TryGetLiveClaim(claim.Order.OrderId, tick, out var current) || !ReferenceEquals(claim, current) ||
            claim.Dispatched || claim.Order.Category != AutomationCategory.FuelAndPower ||
            replacement.Category != AutomationCategory.FuelAndPower ||
            claim.Order.PawnId != replacement.PawnId || claim.Order.Target != replacement.Target ||
            claim.Order.FuelConsumerThingId != replacement.FuelConsumerThingId ||
            claim.Order.FuelDefName != replacement.FuelDefName || claim.Order.FuelBillLoadId != replacement.FuelBillLoadId)
            return false;

        RefreshPendingOrder(claim, replacement);
        return true;
    }

    // Call only after a planner has revalidated the same pending assignment.
    internal static void RefreshPendingOrder(ActiveDispatchClaim claim, DispatchOrder replacement) =>
        claim.Order = replacement with
        {
            OrderId = claim.Order.OrderId,
            CreatedTick = claim.Order.CreatedTick
        };

    public bool AcceptClaim(string orderId, int currentTick)
    {
        if (!TryGetLiveClaim(orderId, currentTick, out var claim) || claim.Accepted)
            return false;

        claim.Accepted = true;
        claim.LastUpdatedTick = currentTick;
        return true;
    }

    public bool MarkDispatched(string orderId, int jobId, int currentTick)
    {
        if (!TryGetLiveClaim(orderId, currentTick, out var claim) || !claim.Accepted || claim.Dispatched)
            return false;

        claim.ActiveJobId = jobId;
        claim.LastUpdatedTick = currentTick;
        ClearEatingDeferral(claim);
        return true;
    }

    public static bool IsTrackedDispatchedJobActive(ActiveDispatchClaim claim, int? currentJobId,
        int queuedJobCount, int? firstQueuedJobId, bool firstQueuedJobPlayerForced) =>
        claim.ActiveJobId is int jobId &&
        (currentJobId == jobId ||
         (queuedJobCount == 1 && firstQueuedJobId == jobId && !firstQueuedJobPlayerForced));

    public void MarkEatingDeferral(ActiveDispatchClaim claim, int currentTick, int? mealJobId)
    {
        if (claim.EatWaitStartedTick.HasValue || !claim.Accepted || claim.Dispatched ||
            claim.Order.Category == AutomationCategory.MedicalTriage ||
            !TryGetLiveClaim(claim.Order.OrderId, currentTick, out var live) || !ReferenceEquals(live, claim))
            return;

        claim.EatWaitStartedTick = currentTick;
        claim.EatingJobId = mealJobId;
        eatingHoldsByPawn.Add(claim.Order.PawnId, claim);
        long deadline = (long)currentTick + WorkerGuardrailScorer.MaxEatBeforeWorkWaitTicks;
        if (deadline > claim.Order.ExpiresTick)
            claim.Order = claim.Order with { ExpiresTick = (int)Math.Min(deadline, int.MaxValue) };
    }

    public void ClearEatingDeferral(ActiveDispatchClaim claim)
    {
        int pawnId = claim.Order.PawnId;
        if (eatingHoldsByPawn.TryGetValue(pawnId, out var tracked) && ReferenceEquals(tracked, claim))
            eatingHoldsByPawn.Remove(pawnId);

        claim.EatWaitStartedTick = null;
        claim.EatingJobId = null;
    }

    internal void CopyActiveEatingHoldsTo(List<ActiveDispatchClaim> destination)
    {
        destination.Clear();
        foreach (var claim in eatingHoldsByPawn.Values)
            destination.Add(claim);
    }

    public void RevalidateEatingHold(ActiveDispatchClaim claim, int currentTick, bool pawnStillValid,
        bool isCurrentlyEatingSameJob, double foodLevel, bool isPostureWait = false)
    {
        if (claim.EatWaitStartedTick is not int started ||
            !claims.TryGetValue(claim.Order.OrderId, out var current) || !ReferenceEquals(current, claim))
            return;

        bool mealInProgressOrTransitioning = isCurrentlyEatingSameJob || isPostureWait;
        if (!pawnStillValid || (long)currentTick - started >= WorkerGuardrailScorer.MaxEatBeforeWorkWaitTicks ||
            (!mealInProgressOrTransitioning && WorkerGuardrailScorer.NeedsFoodBeforeWork(foodLevel)))
            Remove(claim);
        else if (!mealInProgressOrTransitioning)
            ClearEatingDeferral(claim);
    }

    public static bool IsTrackedMealRunningOrQueued(ActiveDispatchClaim claim, int? currentJobId,
        bool currentJobIsIngest, int queuedJobCount, int? firstQueuedJobId, bool firstQueuedJobPlayerForced) =>
        (currentJobIsIngest && (claim.EatingJobId is null || currentJobId == claim.EatingJobId)) ||
        (claim.EatingJobId is int mealId && queuedJobCount == 1 &&
         firstQueuedJobId == mealId && !firstQueuedJobPlayerForced);

    public bool IsTargetHeldByAnotherPawnForMeal(int pollingPawnId, DispatchTargetKey target, int currentTick,
        Func<int, (bool IsEatingVanillaMeal, int? MealJobId)>? probeLiveMeal = null,
        bool forced = false, bool emergency = false)
    {
        if (forced || emergency || !byTarget.TryGetValue(TargetIdentity(target), out var claim) ||
            claim.Order.PawnId == pollingPawnId || !claim.Accepted || claim.Dispatched ||
            claim.Order.Category == AutomationCategory.MedicalTriage || !IsPendingLive(claim, currentTick))
            return false;

        if (claim.HasEatingDeferral(currentTick))
            return true;

        if (probeLiveMeal?.Invoke(claim.Order.PawnId) is not (true, var mealJobId))
            return false;

        MarkEatingDeferral(claim, currentTick, mealJobId);
        return claim.HasEatingDeferral(currentTick);
    }

    public bool ReleaseClaim(string orderId, bool snoozeTarget, int currentTick, int snoozeTicks = 2500)
    {
        if (!claims.TryGetValue(orderId, out var claim))
            return false;

        Remove(claim);
        if (snoozeTarget && snoozeTicks > 0 &&
            (claim.Order.ExpiresTick > currentTick || TracksActiveSupplyJob(claim)))
            snoozedUntil[TargetIdentity(claim.Order.Target)] = (long)currentTick + snoozeTicks;

        return true;
    }

    public void ReleasePawnClaims(int pawnId, int currentTick)
    {
        if (byPawn.TryGetValue(pawnId, out var claim))
            ReleaseClaim(claim.Order.OrderId, false, currentTick);
    }

    public void PruneExpired(int currentTick)
    {
        // Dictionary removals do not invalidate its enumerator on the supported runtime.
        foreach (var claim in claims.Values)
            if ((claim.Order.ExpiresTick <= currentTick && !TracksActiveSupplyJob(claim)) ||
                (claim.EatWaitStartedTick.HasValue && !claim.HasEatingDeferral(currentTick)))
                Remove(claim);

        foreach (var (target, until) in snoozedUntil)
            if (until <= currentTick)
                snoozedUntil.Remove(target);
    }

    public ActiveDispatchClaim? GetReadyClaimForPawn(int pawnId, bool isEmergencyPass, int currentTick) =>
        byPawn.TryGetValue(pawnId, out var claim) && claim.Accepted && !claim.Dispatched &&
        IsPendingLive(claim, currentTick) && claim.Order.AllowEmergencyPass == isEmergencyPass
            ? claim
            : null;

    public bool ValidatePassMembership(ActiveDispatchClaim claim, bool isWorkGiverInPass, int currentTick)
        => ValidateClaimEligibility(claim, isWorkGiverInPass, currentTick);

    public bool ValidateClaimEligibility(ActiveDispatchClaim claim, bool isEligible, int currentTick)
    {
        if (!TryGetLiveClaim(claim.Order.OrderId, currentTick, out var liveClaim) ||
            !ReferenceEquals(liveClaim, claim))
        {
            return false;
        }

        if (isEligible)
            return true;

        ReleaseClaim(claim.Order.OrderId, false, currentTick);
        return false;
    }

    public bool HasActiveClaim(DispatchTargetKey target, AutomationCategory category, int currentTick) =>
        byTarget.TryGetValue(TargetIdentity(target), out var claim) && claim.Order.Category == category &&
        (IsPendingLive(claim, currentTick) || TracksActiveSupplyJob(claim));

    public bool HasAcceptedBillClaim(int pawnId, DispatchTargetKey target, string billLoadId, int currentTick) =>
        byTarget.TryGetValue(TargetIdentity(target), out var claim) && claim.Accepted &&
        claim.Order.PawnId == pawnId && (IsPendingLive(claim, currentTick) || TracksActiveSupplyJob(claim)) &&
        (claim.Order.Category switch
        {
            AutomationCategory.FoodAndRecovery => claim.Order.FoodBillLoadId is { } foodBillId && foodBillId == billLoadId,
            AutomationCategory.FuelAndPower => claim.Order.FuelBillLoadId is { } fuelBillId && fuelBillId == billLoadId,
            _ => false
        });

    public bool IsTargetClaimedByOther(DispatchTargetKey target, int pawnId, int currentTick) =>
        byTarget.TryGetValue(TargetIdentity(target), out var claim) &&
        claim.Order.PawnId != pawnId && (IsPendingLive(claim, currentTick) || TracksActiveSupplyJob(claim));

    // The map component releases supply claims once their matching live job ends.
    internal static bool TracksActiveSupplyJob(ActiveDispatchClaim claim) =>
        claim.Dispatched && claim.Order.Category is AutomationCategory.FuelAndPower or AutomationCategory.FoodAndRecovery;

    public bool IsTargetSnoozed(DispatchTargetKey target, int currentTick) =>
        snoozedUntil.TryGetValue(TargetIdentity(target), out var until) && until > currentTick;

    public void RecordInterrupt(int pawnId, int currentTick) => lastInterrupts[pawnId] = currentTick;

    public int GetLastInterruptTick(int pawnId) =>
        lastInterrupts.TryGetValue(pawnId, out int tick) ? tick : -1;

    public IReadOnlyList<ActiveDispatchClaim> GetActiveClaims() =>
        claims.Count == 0 ? Array.Empty<ActiveDispatchClaim>() : new List<ActiveDispatchClaim>(claims.Values);

    public void Clear()
    {
        foreach (var claim in eatingHoldsByPawn.Values)
            ClearEatingDeferral(claim);

        claims.Clear();
        byPawn.Clear();
        byTarget.Clear();
        snoozedUntil.Clear();
        lastInterrupts.Clear();
    }

    private bool TryGetLiveClaim(string orderId, int currentTick, [NotNullWhen(true)] out ActiveDispatchClaim? claim) =>
        claims.TryGetValue(orderId, out claim) && IsPendingLive(claim, currentTick);

    private static bool IsPendingLive(ActiveDispatchClaim claim, int tick) =>
        claim.Order.ExpiresTick > tick && (!claim.EatWaitStartedTick.HasValue || claim.HasEatingDeferral(tick));

    private void Remove(ActiveDispatchClaim claim)
    {
        ClearEatingDeferral(claim);
        claims.Remove(claim.Order.OrderId);
        byPawn.Remove(claim.Order.PawnId);
        byTarget.Remove(TargetIdentity(claim.Order.Target));
    }

    // A moving thing keeps its identity when the order's location hint changes.
    private static DispatchTargetKey TargetIdentity(DispatchTargetKey target) => target.Kind switch
    {
        DispatchTargetKind.Thing => target with { CellX = 0, CellZ = 0 },
        DispatchTargetKind.Cell => target with { ThingId = 0 },
        _ => target
    };
}

public static class EmergencyInterruptPolicy
{
    public static bool CanManuallyStop(int claimedJobId, int? currentJobId, JobStopProtection protection) =>
        currentJobId == claimedJobId && CanStop(protection);

    public static bool CanManuallyStop(ActiveDispatchClaim claim, int? currentJobId,
        int queuedJobCount, int? firstQueuedJobId, bool firstQueuedJobPlayerForced, JobStopProtection protection) =>
        currentJobId.HasValue && CanStop(protection) &&
        DispatchClaimCoordinator.IsTrackedDispatchedJobActive(claim, currentJobId, queuedJobCount,
            firstQueuedJobId, firstQueuedJobPlayerForced) &&
        (currentJobId != claim.ActiveJobId || queuedJobCount == 0);

    public static bool CanInterrupt(InterruptEvaluationInput input, bool replacementReady) =>
        replacementReady && CanConsiderInterrupt(input);

    public static bool ShouldStartRescueDirectly(
        DispatchOrder order, bool isRescue, bool isAsleep, bool interruptApproved) =>
        interruptApproved && isRescue && isAsleep && order.Category == AutomationCategory.MedicalTriage &&
        order.Urgency == DispatchUrgency.LifeOrDeath && !order.AllowEmergencyPass;

    internal static bool CanConsiderInterrupt(InterruptEvaluationInput input) =>
        input.InterruptsEnabled && input.OrderUrgency >= DispatchUrgency.Critical &&
        CanStop(input.Protection) && !input.HasCriticalNeed && input.IsResumableJob &&
        (input.LastInterruptTick < 0 || (long)input.CurrentTick - input.LastInterruptTick >= input.CooldownTicks);

    private static bool CanStop(JobStopProtection protection) =>
        !protection.IsDrafted && !protection.IsInMentalState && !protection.IsPlayerForcedJob &&
        !protection.HasQueuedJobs && !protection.IsProtectedJob;
}
