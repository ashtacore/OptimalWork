using System;
using System.Collections.Generic;

namespace OptimalWork.Core;

public sealed class AntiBypassGuard
{
    private const int PendingFallbackTtl = 60_000;
    private readonly Dictionary<string, int> pendingFallbacks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (int PawnId, int Tick)> claimedFallbacks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SkillRoutingDecision> guards = new(StringComparer.Ordinal);

    public void SetGuard(SkillRoutingDecision decision)
    {
        pendingFallbacks.Remove(decision.TaskKey);
        claimedFallbacks.Remove(decision.TaskKey);
        guards[decision.TaskKey] = decision;
    }

    public bool TryConsumePendingFallback(string taskKey, int pollingPawnId, int currentTick)
    {
        if (claimedFallbacks.TryGetValue(taskKey, out var claimed))
        {
            // Bill eligibility and job creation can poll the same pawn and bill in one tick.
            if (claimed.PawnId == pollingPawnId && claimed.Tick == currentTick)
                return true;
            claimedFallbacks.Remove(taskKey);
        }

        if (!pendingFallbacks.Remove(taskKey))
            return false;

        claimedFallbacks[taskKey] = (pollingPawnId, currentTick);
        return true;
    }

    private void ExpireGuard(SkillRoutingDecision decision)
    {
        guards.Remove(decision.TaskKey);
        pendingFallbacks[decision.TaskKey] = decision.GuardExpiresTick;
    }

    public SkillRoutingDecision? TryGetActiveGuard(string taskKey, int currentTick)
    {
        if (!guards.TryGetValue(taskKey, out var decision))
            return null;
        if (currentTick < decision.GuardExpiresTick)
            return decision;

        ExpireGuard(decision);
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

    public void RemoveGuard(string taskKey)
    {
        guards.Remove(taskKey);
        pendingFallbacks.Remove(taskKey);
        claimedFallbacks.Remove(taskKey);
    }

    public void PruneExpired(int currentTick)
    {
        foreach (var decision in guards.Values)
        {
            if (currentTick >= decision.GuardExpiresTick)
                ExpireGuard(decision);
        }

        foreach (var (key, expiredTick) in pendingFallbacks)
        {
            if ((long)currentTick - expiredTick >= PendingFallbackTtl)
                pendingFallbacks.Remove(key);
        }

        foreach (var (key, claimed) in claimedFallbacks)
        {
            if (claimed.Tick < currentTick)
                claimedFallbacks.Remove(key);
        }
    }

    public void Clear()
    {
        guards.Clear();
        pendingFallbacks.Clear();
        claimedFallbacks.Clear();
    }
}
