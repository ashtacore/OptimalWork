namespace OptimalWork.Core;

public enum TaskStakes { LowStakes = 0, HighStakes = 1 }

public readonly record struct TaskStakesInput(
    bool HasCompQuality, bool IsColonistCriticalSurgery, bool IsScarceOrganHarvest,
    bool UsesRareMaterial, bool AwardsSkillXp, bool IsDeconstruction);

public sealed record SkillWorkerSnapshot(
    int PawnId, string PawnName, int SkillLevel, PassionTier Passion, double EffectivenessScore,
    bool MeetsHardRequirement, bool IsAvailableNow, double DistanceToTarget,
    bool IsAssignedToWorkType = true, double LearningRateFactor = 1.0,
    MoodRiskLevel MoodRisk = MoodRiskLevel.Stable,
    WorkerNeedState Needs = default);

public sealed record ManagedSkillTask(
    string TaskKey, string SkillDefName, TaskStakes Stakes, bool AwardsSkillXp,
    int MinSkillRequired, int MaxSkillAllowed, int BackupSkillTarget, int DesiredBackupCount,
    bool AllowLowStakesRouting = true, bool RequireApprenticeOnly = false,
    TaskEnvironmentStress EnvironmentStress = default);

public readonly record struct MaterialCostSnapshot(int RequiredCount, double UnitMarketValue, int AvailableStock);

public sealed record SkillRoutingDecision(
    string TaskKey, int PreferredPawnId, string PreferredPawnName, bool IsApprenticeRoute,
    string Reason, int GuardExpiresTick);
