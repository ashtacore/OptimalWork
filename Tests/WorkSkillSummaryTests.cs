using System;
using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class WorkSkillSummaryTests
{
    public static void WorkWithoutSkillsHasNoIndicator()
    {
        var summary = WorkSkillCalculator.Summarize(Array.Empty<SkillSample>());
        Require(!summary.HasSkill && summary.MaxPassion == PassionTier.None,
            "A work type without skills must show neither a level nor a flame.");
    }

    public static void SingleSkillShowsItsLevelAndPassion()
    {
        var summary = WorkSkillCalculator.Summarize([new(0, PassionTier.Minor)]);
        Require(summary.HasSkill && summary.AverageLevel == 0 && summary.MaxPassion == PassionTier.Minor,
            "A level-zero skill must still display its level and minor passion.");
    }

    public static void MultipleSkillsRoundUpAtMidpointAndUseStrongestPassion()
    {
        var summary = WorkSkillCalculator.Summarize([new(4, PassionTier.Major), new(9, PassionTier.Minor)]);
        Require(summary.HasSkill && summary.AverageLevel == 7 && summary.MaxPassion == PassionTier.Major,
            "The work box must round 6.5 to 7 and show the major flame even when the lower skill supplies it.");
    }
}
