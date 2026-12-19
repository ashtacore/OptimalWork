using System;
using System.Collections.Generic;

namespace OptimalWork.Core;

public sealed class AntiBypassGuard
{
    private readonly Dictionary<string, SkillRoutingDecision> guards = new(StringComparer.Ordinal);

    public void SetGuard(SkillRoutingDecision decision) => guards[decision.TaskKey] = decision;

    public SkillRoutingDecision? TryGetActiveGuard(string taskKey, int currentTick)
    {
        if (!guards.TryGetValue(taskKey, out var decision))
            return null;
        if (currentTick < decision.GuardExpiresTick)
            return decision;

        RemoveGuard(taskKey);
        return null;
    }

    public bool ShouldDeferPawn(string taskKey, int pollingPawnId, int currentTick, Func<int, bool> isPreferredStillAvailable)
    {
        var decision = TryGetActiveGuard(taskKey, currentTick);
        if (decision is null || pollingPawnId == decision.PreferredPawnId)
            return false;
        if (isPreferredStillAvailable(decision.PreferredPawnId))
            return true;

        RemoveGuard(taskKey);
        return false;
    }

    public void RemoveGuard(string taskKey) => guards.Remove(taskKey);

    public void PruneExpired(int currentTick)
    {
        foreach (var (key, decision) in guards)
        {
            if (currentTick >= decision.GuardExpiresTick)
                guards.Remove(key);
        }
    }

    public void Clear() => guards.Clear();
}
