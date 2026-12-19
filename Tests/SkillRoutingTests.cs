using OptimalWork.Core;

namespace OptimalWork.Tests;

internal static class SkillRoutingTests
{
    internal static void QualityFurnitureAndScarceOrganHarvestClassifyAsHighStakes()
    {
        Program.Require(SkillStakesClassifier.Classify(new(true, false, false, false, true, false)) ==
            TaskStakes.HighStakes, "Quality furniture needs specialist routing.");
        Program.Require(SkillStakesClassifier.Classify(new(false, false, true, false, true, false)) ==
            TaskStakes.HighStakes, "An organ harvest with no spare needs specialist routing.");
        Program.Require(SkillStakesClassifier.Classify(new(false, true, false, false, false, false)) ==
            TaskStakes.HighStakes, "Critical colonist surgery needs specialist routing regardless of XP.");
        Program.Require(SkillStakesClassifier.Classify(new(false, false, false, true, true, false)) ==
            TaskStakes.HighStakes, "A rare-material wall needs specialist routing.");
    }

    internal static void CheapWallsAndDeconstructionClassifyAsLowStakes()
    {
        Program.Require(SkillStakesClassifier.Classify(new(false, false, false, false, true, false)) ==
            TaskStakes.LowStakes, "A cheap wall can be used for training.");
        Program.Require(SkillStakesClassifier.Classify(new(false, false, false, true, false, true)) ==
            TaskStakes.LowStakes, "Deconstruction does not become high stakes because the material is rare.");
    }

    internal static void HighStakesRoutesToBestSpecialistWhileLowStakesRoutesToPassionateApprentice()
    {
        SkillWorkerSnapshot[] workers =
        [
            new(1, "Specialist", 14, PassionTier.None, 1.15, true, true, 24),
            new(2, "Apprentice", 5, PassionTier.Major, 0.6, true, true, 10),
            new(3, "Other worker", 7, PassionTier.None, 0.8, true, true, 1),
            new(4, "Restricted expert", 20, PassionTier.Major, 1.3, false, true, 1),
            new(5, "Out of range", 4, PassionTier.Major, 1.3, true, true, 1)
        ];
        var task = new ManagedSkillTask("frame", "Construction", TaskStakes.HighStakes, true, 5, 16, 8, 3);
        Program.Require(SkillRoutingPlanner.SelectWorker(task, workers, 100) is
            { PreferredPawnId: 1, IsApprenticeRoute: false }, "High stakes should favor the eligible specialist.");
        var low = task with { Stakes = TaskStakes.LowStakes };
        Program.Require(SkillRoutingPlanner.SelectWorker(low, workers, 100) is
            { PreferredPawnId: 2, IsApprenticeRoute: true }, "Passion should beat skill and distance for training.");
        workers[1] = workers[1] with { IsAvailableNow = false };
        Program.Require(SkillRoutingPlanner.SelectWorker(low, workers, 100) is
            { PreferredPawnId: 3, IsApprenticeRoute: true }, "An available apprentice can train without a passion.");
        Program.Require(SkillRoutingPlanner.SelectWorker(low with { AwardsSkillXp = false }, workers, 100) is
            { PreferredPawnId: 3, IsApprenticeRoute: false }, "A task without XP should skip apprentice routing.");
    }

    internal static void ApprenticeRoutingStopsOnceBackupSkillTargetCoverageIsMet()
    {
        var task = new ManagedSkillTask("frame", "Construction", TaskStakes.LowStakes, true, 0, 20, 8, 2);
        SkillWorkerSnapshot[] workers =
        [
            new(1, "Nearby worker", 14, PassionTier.None, 1.0, true, true, 1),
            new(2, "Off-duty backup", 8, PassionTier.None, 0.8, true, false, 3),
            new(3, "Apprentice", 7, PassionTier.Major, 0.7, true, true, 5)
        ];
        Program.Require(SkillRoutingPlanner.SelectWorker(task, workers, 0) is
            { PreferredPawnId: 1, IsApprenticeRoute: false }, "The off-duty skilled backup should count toward coverage.");
        workers[1] = workers[1] with { IsAssignedToWorkType = false };
        Program.Require(SkillRoutingPlanner.SelectWorker(task, workers, 0) is
            { PreferredPawnId: 3, IsApprenticeRoute: true }, "A skilled worker with the work type disabled should not count.");
        workers[1] = workers[1] with { SkillLevel = 7, IsAssignedToWorkType = true };
        Program.Require(SkillRoutingPlanner.SelectWorker(task, workers, 0) is
            { PreferredPawnId: 3, IsApprenticeRoute: true }, "Training should resume when coverage is below target.");
    }

