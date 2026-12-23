using System;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Linq;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

public sealed class OptimalWorkMapComponent : MapComponent
{
    public const int UrgentIntervalTicks = TickBudgetProfiler.UrgentIntervalTicks;
    public const int ForecastIntervalTicks = TickBudgetProfiler.ForecastIntervalTicks;
    private const int EmergencyInterruptCooldownTicks = 2500;

    [ThreadStatic]
    private static bool suppressManualPriorityRetire;

    internal static bool SuppressManualPriorityRetire => suppressManualPriorityRetire;

    private CategoryModeOverride modeOverride;
    private readonly Dictionary<(int, string), int> _baselineChangeTicks = new();
    private readonly ActiveAutoOverrideStore activeAutoOverrides = new();
    private readonly DispatchStatusPanel statusPanel = new();
    private readonly FuelPowerCollector fuelPowerCollector = new();
    private HashSet<int> criticalLoadThingIds = new();
    private readonly Dictionary<int, Thing> dispatchThingsById = new();
    private readonly Dictionary<int, (Pawn Patient, Pawn? Rescuer)> rescuePatients = new();
    private readonly List<ActiveDispatchClaim> eatingHoldSnapshot = new();
    private int? dispatchThingsState;

    public OptimalWorkMapComponent(Map map) : base(map)
    {
        ProbeLiveMeal = FindLiveMeal;
    }

    public TickBudgetProfiler TickProfiler { get; } = new();
    public WorkTraceBuffer TraceBuffer { get; } = new(64);
    public PriorityLockStore PriorityLocks { get; } = new();
    public PrisonerTrainingStore PrisonerTraining { get; } = new();
    public List<WorkPriorityProposal> PendingBaselineProposals { get; } = new();
    public DispatchClaimCoordinator Claims { get; } = new();
    internal Func<int, (bool IsEatingVanillaMeal, int? MealJobId)> ProbeLiveMeal { get; }
    public AntiBypassGuard SkillGuards { get; } = new();
    // Short cooldown after a failed start probe. Expired guards track their fallback independently.
    internal Dictionary<string, int> SkillRoutingRetryTicks { get; } = new();
    public List<ColonyBlockerAlert> ActiveFuelAlerts { get; } = new();
    public List<ColonyBlockerAlert> ActiveFoodAlerts { get; } = new();
    public List<ColonyBlockerAlert> ActiveCrisisAlerts { get; } = new();

    public CategoryModeOverride ModeOverride
    {
        get => modeOverride;
        set => modeOverride = value;
    }

    public AutomationMode EffectiveGlobalMode => ResolveGlobalMode(LoadedModManager.GetMod<OptimalWorkMod>());

    private AutomationMode ResolveGlobalMode(OptimalWorkMod? mod) => modeOverride switch
    {
        CategoryModeOverride.Monitor => AutomationMode.Monitor,
        CategoryModeOverride.Recommend => AutomationMode.Recommend,
        CategoryModeOverride.Auto => AutomationMode.Auto,
        _ => mod?.GlobalMode ?? AutomationMode.Monitor
    };

    public AutomationPolicy EffectivePolicy =>
        LoadedModManager.GetMod<OptimalWorkMod>()?.GetPolicy(EffectiveGlobalMode) ?? new(EffectiveGlobalMode);

    internal AutomationMode? GetEffectiveMode(AutomationCategory category)
    {
        var mod = LoadedModManager.GetMod<OptimalWorkMod>();
        var globalMode = ResolveGlobalMode(mod);
        return mod is null ? globalMode : mod.GetEffectiveMode(globalMode, category);
    }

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
    public FuelPowerForecast? LastFuelPowerForecast { get; private set; }
    internal IReadOnlyDictionary<int, (string FuelDefName, int Units)>? LastEffectiveFuelCommitments { get; set; }

    internal bool IsMarkedCriticalLoad(int thingId) => criticalLoadThingIds.Contains(thingId);

    internal void ToggleCriticalLoad(int thingId)
    {
        if (!criticalLoadThingIds.Remove(thingId))
            criticalLoadThingIds.Add(thingId);

        LastFuelPowerForecast = null;
        LastEffectiveFuelCommitments = null;
    }

    public override void FinalizeInit()
    {
        base.FinalizeInit();
        // Pawns can pick up saved bills before the first MapComponentTick.
        PrisonerMedicalTrainingDispatcher.RetireUnstartedManagedBillsIfHooksUnavailable(map, this);
    }

