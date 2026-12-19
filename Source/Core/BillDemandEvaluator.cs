using System;
using System.Collections.Generic;

namespace OptimalWork.Core;

internal static class BillDemandEvaluator
{
    internal static bool HasTargetDemand(int productCount, int targetCount, bool pauseWhenSatisfied,
        bool paused, int unpauseWhenYouHave)
    {
        if (productCount >= targetCount)
            return false;

        return !pauseWhenSatisfied || !paused || productCount <= unpauseWhenYouHave;
    }
}

internal sealed class BillDemandByWorkType
{
    private readonly Dictionary<string, int> restricted = new(StringComparer.Ordinal);
    private int unrestricted;

    internal void Add(string? requiredWorkType)
    {
        if (requiredWorkType is null)
            unrestricted++;
        else
            restricted[requiredWorkType] = restricted.GetValueOrDefault(requiredWorkType) + 1;
    }

    internal int CountFor(string workType) => unrestricted + restricted.GetValueOrDefault(workType);
}