    internal static void PrisonerOperationRequiresOptInUnlessHighStakes()
    {
        var task = new ManagedSkillTask("prisoner bill", "Medicine", TaskStakes.LowStakes, true, 0, 20, 8, 2,
            AllowLowStakesRouting: false);
        SkillWorkerSnapshot[] workers =
        [
            new(1, "Specialist", 16, PassionTier.None, 1.2, true, true, 8),
            new(2, "Apprentice", 5, PassionTier.Major, 0.6, true, true, 2)
        ];
        int probes = 0;
        var decision = SkillRoutingPlanner.SelectVerifiedWorker(task, workers, 0, _ => ++probes > 0, 3, out _);
        Program.Require(decision is null && probes == 0, "Leave an unopted prisoner operation to vanilla without probing.");

        var harvest = SkillStakesClassifier.Classify(new(false, false, true, false, true, false));
        Program.Require(SkillRoutingPlanner.SelectWorker(task with { Stakes = harvest }, workers, 0) is
            { PreferredPawnId: 1, IsApprenticeRoute: false }, "Scarce-organ harvest must still favor the specialist.");
        Program.Require(SkillRoutingPlanner.SelectWorker(task with { AllowLowStakesRouting = true }, workers, 0) is
            { PreferredPawnId: 2, IsApprenticeRoute: true }, "An opted-in low-stakes operation may train the apprentice.");
    }

    internal static void AcceptedSupplyBillKeepsItsExpertWhileUnclaimedCookingTrains()
    {
        const string supplyBillId = "Bill_1";
        const string otherBillId = "Bill_2";
        var task = new ManagedSkillTask($"bill:{supplyBillId}", "Cooking", TaskStakes.LowStakes, true, 0, 20, 8, 2);
        SkillWorkerSnapshot[] workers =
        [
            new(1, "Expert cook", 15, PassionTier.None, 1.2, true, true, 1),
            new(2, "Idle trainee", 5, PassionTier.Major, 0.6, true, true, 3)
        ];
        var stove = new DispatchTargetKey(DispatchTargetKind.Thing, 42, 0, 0);
        var order = new DispatchOrder("supply-cooking", AutomationCategory.FoodAndRecovery, DispatchUrgency.Critical,
            1, "Expert cook", "CookMeals", stove with { CellX = 5, CellZ = 6 }, "Stove", "Restore meal supply",
            false, 100, 200) { FoodBillLoadId = supplyBillId };
        var claims = new DispatchClaimCoordinator();
        SkillRoutingDecision? RouteBill(int pawnId, DispatchTargetKey target, string billId, int tick) =>
            claims.HasAcceptedBillClaim(pawnId, target, billId, tick)
                ? null : SkillRoutingPlanner.SelectWorker(task with { TaskKey = $"bill:{billId}" }, workers, tick);

        Program.Require(RouteBill(1, stove, supplyBillId, 100) is { PreferredPawnId: 2, IsApprenticeRoute: true },
            "Ordinary cooking should train the apprentice.");
        Program.Require(claims.TryCreateClaim(order, false, 100), "Create a pending supply recommendation.");
        Program.Require(RouteBill(1, stove, supplyBillId, 100) is { PreferredPawnId: 2, IsApprenticeRoute: true },
            "A pending recommendation must leave skill routing in effect for the proposed bill.");
        Program.Require(claims.AcceptClaim(order.OrderId, 101),
            "The player should be able to accept the recommended supply assignment.");
        Program.Require(RouteBill(1, stove, supplyBillId, 101) is null,
            "Skill routing must let the approved cook reach vanilla bill eligibility.");
        Program.Require(RouteBill(1, stove, otherBillId, 101) is { PreferredPawnId: 2, IsApprenticeRoute: true },
            "A second bill on the same stove must still route to the apprentice.");
        Program.Require(RouteBill(2, stove, supplyBillId, 101) is { PreferredPawnId: 2, IsApprenticeRoute: true } &&
            RouteBill(1, stove with { ThingId = 43 }, supplyBillId, 101) is { PreferredPawnId: 2, IsApprenticeRoute: true } &&
            RouteBill(1, stove, supplyBillId, 200) is { PreferredPawnId: 2, IsApprenticeRoute: true },
            "The routing exemption must match the claim's pawn, workstation, and lifetime.");

        var refinery = new DispatchTargetKey(DispatchTargetKind.Thing, 44, 0, 0);
        var fuelOrder = new DispatchOrder("supply-fuel", AutomationCategory.FuelAndPower, DispatchUrgency.Critical,
            1, "Expert refiner", "RefineFuel", refinery, "Refinery", "Restore fuel supply",
            false, 200, 300) { FuelBillLoadId = supplyBillId };
        Program.Require(claims.TryCreateClaim(fuelOrder, true, 200), "Create an auto-accepted refinery dispatch.");
        Program.Require(claims.HasAcceptedBillClaim(1, refinery, supplyBillId, 200) &&
            !claims.HasAcceptedBillClaim(1, refinery, otherBillId, 200),
            "Only the assigned fuel bill should be exempt at the refinery.");
    }

