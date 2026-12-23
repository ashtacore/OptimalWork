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

    internal static void ManualPriorityEditsInvalidatePendingRecommendation()
    {
        var pending = new WorkPriorityProposal(1, "Pawn", "Cooking", "Cook", 3, 1, "Coverage changed.");
        foreach (int livePriority in new[] { 1, 4, 2 })
        {
            var indicator = WorkCellIndicatorResolver.Resolve(livePriority, pending, null);
            Program.Require(!indicator.HasIndicator,
                $"Expected the 3 → 1 recommendation to disappear after a manual edit to {livePriority}.");
        }

        var applied = new AppliedPriorityOverride(4, 2, 100);
        var fallback = WorkCellIndicatorResolver.Resolve(2, pending, applied);
        Program.Require(fallback == new WorkCellOverrideIndicator(Raised, WorkCellOverrideKind.ActiveAutoOverride, 4, 2),
            "Expected a valid Auto override to show when the pending recommendation is stale.");
    }

    internal static void ManualPriorityChangeRetiresAutoOverride()
    {
        var store = new ActiveAutoOverrideStore();
        store.Record(1, "Cooking", new AppliedPriorityOverride(3, 1, 100));

        var applied = WorkCellIndicatorResolver.Resolve(1, null, store.ResolveForLivePriority(1, "Cooking", 1));
        var changed = WorkCellIndicatorResolver.Resolve(2, null, store.ResolveForLivePriority(1, "Cooking", 2));
        var restored = WorkCellIndicatorResolver.Resolve(1, null, store.ResolveForLivePriority(1, "Cooking", 1));

        Program.Require(applied.Kind == WorkCellOverrideKind.ActiveAutoOverride,
            "Expected the Auto arrow when Auto sets Cooking from 3 to 1.");
        Program.Require(!changed.HasIndicator && !restored.HasIndicator,
            "Expected the Auto arrow to stay gone after manual edits from 1 to 2 and back to 1.");
    }

    internal static void TooltipExplainsIndicatorAndFormatsOff()
    {
        (WorkCellOverrideIndicator Indicator, string? Expected)[] cases =
        [
            (new(Raised, WorkCellOverrideKind.PendingRecommendation, 3, 1), "OptimalWork: Pending recommendation 3 → 1"),
            (new(Raised, WorkCellOverrideKind.PendingRecommendation, 0, 3), "OptimalWork: Pending recommendation Off → 3"),
            (new(Lowered, WorkCellOverrideKind.PendingRecommendation, 3, 0), "OptimalWork: Pending recommendation 3 → Off"),
            (new(Raised, WorkCellOverrideKind.ActiveAutoOverride, 3, 1), "OptimalWork: Auto applied 3 → 1"),
            (default, null)
        ];

        foreach (var (indicator, expected) in cases)
        {
            Program.Require(WorkCellIndicatorResolver.FormatTooltipLine(indicator) == expected,
                $"Expected tooltip detail '{expected}' for {indicator}.");
        }
    }

    internal static void OffscreenBulkEditsRetireAutoArrowBeforeRepaint()
    {
        var store = new ActiveAutoOverrideStore();
        store.Record(1, "Cooking", new AppliedPriorityOverride(3, 1, 100));
        Program.Require(IndicatorAt(1).Kind == WorkCellOverrideKind.ActiveAutoOverride,
            "Auto raising Cooking from 3 to 1 should display an Auto arrow.");

        // The first edit sets priority 2. Its setter retires the record before any repaint.
        store.Retire(1, "Cooking");
        Program.Require(!IndicatorAt(1).HasIndicator,
            "The first edit must remove the override immediately, even when queried for its applied priority.");

        // The second edit sets priority 1 again while the row is still offscreen.
        store.Retire(1, "Cooking");
        Program.Require(!IndicatorAt(1).HasIndicator,
            "The old Auto arrow must stay gone when the row comes back onscreen at priority 1.");

        WorkCellOverrideIndicator IndicatorAt(int priority) =>
            WorkCellIndicatorResolver.Resolve(priority, null, store.ResolveForLivePriority(1, "Cooking", priority));
    }

    internal static void NoChangeShowsNoIndicator()
    {
        var indicator = WorkCellIndicatorResolver.Resolve(2, null, null);

        Program.Require(!indicator.HasIndicator && indicator == default,
            "Expected no arrow without a recommendation or an Auto override.");
    }
}
