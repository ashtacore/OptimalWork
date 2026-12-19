using System.Collections.Generic;
using System.Linq;

namespace OptimalWork.Core;

public static class SkillRoutingPlanner
{
    public static SkillRoutingDecision? SelectWorker(ManagedSkillTask task,
        IReadOnlyList<SkillWorkerSnapshot> allColonyWorkers, int currentTick, int guardDurationTicks = 900)
    {
        var eligible = allColonyWorkers.Where(worker => worker.MeetsHardRequirement && worker.IsAvailableNow &&
            worker.SkillLevel >= task.MinSkillRequired && worker.SkillLevel <= task.MaxSkillAllowed);
        if (task.Stakes == TaskStakes.HighStakes)
        {
            var specialist = eligible.OrderByDescending(worker => worker.EffectivenessScore)
                .ThenByDescending(worker => worker.SkillLevel).ThenBy(worker => worker.DistanceToTarget)
                .ThenBy(worker => worker.PawnId).FirstOrDefault();
            return Decide(specialist, false, "Best available specialist");
        }

        if (task.AwardsSkillXp &&
            allColonyWorkers.Count(worker => worker.SkillLevel >= task.BackupSkillTarget) < task.DesiredBackupCount)
        {
            // None sorts after every passion tier, so it is considered only as a fallback.
            var apprentice = eligible.Where(worker => worker.SkillLevel < task.BackupSkillTarget)
                .OrderByDescending(worker => worker.Passion).ThenByDescending(worker => worker.SkillLevel)
                .ThenBy(worker => worker.DistanceToTarget).ThenBy(worker => worker.PawnId).FirstOrDefault();
            if (apprentice is not null)
                return Decide(apprentice, true, "Build backup skill coverage");
        }

        var closest = eligible.OrderBy(worker => worker.DistanceToTarget)
            .ThenByDescending(worker => worker.EffectivenessScore).ThenByDescending(worker => worker.SkillLevel)
            .ThenBy(worker => worker.PawnId).FirstOrDefault();
        return Decide(closest, false, "Closest available worker");

        SkillRoutingDecision? Decide(SkillWorkerSnapshot? worker, bool apprentice, string reason) =>
            worker is null ? null : new(task.TaskKey, worker.PawnId, worker.PawnName, apprentice, reason,
                currentTick + guardDurationTicks);
    }
}
