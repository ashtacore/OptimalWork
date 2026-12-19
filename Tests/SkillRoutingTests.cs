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
        workers[1] = workers[1] with { SkillLevel = 7 };
        Program.Require(SkillRoutingPlanner.SelectWorker(task, workers, 0) is
            { PreferredPawnId: 3, IsApprenticeRoute: true }, "Training should resume when coverage is below target.");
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
