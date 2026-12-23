using System;
using System.Collections.Generic;
using System.Linq;
using OptimalWork.Core;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class RecoveryCrisisDispatcher
{
    private readonly record struct StorageCell(IntVec3 Position, float Temperature, bool Sheltered, bool IsCold);
    private sealed record StorageGroup(IHaulDestination Destination, StoragePriority Priority,
        List<StorageCell> Cells, List<StorageCell> ColdCells);
    private sealed record StorageOptions(List<(IntVec3 Cell, StoragePriority Priority)> Cells, ColdStoragePriorities? ColdPriorities);

    internal static bool HasThreateningWeather(Map map) =>
        map.gameConditionManager.ConditionIsActive(GameConditionDefOf.ColdSnap) ||
        map.gameConditionManager.ConditionIsActive(GameConditionDefOf.ToxicFallout);

    internal static bool HasBlight(Map map) => map.listerThings.ThingsOfDef(ThingDefOf.Blight).Count > 0;

    internal static bool HasWarmFreezer(Map map) => WarmFreezerRooms(map).Any();

    internal static void EvaluateAndQueue(Map map, OptimalWorkMapComponent component, AutomationMode mode, int tick)
    {
        var warmRooms = WarmFreezerRooms(map).ToHashSet();
        bool weather = HasThreateningWeather(map);
        var things = new Dictionary<int, Thing>();
        var plantSnapshots = new List<CrisisPlantSnapshot>();
        var itemSnapshots = new List<ExposedItemSnapshot>();
        var pawns = new Dictionary<int, (Pawn Pawn, WorkGiver_Scanner[] Scanners)>();
        var workers = new List<CrisisWorkerSnapshot>();
        List<StorageGroup>? storageGroups = null;
        var storageByItem = new Dictionary<int, StorageOptions>();
        var assignments = new Dictionary<(int PawnId, int ThingId, CrisisActionKind Kind), WorkGiver_Scanner?>();
        bool canQueue = mode is AutomationMode.Recommend or AutomationMode.Auto;
        var claims = component.Claims;
        claims.PruneExpired(tick);
        var active = claims.GetActiveClaims();
        var pending = active.Where(c => !c.Dispatched && c.Order.CrisisActionKind.HasValue &&
            !c.HasEatingDeferral(tick)).ToArray();
        var pendingByPawn = pending.ToDictionary(c => c.Order.PawnId);
        var occupiedPawns = active.Except(pending).Select(c => c.Order.PawnId).ToHashSet();
        var occupiedTargets = active.Except(pending).Where(c => c.Order.Target.Kind == DispatchTargetKind.Thing)
            .Select(c => c.Order.Target.ThingId).ToHashSet();

        using var colonists = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.FreeColonistsSpawned);
        foreach (var pawn in colonists)
        {
            if (!WorkDispatchHook.CanSelectWork(pawn) || pawn.CurJob?.playerForced == true ||
                pawn.workSettings is not { EverWork: true, Initialized: true } settings)
                continue;

            var scanners = settings.WorkGiversInOrderNormal.OfType<WorkGiver_Scanner>().Where(g =>
                g is WorkGiver_HaulGeneral or WorkGiver_HaulCorpses or WorkGiver_PlantsCut or WorkGiver_GrowerHarvest).ToArray();
            pawns.Add(pawn.thingIDNumber, (pawn, scanners));
            if (!occupiedPawns.Contains(pawn.thingIDNumber))
                workers.Add(new(pawn.thingIDNumber, pawn.LabelShort, pawn.Position.x, pawn.Position.z,
                    scanners.Any(g => g is WorkGiver_HaulGeneral or WorkGiver_HaulCorpses),
                    scanners.Any(g => g is WorkGiver_PlantsCut), scanners.Any(g => g is WorkGiver_GrowerHarvest),
                    WorkerGuardrailSampler.SampleMoodRisk(pawn),
                    WorkerGuardrailSampler.SampleWorkerNeeds(pawn)));
        }

        foreach (var blight in map.listerThings.ThingsOfDef(ThingDefOf.Blight))
            if (blight is Blight { Plant: { Blighted: true } plant })
                AddPlant(plant, threatened: false);

        if (weather)
            foreach (var thing in map.listerThings.ThingsInGroup(ThingRequestGroup.HarvestablePlant))
                if (thing is Plant { Blighted: false } plant && IsThreatenedCrop(plant, map))
                    AddPlant(plant, threatened: true);

        if (canQueue && workers.Any(worker => worker.CanHaul))
            foreach (var thing in map.listerHaulables.ThingsPotentiallyNeedingHauling())
                AddItem(thing, warmOnly: false);

        // The haulables lister omits stacks already in their preferred stockpile.
        if (warmRooms.Count > 0)
            foreach (var group in map.haulDestinationManager.AllGroupsListForReading)
                foreach (var cell in group.CellsList)
                    if (cell.GetRoom(map) is { } room && warmRooms.Contains(room))
                        foreach (var thing in map.thingGrid.ThingsAt(cell))
                            AddItem(thing, warmOnly: true);

        var plan = RecoveryCrisisPlanner.Plan(itemSnapshots, plantSnapshots, workers, weather,
            (kind, pawnId, thingId) => !occupiedTargets.Contains(thingId) &&
                !claims.IsTargetSnoozed(TargetFor(things[thingId]), tick) && FindAssignment(kind, pawnId, thingId) is not null,
            maxActions: canQueue ? 8 : 0, workerPreference: WorkerPreference);
        component.ActiveCrisisAlerts.Clear();
        component.ActiveCrisisAlerts.AddRange(plan.Alerts);

        var orders = plan.Actions.Select(action =>
        {
            var scanner = assignments[(action.WorkerPawnId, action.TargetThingId, action.ActionKind)]!;
            return new DispatchOrder($"crisis:{action.TargetThingId}:{tick}", AutomationCategory.FoodAndRecovery,
                action.Urgency, action.WorkerPawnId, action.WorkerName, scanner.def.defName,
                TargetFor(things[action.TargetThingId]), action.TargetLabel, action.Reason, AllowEmergencyPass: false,
                CreatedTick: tick, ExpiresTick: tick + 2 * OptimalWorkMapComponent.ForecastIntervalTicks)
                { CrisisActionKind = action.ActionKind };
        }).ToArray();

        bool Matches(ActiveDispatchClaim claim, DispatchOrder order) =>
            claim.AutoAccepted == (mode == AutomationMode.Auto) && claim.Order.PawnId == order.PawnId &&
            claim.Order.Target.ThingId == order.Target.ThingId && claim.Order.CrisisActionKind == order.CrisisActionKind &&
            claim.Order.WorkGiverDefName == order.WorkGiverDefName;

        foreach (var claim in pending)
            if (!orders.Any(order => Matches(claim, order)))
                claims.ReleaseClaim(claim.Order.OrderId, false, tick);

        foreach (var order in orders)
        {
            if (pendingByPawn.TryGetValue(order.PawnId, out var previous) && Matches(previous, order))
                DispatchClaimCoordinator.RefreshPendingOrder(previous, order);
            else
                claims.TryCreateClaim(order, mode == AutomationMode.Auto, tick);
        }

        PendingWorkerPreference WorkerPreference(CrisisActionKind kind, int pawnId, int thingId) =>
            pendingByPawn.TryGetValue(pawnId, out var claim) && claim.AutoAccepted == (mode == AutomationMode.Auto) &&
            claim.Order.Target.ThingId == thingId && claim.Order.CrisisActionKind == kind &&
            claim.Order.WorkGiverDefName == FindAssignment(kind, pawnId, thingId)?.def.defName
                ? claim.WorkerPreference : PendingWorkerPreference.None;

        void AddPlant(Plant plant, bool threatened)
        {
            if (plant.Fogged() || plant.IsForbidden(Faction.OfPlayer) || !things.TryAdd(plant.thingIDNumber, plant))
                return;

            double yield = threatened && plant.def.plant.harvestedThingDef is { } product
                ? EstimateCropYield(plant) * product.GetStatValueAbstract(StatDefOf.MarketValue)
                : 0;
            plantSnapshots.Add(new(plant.thingIDNumber, plant.LabelShort, plant.Position.x, plant.Position.z,
                plant.Blighted, plant.HarvestableNow, threatened, yield,
                WorkerGuardrailSampler.SampleEnvironmentStress(map, plant.Position)));
        }

        void AddItem(Thing thing, bool warmOnly)
        {
            if (!thing.Spawned || !thing.def.EverHaulable || thing.IsForbidden(Faction.OfPlayer) || thing.Fogged() ||
                things.ContainsKey(thing.thingIDNumber))
                return;

            bool warm = IsFood(thing) && warmRooms.Count > 0 &&
                thing.Position.GetRoom(map) is { } room && warmRooms.Contains(room);
            if (warmOnly && !warm)
                return;

            var item = SnapshotItem(thing, warm);
            bool spoiling = RecoveryCrisisPlanner.IsSpoilingInFreezer(item);
            if (!spoiling && (warmOnly || occupiedTargets.Contains(item.ThingId) ||
                RecoveryCrisisPlanner.ComputeAvoidableLossScore(item) < RecoveryCrisisPlanner.MinimumRecoveryScore))
                return;

            things.Add(item.ThingId, thing);
            // Cold storage availability is reported even when no pawn can take the job.
            var storage = spoiling ? GetStorageOptions(thing, needsCold: true) : null;
            itemSnapshots.Add(item with
            {
                HasValidStorageDestination = storage is null || storage.Cells.Count > 0,
                ColdStoragePriorities = storage?.ColdPriorities,
                EnvironmentStress = WorkerGuardrailSampler.SampleEnvironmentStress(map, thing.Position, thing is Corpse)
            });
        }

        StorageOptions GetStorageOptions(Thing thing, bool needsCold)
        {
            if (!storageByItem.TryGetValue(thing.thingIDNumber, out var options))
            {
                storageGroups ??= CollectStorageGroups(map);
                options = FindStorageOptions(map, thing, needsCold, storageGroups);
                storageByItem.Add(thing.thingIDNumber, options);
            }
            return options;
        }

        WorkGiver_Scanner? FindAssignment(CrisisActionKind kind, int pawnId, int id)
        {
            var key = (pawnId, id, kind);
            if (assignments.TryGetValue(key, out var existing))
                return existing;

            var (pawn, scanners) = pawns[pawnId];
            var thing = things[id];
            var scanner = scanners.FirstOrDefault(giver => CanPerform(pawn, thing, kind, giver, out _));
            if (scanner is not null && kind is (CrisisActionKind.HaulSpoilingFood or CrisisActionKind.HaulExposedItem) &&
                !SelectStorage(pawn, thing, GetStorageOptions(thing, kind == CrisisActionKind.HaulSpoilingFood)).IsValid)
                scanner = null;
            assignments.Add(key, scanner);
            return scanner;
        }
    }

    internal static Job? TryGetJob(Pawn pawn, Thing thing, CrisisActionKind kind, WorkGiver_Scanner scanner)
    {
        var map = pawn.Map;
        if (kind == CrisisActionKind.EmergencyHarvestCrop && !HasThreateningWeather(map))
            return null;

        if (kind is CrisisActionKind.HaulSpoilingFood or CrisisActionKind.HaulExposedItem)
        {
            bool warm = IsFood(thing) && WarmFreezerRooms(map).Contains(thing.Position.GetRoom(map));
            var item = SnapshotItem(thing, warm);
            bool spoiling = RecoveryCrisisPlanner.IsSpoilingInFreezer(item);
            if (kind == CrisisActionKind.HaulSpoilingFood ? !spoiling :
                spoiling || RecoveryCrisisPlanner.ComputeAvoidableLossScore(item) < RecoveryCrisisPlanner.MinimumRecoveryScore)
                return null;
        }

        if (!CanPerform(pawn, thing, kind, scanner, out bool useDirectHarvest))
            return null;

        switch (kind)
        {
            case CrisisActionKind.CutBlightedPlant:
                if (map.designationManager.DesignationOn(thing, DesignationDefOf.CutPlant) is not null)
                {
                    var designated = scanner.JobOnThing(pawn, thing, forced: false);
                    if (designated?.def == JobDefOf.CutPlantDesignated)
                        return designated;
                    if (designated is not null)
                        JobMaker.ReturnToPool(designated);
                }
                // Vanilla's scanner requires a designation. Blight removal needs only this job.
                return JobMaker.MakeJob(JobDefOf.CutPlant, thing);
            case CrisisActionKind.EmergencyHarvestCrop:
                if (useDirectHarvest)
                    return JobMaker.MakeJob(JobDefOf.Harvest, thing);

                var job = scanner.JobOnCell(pawn, thing.Position, forced: false);
                if (job?.targetQueueA is not { } queue || !queue.Any(target => target.Thing == thing))
                {
                    if (job is not null)
                        JobMaker.ReturnToPool(job);
                    return null;
                }
                // The vanilla cell scanner batches nearby plants. Keep the claimed crop alone.
                queue.RemoveAll(target => target.Thing != thing);
                return job;
            default:
                var options = FindStorageOptions(map, thing, kind == CrisisActionKind.HaulSpoilingFood, CollectStorageGroups(map));
                var storage = SelectStorage(pawn, thing, options);
                if (!storage.IsValid)
                    return null;

                var haul = HaulAIUtility.HaulToCellStorageJob(pawn, thing, storage, fitInStoreCell: true);
                haul.count = Math.Min(haul.count, storage.GetItemStackSpaceLeftFor(map, thing.def));
                haul.haulOpportunisticDuplicates = false;
                return haul;
        }
    }

    private static bool CanPerform(Pawn pawn, Thing thing, CrisisActionKind kind, WorkGiver_Scanner scanner, out bool useDirectHarvest)
    {
        useDirectHarvest = false;
        var map = pawn.Map;
        if (!thing.Spawned || thing.Map != map || thing.Fogged() || thing.IsForbidden(pawn))
            return false;

        switch (kind)
        {
            case CrisisActionKind.CutBlightedPlant:
                return scanner is WorkGiver_PlantsCut && thing is Plant { Blighted: true } plant &&
                    (!plant.def.plant.IsTree || map.designationManager.DesignationOn(plant, DesignationDefOf.CutPlant) is not null) &&
                    WorkDispatchHook.IsEligibleTarget(pawn, plant, scanner, checkCandidateList: false, checkShouldSkip: false) &&
                    !plant.IsBurning() && PlantUtility.PawnWillingToCutPlant_Job(plant, pawn) &&
                    plant.GetComp<CompPlantPreventCutting>()?.PreventCutting != true;
            case CrisisActionKind.EmergencyHarvestCrop:
                if (scanner is not WorkGiver_GrowerHarvest || thing is not Plant crop || !IsThreatenedCrop(crop, map) ||
                    !WorkDispatchHook.IsEligibleTarget(pawn, crop.Position, scanner) || !pawn.CanReserve(crop) ||
                    !pawn.CanReach(crop, PathEndMode.Touch, scanner.MaxPathDanger(pawn)))
                    return false;

                if (scanner.HasJobOnCell(pawn, crop.Position, forced: false))
                    return true;

                // Bypass only the maturity gate, retaining the other vanilla harvest restrictions.
                useDirectHarvest = crop.LifeStage != PlantLifeStage.Mature && crop.def.plant.autoHarvestable &&
                    !crop.IsBurning() && crop.GetComp<CompPlantPreventCutting>()?.PreventCutting != true &&
                    PlantUtility.PawnWillingToCutPlant_Job(crop, pawn) &&
                    (crop.Position.GetZone(map) is not Zone_Growing { allowCut: false } zone ||
                        zone.GetPlantDefToGrow() == crop.def);
                return useDirectHarvest;
            default:
                if (thing is Corpse)
                {
                    if (scanner is not WorkGiver_HaulCorpses ||
                        map.physicalInteractionReservationManager.FirstReserverOf(thing) is { RaceProps.Animal: true } animal &&
                        animal.Faction == Faction.OfPlayer)
                        return false;
                }
                else if (scanner is not WorkGiver_HaulGeneral)
                    return false;

                return WorkDispatchHook.IsEligibleTarget(pawn, thing, scanner, checkCandidateList: false, checkShouldSkip: false) &&
                    HaulAIUtility.PawnCanAutomaticallyHaulFast(pawn, thing, forced: false);
        }
    }

    private static List<StorageGroup> CollectStorageGroups(Map map)
    {
        var groups = new List<StorageGroup>();
        foreach (var group in map.haulDestinationManager.AllGroupsListInPriorityOrder)
        {
            if ((group.parent is Thing parentThing && parentThing.Faction != Faction.OfPlayer) ||
                group.parent is not IHaulDestination { HaulDestinationEnabled: true } destination)
                continue;

            var cells = new List<StorageCell>(group.CellsList.Count);
            var coldCells = new List<StorageCell>();
            foreach (var cell in group.CellsList)
            {
                if (cell.ContainsStaticFire(map))
                    continue;

                float temperature = cell.GetTemperature(map);
                bool sheltered = cell.Roofed(map) && cell.GetRoom(map)?.UsesOutdoorTemperature == false;
                var candidate = new StorageCell(cell, temperature, sheltered,
                    sheltered && GenTemperature.RotRateAtTemperature(temperature) == 0);
                cells.Add(candidate);
                if (candidate.IsCold)
                    coldCells.Add(candidate);
            }
            groups.Add(new(destination, group.Settings.Priority, cells, coldCells));
        }
        return groups;
    }

    private static StorageOptions FindStorageOptions(Map map, Thing thing, bool needsCold, List<StorageGroup> groups)
    {
        var sourcePriority = StoreUtility.CurrentStoragePriorityOf(thing);
        var bestCompetingPriority = StoragePriority.Unstored;
        StoragePriority? bestColdPriority = null;
        bool sourceOutdoors = !thing.Position.Roofed(map) || thing.Position.GetRoom(map)?.UsesOutdoorTemperature == true;
        bool needsShelter = !needsCold && sourceOutdoors && SteadyEnvironmentEffects.FinalDeteriorationRate(thing) > 0;
        var rot = needsCold ? null : thing.TryGetComp<CompRottable>();
        int sourceRotTicks = rot is { Active: true, Stage: RotStage.Fresh } ? rot.TicksUntilRotAtCurrentTemp : int.MaxValue;

        var cells = new List<(IntVec3 Cell, StoragePriority Priority)>();
        foreach (var group in groups)
        {
            // Groups are ordered by priority. A lower tier cannot resolve a cold storage conflict.
            if ((!needsCold && group.Priority <= sourcePriority) ||
                (bestColdPriority is { } coldPriority && group.Priority < coldPriority))
                break;
            if (!group.Destination.Accepts(thing))
                continue;

            var groupCells = needsCold && group.Priority <= bestCompetingPriority ? group.ColdCells : group.Cells;
            foreach (var cell in groupCells)
            {
                if (cell.Position == thing.Position)
                {
                    // A valid source can take the stack back once the rescue frees its space.
                    if (needsCold && group.Priority > bestCompetingPriority)
                        bestCompetingPriority = group.Priority;
                    continue;
                }

                bool protectsItem = needsCold ? cell.IsCold :
                    (needsShelter && cell.Sheltered) ||
                    (sourceRotTicks != int.MaxValue && rot!.TicksUntilRotAtTemp(cell.Temperature) > sourceRotTicks);
                if ((!protectsItem && (!needsCold || group.Priority <= bestCompetingPriority)) ||
                    cell.Position.GetItemStackSpaceLeftFor(map, thing.def) <= 0 ||
                    !StoreUtility.IsGoodStoreCell(cell.Position, map, thing, null, null))
                    continue;

                if (needsCold && group.Priority > bestCompetingPriority)
                    bestCompetingPriority = group.Priority;
                if (!protectsItem)
                    continue;

                if (needsCold)
                    bestColdPriority ??= group.Priority;
                cells.Add((cell.Position, group.Priority));
            }
        }

        return new(cells, bestColdPriority is { } best
            ? new ColdStoragePriorities((int)best, (int)bestCompetingPriority)
            : null);
    }

    private static IntVec3 SelectStorage(Pawn pawn, Thing thing, StorageOptions options)
    {
        if (options.ColdPriorities is { HasPriorityConflict: true })
            return IntVec3.Invalid;

        var selected = IntVec3.Invalid;
        StoragePriority selectedPriority = default;
        int nearestDistance = int.MaxValue;
        foreach (var (cell, priority) in options.Cells)
        {
            if (selected.IsValid && priority < selectedPriority)
                break;

            int distance = (cell - thing.Position).LengthHorizontalSquared;
            if (distance >= nearestDistance || !StoreUtility.IsGoodStoreCell(cell, pawn.Map, thing, pawn, pawn.Faction))
                continue;

            selected = cell;
            selectedPriority = priority;
            nearestDistance = distance;
        }
        return selected;
    }

    private static IEnumerable<Room> WarmFreezerRooms(Map map)
    {
        foreach (var cooler in map.listerBuildings.AllBuildingsColonistOfClass<Building_Cooler>())
        {
            var coldSide = cooler.Position + IntVec3.South.RotatedBy(cooler.Rotation);
            if (coldSide.InBounds(map) && cooler.GetComp<CompTempControl>() is { TargetTemperature: <= 0 } &&
                coldSide.GetRoom(map) is { UsesOutdoorTemperature: false, Temperature: > 0 } room)
                yield return room;
        }
    }

    private static bool IsThreatenedCrop(Plant plant, Map map) =>
        plant.sown && !plant.def.plant.IsTree && !plant.Blighted && plant.HarvestableNow &&
        plant.CanYieldNow() && !plant.Position.Roofed(map);

    private static float EstimateCropYield(Plant plant)
    {
        // Match the expected vanilla yield before stochastic rounding.
        var properties = plant.def.plant;
        float growthFactor = 0.5f + 0.5f * Mathf.InverseLerp(properties.harvestMinGrowth, 1f, plant.Growth);
        float healthFactor = Mathf.Lerp(0.5f, 1f, (float)plant.HitPoints / plant.MaxHitPoints);
        float difficultyFactor = properties.harvestYieldAffectedByDifficulty ? Find.Storyteller.difficulty.cropYieldFactor : 1f;
        return properties.harvestYield * growthFactor * healthFactor * difficultyFactor;
    }

    private static bool IsFood(Thing thing) => thing.def.IsNutritionGivingIngestible &&
        (thing is not Corpse corpse || corpse.InnerPawn.RaceProps.Animal);

    private static ExposedItemSnapshot SnapshotItem(Thing thing, bool warm)
    {
        var def = thing.def;
        bool meal = def.ingestible is { HumanEdible: true } food && (food.foodType & FoodTypeFlags.Meal) != 0;
        double rotHours = thing.TryGetComp<CompRottable>() is { Active: true, Stage: RotStage.Fresh } rot
            ? (double)rot.TicksUntilRotAtCurrentTemp / GenDate.TicksPerHour
            : double.PositiveInfinity;
        return new(thing.thingIDNumber, thing.LabelShort, thing.Position.x, thing.Position.z,
            thing.MarketValue * (double)thing.stackCount, SteadyEnvironmentEffects.FinalDeteriorationRate(thing), rotHours,
            !thing.Position.Roofed(thing.Map), warm, false, def.IsMedicine || def.IsWeapon || meal ||
            (def.intricate && def.thingCategories?.Contains(ThingCategoryDefOf.Manufactured) == true));
    }

    private static DispatchTargetKey TargetFor(Thing thing) =>
        new(DispatchTargetKind.Thing, thing.thingIDNumber, thing.Position.x, thing.Position.z);
}
