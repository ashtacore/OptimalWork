using System;

namespace OptimalWork.Core;

public enum MoodRiskLevel { Stable = 0, MinorBreakRisk = 1, MajorBreakRisk = 2, ExtremeBreakRisk = 3 }

public readonly record struct TaskEnvironmentStress(bool IsDark = false, bool IsBloody = false, bool InvolvesCorpse = false)
{
    public bool HasStress => IsDark || IsBloody || InvolvesCorpse;
    public int StressWeight => (IsDark ? 1 : 0) + (IsBloody ? 2 : 0) + (InvolvesCorpse ? 3 : 0);
}

public static class WorkerGuardrailScorer
{
    internal const int LocalityRadius = 40;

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

    public static long ComputeEffectiveTravelCost(long manhattanDistance, MoodRiskLevel moodRisk, TaskEnvironmentStress stress)
    {
        int penalty = ComputeMoodDistancePenalty(moodRisk, stress);
        return Math.Min(Math.Max(0, manhattanDistance), long.MaxValue - penalty) + penalty;
    }

    internal static long ManhattanDistance(int ax, int az, int bx, int bz) =>
        Math.Abs((long)ax - bx) + Math.Abs((long)az - bz);
}
