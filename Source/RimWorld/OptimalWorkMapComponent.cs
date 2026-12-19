using System.Collections.Generic;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

public sealed class OptimalWorkMapComponent : MapComponent
{
    public const int UrgentIntervalTicks = 120;
    public const int ForecastIntervalTicks = 600;
    private const int EmergencyInterruptCooldownTicks = 2500;

    private CategoryModeOverride modeOverride;
    private readonly Dictionary<(int, string), int> _baselineChangeTicks = new();
    private readonly DispatchStatusPanel statusPanel = new();

    public OptimalWorkMapComponent(Map map) : base(map)
    {
    }

    public WorkTraceBuffer TraceBuffer { get; } = new(64);
    public PriorityLockStore PriorityLocks { get; } = new();
    public List<WorkPriorityProposal> PendingBaselineProposals { get; } = new();
    public DispatchClaimCoordinator Claims { get; } = new();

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

    public AutomationPolicy EffectivePolicy =>
        LoadedModManager.GetMod<OptimalWorkMod>()?.GetPolicy(EffectiveGlobalMode) ?? new(EffectiveGlobalMode);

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
        {
            LastUrgentEvaluationTick = tick;
            EvaluateDispatchClaims(tick);
        }

        if (LastForecastEvaluationTick is not int forecastTick || tick - forecastTick >= ForecastIntervalTicks)
        {
            LastForecastEvaluationTick = tick;
            EvaluateBaselinePriorities(tick);
        }
    }

    public override void MapComponentOnGUI() => statusPanel.Draw(map, this);

    internal Pawn? FindDispatchPawn(int pawnId)
    {
        foreach (var pawn in map.mapPawns.FreeColonistsSpawned)
            if (pawn.thingIDNumber == pawnId)
                return pawn;

        return null;
    }

    private void EvaluateDispatchClaims(int tick)
    {
        Claims.PruneExpired(tick);
        var claims = Claims.GetActiveClaims();
        if (claims.Count == 0)
            return;

        var policy = EffectivePolicy;
        bool interruptsEnabled = OptimalWorkBootstrap.HarmonyReady &&
            LoadedModManager.GetMod<OptimalWorkMod>()?.AllowEmergencyInterrupts == true;
        foreach (var claim in claims)
        {
            var order = claim.Order;
            var pawn = FindDispatchPawn(order.PawnId);
            if (pawn is null || pawn.Drafted || pawn.Dead || !pawn.Spawned || pawn.Map != map ||
                pawn.CurJob?.playerForced == true || pawn.jobs.jobQueue.Count > 0 ||
                pawn.mindState.priorityWork.IsPrioritized ||
                (claim.Dispatched && pawn.CurJob?.loadID != claim.ActiveJobId))
            {
                Claims.ReleasePawnClaims(order.PawnId, tick);
                continue;
            }

            if (!interruptsEnabled || !claim.Accepted || claim.Dispatched ||
                order.Urgency < DispatchUrgency.Critical || !claim.CanExecute(policy) ||
                !WorkDispatchHook.CanSelectWork(pawn))
            {
                continue;
            }

            var input = JobInterruptGuard.Evaluate(pawn, order, interruptsEnabled, tick,
                Claims.GetLastInterruptTick(order.PawnId), EmergencyInterruptCooldownTicks);
            if (!EmergencyInterruptPolicy.CanInterrupt(input))
                continue;

            if (!WorkDispatchHook.HasEligibleTarget(pawn, map, order))
            {
                Claims.ReleaseClaim(order.OrderId, false, tick);
                continue;
            }

            Claims.RecordInterrupt(order.PawnId, tick);
            pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
        }
    }

    private void EvaluateBaselinePriorities(int tick)
    {
        PendingBaselineProposals.Clear();
        var effectiveMode = EffectivePolicy.GetEffectiveMode(AutomationCategory.BaselinePriorities);
        if (effectiveMode is not (AutomationMode.Recommend or AutomationMode.Auto))
            return;

        var workTypes = DefDatabase<WorkTypeDef>.AllDefsListForReading;
        var demands = BaselinePriorityCollector.CollectDemand(map, workTypes, out var demandGivers);
        var pawns = BaselinePriorityCollector.CollectPawns(map, workTypes, demandGivers);
        var proposals = BaselinePriorityOptimizer.Evaluate(pawns, demands, PriorityLocks, _baselineChangeTicks, tick);

        if (effectiveMode == AutomationMode.Recommend || !Find.PlaySettings.useWorkPriorities)
        {
            PendingBaselineProposals.AddRange(proposals);
            return;
        }

        if (effectiveMode != AutomationMode.Auto || proposals.Count == 0)
            return;

        var colonists = new Dictionary<int, Pawn>();
        foreach (var pawn in map.mapPawns.FreeColonistsSpawned)
            colonists.Add(pawn.thingIDNumber, pawn);

        foreach (var proposal in proposals)
        {
            var workType = DefDatabase<WorkTypeDef>.GetNamedSilentFail(proposal.WorkTypeDefName);
            if (workType is null || !colonists.TryGetValue(proposal.PawnId, out var pawn) ||
                pawn.workSettings is not { EverWork: true, Initialized: true } settings ||
                PriorityLocks.IsLocked(proposal.PawnId, proposal.WorkTypeDefName) ||
                pawn.WorkTypeIsDisabled(workType) || settings.GetPriority(workType) != proposal.CurrentPriority)
            {
                continue;
            }

            ApplyBaselinePriority(settings, workType, proposal);
        }
    }

    internal void ApplyBaselinePriority(Pawn_WorkSettings settings, WorkTypeDef workType, WorkPriorityProposal proposal)
    {
        settings.SetPriority(workType, proposal.ProposedPriority);
        _baselineChangeTicks[(proposal.PawnId, proposal.WorkTypeDefName)] = Find.TickManager.TicksGame;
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
            Claims.Clear();
            PendingBaselineProposals.Clear();
            _baselineChangeTicks.Clear();
            LastUrgentEvaluationTick = null;
            LastForecastEvaluationTick = null;
        }
    }
}
