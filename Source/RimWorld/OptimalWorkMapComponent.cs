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

    public CategoryModeOverride ModeOverride
    {
        get => modeOverride;
        set => modeOverride = value;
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

        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            TraceBuffer.Clear();
            LastUrgentEvaluationTick = null;
            LastForecastEvaluationTick = null;
        }
    }
}
