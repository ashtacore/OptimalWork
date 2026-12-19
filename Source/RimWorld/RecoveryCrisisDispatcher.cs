using System;
using System.Collections.Generic;
using System.Linq;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class RecoveryCrisisDispatcher
{
    private static readonly Lazy<GameConditionDef?> SolarFlare =
        new(() => DefDatabase<GameConditionDef>.GetNamedSilentFail("SolarFlare"));

    internal static bool HasThreateningWeather(Map map) =>
        map.gameConditionManager.ConditionIsActive(GameConditionDefOf.ColdSnap) ||
        map.gameConditionManager.ConditionIsActive(GameConditionDefOf.ToxicFallout);

    internal static bool HasBlight(Map map) => map.listerThings.ThingsOfDef(ThingDefOf.Blight).Count > 0;

    internal static bool IsSolarFlareActive(Map map) =>
        SolarFlare.Value is { } flare && map.gameConditionManager.ConditionIsActive(flare);

    // The game reports live power through CurrentlyUsableForBills / UsableForBillsAfterFueling.
    // Check the condition too, since power components update on the game's power tick.
    internal static bool HasPowerForBills(Building_WorkTable table, bool solarFlare) =>
        table.CanWorkWithoutPower || (!solarFlare && table.GetComp<CompPowerTrader>() is { PowerOn: true });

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
        var assignments = new Dictionary<(int PawnId, int ThingId, CrisisActionKind Kind), WorkGiver_Scanner?>();
        bool canQueue = mode is AutomationMode.Recommend or AutomationMode.Auto;
        var claims = component.Claims;
        claims.PruneExpired(tick);
        var active = claims.GetActiveClaims();
        var pending = active.Where(c => !c.Dispatched && c.Order.CrisisActionKind.HasValue).ToArray();
        var occupiedPawns = active.Except(pending).Select(c => c.Order.PawnId).ToHashSet();
        var occupiedTargets = active.Except(pending).Where(c => c.Order.Target.Kind == DispatchTargetKind.Thing)
            .Select(c => c.Order.Target.ThingId).ToHashSet();

        foreach (var pawn in map.mapPawns.FreeColonistsSpawned)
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
                    scanners.Any(g => g is WorkGiver_PlantsCut), scanners.Any(g => g is WorkGiver_GrowerHarvest)));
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
            maxActions: canQueue ? 8 : 0);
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
            claim.Order.Urgency == order.Urgency && claim.Order.WorkGiverDefName == order.WorkGiverDefName;

        foreach (var claim in pending)
            if (!orders.Any(order => Matches(claim, order)))
                claims.ReleaseClaim(claim.Order.OrderId, false, tick);

        foreach (var order in orders)
            if (!pending.Any(claim => Matches(claim, order)))
                claims.TryCreateClaim(order, mode == AutomationMode.Auto, tick);

        void AddPlant(Plant plant, bool threatened)
        {
            if (plant.Fogged() || plant.IsForbidden(Faction.OfPlayer) || !things.TryAdd(plant.thingIDNumber, plant))
                return;

            double yield = threatened && plant.def.plant.harvestedThingDef is { } product
                ? plant.YieldNow() * product.GetStatValueAbstract(StatDefOf.MarketValue)
                : 0;
            plantSnapshots.Add(new(plant.thingIDNumber, plant.LabelShort, plant.Position.x, plant.Position.z,
                plant.Blighted, plant.HarvestableNow, threatened, yield));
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
            // Ordinary haul feasibility is evaluated lazily by the planner's pawn-specific callback.
            bool hasStorage = !spoiling || occupiedTargets.Contains(item.ThingId) ||
                pawns.Keys.Any(id => FindAssignment(CrisisActionKind.HaulSpoilingFood, id, item.ThingId) is not null);
            itemSnapshots.Add(item with { HasValidStorageDestination = hasStorage });
        }

        WorkGiver_Scanner? FindAssignment(CrisisActionKind kind, int pawnId, int id)
        {
            var key = (pawnId, id, kind);
            if (assignments.TryGetValue(key, out var existing))
                return existing;

            var (pawn, scanners) = pawns[pawnId];
            var thing = things[id];
            var scanner = scanners.FirstOrDefault(giver => CanPerform(pawn, thing, kind, giver, out _));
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

        if (!CanPerform(pawn, thing, kind, scanner, out var storage))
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
                var haul = HaulAIUtility.HaulToCellStorageJob(pawn, thing, storage, fitInStoreCell: true);
                haul.count = Math.Min(haul.count, storage.GetItemStackSpaceLeftFor(map, thing.def));
                haul.haulOpportunisticDuplicates = false;
                return haul;
        }
    }

    private static bool CanPerform(Pawn pawn, Thing thing, CrisisActionKind kind, WorkGiver_Scanner scanner, out IntVec3 storage)
    {
        storage = IntVec3.Invalid;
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
                return scanner is WorkGiver_GrowerHarvest && thing is Plant crop && IsThreatenedCrop(crop, map) &&
                    WorkDispatchHook.IsEligibleTarget(pawn, crop.Position, scanner) &&
                    scanner.HasJobOnCell(pawn, crop.Position, forced: false);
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
                    HaulAIUtility.PawnCanAutomaticallyHaulFast(pawn, thing, forced: false) &&
                    TryFindStorage(pawn, thing, kind == CrisisActionKind.HaulSpoilingFood, out storage);
        }
    }

    private static bool TryFindStorage(Pawn pawn, Thing thing, bool needsCold, out IntVec3 storage)
    {
        var map = pawn.Map;
        var priority = StoreUtility.CurrentStoragePriorityOf(thing);
        bool sourceOutdoors = !thing.Position.Roofed(map) || thing.Position.GetRoom(map)?.UsesOutdoorTemperature == true;
        bool needsShelter = !needsCold && sourceOutdoors && SteadyEnvironmentEffects.FinalDeteriorationRate(thing) > 0;
        var rot = needsCold ? null : thing.TryGetComp<CompRottable>();
        int sourceRotTicks = rot is { Active: true, Stage: RotStage.Fresh } ? rot.TicksUntilRotAtCurrentTemp : int.MaxValue;
        if (StoreUtility.TryFindBestBetterStoreCellFor(thing, pawn, map, priority, pawn.Faction, out storage) &&
            StoreUtility.IsValidStorageFor(storage, map, thing) && ProtectsItem(storage))
            return true;

        // A priority-only lookup can prefer a warm stockpile over usable cold storage.
        foreach (var group in map.haulDestinationManager.AllGroupsListInPriorityOrder)
        {
            // Vanilla would move food back to the warm stockpile if it has higher priority.
            if (group.Settings.Priority < priority || (!needsCold && group.Settings.Priority == priority) ||
                !group.Settings.AllowedToAccept(thing))
                continue;

            foreach (var cell in group.CellsList)
                if (cell != thing.Position && ProtectsItem(cell) && StoreUtility.IsValidStorageFor(cell, map, thing) &&
                    StoreUtility.IsGoodStoreCell(cell, map, thing, pawn, pawn.Faction))
                {
                    storage = cell;
                    return true;
                }
        }

        storage = IntVec3.Invalid;
        return false;

        bool ProtectsItem(IntVec3 cell)
        {
            if (needsCold)
                return GenTemperature.RotRateAtTemperature(cell.GetTemperature(map)) == 0;

            if (needsShelter && cell.Roofed(map) && cell.GetRoom(map)?.UsesOutdoorTemperature == false)
                return true;

            return sourceRotTicks != int.MaxValue && rot!.TicksUntilRotAtTemp(cell.GetTemperature(map)) > sourceRotTicks;
        }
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