    public override void MapComponentTick()
    {
        int tick = Find.TickManager.TicksGame;
        bool forecastDue = LastForecastEvaluationTick is not int forecastTick ||
            tick - forecastTick >= ForecastIntervalTicks;
        bool urgentDue = LastUrgentEvaluationTick is not int urgentTick ||
            tick - urgentTick >= UrgentIntervalTicks;
        if (!urgentDue && Claims.HasActiveEatingHolds)
        {
            // Starting work can change claims, so iterate a reusable snapshot.
            Claims.CopyActiveEatingHoldsTo(eatingHoldSnapshot);
            EvaluateDispatchClaims(tick, GetEffectiveMode(AutomationCategory.FuelAndPower),
                GetEffectiveMode(AutomationCategory.FoodAndRecovery), eatingHoldSnapshot, eatingHoldsOnly: true);
            eatingHoldSnapshot.Clear();
        }
        if (!urgentDue && !forecastDue && LastFuelPowerForecast is not null)
            return;

        bool hadActiveCrisis = ActiveCrisisAlerts.Count > 0;
        var fuelMode = GetEffectiveMode(AutomationCategory.FuelAndPower);
        var foodMode = GetEffectiveMode(AutomationCategory.FoodAndRecovery);
        if (foodMode is null)
        {
            ActiveFoodAlerts.Clear();
            ActiveCrisisAlerts.Clear();
        }
        if (fuelMode is null)
            ActiveFuelAlerts.Clear();
        bool debugLogging = (urgentDue || forecastDue) && LoadedModManager.GetMod<OptimalWorkMod>()?.DebugLogging == true;
        if (urgentDue)
        {
            long allocatedBefore = debugLogging ? System.GC.GetAllocatedBytesForCurrentThread() : 0;
            long start = Stopwatch.GetTimestamp();
            LastUrgentEvaluationTick = tick;
            SkillGuards.PruneExpired(tick);
            foreach (var (taskKey, retryTick) in SkillRoutingRetryTicks)
            {
                if (tick >= retryTick)
                    SkillRoutingRetryTicks.Remove(taskKey);
            }
            if (dispatchThingsState is int state &&
                state != map.listerThings.StateHashOfGroup(ThingRequestGroup.Everything))
            {
                dispatchThingsById.Clear();
                dispatchThingsState = null;
            }
            Claims.PruneExpired(tick);
            EvaluateDispatchClaims(tick, fuelMode, foodMode, Claims.GetActiveClaims());
            ConsumeBedDeliveries();
            EvaluateMedicalTriage(tick);
            bool urgentFuelDue = !forecastDue && fuelMode.HasValue &&
                LastFuelPowerForecast?.Consumers.Any(static projection => projection.IsCriticalThreat) == true;
            bool urgentCrisisDue = !forecastDue && foodMode.HasValue && (hadActiveCrisis ||
                RecoveryCrisisDispatcher.HasBlight(map) || RecoveryCrisisDispatcher.HasThreateningWeather(map) ||
                map.gameConditionManager.ElectricityDisabled(map) || RecoveryCrisisDispatcher.HasWarmFreezer(map) ||
                Claims.GetActiveClaims().Any(c => !c.Dispatched && c.Order.CrisisActionKind is
                    CrisisActionKind.CutBlightedPlant or CrisisActionKind.HaulSpoilingFood or CrisisActionKind.EmergencyHarvestCrop));
            if (!forecastDue && (urgentFuelDue || LastFuelPowerForecast is null))
                EvaluateFuel(tick, fuelMode);
            if (urgentCrisisDue && foodMode is AutomationMode urgentFood)
                RecoveryCrisisDispatcher.EvaluateAndQueue(map, this, urgentFood, tick);
            long elapsed = Stopwatch.GetTimestamp() - start;
            long allocatedBytes = debugLogging ? System.GC.GetAllocatedBytesForCurrentThread() - allocatedBefore : 0;
            TickProfiler.RecordUrgent(TickBudgetProfiler.ToMicroseconds(elapsed), allocatedBytes);
        }

        if (forecastDue)
        {
            long allocatedBefore = debugLogging ? System.GC.GetAllocatedBytesForCurrentThread() : 0;
            long start = Stopwatch.GetTimestamp();
            LastForecastEvaluationTick = tick;
            EvaluateBaselinePriorities(tick);
            EvaluateFuel(tick, fuelMode);
            if (foodMode is AutomationMode food)
            {
                RecoveryCrisisDispatcher.EvaluateAndQueue(map, this, food, tick);
                FoodSupplyChainDispatcher.EvaluateAndQueue(map, this, food, tick);
            }
            PrisonerMedicalTrainingDispatcher.EvaluateAndApply(map, this, tick);
            long elapsed = Stopwatch.GetTimestamp() - start;
            long allocatedBytes = debugLogging ? System.GC.GetAllocatedBytesForCurrentThread() - allocatedBefore : 0;
            TickProfiler.RecordForecast(TickBudgetProfiler.ToMicroseconds(elapsed), allocatedBytes);
            if (debugLogging)
            {
                var urgent = TickProfiler.Urgent;
                var forecast = TickProfiler.Forecast;
                Log.Message($"[OptimalWork] Profiler ({map.Index}): urgent={urgent.AverageMicroseconds:0.0}us (max {urgent.MaxMicroseconds:0.0}us, n={urgent.SampleCount}), forecast={forecast.AverageMicroseconds:0.0}us (max {forecast.MaxMicroseconds:0.0}us, n={forecast.SampleCount}), urgentAlloc={urgent.MaxAllocatedBytes}B, forecastAlloc={forecast.MaxAllocatedBytes}B, amortized={TickProfiler.AmortizedMicrosecondsPerTick:0.00}us/tick");
            }
        }
        else if (LastFuelPowerForecast is null)
        {
            // A player toggled the critical-load designation between cadences.
            EvaluateFuel(tick, fuelMode);
        }
    }

