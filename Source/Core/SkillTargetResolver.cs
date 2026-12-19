using System;
using System.Collections.Generic;

namespace OptimalWork.Core;

public static class SkillTargetResolver
{
    public const int MinTarget = 4;
    public const int MaxTarget = 16;

    public static int ResolveBackupSkillTarget(string workTypeDefName, int defaultTarget,
        IReadOnlyDictionary<string, int>? perWorkTypeTargets)
    {
        int target = perWorkTypeTargets is not null && perWorkTypeTargets.TryGetValue(workTypeDefName, out int overrideTarget)
            ? overrideTarget : defaultTarget;
        return Math.Clamp(target, MinTarget, MaxTarget);
    }
}
