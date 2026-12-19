using System;
using System.Collections.Generic;
using System.Linq;

namespace OptimalWork.Core;

public static class BaselinePriorityOptimizer
{
    private const double PointsPerPriority = 5;
    private static readonly BaselineOptimizerConfig DefaultConfig = new();

    public static IReadOnlyList<WorkPriorityProposal> Evaluate(
        IReadOnlyList<PawnWorkSnapshot> pawns,
        IReadOnlyList<WorkTypeDemandSnapshot> demands,
        PriorityLockStore locks,
        IReadOnlyDictionary<(int PawnId, string WorkTypeDefName), int> lastChangeTicks,
        int currentTick,
        BaselineOptimizerConfig? config = null)
    {
        config ??= DefaultConfig;
        var proposals = new List<WorkPriorityProposal>();
        var candidates = new List<Candidate>(pawns.Count);
        foreach (var demand in demands.OrderBy(demand => demand.DefName, StringComparer.Ordinal))
        {
            bool hasBacklog = demand.BacklogPressure > 0;
            int coverage = Math.Max(demand.MinCoverage,
                demand.AlwaysStartActive || demand.HasUpcomingCycle || hasBacklog ? 1 : 0);
            if (coverage == 0)
                continue;

            candidates.Clear();
            int fixedCoverage = 0;
            double bestScore = 0;
            foreach (var pawn in pawns)
            {
                // A pawn who cannot perform the active demand cannot fill a coverage slot, even with a locked priority.
                if (!pawn.WorkTypes.TryGetValue(demand.DefName, out var cell) ||
                    cell.Disabled || !double.IsFinite(cell.CapacityFactor) || cell.CapacityFactor <= 0)
                {
                    continue;
                }

                bool enabled = cell.CurrentPriority > 0;
                double score = Score(cell, demand.HasRelevantSkills);
                if (enabled)
                    bestScore = Math.Max(bestScore, score);
                if (locks.IsLocked(pawn.PawnId, demand.DefName) ||
                    (lastChangeTicks.TryGetValue((pawn.PawnId, demand.DefName), out int lastTick) &&
                     (long)currentTick - lastTick < config.CooldownTicks))
                {
                    if (enabled)
                        fixedCoverage++;
                    continue;
                }

                candidates.Add(new Candidate(pawn, cell.CurrentPriority, score));
            }

            // During a quiet period, count existing assignments before activating more workers.
            candidates.Sort((left, right) =>
            {
                if (!hasBacklog)
                {
                    int byEnabled = (right.CurrentPriority > 0).CompareTo(left.CurrentPriority > 0);
                    if (byEnabled != 0)
                        return byEnabled;
                }

                int byScore = right.Score.CompareTo(left.Score);
                if (byScore != 0)
                    return byScore;
                int byIncumbent = (right.CurrentPriority > 0).CompareTo(left.CurrentPriority > 0);
                return byIncumbent != 0 ? byIncumbent : left.Pawn.PawnId.CompareTo(right.Pawn.PawnId);
            });

            int openSlots = Math.Max(0, coverage - fixedCoverage);
            if (openSlots > 0 && candidates.Count > 0)
                bestScore = Math.Max(bestScore, candidates[0].Score);

            for (int i = 0; i < candidates.Count; i++)
            {
                var candidate = candidates[i];
                int current = candidate.CurrentPriority;
                if (current == 0 ? i >= openSlots : !hasBacklog)
                    continue;

                double pressure = hasBacklog ? Math.Min(demand.BacklogPressure, PointsPerPriority) : 0;
                double target = hasBacklog
                    ? 1 + (bestScore - candidate.Score - pressure) / PointsPerPriority
                    : 3;
                int proposed = (int)Math.Round(Math.Clamp(target, 1, Math.Max(1, config.MaxPriority)),
                    MidpointRounding.AwayFromZero);
                if (proposed == current || (current > 0 &&
                    (Math.Abs(target - current) - 0.5) * PointsPerPriority <= config.HysteresisMargin))
                {
                    continue;
                }

                string reason;
                if (current == 0)
                    reason = demand.HasUpcomingCycle && !hasBacklog
                        ? "Maintain coverage for the upcoming work cycle."
                        : "Fill a colony coverage slot.";
                else
                    reason = proposed < current
                        ? "Raise priority for current work based on aptitude."
                        : "Give better-suited workers precedence on the current backlog.";
                proposals.Add(new WorkPriorityProposal(candidate.Pawn.PawnId, candidate.Pawn.PawnName,
                    demand.DefName, demand.Label, current, proposed, reason));
            }
        }

        return proposals.AsReadOnly();
    }

    private static double Score(WorkTypeAptitude cell, bool hasRelevantSkills)
    {
        if (!hasRelevantSkills)
            return 10 * cell.CapacityFactor;

        double passion = cell.Skill.MaxPassion switch
        {
            PassionTier.Minor => 2.5,
            PassionTier.Major => 5.0,
            _ => 0
        };
        return (cell.Skill.AverageLevel + passion) * cell.CapacityFactor;
    }

    private readonly record struct Candidate(PawnWorkSnapshot Pawn, int CurrentPriority, double Score);
}