    private void EvaluateFuel(int tick, AutomationMode? fuelMode)
    {
        var forecast = fuelPowerCollector.Collect(map, this, tick);
        LastFuelPowerForecast = forecast;
        LastEffectiveFuelCommitments = null;
        if (fuelMode is AutomationMode mode)
            FuelSupplyChainDispatcher.EvaluateAndQueue(map, this, forecast, mode, tick);
    }

    public override void MapComponentOnGUI() => statusPanel.Draw(map, this);

    internal void TrackRescuePatient(Pawn patient, Pawn? rescuer = null)
    {
        if (patient.Dead || (patient.Spawned && patient.InBed()))
            return;

        int id = patient.thingIDNumber;
        if (rescuer is not null || !rescuePatients.ContainsKey(id))
            rescuePatients[id] = (patient, rescuer);
    }

    internal void ReplanAfterBedDelivery(int tick)
    {
        if (ConsumeBedDeliveries())
            EvaluateMedicalTriage(tick);
    }

    private bool ConsumeBedDeliveries()
    {
        bool delivered = false;
        foreach (var (id, (patient, rescuer)) in rescuePatients)
        {
            if (patient.Dead || patient.MapHeld != map)
            {
                rescuePatients.Remove(id);
                continue;
            }

            if (!patient.Spawned)
                continue; // A carried pawn is off the thing grid until delivery.

            if (!patient.InBed())
            {
                if (!patient.Downed)
                    rescuePatients.Remove(id);
                continue;
            }

            // The rescue job can still own the patient reservation during its drop toil.
            if (rescuer is not null && rescuer.CurJob is Job job && job.def == JobDefOf.Rescue &&
                job.targetA.Thing == patient && map.reservationManager.ReservedBy(patient, rescuer, job))
                continue;

            rescuePatients.Remove(id);
            delivered |= MedicalTriageCollector.IsBleedingPatient(patient);
        }

        return delivered;
    }

    private void EvaluateMedicalTriage(int tick)
    {
        var mode = EffectivePolicy.GetEffectiveMode(AutomationCategory.MedicalTriage);
        if (mode is AutomationMode.Recommend or AutomationMode.Auto)
            MedicalTriageCollector.EvaluateAndQueue(map, this, mode.Value, tick);
    }

    internal Pawn? FindDispatchPawn(int pawnId)
    {
        var colonists = map.mapPawns.FreeColonistsSpawned;
        for (int i = 0; i < colonists.Count; i++)
        {
            var pawn = colonists[i];
            if (pawn.thingIDNumber == pawnId)
                return pawn;
        }

        return null;
    }