    internal static void DisabledScannerTagExcludesWorkerButBusyEligibleBackupCounts()
    {
        var task = new ManagedSkillTask("produce drugs", "Crafting", TaskStakes.LowStakes, true, 0, 20, 8, 2);
        SkillWorkerSnapshot[] workers =
        [
            new(1, "Available crafter", 14, PassionTier.None, 1.0, true, true, 2),
            new(2, "Crafter with Intellectual disabled", 20, PassionTier.None, 1.5, true, true, 1,
                IsAssignedToWorkType: SkillRoutingPlanner.IsWorkTypeEligible(true, false, true)),
            new(3, "Apprentice", 5, PassionTier.Major, 0.6, true, true, 3)
        ];

        Program.Require(SkillRoutingPlanner.SelectWorker(task, workers, 100) is
            { PreferredPawnId: 3, IsApprenticeRoute: true }, "The scanner-ineligible expert must not count toward coverage.");
        Program.Require(SkillRoutingPlanner.SelectWorker(task with { Stakes = TaskStakes.HighStakes }, workers, 100) is
            { PreferredPawnId: 1 }, "The scanner-ineligible expert must not be selected even when available.");
        workers[1] = workers[1] with
        {
            IsAssignedToWorkType = SkillRoutingPlanner.IsWorkTypeEligible(true, false, false),
            IsAvailableNow = false
        };
        Program.Require(SkillRoutingPlanner.SelectWorker(task, workers, 100) is
            { PreferredPawnId: 1, IsApprenticeRoute: false }, "A busy but scanner-eligible backup should count toward coverage.");
    }

    internal static void UniqueIngredientAccessSelectsAndRevalidatesBackupDoctor()
    {
        var task = new ManagedSkillTask("implant", "Medicine", TaskStakes.HighStakes, true, 0, 20, 8, 2);
        SkillWorkerSnapshot[] workers =
        [
            new(1, "Specialist", 17, PassionTier.None, 1.3, true, true, 1),
            new(2, "Backup", 10, PassionTier.None, 1.0, true, true, 4)
        ];
        bool backupCanReachUniqueIngredient = true;
        bool CanStart(int id) => id == 2 && backupCanReachUniqueIngredient;

        var decision = SkillRoutingPlanner.SelectVerifiedWorker(task, workers, 0, CanStart, 3, out bool exhausted)
            ?? throw new System.InvalidOperationException("Select the backup who can reach the unique ingredient.");
        Program.Require(decision.PreferredPawnId == 2 && !exhausted, "Skip the specialist who cannot reach the unique ingredient.");
        var guard = new AntiBypassGuard();
        guard.SetGuard(decision);
        Program.Require(guard.ShouldDeferPawn(task.TaskKey, 1, 1, CanStart), "Defer while the backup can still start.");
        backupCanReachUniqueIngredient = false;
        Program.Require(!guard.ShouldDeferPawn(task.TaskKey, 1, 2, CanStart) &&
            guard.TryGetActiveGuard(task.TaskKey, 2) is null, "Release the guard when the backup loses access.");
    }

