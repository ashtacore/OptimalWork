using System;

namespace OptimalWork.Core;

public enum MoodRiskLevel { Stable = 0, MinorBreakRisk = 1, MajorBreakRisk = 2, ExtremeBreakRisk = 3 }

public readonly record struct WorkerNeedState(
    double RestLevel = 1.0, bool IsAsleep = false, double FoodLevel = 1.0,
    double MoodRate = 0.0)
{
    // An omitted snapshot is neutral, even though default(struct) zeroes its fields.
    internal bool IsSampled { get; } = true;

    public WorkerNeedState() : this(RestLevel: 1.0) { }
}

public readonly record struct TaskEnvironmentStress(bool IsDark = false, bool IsBloody = false, bool InvolvesCorpse = false)
{
    public bool HasStress => IsDark || IsBloody || InvolvesCorpse;
    public int StressWeight => (IsDark ? 1 : 0) + (IsBloody ? 2 : 0) + (InvolvesCorpse ? 3 : 0);
}

public enum PendingWorkerPreference { None, Incumbent, Accepted }

public enum WorkerDispatchStep { Work, EatFirst, StartHeldWork }

public static class WorkerGuardrailScorer
{
    internal const int LocalityRadius = 40;
    public const double MinSleepingRestForNonMedical = 0.50;
    public const double WellRestedSleepingThreshold = 0.75;
    public const double EatBeforeWorkFoodThreshold = 0.35;
    public const int MaxEatBeforeWorkWaitTicks = 1200;
    public const int IncumbentStabilityBonus = 90;

    internal static bool NeedsFoodBeforeWork(double foodLevel) =>
        (float)foodLevel < (float)EatBeforeWorkFoodThreshold;

    public static bool IsVanillaMealIngest(double foodLevel, bool isNutritionalFood, bool isDrug) =>
        foodLevel < EatBeforeWorkFoodThreshold && isNutritionalFood && !isDrug;

    public static WorkerDispatchStep GetDispatchStep(
        AutomationCategory category, double foodLevel, bool mealJobAvailable, int? eatWaitStartedTick, int currentTick) =>
        ShouldDeferForEatingFirst(category, foodLevel, mealJobAvailable, false, eatWaitStartedTick, currentTick)
            ? WorkerDispatchStep.EatFirst : WorkerDispatchStep.Work;

    public static WorkerDispatchStep GetPostMealDispatchStep(bool hasActiveClaim, bool wasWaitingForMeal,
        bool mealRunningOrQueued, double foodLevel, bool isIdleOrDiscretionaryJoy, bool isPostureWait,
        bool hasPlayerOrUrgentProtection) =>
        hasActiveClaim && wasWaitingForMeal && !mealRunningOrQueued &&
        (float)foodLevel >= (float)EatBeforeWorkFoodThreshold && (isIdleOrDiscretionaryJoy || isPostureWait) &&
        !hasPlayerOrUrgentProtection
            ? WorkerDispatchStep.StartHeldWork : WorkerDispatchStep.Work;

    public static bool CanAssignNonMedicalWork(WorkerNeedState needs) =>
        !needs.IsAsleep || needs.RestLevel >= MinSleepingRestForNonMedical;

    public static int ComputeMoodDistancePenalty(MoodRiskLevel moodRisk, TaskEnvironmentStress stress)
    {
        if (!stress.HasStress)
            return 0;

        int moodWeight = moodRisk switch
        {
            MoodRiskLevel.MinorBreakRisk => 40,
            MoodRiskLevel.MajorBreakRisk => 120,
            MoodRiskLevel.ExtremeBreakRisk => 300,
            _ => 0
        };
        return moodWeight * stress.StressWeight;
    }

    public static int ComputeNeedDistancePenalty(MoodRiskLevel moodRisk, WorkerNeedState needs, TaskEnvironmentStress stress)
    {
        int penalty = ComputeMoodDistancePenalty(moodRisk, stress);
        if (!needs.IsSampled)
            return penalty;

        if (needs.IsAsleep)
        {
            if (!CanAssignNonMedicalWork(needs))
                penalty += 1000;
            else if (needs.RestLevel < WellRestedSleepingThreshold)
                penalty += 180 + (int)((WellRestedSleepingThreshold - needs.RestLevel) * 400);
            else if (needs.MoodRate < 0)
                penalty += 15;
        }
        else
        {
            if (needs.RestLevel < 0.25)
                penalty += 240;
            else if (needs.RestLevel < 0.45)
                penalty += 80;

            if (needs.RestLevel < 0.40 && needs.MoodRate < 0)
                penalty += 60;
        }

        if (NeedsFoodBeforeWork(needs.FoodLevel))
            penalty += 30;
        return penalty;
    }

    public static long ComputeEffectiveTravelCost(long manhattanDistance, MoodRiskLevel moodRisk, TaskEnvironmentStress stress) =>
        ComputeEffectiveTravelCost(manhattanDistance, moodRisk, default, stress);

    public static long ComputeEffectiveTravelCost(
        long manhattanDistance, MoodRiskLevel moodRisk, WorkerNeedState needs, TaskEnvironmentStress stress, bool isIncumbent = false)
    {
        int penalty = ComputeNeedDistancePenalty(moodRisk, needs, stress);
        long cost = Math.Min(Math.Max(0, manhattanDistance), long.MaxValue - penalty) + penalty;
        return isIncumbent && CanAssignNonMedicalWork(needs) ? cost - IncumbentStabilityBonus : cost;
    }

    public static bool ShouldDeferForEatingFirst(
        AutomationCategory category, double foodLevel, bool hasEdibleFoodAvailable, bool isCurrentlyEating,
        int? eatWaitStartedTick, int currentTick, int maxWaitTicks = MaxEatBeforeWorkWaitTicks) =>
        category != AutomationCategory.MedicalTriage && NeedsFoodBeforeWork(foodLevel) &&
        (isCurrentlyEating || hasEdibleFoodAvailable) &&
        (eatWaitStartedTick is not int started || (long)currentTick - started < maxWaitTicks);

    internal static long ManhattanDistance(int ax, int az, int bx, int bz) =>
        Math.Abs((long)ax - bx) + Math.Abs((long)az - bz);
}
