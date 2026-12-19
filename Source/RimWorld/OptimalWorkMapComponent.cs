using System.Collections.Generic;
using OptimalWork.Core;
using Verse;

namespace OptimalWork.RimWorld;

public sealed class OptimalWorkMapComponent : MapComponent
{
    public const int UrgentIntervalTicks = 120;
    public const int ForecastIntervalTicks = 600;

    private CategoryModeOverride modeOverride;

    public OptimalWorkMapComponent(Map map) : base(map)
    {
    }

    public WorkTraceBuffer TraceBuffer { get; } = new(64);
    public PriorityLockStore PriorityLocks { get; } = new();
    public List<WorkPriorityProposal> PendingBaselineProposals { get; } = new();

    public CategoryModeOverride ModeOverride
    {
        get => modeOverride;
        set => modeOverride = value;
    }

    public AutomationMode EffectiveGlobalMode => modeOverride switch
    {
        CategoryModeOverride.Monitor => AutomationMode.Monitor,
        CategoryModeOverride.Recommend => AutomationMode.Recommend,
        CategoryModeOverride.Auto => AutomationMode.Auto,
        _ => LoadedModManager.GetMod<OptimalWorkMod>()?.GlobalMode ?? AutomationMode.Monitor
    };

    public void CycleMapMode()
    {
        modeOverride = EffectiveGlobalMode switch
        {
            AutomationMode.Monitor => CategoryModeOverride.Recommend,
            AutomationMode.Recommend => CategoryModeOverride.Auto,
            _ => CategoryModeOverride.Monitor
        };
    }

    public int? LastUrgentEvaluationTick { get; private set; }
    public int? LastForecastEvaluationTick { get; private set; }

    public override void MapComponentTick()
    {
        int tick = Find.TickManager.TicksGame;
        if (LastUrgentEvaluationTick is not int urgentTick || tick - urgentTick >= UrgentIntervalTicks)
            LastUrgentEvaluationTick = tick;

        if (LastForecastEvaluationTick is not int forecastTick || tick - forecastTick >= ForecastIntervalTicks)
            LastForecastEvaluationTick = tick;
    }

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref modeOverride, "modeOverride", CategoryModeOverride.Inherit);

        if (Scribe.mode is LoadSaveMode.Saving or LoadSaveMode.LoadingVars)
        {
            List<int>? lockedPawns = Scribe.mode == LoadSaveMode.Saving ? PriorityLocks.ExportLockedPawns() : null;
            List<string>? lockedCells = Scribe.mode == LoadSaveMode.Saving ? PriorityLocks.ExportLockedCells() : null;
            Scribe_Collections.Look(ref lockedPawns, "lockedPawns", LookMode.Value);
            Scribe_Collections.Look(ref lockedCells, "lockedCells", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.LoadingVars)
                PriorityLocks.Import(lockedPawns, lockedCells);
        }

        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            TraceBuffer.Clear();
            PendingBaselineProposals.Clear();
            LastUrgentEvaluationTick = null;
            LastForecastEvaluationTick = null;
        }
    }
}
