using System.Collections.Frozen;
using System.Collections.Generic;

namespace OptimalWork.Core;

public sealed record WorkTypeAptitude(bool Disabled, int CurrentPriority, WorkSkillSummary Skill, double CapacityFactor);

public sealed record PawnWorkSnapshot(int PawnId, string PawnName, IReadOnlyDictionary<string, WorkTypeAptitude> WorkTypes)
{
    public IReadOnlyDictionary<string, WorkTypeAptitude> WorkTypes { get; } = WorkTypes.ToFrozenDictionary();
}

public sealed record WorkTypeDemandSnapshot(
    string DefName,
    string Label,
    bool AlwaysStartActive,
    bool HasRelevantSkills,
    int MinCoverage,
    double BacklogPressure,
    bool HasUpcomingCycle,
    int NaturalPriority = 0);

public sealed record BaselineOptimizerConfig(int CooldownTicks = 2500, double HysteresisMargin = 1.5, int MaxPriority = 4);
