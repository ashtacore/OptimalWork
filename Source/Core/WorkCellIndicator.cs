using System.Collections.Generic;

namespace OptimalWork.Core;

public enum WorkCellOverrideDirection { None = 0, Raised = 1, Lowered = 2 }

public enum WorkCellOverrideKind { None = 0, PendingRecommendation = 1, ActiveAutoOverride = 2 }

public readonly record struct AppliedPriorityOverride(int PreviousPriority, int AppliedPriority, int AppliedTick);

internal sealed class ActiveAutoOverrideStore
{
    private readonly Dictionary<(int PawnId, string WorkTypeDefName), AppliedPriorityOverride> records = new();

    public void Record(int pawnId, string workTypeDefName, AppliedPriorityOverride applied) =>
        records[(pawnId, workTypeDefName)] = applied;

    public void Retire(int pawnId, string workTypeDefName) => records.Remove((pawnId, workTypeDefName));

    public void Clear() => records.Clear();

    public AppliedPriorityOverride? ResolveForLivePriority(int pawnId, string workTypeDefName, int livePriority)
    {
        var key = (pawnId, workTypeDefName);
        if (!records.TryGetValue(key, out var applied))
            return null;
        if (livePriority == applied.AppliedPriority)
            return applied;

        records.Remove(key);
        return null;
    }
}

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
        if (pendingProposal is not null && pendingProposal.CurrentPriority == currentPriority)
        {
            var direction = ResolveDirection(pendingProposal.CurrentPriority, pendingProposal.ProposedPriority);
            if (direction != WorkCellOverrideDirection.None)
                return new(direction, WorkCellOverrideKind.PendingRecommendation,
                    pendingProposal.CurrentPriority, pendingProposal.ProposedPriority);
        }

        if (activeOverride is { } applied && currentPriority == applied.AppliedPriority)
        {
            var direction = ResolveDirection(applied.PreviousPriority, applied.AppliedPriority);
            if (direction != WorkCellOverrideDirection.None)
                return new(direction, WorkCellOverrideKind.ActiveAutoOverride, applied.PreviousPriority, applied.AppliedPriority);
        }

        return default;
    }

    public static string? FormatTooltipLine(WorkCellOverrideIndicator indicator)
    {
        if (!indicator.HasIndicator)
            return null;

        var action = indicator.Kind switch
        {
            WorkCellOverrideKind.PendingRecommendation => "Pending recommendation",
            WorkCellOverrideKind.ActiveAutoOverride => "Auto applied",
            _ => null
        };
        return action is null ? null :
            $"OptimalWork: {action} {FormatPriority(indicator.PreviousPriority)} → {FormatPriority(indicator.TargetPriority)}";
    }

    private static string FormatPriority(int priority) => priority == 0 ? "Off" : priority.ToString();
}
