using System;
using System.Collections.Generic;

namespace OptimalWork.Core;

public static class SkillRoutingPlanner
{
    internal static bool IsWorkTypeEligible(bool workTypeActive, bool workTypeTagDisabled, bool scannerTagDisabled) =>
        workTypeActive && !workTypeTagDisabled && !scannerTagDisabled;

    public static bool CanRouteMinorTend(bool forced, bool selfTend, bool humanlike, bool emergency,
        float bleedRate, bool urgentCondition, bool hasMedicalClaim) =>
        !forced && !selfTend && humanlike && !emergency && bleedRate <= MedicalTriagePlanner.MinBleedingRate &&
        !urgentCondition && !hasMedicalClaim;

    public static SkillRoutingDecision? SelectWorker(ManagedSkillTask task,
        IReadOnlyList<SkillWorkerSnapshot> allColonyWorkers, int currentTick, int guardDurationTicks = 900) =>
        SelectVerifiedWorker(task, allColonyWorkers, currentTick, static _ => true, 1, out _, guardDurationTicks);

    public static SkillRoutingDecision? SelectVerifiedWorker(ManagedSkillTask task,
        IReadOnlyList<SkillWorkerSnapshot> allColonyWorkers, int currentTick, Func<int, bool> canStart,
        int maxStartProbes, out bool probeBudgetExhausted, int guardDurationTicks = 900)
    {
        probeBudgetExhausted = false;
        bool highStakes = task.Stakes == TaskStakes.HighStakes;
        if (!CanRouteTask(task.Stakes, task.AllowLowStakesRouting))
            return null;

        int trainedWorkers = 0;
        var eligible = new List<SkillWorkerSnapshot>();
        for (int i = 0; i < allColonyWorkers.Count; i++)
        {
            var worker = allColonyWorkers[i];
            if (!worker.IsAssignedToWorkType)
                continue;

            if (worker.SkillLevel >= task.BackupSkillTarget)
                trainedWorkers++;
            if (worker.MeetsHardRequirement && worker.IsAvailableNow &&
                WorkerGuardrailScorer.CanAssignNonMedicalWork(worker.Needs) &&
                (!task.RequireApprenticeOnly || worker.SkillLevel < task.BackupSkillTarget) &&
                worker.SkillLevel >= task.MinSkillRequired && worker.SkillLevel <= task.MaxSkillAllowed)
            {
                eligible.Add(worker);
            }
        }

        bool needsTraining = task.RequireApprenticeOnly ||
            !highStakes && task.AwardsSkillXp && trainedWorkers < task.DesiredBackupCount;
        bool IsApprentice(SkillWorkerSnapshot worker) => needsTraining && worker.SkillLevel < task.BackupSkillTarget;

        long TravelCost(SkillWorkerSnapshot worker) => WorkerGuardrailScorer.ComputeEffectiveTravelCost(
            (long)Math.Sqrt(Math.Max(0, worker.DistanceToTarget)), worker.MoodRisk, worker.Needs, task.EnvironmentStress);

        // A local apprentice can make up one skill level after passion and learning rate tie.
        int ApprenticeSkillRank(SkillWorkerSnapshot worker) =>
            2 * worker.SkillLevel + (TravelCost(worker) <= WorkerGuardrailScorer.LocalityRadius ? 3 : 0);

        eligible.Sort((left, right) =>
        {
            bool leftApprentice = IsApprentice(left);
            int byRoute = IsApprentice(right).CompareTo(leftApprentice);
            if (byRoute != 0)
                return byRoute;

            if (leftApprentice)
            {
                int byPassion = ((int)right.Passion).CompareTo((int)left.Passion);
                if (byPassion != 0)
                    return byPassion;
                int byLearningRate = right.LearningRateFactor.CompareTo(left.LearningRateFactor);
                if (byLearningRate != 0)
                    return byLearningRate;
                int byLocalSkill = ApprenticeSkillRank(right).CompareTo(ApprenticeSkillRank(left));
                if (byLocalSkill != 0)
                    return byLocalSkill;
            }
            if (!highStakes || leftApprentice)
            {
                int byDistance = TravelCost(left).CompareTo(TravelCost(right));
                if (byDistance != 0)
                    return byDistance;
            }

            if (!leftApprentice)
            {
                int byEffectiveness = right.EffectivenessScore.CompareTo(left.EffectivenessScore);
                if (byEffectiveness != 0)
                    return byEffectiveness;
            }

            int bySkill = right.SkillLevel.CompareTo(left.SkillLevel);
            if (bySkill != 0)
                return bySkill;
            int byRemainingDistance = TravelCost(left).CompareTo(TravelCost(right));
            if (byRemainingDistance != 0)
                return byRemainingDistance;
            int byExactDistance = left.DistanceToTarget.CompareTo(right.DistanceToTarget);
            return byExactDistance != 0 ? byExactDistance : left.PawnId.CompareTo(right.PawnId);
        });

        for (int i = 0; i < eligible.Count; i++)
        {
            if (i >= maxStartProbes)
            {
                probeBudgetExhausted = true;
                return null;
            }

            var worker = eligible[i];
            if (!canStart(worker.PawnId))
                continue;

            bool apprentice = IsApprentice(worker);
            string reason = highStakes ? "Best available specialist" :
                apprentice ? "Build backup skill coverage" : "Closest available worker";
            return new(task.TaskKey, worker.PawnId, worker.PawnName, apprentice, reason, currentTick + guardDurationTicks);
        }

        return null;
    }

    public static bool CanRouteTask(TaskStakes stakes, bool allowLowStakesRouting) =>
        stakes == TaskStakes.HighStakes || allowLowStakesRouting;

    public static bool ShouldDeferWorker(ManagedSkillTask task, SkillRoutingDecision? decision, int pollingPawnId) =>
        decision is null ? task.RequireApprenticeOnly : decision.PreferredPawnId != pollingPawnId;
}
