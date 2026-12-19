using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class DispatchClaimCoordinatorTests
{
    public static void ClaimPreventsDuplicatePawnAssignmentToSameTarget()
    {
        var claims = new DispatchClaimCoordinator();
        var first = Order("primary", pawn: 1);
        var backup = Order("backup", pawn: 2) with { Target = first.Target with { CellX = 12 } };
        var secondTarget = Order("second-target", pawn: 1) with { Target = new(DispatchTargetKind.Cell, 0, 8, 9) };

        Require(claims.TryCreateClaim(first, true, 100), "The first pawn should claim the target.");
        Require(!claims.TryCreateClaim(backup, true, 101), "A moving target cannot be claimed by a second pawn.");
        Require(!claims.TryCreateClaim(secondTarget, true, 101), "A pawn cannot claim a second target.");
        Require(claims.IsTargetClaimedByOther(backup.Target, backup.PawnId, 101),
            "The backup pawn should see the primary pawn's target claim.");
        Require(claims.ReleaseClaim(first.OrderId, false, 101) && claims.TryCreateClaim(backup, true, 101),
            "After the primary pawn cannot take the job, the backup should be eligible immediately.");
    }

    public static void ExpiredClaimReleasesTargetForFallbackPawn()
    {
        var claims = new DispatchClaimCoordinator();
        var expired = Order("primary", pawn: 1, expires: 102);
        Require(claims.TryCreateClaim(expired, true, 100), "The primary pawn should claim the target.");
        Require(claims.MarkDispatched(expired.OrderId, 42, 101), "The primary claim should track its issued job.");
        claims.PruneExpired(102);

        var fallback = Order("backup", pawn: 2);
        Require(claims.TryCreateClaim(fallback, true, 102), "The backup pawn should claim at the expiry tick.");
        Require(claims.GetReadyClaimForPawn(1, false, 102) is null &&
            claims.GetReadyClaimForPawn(2, false, 102)?.Order == fallback,
            "Only the fallback order should be ready after expiry.");
    }

    public static void SnoozedTargetBlocksImmediateReclaimUntilExpiry()
    {
        var claims = new DispatchClaimCoordinator();
        var first = Order("primary", pawn: 1);
        var fallback = Order("backup", pawn: 2);
        Require(claims.TryCreateClaim(first, true, 100), "The primary pawn should claim the target.");
        Require(claims.ReleaseClaim(first.OrderId, true, 101, snoozeTicks: 50), "Cancel should snooze the target.");

        Require(!claims.TryCreateClaim(fallback, true, 101), "The target cannot be reclaimed immediately after cancel.");
        Require(!claims.TryCreateClaim(fallback, true, 150), "The target should stay snoozed through the last tick.");
        Require(claims.TryCreateClaim(fallback, true, 151), "The target can be reclaimed at the snooze expiry tick.");
    }

    public static void EmergencyPassDoesNotDispatchOrdinaryClaim()
    {
        var claims = new DispatchClaimCoordinator();
        var ordinary = Order("ordinary", pawn: 1);
        Require(claims.TryCreateClaim(ordinary, false, 100), "The ordinary work proposal should be recorded.");
        Require(claims.GetReadyClaimForPawn(1, false, 100) is null, "A proposal needs approval before dispatch.");
        Require(claims.AcceptClaim(ordinary.OrderId, 101), "The ordinary work proposal should be accepted.");
        Require(claims.GetReadyClaimForPawn(1, true, 101) is null, "Emergency selection must skip ordinary work.");
        Require(claims.GetReadyClaimForPawn(1, false, 101)?.Order == ordinary, "The normal pass should see ordinary work.");
        Require(claims.MarkDispatched(ordinary.OrderId, 42, 101), "The claim should track the selected job.");
        Require(claims.GetReadyClaimForPawn(1, false, 102) is null, "A claim should issue its job only once.");

        claims.ReleasePawnClaims(1, 102);
        var emergency = ordinary with { OrderId = "emergency", AllowEmergencyPass = true };
        Require(claims.TryCreateClaim(emergency, true, 103), "The emergency order should claim the released target.");
        Require(claims.GetReadyClaimForPawn(1, false, 103) is null &&
            claims.GetReadyClaimForPawn(1, true, 103)?.Order == emergency,
            "An emergency order should be ready only on the emergency pass.");
    }

    public static void InterruptPolicyBlocksPlayerForcedDraftedQueuedAndCriticalNeeds()
    {
        var input = InterruptInput();
        Require(!EmergencyInterruptPolicy.CanInterrupt(input with { IsPlayerForcedJob = true }), "Player-forced work is protected.");
        Require(!EmergencyInterruptPolicy.CanInterrupt(input with { IsDrafted = true }), "Drafted pawns are protected.");
        Require(!EmergencyInterruptPolicy.CanInterrupt(input with { HasQueuedJobs = true }), "Queued work is protected.");
        Require(!EmergencyInterruptPolicy.CanInterrupt(input with { HasCriticalNeed = true }), "Critical needs are protected.");
        Require(!EmergencyInterruptPolicy.CanInterrupt(input with { IsInMentalState = true }), "Mental states are protected.");
        Require(!EmergencyInterruptPolicy.CanInterrupt(input with { IsResumableJob = false }), "Non-resumable jobs are protected.");
    }

    public static void InterruptPolicyAllowsResumableJobForCriticalClaimAfterCooldown()
    {
        var claims = new DispatchClaimCoordinator();
        var input = InterruptInput() with { LastInterruptTick = claims.GetLastInterruptTick(1) };
        Require(EmergencyInterruptPolicy.CanInterrupt(input), "A pawn with no prior interrupt should be eligible.");

        claims.RecordInterrupt(1, 300);
        input = input with { LastInterruptTick = claims.GetLastInterruptTick(1) };
        Require(!EmergencyInterruptPolicy.CanInterrupt(input with { CurrentTick = 399 }), "The cooldown must elapse.");
        Require(EmergencyInterruptPolicy.CanInterrupt(input with { CurrentTick = 400 }), "A critical order can interrupt at the boundary.");
        Require(!EmergencyInterruptPolicy.CanInterrupt(input with { OrderUrgency = DispatchUrgency.High }), "High urgency does not justify interruption.");
        Require(!EmergencyInterruptPolicy.CanInterrupt(input with { InterruptsEnabled = false }), "Interrupts require opt-in.");
    }

    private static DispatchOrder Order(string id, int pawn, int expires = 250) =>
        new(id, AutomationCategory.MedicalTriage, DispatchUrgency.Critical, pawn, $"Pawn {pawn}",
            "DoctorTend", new(DispatchTargetKind.Thing, 10, 4, 5), "Patient", "Tend bleeding", false, 100, expires);

    private static InterruptEvaluationInput InterruptInput() =>
        new(true, DispatchUrgency.Critical, false, false, false, false, true, false, 400, -1, 100);
}
