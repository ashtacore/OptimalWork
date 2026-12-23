using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class FuelSupplyChainDispatcher
{
    private delegate bool FindBillIngredients(
        Bill bill, Pawn pawn, Thing table, List<ThingCount> chosen, List<IngredientCount>? missingIngredients);

    private static readonly Lazy<FindBillIngredients?> BillIngredientSearch =
        new(() => BindVanillaMethod<FindBillIngredients>(typeof(WorkGiver_DoBill), "TryFindBestBillIngredients"));
    private static readonly Lazy<Func<Pawn, Thing, Thing?>?> FuelSearch =
        new(() => BindVanillaMethod<Func<Pawn, Thing, Thing?>>(typeof(RefuelWorkGiverUtility), "FindBestFuel"));

    private static readonly Lazy<Func<Pawn, Thing, List<Thing>>?> AtomicFuelSearch =
        new(() => BindVanillaMethod<Func<Pawn, Thing, List<Thing>>>(typeof(RefuelWorkGiverUtility), "FindAllFuel"));

    private static T? BindVanillaMethod<T>(Type type, string name) where T : Delegate
    {
        var parameters = typeof(T).GetMethod("Invoke")!.GetParameters().Select(p => p.ParameterType).ToArray();
        var method = type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic, null, parameters, null);
        if (method is not null && method.ReturnType == typeof(T).GetMethod("Invoke")!.ReturnType)
            return method.CreateDelegate<T>();

        Log.Warning($"[OptimalWork] Fuel dispatch could not bind {type.Name}.{name}.");
        return null;
    }

    internal static void EvaluateAndQueue(
        Map map, OptimalWorkMapComponent component, FuelPowerForecast forecast, AutomationMode mode, int tick)
    {
        var alerts = component.ActiveFuelAlerts;
        alerts.Clear();
        var consumers = new Dictionary<int, ConsumerFuelProjection>(forecast.Consumers.Count);
        var sampledConsumers = new ConsumerFuelProjection[forecast.Consumers.Count];
        for (int i = 0; i < sampledConsumers.Length; i++)
        {
            var projection = forecast.Consumers[i];
            if (projection.ReadyForRefuelNow && !projection.AutoRefuelBlocked &&
                (projection.IsCriticalThreat || projection.Urgency >= DispatchUrgency.High))
            {
                var cell = new IntVec3(projection.CellX, 0, projection.CellZ);
                var stress = WorkerGuardrailSampler.SampleEnvironmentStress(map, cell);
                if (stress.HasStress)
                    projection = projection with { EnvironmentStress = stress };
            }
            sampledConsumers[i] = projection;
            consumers.Add(projection.ThingId, projection);
        }

        bool allowDesignation = mode == AutomationMode.Auto &&
            LoadedModManager.GetMod<OptimalWorkMod>()?.AllowAutoDesignateTrees == true;
        var shortfallFuels = consumers.Values
            .Where(static p => !p.AutoRefuelBlocked && p.AllocatedStock + p.UncoveredShortfall > 0)
            .Select(static p => p.FuelDefName).ToHashSet(StringComparer.Ordinal);
        var woodFuels = shortfallFuels.Count == 0 ? new HashSet<string>(StringComparer.Ordinal) :
            DefDatabase<ThingDef>.AllDefsListForReading
            .Where(static d => d.plant is { IsTree: true, harvestTag: "Wood", harvestedThingDef: not null })
            .Select(static d => d.plant.harvestedThingDef.defName).Where(shortfallFuels.Contains)
            .ToHashSet(StringComparer.Ordinal);
        var targets = new Dictionary<int, Thing>();
        var trees = CollectTrees(map, woodFuels,
            allowDesignation && consumers.Values.Any(p => p.IsCriticalThreat && woodFuels.Contains(p.FuelDefName)), targets);
        shortfallFuels.ExceptWith(woodFuels);
        var claims = component.Claims;
        claims.PruneExpired(tick);
        var activeClaims = claims.GetActiveClaims().ToDictionary(static c => c.Order.PawnId);
        var replannable = activeClaims.Values.Where(c => !c.Dispatched &&
            c.Order.Category == AutomationCategory.FuelAndPower && !c.HasEatingDeferral(tick)).ToArray();
        var replannableByPawn = replannable.ToDictionary(c => c.Order.PawnId);
        var occupiedTargets = activeClaims.Values.Except(replannable)
            .Where(c => c.Order.Target.Kind == DispatchTargetKind.Thing).Select(c => c.Order.Target.ThingId).ToHashSet();
        var inFlightFuel = new Dictionary<string, double>(StringComparer.Ordinal);
        var inFlightRefuels = new Dictionary<int, double>();
        var activeTrees = new HashSet<int>();
        var reservedFuel = new HashSet<Thing>(map.reservationManager.AllReservedThings());
        foreach (var claim in activeClaims.Values)
        {
            if (GetActiveFuelJob(component, claim) is not { } active || claim.Order.FuelDefName is not { } fuel)
                continue;

            var (pawn, job, target) = active;
            switch (claim.Order.FuelActionKind)
            {
                case FuelChainActionKind.RefuelDevice:
                    if (consumers.TryGetValue(target.thingIDNumber, out var projection) && projection.AcceptsFuel(fuel))
                        inFlightRefuels[target.thingIDNumber] = PendingRefuelUnits(pawn, job, target, fuel);
                    AddPlacedFuel(job, reservedFuel);
                    break;
                case FuelChainActionKind.CutMarkedTree or FuelChainActionKind.AutoDesignateTree
                    when target is Plant tree && tree.CanYieldNow() && tree.def.plant.harvestedThingDef?.defName == fuel:
                    activeTrees.Add(tree.thingIDNumber);
                    inFlightFuel[fuel] = inFlightFuel.GetValueOrDefault(fuel) + EstimateTreeYield(tree);
                    break;
                case FuelChainActionKind.RefineChemfuel when job.bill is { } bill &&
                    bill.GetUniqueLoadID() == claim.Order.FuelBillLoadId && target is Building_WorkTable table &&
                    PowerGuard.IsPoweredForBills(map, table):
                    inFlightFuel[fuel] = inFlightFuel.GetValueOrDefault(fuel) + Output(bill.recipe, fuel);
                    break;
            }
        }
        trees.RemoveAll(tree => activeTrees.Contains(tree.ThingId));
        var workers = new List<FuelWorkerSnapshot>();
        var scanners = new Dictionary<int, WorkGiver_Scanner[]>();
        var pawns = new Dictionary<int, Pawn>();

        using var colonists = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.FreeColonistsSpawned);
        foreach (var pawn in colonists)
        {
            if (!WorkDispatchHook.CanSelectWork(pawn) || pawn.CurJob?.playerForced == true ||
                (activeClaims.TryGetValue(pawn.thingIDNumber, out var claim) && claim.HasEatingDeferral(tick)) ||
                pawn.workSettings is not { EverWork: true, Initialized: true } work)
                continue;

            var givers = work.WorkGiversInOrderNormal.OfType<WorkGiver_Scanner>()
                .Where(static g => g is WorkGiver_Refuel or WorkGiver_PlantsCut or WorkGiver_DoBill).ToArray();
            int id = pawn.thingIDNumber;
            pawns.Add(id, pawn);
            scanners.Add(id, givers);
            workers.Add(new(id, pawn.LabelShort, pawn.Position.x, pawn.Position.z,
                givers.Any(static g => g is WorkGiver_Refuel), givers.Any(static g => g is WorkGiver_PlantsCut),
                givers.Any(static g => g is WorkGiver_DoBill), WorkerGuardrailSampler.SampleMoodRisk(pawn),
                WorkerGuardrailSampler.SampleWorkerNeeds(pawn)));
        }

        var assignments = new Dictionary<(FuelChainActionKind, int, int, string), WorkGiver_Scanner?>();
        var markedTreeScanners = new Dictionary<(int Pawn, int Tree), WorkGiver_Scanner?>();
        var refillSources = new Dictionary<(int Pawn, int Target), FuelRefillSource>();
        var billScanners = new Dictionary<(int Pawn, int Table, string Bill), WorkGiver_DoBill>();
        var refuelers = FuelPowerCollector.CollectRefuelers(map);
        var refineries = CollectRefineries(map, shortfallFuels, targets, pawns, scanners, reservedFuel,
            (pawn, table, scanner) => CanUseTarget(pawn, table) &&
                WorkDispatchHook.IsEligibleTarget(pawns[pawn], table, scanner, checkShouldSkip: false), billScanners);
        var plan = FuelSupplyChainPlanner.Plan(forecast with { Consumers = sampledConsumers }, trees, refineries, workers, allowDesignation,
            refineries.Any(r => r.IngredientsByWorker.Values.Any(items => items.Any(i => i.NutritionPerUnit > 0)))
                ? SurplusFoodNutrition(map) : 0,
            CanAssign, woodFuels, (pawn, target) => refillSources.GetValueOrDefault((pawn, target)),
            (pawn, tree) => GetMarkedTreeScanner(pawn, tree) is not null,
            (consumer, fuel) => ResolveConsumer(component, consumer) is { } target
                ? FuelPowerCollector.CollectReachableStock(map, target, fuel, refuelers, reservedFuel)
                : [],
            inFlightFuel, inFlightRefuels, WorkerPreference);
        component.LastEffectiveFuelCommitments = plan.EffectiveFuelCommitments;
        alerts.AddRange(plan.Alerts);

        var plannedByWorker = plan.Actions.ToDictionary(static action => action.WorkerPawnId);
        foreach (var claim in activeClaims.Values)
        {
            if (claim.Dispatched || claim.Order.Category != AutomationCategory.FuelAndPower)
                continue;

            var order = claim.Order;
            if (claim.HasEatingDeferral(tick) && claim.CanExecute(component.EffectivePolicy) &&
                IsCurrentFuelOrder(component, order))
                continue;

            if (mode is not (AutomationMode.Recommend or AutomationMode.Auto) ||
                claim.AutoAccepted != (mode == AutomationMode.Auto) ||
                !plannedByWorker.TryGetValue(order.PawnId, out var action) ||
                !MatchesFuelAssignment(order, action.ActionKind, action.TargetThingId, action.ConsumerThingId,
                    action.FuelDefName, action.BillLoadId))
            {
                claims.ReleaseClaim(order.OrderId, false, tick);
                activeClaims.Remove(order.PawnId);
            }
        }

        if (mode is not (AutomationMode.Recommend or AutomationMode.Auto))
            return;

        foreach (var action in plan.Actions)
        {
            var scanner = action.ActionKind == FuelChainActionKind.RefineChemfuel
                ? billScanners.GetValueOrDefault((action.WorkerPawnId, action.TargetThingId, action.BillLoadId!))
                : assignments.GetValueOrDefault((action.ActionKind, action.WorkerPawnId, action.TargetThingId,
                    action.ActionKind == FuelChainActionKind.RefuelDevice ? string.Empty : action.FuelDefName));
            if (scanner is null)
                continue;

            var target = new DispatchTargetKey(DispatchTargetKind.Thing, action.TargetThingId, action.CellX, action.CellZ);
            var order = new DispatchOrder($"fuel:{action.TargetThingId}:{tick}", AutomationCategory.FuelAndPower,
                action.Urgency, action.WorkerPawnId, action.WorkerName, scanner.def.defName, target, action.TargetLabel,
                action.Reason, AllowEmergencyPass: false, CreatedTick: tick,
                ExpiresTick: tick + OptimalWorkMapComponent.ForecastIntervalTicks * 2)
            {
                FuelDefName = action.FuelDefName,
                FuelConsumerThingId = action.ConsumerThingId,
                FuelActionKind = action.ActionKind,
                FuelBillLoadId = action.BillLoadId,
                FuelIngredients = action.Ingredients,
                FuelRefillSource = action.RefillSource
            };
            if (action.ActionKind == FuelChainActionKind.AutoDesignateTree &&
                (!allowDesignation || !consumers[action.ConsumerThingId].IsCriticalThreat || targets[action.TargetThingId] is not Plant plant ||
                 !CanDesignateTree(plant, pawns[action.WorkerPawnId])))
            {
                continue;
            }

            if (activeClaims.TryGetValue(order.PawnId, out var existing) &&
                claims.RefreshFuelClaim(existing, order, tick))
                continue;

            if (!claims.TryCreateClaim(order, autoAccepted: mode == AutomationMode.Auto, tick))
                continue;

            if (action.ActionKind == FuelChainActionKind.AutoDesignateTree)
                map.designationManager.AddDesignation(new Designation(targets[action.TargetThingId], DesignationDefOf.CutPlant));
        }

        PendingWorkerPreference WorkerPreference(FuelChainActionKind kind, int pawnId, int targetId,
            int consumerId, string fuel, string? billId) =>
            replannableByPawn.TryGetValue(pawnId, out var claim) && claim.AutoAccepted == (mode == AutomationMode.Auto) &&
            MatchesFuelAssignment(claim.Order, kind, targetId, consumerId,
                kind == FuelChainActionKind.RefuelDevice && claim.Order.FuelDefName is { } claimedFuel &&
                consumers[consumerId].AcceptsFuel(claimedFuel) ? claimedFuel : fuel, billId)
                ? claim.WorkerPreference : PendingWorkerPreference.None;

        bool CanAssign(FuelChainActionKind kind, int pawnId, int thingId, string fuel)
        {
            var key = (kind, pawnId, thingId, kind == FuelChainActionKind.RefuelDevice ? string.Empty : fuel);
            if (assignments.TryGetValue(key, out var cached))
                return cached is not null;

            var pawn = pawns[pawnId];
            if (!targets.TryGetValue(thingId, out var thing) && consumers.TryGetValue(thingId, out var consumer))
            {
                var target = new DispatchTargetKey(DispatchTargetKind.Thing, thingId, consumer.CellX, consumer.CellZ);
                thing = component.ResolveDispatchTarget(target).Thing;
                if (thing is not null)
                    targets.Add(thingId, thing);
            }

            WorkGiver_Scanner? scanner = null;
            if (thing is not null && CanUseTarget(pawnId, thing))
            {
                scanner = kind == FuelChainActionKind.CutMarkedTree ? GetMarkedTreeScanner(pawnId, thingId) :
                    scanners[pawnId].FirstOrDefault(g => kind switch
                {
                    FuelChainActionKind.RefuelDevice => g is WorkGiver_Refuel &&
                        WorkDispatchHook.IsEligibleTarget(pawn, thing, g) && IsRefuelReady(pawn, thing, g),
                    FuelChainActionKind.AutoDesignateTree => g is WorkGiver_PlantsCut &&
                        thing is Plant tree && CanDesignateTree(tree, pawn) &&
                        WorkDispatchHook.IsEligibleTarget(pawn, thing, g,
                            checkCandidateList: false, checkShouldSkip: false),
                    _ => false
                });
                if (scanner is not null && kind == FuelChainActionKind.RefuelDevice)
                {
                    var source = GetRefillSource(pawn, thing, fuel, consumers[thingId]);
                    if (source is null)
                        scanner = null;
                    else
                        refillSources[(pawnId, thingId)] = source;
                }
            }

            assignments.Add(key, scanner);
            return scanner is not null;
        }

        WorkGiver_Scanner? GetMarkedTreeScanner(int pawnId, int treeId)
        {
            var key = (pawnId, treeId);
            if (markedTreeScanners.TryGetValue(key, out var scanner))
                return scanner;

            var pawn = pawns[pawnId];
            var tree = targets[treeId];
            scanner = CanCutTree(pawn, tree) ? scanners[pawnId].FirstOrDefault(g =>
                g is WorkGiver_PlantsCut && WorkDispatchHook.IsEligibleTarget(pawn, tree, g)) : null;
            markedTreeScanners.Add(key, scanner);
            return scanner;
        }

        bool CanUseTarget(int pawnId, Thing thing)
        {
            var target = new DispatchTargetKey(DispatchTargetKind.Thing, thing.thingIDNumber, thing.Position.x, thing.Position.z);
            return (!activeClaims.ContainsKey(pawnId) || replannableByPawn.ContainsKey(pawnId)) &&
                !occupiedTargets.Contains(thing.thingIDNumber) && !claims.IsTargetSnoozed(target, tick);
        }
    }

    private static bool MatchesFuelAssignment(DispatchOrder order, FuelChainActionKind kind, int targetId,
        int consumerId, string fuel, string? billId) =>
        order.Target.ThingId == targetId && order.FuelConsumerThingId == consumerId &&
        order.FuelDefName == fuel && order.FuelBillLoadId == billId &&
        (order.FuelActionKind == kind ||
            (order.FuelActionKind == FuelChainActionKind.AutoDesignateTree && kind == FuelChainActionKind.CutMarkedTree));

    private static void AddPlacedFuel(Job job, HashSet<Thing> reserved)
    {
        if (job.placedThings is { } placed)
            foreach (var pickup in placed)
                if (pickup.thing is { Spawned: true } stack)
                    reserved.Add(stack);
    }

    private static Thing? ResolveConsumer(OptimalWorkMapComponent component, ConsumerFuelProjection consumer) =>
        component.ResolveDispatchTarget(new(DispatchTargetKind.Thing, consumer.ThingId, consumer.CellX, consumer.CellZ)).Thing;

    private static (Pawn Pawn, Job Job, Thing Target)? GetActiveFuelJob(
        OptimalWorkMapComponent component, ActiveDispatchClaim claim)
    {
        if (claim.Order.Category != AutomationCategory.FuelAndPower || !claim.Dispatched ||
            component.FindDispatchPawn(claim.Order.PawnId) is not { Spawned: true, Dead: false } pawn ||
            WorkDispatchHook.GetTrackedDispatchedJob(pawn, claim) is not { } job ||
            job.targetA.Thing is not { Spawned: true } target || target.Map != pawn.Map ||
            target.thingIDNumber != claim.Order.Target.ThingId)
            return null;
        return (pawn, job, target);
    }

    private static int PendingRefuelUnits(Pawn pawn, Job job, Thing target, string fuel)
    {
        if (target.TryGetComp<CompRefuelable>() is not { allowAutoRefuel: true } comp ||
            !FuelPowerCollector.CanReachRefuelTarget(pawn, target))
            return 0;

        int needed = comp.GetFuelCountToFullyRefuel();
        bool isCurrentJob = pawn.CurJob == job;
        var carried = isCurrentJob ? pawn.carryTracker.CarriedThing : null;
        int carriedUnits = carried is not null && carried.def.defName == fuel ? carried.stackCount : 0;
        var current = job.targetB.Thing;
        if (!comp.Props.atomicFueling)
        {
            int reserved = current != carried ? ReservedUnits(current) : 0;
            int carriedCapacity = carried is not null ? pawn.carryTracker.MaxStackSpaceEver(carried.def) : 0;
            int pickupCapacity = reserved > 0 && current is not null && carried is null
                ? pawn.carryTracker.MaxStackSpaceEver(current.def) : 0;
            return FuelSupplyChainPlanner.EstimatePendingRefuelUnits(isCurrentJob, carriedUnits, carriedCapacity,
                reserved, pickupCapacity, job.count, needed);
        }

        int units = carriedUnits + (carriedUnits == 0 ? ReservedUnits(current) : 0);
        if (job.targetQueueB is { } queue)
            foreach (var pickup in queue)
                if (pickup.Thing != current)
                    units += ReservedUnits(pickup.Thing);
        if (isCurrentJob && job.placedThings is { } placed)
            foreach (var pickup in placed)
                if (pickup.thing is { Spawned: true } stack && stack.Map == pawn.Map && stack.def.defName == fuel)
                    units += Math.Min(pickup.Count, stack.stackCount);
        return units >= needed ? needed : 0;

        int ReservedUnits(Thing? stack) =>
            stack is { Spawned: true } && stack.def.defName == fuel && stack.Map == pawn.Map &&
            !stack.IsForbidden(Faction.OfPlayer) && FuelPowerCollector.CanReachFuel(pawn, stack) &&
            pawn.Map.reservationManager.ReservedBy(stack, pawn, job) &&
            job.placedThings?.Any(pickup => pickup.thing == stack) != true
                ? stack.stackCount : 0;
    }

    internal static bool IsRefuelReady(Pawn pawn, Thing thing, WorkGiver_Scanner scanner) =>
        thing.TryGetComp<CompRefuelable>() is { allowAutoRefuel: true, ShouldAutoRefuelNow: true } &&
        scanner.HasJobOnThing(pawn, thing, forced: false);

    internal static bool IsCurrentFuelOrder(OptimalWorkMapComponent component, DispatchOrder order)
    {
        var consumer = component.LastFuelPowerForecast?.Consumers.FirstOrDefault(p => p.ThingId == order.FuelConsumerThingId);
        if (consumer is null || order.FuelDefName is not { } fuel || consumer.AutoRefuelBlocked ||
            consumer.AllocatedStock + consumer.UncoveredShortfall <= 0 ||
            (order.FuelActionKind == FuelChainActionKind.RefuelDevice
                ? !consumer.ReadyForRefuelNow || !consumer.AcceptsFuel(fuel)
                : consumer.FuelDefName != fuel) ||
            (order.FuelActionKind == FuelChainActionKind.AutoDesignateTree && !consumer.IsCriticalThreat))
            return false;

        var target = new DispatchTargetKey(DispatchTargetKind.Thing, consumer.ThingId, consumer.CellX, consumer.CellZ);
        if (component.ResolveDispatchTarget(target).Thing?.TryGetComp<CompRefuelable>() is not { allowAutoRefuel: true })
            return false;

        return component.ResolveDispatchTarget(order.Target).Thing switch
        {
            Plant plant => plant.CanYieldNow() && (plant.Map.designationManager.DesignationOn(plant, DesignationDefOf.CutPlant)
                is not null || plant.Map.designationManager.DesignationOn(plant, DesignationDefOf.HarvestPlant) is not null),
            Building_WorkTable table when order.FuelBillLoadId is { } billId =>
                PowerGuard.IsPoweredForBills(table.Map, table) && table.CurrentlyUsableForBills() &&
                table.BillStack.Bills.Any(bill => bill.GetUniqueLoadID() == billId && HasEligibleBill(bill)),
            Thing => order.FuelActionKind == FuelChainActionKind.RefuelDevice,
            _ => false
        };
    }

    internal static bool CanCutTree(Pawn pawn, Thing thing) =>
        thing is Plant && !thing.IsBurning() &&
        (thing.def.plant is not { IsTree: true, treeLoversCareIfChopped: true } ||
            IdeoUtility.DoerWillingToDo(HistoryEventDefOf.CutTree, pawn)) &&
        thing.TryGetComp<CompPlantPreventCutting>()?.PreventCutting != true;

    private static bool CanDesignateTree(Plant tree, Pawn pawn) =>
        tree.Spawned && tree.Map == pawn.Map && tree.Position.InBounds(pawn.Map) &&
        !tree.Fogged() && pawn.Map.areaManager.Home[tree.Position] &&
        tree.Position.InAllowedArea(pawn) && !tree.Position.IsForbidden(pawn) && !tree.IsForbidden(pawn) &&
        tree.LifeStage == PlantLifeStage.Mature && tree.HarvestableNow && tree.def.plant.allowAutoCut &&
        !pawn.Map.designationManager.HasMapDesignationOn(tree) && CanCutTree(pawn, tree);

    private static List<TreeCandidateSnapshot> CollectTrees(
        Map map, HashSet<string> woodFuels, bool allowDesignation, Dictionary<int, Thing> targets)
    {
        var trees = new List<TreeCandidateSnapshot>();
        if (woodFuels.Count == 0)
            return trees;

        foreach (var designation in map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.CutPlant))
            Add(designation.target.Thing, marked: true);
        foreach (var designation in map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.HarvestPlant))
            if (designation.target.Thing is Plant { HarvestableNow: true })
                Add(designation.target.Thing, marked: true);

        if (allowDesignation)
            foreach (var thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Plant))
                if (thing is Plant { LifeStage: PlantLifeStage.Mature, HarvestableNow: true } tree &&
                    tree.Position.InBounds(map) && map.areaManager.Home[tree.Position] &&
                    tree.def.plant.allowAutoCut && !map.designationManager.HasMapDesignationOn(tree))
                    Add(tree, marked: false);

        return trees;

        void Add(Thing? thing, bool marked)
        {
            if (thing is not Plant { Spawned: true } tree || tree.Map != map ||
                tree.def.plant is not { IsTree: true, harvestedThingDef: { } output } ||
                !woodFuels.Contains(output.defName) || tree.IsForbidden(Faction.OfPlayer) ||
                !tree.CanYieldNow() || targets.ContainsKey(tree.thingIDNumber))
                return;

            int estimatedYield = EstimateTreeYield(tree);
            if (estimatedYield <= 0)
                return;

            targets.Add(tree.thingIDNumber, tree);
            trees.Add(new(tree.thingIDNumber, tree.LabelCap.ToString(), tree.Position.x, tree.Position.z, estimatedYield, marked,
                WorkerGuardrailSampler.SampleEnvironmentStress(map, tree.Position))
                { FuelDefName = output.defName });
        }
    }

    private static int EstimateTreeYield(Plant tree)
    {
        // Plant.YieldNow rounds randomly. Use the lower bound of its growth and health estimate.
        var props = tree.def.plant;
        double growth = props.harvestMinGrowth == 1 ? 0 :
            Math.Clamp((tree.Growth - props.harvestMinGrowth) / (1d - props.harvestMinGrowth), 0, 1);
        double health = 0.5 + 0.5 * tree.HitPoints / tree.MaxHitPoints;
        double difficulty = props.harvestYieldAffectedByDifficulty ? Find.Storyteller.difficulty.cropYieldFactor : 1;
        return (int)Math.Floor(props.harvestYield * (0.5 + 0.5 * growth) * health * difficulty);
    }

    private static List<RefineryBillCandidate> CollectRefineries(
        Map map, HashSet<string> fuels, Dictionary<int, Thing> targets, Dictionary<int, Pawn> pawns,
        Dictionary<int, WorkGiver_Scanner[]> scanners, HashSet<Thing> reserved,
        Func<int, Thing, WorkGiver_DoBill, bool> canUseTable,
        Dictionary<(int Pawn, int Table, string Bill), WorkGiver_DoBill> billScanners)
    {
        var candidates = new List<RefineryBillCandidate>();
        if (fuels.Count == 0)
            return candidates;

        var chosen = new List<ThingCount>();
        int tick = Find.TickManager.TicksGame;
        foreach (var building in map.listerBuildings.allBuildingsColonist)
        {
            if (building is not Building_WorkTable { Spawned: true } table || table.IsForbidden(Faction.OfPlayer))
                continue;

            var recipes = table.def.AllRecipes.Where(recipe => fuels.Any(fuel => Output(recipe, fuel) > 0)).ToArray();
            if (recipes.Length == 0)
                continue;

            int tableId = table.thingIDNumber;
            string label = table.LabelCap.ToString();
            bool powered = PowerGuard.IsPoweredForBills(map, table);
            var environmentStress = WorkerGuardrailSampler.SampleEnvironmentStress(map,
                table.InteractionCell.IsValid ? table.InteractionCell : table.Position);
            targets.TryAdd(tableId, table);
            var bills = table.BillStack.Bills.Where(HasEligibleBill).ToArray();
            var sources = new Dictionary<Bill, Dictionary<int, IReadOnlyList<RefineryIngredient>>>();
            var staffed = new HashSet<Bill>();
            if (powered && table.CurrentlyUsableForBills() && table.GetComp<CompRefuelable>() is not { HasFuel: false })
            {
                foreach (var (pawnId, pawn) in pawns)
                {
                    foreach (var scanner in scanners[pawnId].OfType<WorkGiver_DoBill>())
                    {
                        if (!canUseTable(pawnId, table, scanner) || !scanner.ThingIsUsableBillGiver(table))
                            continue;

                        foreach (var bill in bills)
                        {
                            if (!CanRunBill(pawn, bill, scanner, tick))
                                continue;

                            staffed.Add(bill);
                            chosen.Clear();
                            if (!TryFindBillIngredients(bill, pawn, table, chosen))
                                continue;

                            // Vanilla can select this bill first. A later bill cannot inherit its worker or inputs.
                            if (fuels.Any(fuel => Output(bill.recipe, fuel) > 0) &&
                                chosen.All(item => !reserved.Contains(item.Thing) && !item.Thing.IsForbidden(Faction.OfPlayer)))
                            {
                                if (!sources.TryGetValue(bill, out var byWorker))
                                    sources.Add(bill, byWorker = new());
                                if (byWorker.TryAdd(pawnId, chosen.GroupBy(item => item.Thing).Select(group =>
                                    new RefineryIngredient(group.Key.thingIDNumber, group.Key.def.defName,
                                        group.Sum(item => item.Count), group.Key.stackCount, FoodNutritionPerUnit(group.Key)))
                                    .ToArray()))
                                    billScanners.Add((pawnId, tableId, bill.GetUniqueLoadID()), scanner);
                            }
                            break;
                        }
                    }
                }
            }

            foreach (string fuel in fuels)
            {
                int output = recipes.Max(recipe => Output(recipe, fuel));
                if (output <= 0)
                    continue;

                bool hasBill = false;
                foreach (var bill in bills)
                {
                    int batchOutput = Output(bill.recipe, fuel);
                    if (batchOutput <= 0)
                        continue;

                    hasBill = true;
                    candidates.Add(new(tableId, label, table.Position.x, table.Position.z, fuel, batchOutput, powered,
                        bill.GetUniqueLoadID(), sources.GetValueOrDefault(bill) ?? new(), staffed.Contains(bill), environmentStress));
                }

                if (!hasBill)
                    candidates.Add(new(tableId, label, table.Position.x, table.Position.z, fuel, output, powered,
                        null, new Dictionary<int, IReadOnlyList<RefineryIngredient>>(), false, environmentStress));
            }
        }

        return candidates;
    }

    internal static bool IsRefineryReady(Pawn pawn, Thing thing, WorkGiver_DoBill scanner, DispatchOrder order,
        OptimalWorkMapComponent component)
    {
        if (thing is not Building_WorkTable table || !PowerGuard.IsPoweredForBills(pawn.Map, table) || !table.CurrentlyUsableForBills() ||
            table.GetComp<CompRefuelable>() is { HasFuel: false } || !scanner.ThingIsUsableBillGiver(table) ||
            order.FuelBillLoadId is not string billId || order.FuelDefName is not string fuel ||
            order.FuelIngredients is not { } ingredients)
            return false;

        var chosen = new List<ThingCount>();
        foreach (var bill in table.BillStack.Bills)
        {
            if (!HasEligibleBill(bill) || !CanRunBill(pawn, bill, scanner, Find.TickManager.TicksGame))
                continue;

            chosen.Clear();
            if (!TryFindBillIngredients(bill, pawn, table, chosen))
                continue;

            if (bill.GetUniqueLoadID() != billId || Output(bill.recipe, fuel) <= 0 ||
                !MatchesIngredients(chosen.Select(item => (item.Thing, item.Count)), ingredients))
                return false;

            double nutrition = chosen.Sum(item => FoodNutritionPerUnit(item.Thing) * item.Count);
            return (nutrition <= 0 || nutrition <= SurplusFoodNutrition(pawn.Map)) &&
                PreservesLiveRefuelCommitments(pawn.Map, component, chosen);
        }
        return false;
    }

    internal static bool PreservesFuelCommitments(Pawn pawn, Thing target, OptimalWorkMapComponent component,
        Job? job = null)
    {
        if (target.TryGetComp<CompRefuelable>() is not { } comp)
            return false;

        int needed = comp.GetFuelCountToFullyRefuel();
        var pickups = new List<ThingCount>();
        if (comp.Props.atomicFueling)
        {
            IEnumerable<Thing?>? stacks = job is null
                ? AtomicFuelSearch.Value?.Invoke(pawn, target)
                : job.targetQueueB?.Select(pickup => pickup.Thing);
            if (stacks is null)
                return false;

            foreach (var stack in stacks)
            {
                if (stack is null || !UsablePickup(stack))
                    return false;
                pickups.Add(new ThingCount(stack, stack.stackCount, ignoreStackLimit: true));
            }
            if (pickups.Sum(pickup => pickup.Count) < needed)
                return false;
        }
        else
        {
            var stack = job is null ? FuelSearch.Value?.Invoke(pawn, target) : job.targetB.Thing;
            // A short first pickup can trigger vanilla's search for additional, unbudgeted stacks.
            if (stack is null || !UsablePickup(stack) || stack.stackCount < needed)
                return false;
            pickups.Add(new ThingCount(stack, stack.stackCount, ignoreStackLimit: true));
        }

        // Refuel drivers reserve each whole pickup stack, including any units left after the refill.
        return pickups.Count > 0 && PreservesLiveRefuelCommitments(pawn.Map, component, pickups, target.thingIDNumber);

        bool UsablePickup(Thing stack) => stack.Spawned && stack.Map == pawn.Map &&
            comp.Props.fuelFilter.Allows(stack) && !stack.IsForbidden(Faction.OfPlayer) &&
            FuelPowerCollector.CanReachFuel(pawn, stack) && !pawn.Map.reservationManager.IsReserved(stack);
    }

    private static bool PreservesLiveRefuelCommitments(
        Map map, OptimalWorkMapComponent component, List<ThingCount> ingredients, int? refillTargetId = null)
    {
        if (component.LastFuelPowerForecast is not { } forecast)
            return false;

        int tick = Find.TickManager.TicksGame;
        var refuels = component.Claims.GetActiveClaims()
            .Where(c => c.Order.FuelActionKind == FuelChainActionKind.RefuelDevice &&
                (c.Dispatched || c.Order.ExpiresTick > tick))
            .ToDictionary(c => c.Order.FuelConsumerThingId);
        var ingredientDefs = ingredients.Select(item => item.Thing.def.defName).ToHashSet(StringComparer.Ordinal);
        var consumers = forecast.Consumers.Where(p => p.ThingId != refillTargetId && !p.AutoRefuelBlocked)
            .OrderByDescending(static p => p.IsCriticalThreat)
            .ThenBy(static p => p.HoursRemaining).ThenBy(static p => p.ThingId).ToArray();
        if (consumers.Length == 0)
            return true;

        if (refillTargetId.HasValue && consumers.Any(consumer =>
                refuels.TryGetValue(consumer.ThingId, out var claim) && !claim.Dispatched &&
                claim.Order.FuelRefillSource is { } source &&
                ingredients.Any(item => source.StackIds.Contains(item.Thing.thingIDNumber))))
            return false;
        var refuelers = FuelPowerCollector.CollectRefuelers(map);
        var reserved = new HashSet<Thing>(map.reservationManager.AllReservedThings());
        foreach (var claim in refuels.Values)
            if (GetActiveFuelJob(component, claim) is { } active)
                AddPlacedFuel(active.Job, reserved);
        if (ingredients.Any(item => reserved.Contains(item.Thing)))
            return false;
        var inputs = ingredients.GroupBy(item => item.Thing.thingIDNumber)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Count));
        return FuelSupplyChainPlanner.PreservesRefuelCommitments(Commitments(), inputs);

        IEnumerable<(IReadOnlyList<FuelStockStack>, int)> Commitments()
        {
            foreach (var consumer in consumers)
            {
                refuels.TryGetValue(consumer.ThingId, out var claim);
                string? claimedFuel = claim?.Order.FuelDefName is { } orderFuel && consumer.AcceptsFuel(orderFuel)
                    ? orderFuel : null;
                string fuel = component.LastEffectiveFuelCommitments?.TryGetValue(consumer.ThingId, out var commitment) == true
                    ? commitment.FuelDefName : claimedFuel ?? consumer.FuelDefName;
                if (!ingredientDefs.Contains(fuel) || (!consumer.IsCriticalThreat && claim is null) ||
                    ResolveConsumer(component, consumer) is not { } target ||
                    target.TryGetComp<CompRefuelable>() is not { allowAutoRefuel: true } comp)
                    continue;

                int fullRefill = comp.GetFuelCountToFullyRefuel();
                int demand = comp.ShouldAutoRefuelNow && (claim is not null || consumer.IsCriticalThreat)
                    ? fullRefill
                    : Math.Min(fullRefill, consumer.AllocatedStock + consumer.UncoveredShortfall);
                if (claim is not null && GetActiveFuelJob(component, claim) is { } active)
                    demand = FuelSupplyChainPlanner.RemainingRefuelDemand(demand,
                        PendingRefuelUnits(active.Pawn, active.Job, target, claimedFuel ?? fuel));

                if (demand > 0)
                    yield return (FuelPowerCollector.CollectReachableStock(map, target, fuel, refuelers, reserved),
                        demand);
            }
        }
    }

    internal static bool MatchesFuelJob(Job job, DispatchOrder order)
    {
        if (order.FuelActionKind == FuelChainActionKind.RefuelDevice)
        {
            if (order.FuelRefillSource is not { } plannedSource)
                return false;

            return job.targetQueueB is { } queue
                ? plannedSource.StackIds.SequenceEqual(queue.Select(target => target.Thing?.thingIDNumber ?? -1))
                : plannedSource.StackIds.Count == 1 && job.targetB.Thing?.thingIDNumber == plannedSource.StackIds[0];
        }

        if (order.FuelActionKind != FuelChainActionKind.RefineChemfuel)
            return true;

        if (job.bill?.GetUniqueLoadID() != order.FuelBillLoadId ||
            order.FuelIngredients is not { } planned)
            return false;

        if (job.targetQueueB is not { } targets || job.countQueue is not { } counts)
            return planned.Count == 0;

        return targets.Count == counts.Count && targets.All(t => t.Thing is not null) &&
            MatchesIngredients(targets.Select((target, index) => (target.Thing!, counts[index])), planned);
    }

    private static bool MatchesIngredients(IEnumerable<(Thing Thing, int Count)> actual,
        IReadOnlyList<RefineryIngredient> planned) =>
        actual.GroupBy(item => item.Thing.thingIDNumber).All(group => planned.Any(i =>
            i.StackId == group.Key && i.Units >= group.Sum(item => item.Count)));

    internal static bool MatchesRefillSource(Pawn pawn, Thing target, DispatchOrder order) =>
        order.FuelRefillSource is { } planned && order.FuelDefName is { } fuel &&
        GetRefillSource(pawn, target, fuel) is { } source && planned.StackIds.SequenceEqual(source.StackIds);

    private static FuelRefillSource? GetRefillSource(Pawn pawn, Thing target, string fuel,
        ConsumerFuelProjection? projection = null)
    {
        if (target.TryGetComp<CompRefuelable>() is { Props.atomicFueling: true })
        {
            var stacks = AtomicFuelSearch.Value?.Invoke(pawn, target);
            return stacks is { Count: > 0 } && CanUseFuel(stacks[0].def.defName) &&
                stacks.All(stack => stack.def == stacks[0].def && IsUsable(stack))
                ? new(stacks.Select(stack => stack.thingIDNumber).ToArray(), stacks[0].def.defName)
                : null;
        }

        return FuelSearch.Value?.Invoke(pawn, target) is { } singleStack &&
            CanUseFuel(singleStack.def.defName) && IsUsable(singleStack)
            ? new([singleStack.thingIDNumber], singleStack.def.defName) : null;

        bool CanUseFuel(string actualFuel) => actualFuel == fuel || projection?.AcceptsFuel(actualFuel) == true;

        bool IsUsable(Thing stack) => !stack.IsForbidden(Faction.OfPlayer) &&
            !stack.Position.IsForbidden(pawn) && !pawn.Map.reservationManager.IsReserved(stack);
    }

    private static double FoodNutritionPerUnit(Thing thing) =>
        thing.def.ingestible is not null && ThingDefOf.Human.race.CanEverEat(thing)
            ? thing.GetStatValue(StatDefOf.Nutrition) : 0;

    private static double SurplusFoodNutrition(Map map)
    {
        using var colonists = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.FreeColonistsSpawned);
        double reserve = 0;
        foreach (var pawn in colonists)
        {
            if (pawn.needs.food is { } need)
                reserve += (double)need.FoodFallPerTickAssumingCategory(HungerCategory.Fed, ignoreMalnutrition: true) *
                    GenDate.TicksPerDay;
        }
        var reserved = new HashSet<Thing>(map.reservationManager.AllReservedThings());
        double stock = 0;
        foreach (var thing in map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree))
        {
            if (!thing.Spawned || reserved.Contains(thing) || thing.IsForbidden(Faction.OfPlayer))
                continue;

            double nutrition = FoodNutritionPerUnit(thing);
            if (!(nutrition > 0))
                continue;

            foreach (var pawn in colonists)
            {
                if (!pawn.Downed && pawn.RaceProps.CanEverEat(thing) &&
                    !thing.IsForbidden(pawn) && !thing.Position.IsForbidden(pawn) &&
                    pawn.CanReach(thing, PathEndMode.ClosestTouch, Danger.Some))
                {
                    stock += nutrition * thing.stackCount;
                    break;
                }
            }
        }

        return Math.Max(0, stock - reserve);
    }

    internal static bool TryFindBillIngredients(Bill bill, Pawn pawn, Thing table, List<ThingCount> chosen) =>
        BillIngredientSearch.Value?.Invoke(bill, pawn, table, chosen, null) == true;

    internal static bool CanRunBill(Pawn pawn, Bill bill, WorkGiver_DoBill scanner, int tick) =>
        (bill.recipe.requiredGiverWorkType is not { } workType || workType == scanner.def.workType) &&
        bill.nextTickToSearchForIngredients <= tick && CanStartProductionBill(pawn, bill);

    internal static bool HasEligibleBill(Bill bill) =>
        bill is Bill_Production && bill.recipe.AvailableNow && BaselinePriorityCollector.HasBillDemand(bill);

    private static bool CanStartProductionBill(Pawn pawn, Bill bill)
    {
        if ((bill.PawnRestriction is { } restrictedPawn && restrictedPawn != pawn) ||
            (bill.SlavesOnly && !pawn.IsSlave) || bill.MechsOnly ||
            (ModsConfig.BiotechActive && bill.recipe.mechanitorOnlyRecipe && !MechanitorUtility.IsMechanitor(pawn)) ||
            !bill.recipe.PawnSatisfiesSkillRequirements(pawn))
            return false;

        // Only free colonists are considered. Match the vanilla skill range without setting JobFailReason.
        if (bill.recipe.workSkill is not SkillDef skill || pawn.skills is null)
            return true;

        int level = pawn.skills.GetSkill(skill).Level;
        return level >= bill.allowedSkillRange.min && level <= bill.allowedSkillRange.max;
    }

    private static int Output(RecipeDef recipe, string fuel) =>
        recipe.products?.FirstOrDefault(p => p.thingDef.defName == fuel)?.count ?? 0;

}