    internal static void ExpiredGuardLetsBothBillPollsThroughAndPrunesVanishedTasks()
    {
        var guard = new AntiBypassGuard();
        var decision = new SkillRoutingDecision("late poll", 1, "Preferred worker", false, "Specialist", 900);
        guard.SetGuard(decision);
        guard.SetGuard(decision with { TaskKey = "vanished task" });
        guard.PruneExpired(960);
        Program.Require(guard.TryGetActiveGuard(decision.TaskKey, 1050) is null &&
            guard.TryConsumePendingFallback(decision.TaskKey, 2, 1050), "HasJobOnThing must pass after periodic pruning.");
        Program.Require(guard.TryConsumePendingFallback(decision.TaskKey, 2, 1050),
            "JobOnThing must also pass for the same pawn and bill in the same tick.");
        Program.Require(!guard.TryConsumePendingFallback(decision.TaskKey, 2, 1051),
            "The same pawn must be eligible for normal routing again on the next tick.");

        guard.SetGuard(decision with { TaskKey = "poll detects expiry" });
        Program.Require(guard.TryGetActiveGuard("poll detects expiry", 1050) is null &&
            guard.TryConsumePendingFallback("poll detects expiry", 2, 1050), "A poll that discovers expiry must get the same fallback.");
        Program.Require(!guard.TryConsumePendingFallback("poll detects expiry", 3, 1050),
            "A different pawn must re-evaluate normally even in the same tick.");
        guard.PruneExpired(60_900);
        Program.Require(!guard.TryConsumePendingFallback("vanished task", 2, 60_900),
            "Stale fallback for a vanished task must be removed.");
    }

    internal static void MinorTendingTrainsApprenticesAndLeavesProtectedTendingAlone()
    {
        var task = new ManagedSkillTask("tend:1", "Medicine", TaskStakes.LowStakes, true, 0, 20, 8, 2);
        SkillWorkerSnapshot[] workers =
        [
            new(1, "Doctor", 15, PassionTier.None, 1.2, true, true, 1),
            new(2, "Apprentice", 5, PassionTier.Major, 0.6, true, true, 3)
        ];
        SkillRoutingDecision? RouteTend(bool forced = false, bool selfTend = false, bool humanlike = true,
            bool emergency = false, float bleedRate = 0f, bool urgentCondition = false, bool hasMedicalClaim = false) =>
            SkillRoutingPlanner.CanRouteMinorTend(forced, selfTend, humanlike, emergency, bleedRate, urgentCondition,
                hasMedicalClaim) ? SkillRoutingPlanner.SelectWorker(task, workers, 0) : null;

        Program.Require(RouteTend() is { PreferredPawnId: 2, IsApprenticeRoute: true },
            "Ordinary minor tending should train the apprentice.");
        Program.Require(RouteTend(forced: true) is null, "Forced tending must stay with the selected doctor.");
        Program.Require(RouteTend(selfTend: true) is null, "Self-tend must remain available.");
        Program.Require(RouteTend(humanlike: false) is null, "This routing should leave animal tending alone.");
        Program.Require(RouteTend(emergency: true) is null, "The emergency work giver must retain control.");
        Program.Require(RouteTend(bleedRate: 0.01f) is null && RouteTend(bleedRate: 0.002f) is null,
            "Patients above the triage bleeding threshold must bypass training before any claim exists.");
        Program.Require(RouteTend(bleedRate: 0.001f) is { PreferredPawnId: 2, IsApprenticeRoute: true },
            "Bleeding right at the threshold can remain minor tending.");
        Program.Require(RouteTend(urgentCondition: true) is null, "A life-threatening condition must bypass training.");
        Program.Require(RouteTend(hasMedicalClaim: true) is null, "A medical triage claim must retain control.");
    }

    internal static void WorkTypeTargetsOverrideDefaultAndClampToSupportedLevels()
    {
        var targets = new System.Collections.Generic.Dictionary<string, int>
        {
            ["Construction"] = 8,
            ["Medicine"] = 12,
            ["TooLow"] = 1,
            ["TooHigh"] = 20
        };
        int Resolve(string workType) => SkillTargetResolver.ResolveBackupSkillTarget(workType, 10, targets);
        Program.Require(Resolve("Construction") == 8 && Resolve("Medicine") == 12 && Resolve("Crafting") == 10,
            "Work types should resolve their own targets and inherit the shared default when unset.");
        Program.Require(targets.Remove("Medicine") && Resolve("Medicine") == 10, "Reset should restore inheritance.");
        Program.Require(Resolve("TooLow") == 4 && Resolve("TooHigh") == 16 &&
            SkillTargetResolver.ResolveBackupSkillTarget("Crafting", 18, null) == 16,
            "Both loaded overrides and the inherited target must stay within the supported range.");
    }

