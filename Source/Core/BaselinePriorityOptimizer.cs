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
        var plans = new List<WorkPlan>(demands.Count);
        var primaryByPawn = new Dictionary<int, WorkPlan>(pawns.Count);
        var opportunityScores = new Dictionary<int, double>(pawns.Count);
        foreach (var demand in demands.OrderBy(demand => demand.DefName, StringComparer.Ordinal))
        {
            bool hasBacklog = demand.BacklogPressure > 0;
            int coverage = Math.Max(demand.MinCoverage,
                demand.AlwaysStartActive || demand.HasUpcomingCycle || hasBacklog ? 1 : 0);
            if (coverage == 0)
                continue;

            var plan = new WorkPlan(demand, coverage);
            plans.Add(plan);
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
                {
                    plan.EnabledCount++;
                    plan.BestScore = Math.Max(plan.BestScore, score);
                }

                if (locks.IsLocked(pawn.PawnId, demand.DefName) ||
                    (lastChangeTicks.TryGetValue((pawn.PawnId, demand.DefName), out int lastTick) &&
                     (long)currentTick - lastTick < config.CooldownTicks))
                {
                    if (enabled)
                        plan.FixedCoverage++;
                    // Keep the first plan in ordinal DefName order when natural priorities tie.
                    if (hasBacklog && cell.CurrentPriority == 1 &&
                        (!primaryByPawn.TryGetValue(pawn.PawnId, out var fixedPrimary) ||
                         demand.NaturalPriority > fixedPrimary.Demand.NaturalPriority))
                    {
                        primaryByPawn[pawn.PawnId] = plan;
                    }
                    continue;
                }

                plan.Candidates.Add(new Candidate(pawn, cell.CurrentPriority, score));
                if (hasBacklog)
                    opportunityScores[pawn.PawnId] = opportunityScores.GetValueOrDefault(pawn.PawnId) + score;
            }

            // During a quiet period, count existing assignments before activating more workers.
            plan.Candidates.Sort((left, right) =>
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

            if (hasBacklog && plan.FixedCoverage < coverage && plan.Candidates.Count > 0)
                plan.BestScore = Math.Max(plan.BestScore, plan.Candidates[0].Score);
        }

        foreach (var fixedPrimary in primaryByPawn.Values)
            fixedPrimary.PrimaryCount++;

        AssignPrimaries(plans, primaryByPawn, opportunityScores, config);

        var proposals = new List<WorkPriorityProposal>();
        int maxPriority = Math.Max(1, config.MaxPriority);
        foreach (var plan in plans)
        {
            var demand = plan.Demand;
            bool hasBacklog = demand.BacklogPressure > 0;
            int openSlots = Math.Max(0, plan.Coverage - plan.FixedCoverage - plan.AssignedPrimaries);
            foreach (var candidate in plan.Candidates)
            {
                primaryByPawn.TryGetValue(candidate.Pawn.PawnId, out var primary);
                bool isPrimary = primary == plan;
                int current = candidate.CurrentPriority;
                if (!isPrimary)
                {
                    if (current == 0)
                    {
                        if (openSlots <= 0)
                            continue;
                        openSlots--;
                    }
                    else
                    {
                        openSlots--;
                        if (!hasBacklog)
                            continue;
                    }
                }

                double target = isPrimary ? 1 : hasBacklog ? AptitudeTarget(plan, candidate) : 3;
                bool leftOfPrimary = hasBacklog && primary is not null && !isPrimary &&
                    demand.NaturalPriority >= primary.Demand.NaturalPriority;
                if (hasBacklog && primary is not null && !isPrimary && (leftOfPrimary || plan.PrimaryCount > 0))
                    target = Math.Max(2, target);

                int proposed = (int)Math.Round(Math.Clamp(target, 1, maxPriority),
                    MidpointRounding.AwayFromZero);
                bool resolvesConflict = leftOfPrimary && current == 1 && proposed >= 2;
                if (proposed == current || (current > 0 && !resolvesConflict &&
                    PriorityChangePoints(target, current) <= config.HysteresisMargin))
                {
                    continue;
                }

                string reason;
                if (resolvesConflict)
                    reason = "Keep secondary work below the primary specialty so Work tab order does not starve it.";
                else if (current == 0)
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

    private static void AssignPrimaries(
        List<WorkPlan> plans,
        Dictionary<int, WorkPlan> primaryByPawn,
        Dictionary<int, double> opportunityScores,
        BaselineOptimizerConfig config)
    {
        var backlogs = plans.Where(plan => plan.Demand.BacklogPressure > 0)
            .OrderByDescending(plan => plan.Demand.BacklogPressure)
            .ThenBy(plan => plan.Demand.DefName, StringComparer.Ordinal)
            .ToArray();

        foreach (var plan in backlogs)
        {
            plan.PrimaryCandidates = plan.Candidates
                .Where(candidate => !primaryByPawn.ContainsKey(candidate.Pawn.PawnId) &&
                    (candidate.CurrentPriority <= 1 ||
                     (candidate.CurrentPriority - 1.5) * PointsPerPriority > config.HysteresisMargin))
                .OrderByDescending(candidate => candidate.Score)
                .ThenBy(candidate => opportunityScores[candidate.Pawn.PawnId] - candidate.Score)
                .ThenBy(candidate => candidate.CurrentPriority == 0 ? int.MaxValue : candidate.CurrentPriority)
                .ThenBy(candidate => candidate.Pawn.PawnId)
                .ToArray();

            // Measure scarcity from movable workers. Fixed coverage is counted separately.
            if (plan.PrimaryCandidates.Length > 0)
            {
                plan.CompetitiveThreshold = plan.PrimaryCandidates[0].Score - PointsPerPriority;
                plan.Scarcity = plan.PrimaryCandidates.Count(candidate => candidate.Score >= plan.CompetitiveThreshold);
            }
        }

        // Seed scarce work first, preserving any fixed priority-1 coverage.
        foreach (var plan in backlogs.Where(plan => plan.PrimaryCount == 0).OrderBy(plan => plan.Scarcity))
        {
            if ((FindPrimary(plan, additional: false) ??
                 FindAugmentingSeed(plan, competitiveOnly: true) ??
                 FindAugmentingSeed(plan, competitiveOnly: false)) is { } candidate)
                Assign(plan, candidate);
        }

        while (true)
        {
            WorkPlan? next = null;
            Candidate worker = default;
            double highestAverage = 0;
            foreach (var plan in backlogs)
            {
                double average = plan.Demand.BacklogPressure / (plan.PrimaryCount + 1);
                if (average <= highestAverage || FindPrimary(plan, additional: true) is not { } candidate)
                    continue;
                next = plan;
                worker = candidate;
                highestAverage = average;
            }

            if (next is null)
                break;
            Assign(next, worker);
        }

        Candidate? FindAugmentingSeed(WorkPlan uncovered, bool competitiveOnly)
        {
            var pending = new Queue<WorkPlan>();
            var parents = new Dictionary<WorkPlan, (WorkPlan Plan, Candidate Candidate)>();
            pending.Enqueue(uncovered);

            // Search shortest paths first to move as few existing seeds as possible.
            while (pending.TryDequeue(out var plan))
            {
                foreach (var candidate in plan.PrimaryCandidates)
                {
                    if (competitiveOnly && candidate.Score < plan.CompetitiveThreshold)
                        break;

                    if (primaryByPawn.TryGetValue(candidate.Pawn.PawnId, out var occupied))
                    {
                        if (occupied.AssignedPrimaries > 0 && parents.TryAdd(occupied, (plan, candidate)))
                            pending.Enqueue(occupied);
                        continue;
                    }

                    // Each displaced plan keeps its one seed. Only its off-cell count can change.
                    var replacement = candidate;
                    while (parents.TryGetValue(plan, out var parent))
                    {
                        primaryByPawn[replacement.Pawn.PawnId] = plan;
                        plan.NewPrimaries = replacement.CurrentPriority == 0 ? 1 : 0;
                        (plan, replacement) = parent;
                    }
                    return replacement;
                }
            }

            return null;
        }

        Candidate? FindPrimary(WorkPlan plan, bool additional)
        {
            foreach (var candidate in plan.PrimaryCandidates)
            {
                if (!additional && candidate.Score < plan.CompetitiveThreshold)
                    break;

                if (primaryByPawn.ContainsKey(candidate.Pawn.PawnId))
                    continue;

                if (additional)
                {
                    double target = AptitudeTarget(plan, candidate);
                    int current = candidate.CurrentPriority;
                    if (target >= 1.5 ||
                        (current > 1 && PriorityChangePoints(target, current) <= config.HysteresisMargin) ||
                        (current == 0 && plan.EnabledCount + plan.NewPrimaries >= plan.Coverage))
                    {
                        continue;
                    }
                }
                return candidate;
            }

            return null;
        }

        void Assign(WorkPlan plan, Candidate candidate)
        {
            primaryByPawn[candidate.Pawn.PawnId] = plan;
            plan.PrimaryCount++;
            plan.AssignedPrimaries++;
            if (candidate.CurrentPriority == 0)
                plan.NewPrimaries++;
        }
    }

    private static double PriorityChangePoints(double target, int current) =>
        (Math.Abs(target - current) - 0.5) * PointsPerPriority;

    private static double AptitudeTarget(WorkPlan plan, Candidate candidate) =>
        1 + (plan.BestScore - candidate.Score - Math.Min(plan.Demand.BacklogPressure, PointsPerPriority)) / PointsPerPriority;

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

    private sealed class WorkPlan(WorkTypeDemandSnapshot demand, int coverage)
    {
        public WorkTypeDemandSnapshot Demand { get; } = demand;
        public int Coverage { get; } = coverage;
        public List<Candidate> Candidates { get; } = new();
        public Candidate[] PrimaryCandidates { get; set; } = [];
        public int EnabledCount { get; set; }
        public int FixedCoverage { get; set; }
        public double BestScore { get; set; }
        public double CompetitiveThreshold { get; set; }
        public int Scarcity { get; set; }
        public int PrimaryCount { get; set; }
        public int AssignedPrimaries { get; set; }
        public int NewPrimaries { get; set; }
    }
}
