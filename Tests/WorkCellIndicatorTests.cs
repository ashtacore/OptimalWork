using OptimalWork.Core;
using static OptimalWork.Core.WorkCellOverrideDirection;

namespace OptimalWork.Tests;

internal static class WorkCellIndicatorTests
{
    internal static void DirectionFollowsWorkPriorityOrder()
    {
        (int Previous, int Target, WorkCellOverrideDirection Expected)[] cases =
        [
            (3, 1, Raised),
            (1, 3, Lowered),
            (0, 3, Raised),
            (2, 0, Lowered),
            (2, 2, None)
        ];

        foreach (var (previous, target, expected) in cases)
        {
            Program.Require(WorkCellIndicatorResolver.ResolveDirection(previous, target) == expected,
                $"Expected {previous} → {target} to resolve to {expected}.");
        }
    }

    internal static void PendingRecommendationTakesPrecedenceOverAutoOverride()
    {
        var applied = new AppliedPriorityOverride(3, 1, 100);
        var pending = new WorkPriorityProposal(1, "Pawn", "Cooking", "Cook", 1, 2, "Coverage changed.");

        var indicator = WorkCellIndicatorResolver.Resolve(1, pending, applied);

        Program.Require(indicator.HasIndicator &&
            indicator == new WorkCellOverrideIndicator(Lowered, WorkCellOverrideKind.PendingRecommendation, 1, 2),
            "Expected the pending downward recommendation to supersede the applied upward override.");
    }

    internal static void AutoOverrideShowsOnlyWhileItsPriorityIsCurrent()
    {
        var applied = new AppliedPriorityOverride(3, 1, 100);

        var current = WorkCellIndicatorResolver.Resolve(1, null, applied);
        var changed = WorkCellIndicatorResolver.Resolve(2, null, applied);

        Program.Require(current.HasIndicator &&
            current == new WorkCellOverrideIndicator(Raised, WorkCellOverrideKind.ActiveAutoOverride, 3, 1),
            "Expected an upward Auto arrow while the applied priority is current.");
        Program.Require(!changed.HasIndicator && changed == default,
            "Expected the Auto arrow to disappear after the player changes the priority.");
    }

    internal static void NoChangeShowsNoIndicator()
    {
        var indicator = WorkCellIndicatorResolver.Resolve(2, null, null);

        Program.Require(!indicator.HasIndicator && indicator == default,
            "Expected no arrow without a recommendation or an Auto override.");
    }
}
