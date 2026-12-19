using System;
using System.Collections.Generic;

namespace OptimalWork.Core;

public enum PassionTier { None = 0, Minor = 1, Major = 2 }

public readonly record struct SkillSample(int Level, PassionTier Passion);

public readonly record struct WorkSkillSummary(bool HasSkill, int AverageLevel, PassionTier MaxPassion);

public static class WorkSkillCalculator
{
    public static WorkSkillSummary Summarize(IReadOnlyList<SkillSample> samples)
    {
        if (samples.Count == 0)
            return default;

        long totalLevel = 0;
        var maxPassion = PassionTier.None;
        for (int i = 0; i < samples.Count; i++)
        {
            var sample = samples[i];
            totalLevel += sample.Level;
            if (sample.Passion > maxPassion)
                maxPassion = sample.Passion;
        }

        int average = (int)Math.Round((double)totalLevel / samples.Count, MidpointRounding.AwayFromZero);
        return new WorkSkillSummary(true, average, maxPassion);
    }
}