    private (bool IsEatingVanillaMeal, int? MealJobId) FindLiveMeal(int pawnId) =>
        FindDispatchPawn(pawnId) is { } pawn && WorkDispatchHook.CanSelectWork(pawn) &&
        pawn.CurJob is { } job && WorkDispatchHook.IsVanillaMealIngest(job, WorkerGuardrailSampler.SampleFoodLevel(pawn))
            ? (true, job.loadID)
            : (false, null);

    internal void StopDispatchedClaim(Pawn pawn, ActiveDispatchClaim claim, int tick)
    {
        if (!JobInterruptGuard.CanManuallyStop(pawn, claim) ||
            !Claims.ReleaseClaim(claim.Order.OrderId, true, tick))
            return;

        // Remove the tracked job and its reservations before ending the haul can resume it.
        if (pawn.CurJob?.loadID != claim.ActiveJobId)
            pawn.jobs.jobQueue.Dequeue().Cleanup(pawn, canReturnToPool: true);
        pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
    }

    internal LocalTargetInfo ResolveDispatchTarget(DispatchTargetKey target)
    {
        var cell = new IntVec3(target.CellX, 0, target.CellZ);
        if (target.Kind == DispatchTargetKind.Cell)
            return cell.InBounds(map) ? cell : LocalTargetInfo.Invalid;
        if (target.Kind != DispatchTargetKind.Thing)
            return LocalTargetInfo.Invalid;

        if (cell.InBounds(map))
            foreach (var thing in map.thingGrid.ThingsAt(cell))
                if (Matches(thing))
                    return thing;

        if (dispatchThingsById.TryGetValue(target.ThingId, out var cached) && Matches(cached))
            return cached;

        // Movement doesn't change Thing identity. Refresh misses on lister membership changes.
        var lister = map.listerThings;
        int state = lister.StateHashOfGroup(ThingRequestGroup.Everything);
        if (dispatchThingsState != state)
        {
            dispatchThingsById.Clear();
            foreach (var thing in lister.AllThings)
                dispatchThingsById[thing.thingIDNumber] = thing;
            dispatchThingsState = state;
        }

        return dispatchThingsById.TryGetValue(target.ThingId, out var found) && Matches(found)
            ? found
            : LocalTargetInfo.Invalid;

        bool Matches(Thing thing) => thing.Spawned && thing.Map == map && thing.thingIDNumber == target.ThingId;
    }

