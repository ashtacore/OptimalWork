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

    public static void ActiveFuelClaimSurvivesProposalExpiryUntilJobEnds()
    {
        var claims = new DispatchClaimCoordinator();
        var fuel = Order("refinery", pawn: 1, expires: 102) with { Category = AutomationCategory.FuelAndPower };
        var fallback = fuel with { OrderId = "backup", PawnId = 2, ExpiresTick = 250 };
        Require(claims.TryCreateClaim(fuel, true, 100) && claims.MarkDispatched(fuel.OrderId, 42, 101),
            "The refinery should have an active dispatch before the original proposal expires.");
        claims.PruneExpired(102);
        Require(claims.IsTargetClaimedByOther(fuel.Target, 2, 102) && !claims.TryCreateClaim(fallback, true, 102),
            "A running refinery job must keep its target after the proposal deadline.");
        Require(claims.ReleaseClaim(fuel.OrderId, false, 103) && claims.TryCreateClaim(fallback, true, 103),
            "After the job ends, a new worker can claim the refinery.");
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
        Require(!CanInterrupt(input with { Protection = input.Protection with { IsPlayerForcedJob = true } }),
            "Player-forced work is protected.");
        Require(!CanInterrupt(input with { Protection = input.Protection with { IsDrafted = true } }),
            "Drafted pawns are protected.");
        Require(!CanInterrupt(input with { Protection = input.Protection with { HasQueuedJobs = true } }),
            "Queued work is protected.");
        Require(!CanInterrupt(input with { HasCriticalNeed = true }), "Critical needs are protected.");
        Require(!CanInterrupt(input with { Protection = input.Protection with { IsInMentalState = true } }),
            "Mental states are protected.");
        Require(!CanInterrupt(input with { IsResumableJob = false }), "Non-resumable jobs are protected.");
    }

    public static void InterruptPolicyAllowsResumableJobForCriticalClaimAfterCooldown()
    {
        var claims = new DispatchClaimCoordinator();
        var input = InterruptInput() with { LastInterruptTick = claims.GetLastInterruptTick(1) };
        Require(CanInterrupt(input), "A pawn with no prior interrupt should be eligible.");

        claims.RecordInterrupt(1, 300);
        input = input with { LastInterruptTick = claims.GetLastInterruptTick(1) };
        Require(!CanInterrupt(input with { CurrentTick = 399 }), "The cooldown must elapse.");
        Require(CanInterrupt(input with { CurrentTick = 400 }), "A critical order can interrupt at the boundary.");
        Require(!CanInterrupt(input with { OrderUrgency = DispatchUrgency.High }), "High urgency does not justify interruption.");
        Require(!CanInterrupt(input with { InterruptsEnabled = false }), "Interrupts require opt-in.");
    }

    public static void ManualStopBlocksMatchingActiveTreatmentAndAllowsMatchingOrdinaryJob()
    {
        const int claimedJobId = 42;
        JobStopProtection ordinary = default;
        var treatment = ordinary with { IsProtectedJob = true };

        Require(!EmergencyInterruptPolicy.CanManuallyStop(claimedJobId, claimedJobId, treatment),
            "A matching job ID cannot authorize stopping active tending or surgery.");
        Require(EmergencyInterruptPolicy.CanManuallyStop(claimedJobId, claimedJobId, ordinary),
            "A matching ordinary job can be stopped.");
        Require(!EmergencyInterruptPolicy.CanManuallyStop(claimedJobId, claimedJobId + 1, ordinary),
            "A replacement job cannot be stopped by a stale claim.");
        Require(!EmergencyInterruptPolicy.CanManuallyStop(claimedJobId, claimedJobId, ordinary with { HasQueuedJobs = true }),
            "Stop must preserve queued orders even on a matching ordinary job.");
    }

    public static void UnreadyReplacementPreservesInterruptCooldown()
    {
        var claims = new DispatchClaimCoordinator();
        const int pawnId = 1;
        claims.RecordInterrupt(pawnId, 300);
        var input = InterruptInput() with { LastInterruptTick = claims.GetLastInterruptTick(pawnId) };

        bool allowed = EmergencyInterruptPolicy.CanInterrupt(input, replacementReady: false);
        if (allowed)
            claims.RecordInterrupt(pawnId, input.CurrentTick);

        Require(!allowed, "Losing the rescue bed must prevent interrupting the current job.");
        Require(CanInterrupt(input with { LastInterruptTick = claims.GetLastInterruptTick(pawnId) }),
            "Restoring readiness should allow an interrupt immediately, without restarting the cooldown.");
    }

    public static void OpportunisticHaulKeepsRefuelClaimStoppableAcrossUrgentTick()
    {
        const int refuelJobId = 42;
        const int haulJobId = 43;
        const int urgentTick = 220;
        var claims = new DispatchClaimCoordinator();
        var order = Order("refuel", pawn: 1, expires: urgentTick) with
        {
            Category = AutomationCategory.FuelAndPower,
            FuelActionKind = FuelChainActionKind.RefuelDevice
        };
        Require(claims.TryCreateClaim(order, true, 100) && claims.MarkDispatched(order.OrderId, refuelJobId, 101),
            "The refuel job should be dispatched before the opportunistic haul starts.");

        claims.PruneExpired(urgentTick);
        Require(claims.HasActiveClaim(order.Target, order.Category, urgentTick),
            "The queued refuel should keep its claim at the next urgent evaluation, even at proposal expiry.");
        var claim = claims.GetActiveClaims()[0];
        Require(IsTracked(1, refuelJobId, false) && CanStop(1, refuelJobId, false),
            "The lone unforced refuel behind the haul should stay tracked and be stoppable.");
        Require(DispatchClaimCoordinator.IsTrackedDispatchedJobActive(claim, refuelJobId, 0, null, false),
            "The same refuel should stay tracked when the haul ends and refueling starts.");
        Require(EmergencyInterruptPolicy.CanManuallyStop(claim, refuelJobId, 0, null, false, default) &&
            !EmergencyInterruptPolicy.CanManuallyStop(claim, refuelJobId, 1, 99, true, default),
            "A running refuel can be stopped only when no player orders are queued.");

        foreach (var (count, first, forced) in new[] { (1, refuelJobId, true), (1, 99, false), (2, refuelJobId, false) })
        {
            Require(!IsTracked(count, first, forced) && !CanStop(count, first, forced),
                "A forced, unrelated, or longer queue must remain protected.");
        }

        foreach (var protection in new JobStopProtection[]
        {
            new() { IsPlayerForcedJob = true },
            new() { IsProtectedJob = true },
            new() { IsDrafted = true },
            new() { IsInMentalState = true },
            new() { HasQueuedJobs = true }
        })
        {
            Require(!CanStop(1, refuelJobId, false, protection),
                "A tracked refuel cannot authorize interrupting a protected pawn or prefix.");
        }

        Require(claims.ReleaseClaim(order.OrderId, true, urgentTick) &&
            claims.IsTargetSnoozed(order.Target, urgentTick),
            "Stopping the active dispatch after proposal expiry should still snooze its target.");

        bool IsTracked(int count, int first, bool forced) =>
            DispatchClaimCoordinator.IsTrackedDispatchedJobActive(claim, haulJobId, count, first, forced);

        bool CanStop(int count, int first, bool forced, JobStopProtection protection = default) =>
            EmergencyInterruptPolicy.CanManuallyStop(claim, haulJobId, count, first, forced, protection);
    }

    public static void MissingLivePassMembershipReleasesClaimWithoutSnoozing()
    {
        var claims = new DispatchClaimCoordinator();
        var order = Order("urgent-tend", pawn: 1) with { AllowEmergencyPass = true };
        Require(claims.TryCreateClaim(order, true, 100), "The urgent tend order should claim the patient.");
        var claim = claims.GetReadyClaimForPawn(order.PawnId, true, 101)
            ?? throw new System.InvalidOperationException("The accepted claim should reach live pass validation.");

        Require(claims.ValidatePassMembership(claim, isWorkGiverInPass: true, currentTick: 101),
            "Live emergency membership permits the claim to proceed.");
        Require(!claims.ValidatePassMembership(claim, isWorkGiverInPass: false, currentTick: 102),
            "Dispatch and interrupts must stop when the giver moves to the normal pass.");
        Require(claims.GetReadyClaimForPawn(order.PawnId, true, 102) is null,
            "The stale claim must no longer be selectable.");
        Require(claims.TryCreateClaim(Order("fallback", pawn: 2), true, 102),
            "A backup pawn can claim the patient immediately.");
    }

    public static void BleedingEmergencySupersedesUndispatchedFuelClaim()
    {
        var claims = new DispatchClaimCoordinator();
        var fuel = Order("fuel", pawn: 1) with
        {
            Category = AutomationCategory.FuelAndPower,
            Target = new(DispatchTargetKind.Thing, 20, 0, 0)
        };
        Require(claims.TryCreateClaim(fuel, false, 100), "Fuel starts as an unaccepted recommendation.");
        var doctor = new DoctorCandidateSnapshot(1, "Doctor", 1, true, true, false, false, false, false,
            HasPendingFuelClaim: true);
        var patient = new PatientTriageSnapshot(10, "Patient", 0, 0, 5000, true, false, false, false, false, true);
        var edge = new DoctorPatientEdge(1, 10, true, 100, 0, 500);
        var assignment = System.Linq.Enumerable.Single(MedicalTriagePlanner.Plan([patient], [doctor], [edge]));
        var emergency = Order("medical", assignment.DoctorId) with { Urgency = assignment.Urgency };

        Require(!claims.TryCreateClaim(emergency with { Urgency = DispatchUrgency.High }, true, 101),
            "A routine-priority medical order cannot displace the fuel proposal.");
        Require(claims.TryCreateClaim(emergency, true, 102), "The only doctor must be available for the bleeding emergency.");
        Require(claims.TryCreateClaim(fuel with { PawnId = 2 }, false, 103),
            "Superseding a fuel proposal must immediately release its target without snoozing.");

        claims.Clear();
        Require(claims.TryCreateClaim(fuel, true, 100) && claims.MarkDispatched(fuel.OrderId, 42, 101) &&
            !claims.TryCreateClaim(emergency, true, 102),
            "The coordinator must preserve active fuel jobs.");
        Require(!CanInterrupt(InterruptInput() with { Protection = new JobStopProtection(false, false, true, false, false) }),
            "An urgent medical claim does not authorize interruption of player-forced work.");
    }

    public static void BleedingEmergencySupersedesOnlyUndispatchedFoodClaim()
    {
        var claims = new DispatchClaimCoordinator();
        var cook = Order("cook", pawn: 1) with
        {
            Category = AutomationCategory.FoodAndRecovery,
            Target = new(DispatchTargetKind.Thing, 20, 0, 0)
        };
        var emergency = Order("medical", pawn: 1);
        Require(claims.TryCreateClaim(cook, true, 100) &&
            !claims.TryCreateClaim(emergency with { Urgency = DispatchUrgency.High }, true, 101) &&
            claims.TryCreateClaim(emergency, true, 102), "Only critical triage can supersede pending cooking.");
        Require(claims.TryCreateClaim(cook with { PawnId = 2 }, true, 102),
            "Displacing the cook should release the stove without snoozing it.");

        claims.Clear();
        Require(claims.TryCreateClaim(cook, true, 100) && claims.MarkDispatched(cook.OrderId, 42, 101),
            "The cooking claim should track its active job.");
        claims.PruneExpired(251);
        Require(!claims.TryCreateClaim(emergency with { ExpiresTick = 300 }, true, 251),
            "A dispatched food job retains its pawn even after its proposal expiry.");
    }

    private static bool CanInterrupt(InterruptEvaluationInput input) =>
        EmergencyInterruptPolicy.CanInterrupt(input, replacementReady: true);

    private static DispatchOrder Order(string id, int pawn, int expires = 250) =>
        new(id, AutomationCategory.MedicalTriage, DispatchUrgency.Critical, pawn, $"Pawn {pawn}",
            "DoctorTend", new(DispatchTargetKind.Thing, 10, 4, 5), "Patient", "Tend bleeding", false, 100, expires);

    private static InterruptEvaluationInput InterruptInput() =>
        new(true, DispatchUrgency.Critical, default, true, false, 400, -1, 100);
}