    internal static void FrameStakesUseAdjustedCostAndScarceStock()
    {
        static TaskStakes Classify(params MaterialCostSnapshot[] materials) =>
            SkillStakesClassifier.Classify(new(false, false, false,
                SkillStakesClassifier.EvaluateRareMaterial(materials), true, false));

        Program.Require(Classify(new MaterialCostSnapshot(50, 1.0, 100)) == TaskStakes.HighStakes,
            "A small-volume silver wall has 50 units of adjusted material cost.");
        Program.Require(Classify(new MaterialCostSnapshot(5, 9.0, 100)) == TaskStakes.HighStakes,
            "Plasteel's total material value warrants specialist routing.");
        foreach (double price in new[] { 0.9, 1.2, 1.9 })
        {
            Program.Require(Classify(new MaterialCostSnapshot(5, price, 0)) == TaskStakes.LowStakes &&
                Classify(new MaterialCostSnapshot(5, price, 10)) == TaskStakes.LowStakes,
                "Cheap stone, wood and steel walls stay low stakes even with no spare stock.");
        }

        Program.Require(Classify(new(10, 2, 9), new(5, 1, 5)) == TaskStakes.HighStakes &&
            Classify(new(10, 2, 10), new(5, 1, 5)) == TaskStakes.LowStakes,
            "A nearly depleted reserve raises stakes for a meaningful part of a moderately priced frame.");
        Program.Require(Classify(new MaterialCostSnapshot(2, 5, 1)) == TaskStakes.HighStakes &&
            Classify(new MaterialCostSnapshot(2, 5, 2)) == TaskStakes.LowStakes,
            "A costly unit with insufficient stock raises stakes even at low total cost.");
    }

    internal static void MissingMaterialsExhaustProbeBudgetAndLeaveTheTaskToVanilla()
    {
        var task = new ManagedSkillTask("bill", "Crafting", TaskStakes.HighStakes, true, 0, 20, 8, 2);
        var workers = new SkillWorkerSnapshot[6];
        for (int i = 0; i < workers.Length; i++)
            workers[i] = new(i + 1, "Worker", 15 - i, PassionTier.None, 1.0, true, true, 1);

        var probed = new System.Collections.Generic.List<int>();
        bool CanStart(int id)
        {
            probed.Add(id);
            return false;
        }

        var decision = SkillRoutingPlanner.SelectVerifiedWorker(task, workers, 0, CanStart, 3, out bool exhausted);
        Program.Require(decision is null && exhausted && probed.Count == 3 &&
            probed[0] == 1 && probed[1] == 2 && probed[2] == 3,
            "Missing materials must leave the task to vanilla after checking only the top three workers.");
    }

    internal static void FasterLearnerWinsBetweenEquallyPassionateApprentices()
    {
        var task = new ManagedSkillTask("bill", "Crafting", TaskStakes.LowStakes, true, 0, 20, 8, 2);
        SkillWorkerSnapshot[] workers =
        [
            new(1, "Saturated apprentice", 6, PassionTier.Minor, 0.6, true, true, 1, LearningRateFactor: 0.2),
            new(2, "Unsaturated apprentice", 4, PassionTier.Minor, 0.4, true, true, 3, LearningRateFactor: 1.0)
        ];
        Program.Require(SkillRoutingPlanner.SelectWorker(task, workers, 0) is
            { PreferredPawnId: 2, IsApprenticeRoute: true }, "Learning speed should beat skill and distance at equal passion.");
        workers[0] = workers[0] with { Passion = PassionTier.Major };
        Program.Require(SkillRoutingPlanner.SelectWorker(task, workers, 0) is
            { PreferredPawnId: 1, IsApprenticeRoute: true }, "Passion should still take precedence over learning speed.");
    }

    internal static void AntiBypassGuardDefersWrongPawnUnderBothPollingOrdersAndFallsBackOnExpiryOrUnavailability()
    {
        var decision = new SkillRoutingDecision("bill", 1, "Preferred worker", false, "Specialist", 20);
        foreach (int[] polling in new[] { new[] { 1, 2 }, new[] { 2, 1 } })
        {
            var guard = new AntiBypassGuard();
            guard.SetGuard(decision);
            foreach (int pawnId in polling)
            {
                Program.Require(guard.ShouldDeferPawn("bill", pawnId, 19, availableId => availableId == 1) == (pawnId == 2),
                    "Polling order must not let a nonpreferred worker take a guarded bill.");
            }

            Program.Require(!guard.ShouldDeferPawn("bill", 2, 20, _ => true) &&
                guard.TryGetActiveGuard("bill", 20) is null, "The expiry tick must release the bill immediately.");
            guard.SetGuard(decision);
            Program.Require(!guard.ShouldDeferPawn("bill", 2, 19, _ => false) &&
                !guard.ShouldDeferPawn("bill", 2, 19, _ => true), "An unavailable preferred worker must release the guard.");
        }
    }
}