    private void EvaluateDispatchClaims(int tick, AutomationMode? fuelMode, AutomationMode? foodMode,
        IReadOnlyList<ActiveDispatchClaim> claims, bool eatingHoldsOnly = false)
    {
        if (claims.Count == 0)
            return;

        AutomationPolicy? policy = null;
        bool interruptsEnabled = !eatingHoldsOnly && OptimalWorkBootstrap.HarmonyReady &&
            LoadedModManager.GetMod<OptimalWorkMod>()?.AllowEmergencyInterrupts == true;
        for (int i = 0; i < claims.Count; i++)
        {
            var claim = claims[i];
            bool waitingForMeal = claim.EatWaitStartedTick.HasValue;
            if (eatingHoldsOnly && !waitingForMeal)
                continue;

            var order = claim.Order;
            var pawn = FindDispatchPawn(order.PawnId);
            bool mealRunningOrQueued = pawn is not null && waitingForMeal &&
                WorkDispatchHook.IsTrackedMealRunningOrQueued(pawn, claim);
            var trackedJob = pawn is not null && claim.Dispatched
                ? WorkDispatchHook.GetTrackedDispatchedJob(pawn, claim)
                : null;
            if (pawn is null || pawn.Drafted || pawn.Dead || !pawn.Spawned || pawn.Map != map ||
                pawn.CurJob?.playerForced == true ||
                (pawn.jobs.jobQueue.Count > 0 && !mealRunningOrQueued &&
                 (trackedJob is null || trackedJob == pawn.CurJob)) ||
                pawn.mindState.priorityWork.IsPrioritized ||
                (claim.Dispatched && trackedJob is null))
            {
                Claims.ReleasePawnClaims(order.PawnId, tick);
                continue;
            }

            if (eatingHoldsOnly && mealRunningOrQueued && claim.HasEatingDeferral(tick))
                continue;

            if (!claim.Dispatched && order.Category == AutomationCategory.FuelAndPower &&
                (fuelMode is not (AutomationMode.Recommend or AutomationMode.Auto) ||
                 (claim.AutoAccepted && fuelMode != AutomationMode.Auto) ||
                 WorkDispatchHook.FindScannerInPass(pawn, order.WorkGiverDefName, false) is null ||
                 !FuelSupplyChainDispatcher.IsCurrentFuelOrder(this, order)))
            {
                Claims.ReleaseClaim(order.OrderId, false, tick);
                continue;
            }

            if (!claim.Dispatched && order.Category == AutomationCategory.FoodAndRecovery &&
                (foodMode is not (AutomationMode.Recommend or AutomationMode.Auto) ||
                 (claim.AutoAccepted && foodMode != AutomationMode.Auto) ||
                 WorkDispatchHook.FindScannerInPass(pawn, order.WorkGiverDefName, false) is null))
            {
                Claims.ReleaseClaim(order.OrderId, false, tick);
                continue;
            }

            if (!claim.Dispatched && order.Category != AutomationCategory.MedicalTriage &&
                (!WorkDispatchHook.CanSelectWork(pawn, mealRunningOrQueued) ||
                 WorkerGuardrailSampler.IsSleepingLowRest(pawn)))
            {
                Claims.ReleaseClaim(order.OrderId, false, tick);
                continue;
            }

            policy ??= EffectivePolicy;
            if (waitingForMeal)
            {
                double foodLevel = WorkerGuardrailSampler.SampleFoodLevel(pawn);
                var current = pawn.CurJob;
                bool isPostureWait = current?.def == JobDefOf.Wait_MaintainPosture;
                if (WorkerGuardrailScorer.GetPostMealDispatchStep(claim.CanExecute(policy) &&
                        Claims.GetReadyClaimForPawn(order.PawnId, order.AllowEmergencyPass, tick) == claim,
                        waitingForMeal, mealRunningOrQueued, foodLevel,
                        current is null || current is { playerForced: false, def.joyKind: not null }, isPostureWait,
                        hasPlayerOrUrgentProtection: current is not null && JobInterruptGuard.IsProtectedJob(current))
                    == WorkerDispatchStep.StartHeldWork)
                {
                    WorkDispatchHook.TryStartHeldWorkAfterMeal(pawn, this, claim, tick);
                }
                else
                {
                    Claims.RevalidateEatingHold(claim, tick, pawnStillValid: true, mealRunningOrQueued, foodLevel,
                        isPostureWait);
                }
                continue;
            }

            // Vanilla's food giver can win before the normal work giver is evaluated.
            if (!claim.Dispatched && claim.CanExecute(policy) && order.Category != AutomationCategory.MedicalTriage &&
                pawn.CurJob is { } ingest &&
                WorkDispatchHook.IsVanillaMealIngest(ingest, WorkerGuardrailSampler.SampleFoodLevel(pawn)))
            {
                Claims.MarkEatingDeferral(claim, tick, ingest.loadID);
            }

            if (!claim.Accepted || claim.Dispatched ||
                order.Category is AutomationCategory.FuelAndPower or AutomationCategory.FoodAndRecovery)
                continue;

            var scanner = WorkDispatchHook.GetScannerInPass(pawn, Claims, claim, order.AllowEmergencyPass, tick);
            if (scanner is null || !interruptsEnabled ||
                order.Urgency < DispatchUrgency.Critical || !claim.CanExecute(policy) ||
                !WorkDispatchHook.CanSelectWork(pawn))
            {
                continue;
            }

            var input = JobInterruptGuard.Evaluate(pawn, order, interruptsEnabled, tick,
                Claims.GetLastInterruptTick(order.PawnId), EmergencyInterruptCooldownTicks);
            if (!EmergencyInterruptPolicy.CanConsiderInterrupt(input))
                continue;

            bool replacementReady = WorkDispatchHook.HasReadyReplacement(pawn, this, order, scanner);
            if (!EmergencyInterruptPolicy.CanInterrupt(input, replacementReady))
                continue;

            if (order.Category == AutomationCategory.MedicalTriage &&
                !MedicalTriageCollector.HasMedicalStaffingCapacity(map, order.PawnId))
            {
                Claims.ReleaseClaim(order.OrderId, false, tick);
                continue;
            }

            if (EmergencyInterruptPolicy.ShouldStartRescueDirectly(order, scanner is WorkGiver_RescueDowned,
                    !pawn.Awake(), interruptApproved: true))
            {
                if (WorkDispatchHook.TryStartRescue(pawn, this, claim, scanner, tick))
                    Claims.RecordInterrupt(order.PawnId, tick);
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
        using var colonistSnapshot = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.FreeColonistsSpawned);
        foreach (var pawn in colonistSnapshot)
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

            ApplyBaselinePriority(settings, workType, proposal, recordAutoOverride: true);
        }
    }

