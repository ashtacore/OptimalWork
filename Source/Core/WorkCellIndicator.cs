namespace OptimalWork.Core;

public enum WorkCellOverrideDirection { None = 0, Raised = 1, Lowered = 2 }

public enum WorkCellOverrideKind { None = 0, PendingRecommendation = 1, ActiveAutoOverride = 2 }

public readonly record struct AppliedPriorityOverride(int PreviousPriority, int AppliedPriority, int AppliedTick);

public readonly record struct WorkCellOverrideIndicator(
    WorkCellOverrideDirection Direction,
    WorkCellOverrideKind Kind,
    int PreviousPriority,
    int TargetPriority)
{
    public bool HasIndicator => Direction != WorkCellOverrideDirection.None && Kind != WorkCellOverrideKind.None;
}

public static class WorkCellIndicatorResolver
{
    public static WorkCellOverrideDirection ResolveDirection(int previousPriority, int targetPriority)
    {
        if (previousPriority == targetPriority)
            return WorkCellOverrideDirection.None;
        if (previousPriority == 0 && targetPriority > 0)
            return WorkCellOverrideDirection.Raised;
        if (previousPriority > 0 && targetPriority == 0)
            return WorkCellOverrideDirection.Lowered;

        return targetPriority < previousPriority ? WorkCellOverrideDirection.Raised : WorkCellOverrideDirection.Lowered;
    }

    public static WorkCellOverrideIndicator Resolve(
        int currentPriority, WorkPriorityProposal? pendingProposal, AppliedPriorityOverride? activeOverride)
    {
        if (pendingProposal is not null)
        {
            var direction = ResolveDirection(pendingProposal.CurrentPriority, pendingProposal.ProposedPriority);
            if (direction != WorkCellOverrideDirection.None)
                return new(direction, WorkCellOverrideKind.PendingRecommendation,
                    pendingProposal.CurrentPriority, pendingProposal.ProposedPriority);
        }
        else if (activeOverride is { } applied && currentPriority == applied.AppliedPriority)
        {
            var direction = ResolveDirection(applied.PreviousPriority, applied.AppliedPriority);
            if (direction != WorkCellOverrideDirection.None)
                return new(direction, WorkCellOverrideKind.ActiveAutoOverride, applied.PreviousPriority, applied.AppliedPriority);
        }

        return default;
    }
}