    internal void ApplyBaselinePriority(
        Pawn_WorkSettings settings, WorkTypeDef workType, WorkPriorityProposal proposal, bool recordAutoOverride)
    {
        bool wasSuppressed = suppressManualPriorityRetire;
        suppressManualPriorityRetire = true;
        try
        {
            settings.SetPriority(workType, proposal.ProposedPriority);
        }
        finally
        {
            suppressManualPriorityRetire = wasSuppressed;
        }

        int tick = Find.TickManager.TicksGame;
        var key = (proposal.PawnId, proposal.WorkTypeDefName);
        _baselineChangeTicks[key] = tick;
        if (recordAutoOverride)
            activeAutoOverrides.Record(proposal.PawnId, proposal.WorkTypeDefName,
                new AppliedPriorityOverride(proposal.CurrentPriority, proposal.ProposedPriority, tick));
        else
            RetireActiveAutoOverride(proposal.PawnId, proposal.WorkTypeDefName);
    }

    internal void RetireActiveAutoOverride(int pawnId, string workTypeDefName) =>
        activeAutoOverrides.Retire(pawnId, workTypeDefName);

    internal AppliedPriorityOverride? ResolveActiveAutoOverride(int pawnId, string workTypeDefName, int livePriority) =>
        activeAutoOverrides.ResolveForLivePriority(pawnId, workTypeDefName, livePriority);

    public override void ExposeData()
    {
        base.ExposeData();
        if (Scribe.mode == LoadSaveMode.LoadingVars)
        {
            SkillGuards.Clear();
            SkillRoutingRetryTicks.Clear();
            activeAutoOverrides.Clear();
        }
        Scribe_Values.Look(ref modeOverride, "modeOverride", CategoryModeOverride.Inherit);
        Scribe_Collections.Look(ref criticalLoadThingIds, "criticalLoadThingIds", LookMode.Value);
        criticalLoadThingIds ??= new HashSet<int>();

        if (Scribe.mode is LoadSaveMode.Saving or LoadSaveMode.LoadingVars)
        {
            List<int>? lockedPawns = Scribe.mode == LoadSaveMode.Saving ? PriorityLocks.ExportLockedPawns() : null;
            List<string>? lockedCells = Scribe.mode == LoadSaveMode.Saving ? PriorityLocks.ExportLockedCells() : null;
            List<int>? optedInPrisoners = Scribe.mode == LoadSaveMode.Saving
                ? PrisonerTraining.ExportOptedInPrisoners() : null;
            List<string>? managedTrainingBills = Scribe.mode == LoadSaveMode.Saving
                ? PrisonerTraining.ExportManagedBills() : null;
            Scribe_Collections.Look(ref lockedPawns, "lockedPawns", LookMode.Value);
            Scribe_Collections.Look(ref lockedCells, "lockedCells", LookMode.Value);
            Scribe_Collections.Look(ref optedInPrisoners, "medicalTrainingPrisoners", LookMode.Value);
            Scribe_Collections.Look(ref managedTrainingBills, "medicalTrainingBills", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                PriorityLocks.Import(lockedPawns, lockedCells);
                PrisonerTraining.Import(optedInPrisoners, managedTrainingBills);
            }
        }

        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            TraceBuffer.Clear();
            Claims.Clear();
            ActiveFuelAlerts.Clear();
            ActiveFoodAlerts.Clear();
            ActiveCrisisAlerts.Clear();
            dispatchThingsById.Clear();
            rescuePatients.Clear();
            dispatchThingsState = null;
            PendingBaselineProposals.Clear();
            _baselineChangeTicks.Clear();
            activeAutoOverrides.Clear();
            LastUrgentEvaluationTick = null;
            LastForecastEvaluationTick = null;
            LastFuelPowerForecast = null;
            LastEffectiveFuelCommitments = null;
            TickProfiler.Reset();
            fuelPowerCollector.Clear();
        }
    }
}
