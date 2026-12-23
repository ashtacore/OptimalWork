using System;
using System.Collections.Generic;
using System.Linq;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class FoodSupplyChainDispatcher
{
    private const string OptimalHuntingPackageId = "ashtacore.optimalhunting";
    private const double HorizonHours = 24;

    private static readonly Lazy<RecipeDef[]> CookingRecipes = new(() =>
        DefDatabase<RecipeDef>.AllDefsListForReading.Where(r => IsRecipe(r, FoodActionKind.CookMeal)).ToArray());
    private static readonly Dictionary<ThingDef, bool> CookableDefs = new();

    internal static void EvaluateAndQueue(Map map, OptimalWorkMapComponent component, AutomationMode mode, int tick)
    {
        using var colonists = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.FreeColonistsSpawned);
        using var eaters = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.FreeColonistsAndPrisonersSpawned);
        eaters.Items.RemoveAll(static pawn => pawn.needs.food is null);
        var eaterDemand = eaters.Count == 0 ? Array.Empty<double>() : new double[eaters.Count];
        for (int i = 0; i < eaters.Count; i++)
        {
            eaterDemand[i] = (double)eaters[i].needs.food
                .FoodFallPerTickAssumingCategory(HungerCategory.Fed, ignoreMalnutrition: true) * GenDate.TicksPerDay;
        }
        double demand = eaterDemand.Sum();
        bool canQueue = mode is AutomationMode.Recommend or AutomationMode.Auto;
        bool allowDesignation = mode == AutomationMode.Auto &&
            LoadedModManager.GetMod<OptimalWorkMod>()?.AllowAutoDesignateHunts == true;
        bool optimalHunting = ModsConfig.IsActive(OptimalHuntingPackageId);

        var claims = component.Claims;
        claims.PruneExpired(tick);
        var active = claims.GetActiveClaims();
        var pendingFood = active.Where(IsReplannableFood).ToDictionary(c => c.Order.PawnId);
        var occupiedPawns = active.Where(c => !IsReplannableFood(c)).Select(c => c.Order.PawnId).ToHashSet();
        var occupiedTargets = active.Where(c => !IsReplannableFood(c) && c.Order.Target.Kind == DispatchTargetKind.Thing)
            .Select(c => c.Order.Target.ThingId).ToHashSet();

        bool IsReplannableFood(ActiveDispatchClaim claim) => IsPendingFood(claim) && !claim.HasEatingDeferral(tick);

        var workers = new List<FoodWorkerSnapshot>();
        var workerScanners = new Dictionary<int, (Pawn Pawn, WorkGiver_Scanner[] Scanners)>();
        foreach (var pawn in colonists)
        {
            if (occupiedPawns.Contains(pawn.thingIDNumber) || !WorkDispatchHook.CanSelectWork(pawn) ||
                pawn.CurJob?.playerForced == true || pawn.workSettings is not { EverWork: true, Initialized: true } work)
                continue;

            var scanners = work.WorkGiversInOrderNormal.OfType<WorkGiver_Scanner>()
                .Where(g => g is WorkGiver_Refuel or WorkGiver_DoBill or WorkGiver_HunterHunt).ToArray();
            bool bills = scanners.Any(g => g is WorkGiver_DoBill);
            bool hunt = scanners.Any(g => g is WorkGiver_HunterHunt) && CanHunt(pawn);
            workers.Add(new(pawn.thingIDNumber, pawn.LabelShort, pawn.Position.x, pawn.Position.z,
                bills, bills, hunt, scanners.Any(g => g is WorkGiver_Refuel), WorkerGuardrailSampler.SampleMoodRisk(pawn),
                WorkerGuardrailSampler.SampleWorkerNeeds(pawn)));
            workerScanners.Add(pawn.thingIDNumber, (pawn, scanners));
        }

        var mealStacks = new List<(double Nutrition, IReadOnlyList<int> Eaters)>();
        double raw = 0;
        foreach (var thing in map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree))
        {
            if (thing is Corpse || thing.def.ingestible is not { HumanEdible: true } || !thing.IngestibleNow)
                continue;
            bool meal = IsMeal(thing.def);
            if ((!meal && !IsCookable(thing.def)) || !IsAccessible(thing))
                continue;
            double nutrition = FoodUtility.NutritionForEater(null, thing) * (double)thing.stackCount;
            if (meal)
            {
                var permittedEaters = new List<int>();
                for (int i = 0; i < eaters.Count; i++)
                {
                    var eater = eaters[i];
                    if (eaterDemand[i] > 0 &&
                        FoodUtility.WillEat(eater, thing, careIfNotAcceptableForTitle: false) &&
                        eater.foodRestriction?.CurrentFoodPolicy?.Allows(thing) != false)
                        permittedEaters.Add(i);
                }
                if (permittedEaters.Count > 0)
                    mealStacks.Add((nutrition, permittedEaters));
            }
            else
            {
                // Budget raw ingredients by their recipe nutrition, before any cooking yield.
                raw += nutrition;
            }
        }
        double meals = FoodDietBudget.ComputePermittedNutrition(eaterDemand, mealStacks);

        var targets = new List<FoodTargetSnapshot>();
        var things = new Dictionary<int, Thing>();
        var targetKeys = new HashSet<(int ThingId, FoodActionKind Kind)>();
        var assignments = new Dictionary<(FoodActionKind Kind, int Pawn, int Thing), (WorkGiver_Scanner Scanner, string? BillId)>();
        var unavailableAssignments = new HashSet<(FoodActionKind Kind, int Pawn, int Thing)>();
        double corpses = 0;
        double crops = 0;
        bool cookBill = false;
        bool butcherBill = false;
        bool feasibleCookBill = false;
        bool feasibleButcherBill = false;
        bool operationalStove = false;
        bool operationalCookBill = false;
        var unfueledCookBills = new HashSet<int>();
        int? unfueledStove = null;

        if (demand > 0 && meals < demand)
        {
            foreach (var corpse in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>())
                if (IsFreshAnimalCorpse(corpse) && IsAccessible(corpse))
                    corpses += EstimateMeatNutrition(corpse.InnerPawn);

            foreach (var plant in map.listerThings.ThingsInGroup(ThingRequestGroup.Plant).OfType<Plant>())
            {
                var properties = plant.def.plant;
                if (plant.Blighted || properties.harvestedThingDef is not { } harvest || !IsCookable(harvest) ||
                    (!plant.sown && map.designationManager.DesignationOn(plant, DesignationDefOf.HarvestPlant) is null))
                    continue;

                float artificialGlow = map.glowGrid.GroundGlowAt(plant.Position, ignoreSky: true);
                if (CropGrowthForecast.ReachesMaturityWithinDay(plant.Growth, properties.growDays,
                        plant.GrowthRateFactor_Fertility,
                        plant.GrowthRateFactor_Temperature * plant.GrowthRateFactor_Drought * plant.GrowthRateFactor_NoxiousHaze,
                        map.roofGrid.Roofed(plant.Position), PlantUtility.GrowthRateFactorFor_Light(plant.def, artificialGlow),
                        PlantUtility.GrowthRateFactorFor_Light(plant.def, 1f)) && IsAccessible(plant))
                    crops += properties.harvestYield * harvest.GetStatValueAbstract(StatDefOf.Nutrition);
            }

            foreach (var table in map.listerThings.ThingsInGroup(ThingRequestGroup.PotentialBillGiver).OfType<Building_WorkTable>())
            {
                if (table.Faction != Faction.OfPlayer || table.IsForbidden(Faction.OfPlayer))
                    continue;

                bool hasPower = PowerGuard.IsPoweredForBills(map, table);
                bool operational = hasPower && table.CurrentlyUsableForBills();
                bool canRestoreByRefueling = hasPower && IsUnfueledStove(table);
                bool cooks = table.def.AllRecipes.Any(r => IsRecipe(r, FoodActionKind.CookMeal));
                bool tableCookBill = false;
                bool tableButcherBill = false;
                if (cooks)
                {
                    operationalStove |= operational;
                    if (!operational && canRestoreByRefueling)
                        AddTarget(table, FoodActionKind.RefuelStove);
                }

                foreach (var bill in table.BillStack.Bills)
                {
                    if (!FuelSupplyChainDispatcher.HasEligibleBill(bill))
                        continue;

                    if (IsRecipe(bill.recipe, FoodActionKind.CookMeal))
                    {
                        cookBill = true;
                        tableCookBill = true;
                        if (operational)
                            AddTarget(table, FoodActionKind.CookMeal);
                        else if (canRestoreByRefueling)
                            AddTarget(table, FoodActionKind.RefuelStove);
                    }
                    else if (IsRecipe(bill.recipe, FoodActionKind.ButcherCorpse))
                    {
                        butcherBill = true;
                        tableButcherBill = true;
                        if (operational)
                            AddTarget(table, FoodActionKind.ButcherCorpse);
                    }
                }

                if (hasPower && tableCookBill && raw > 0 && HasFeasibleBill(FoodActionKind.CookMeal, table, operational))
                {
                    feasibleCookBill = true;
                    operationalCookBill |= operational;
                    if (!operational && canRestoreByRefueling)
                        unfueledCookBills.Add(table.thingIDNumber);
                }
                if (hasPower && tableButcherBill && corpses > 0)
                    feasibleButcherBill |= HasFeasibleBill(FoodActionKind.ButcherCorpse, table, operational);
            }

            if (cookBill)
                operationalStove = operationalCookBill;

            if (!operationalStove)
            {
                var stoves = targets.Where(t => t.Kind == FoodActionKind.RefuelStove &&
                    (!cookBill || unfueledCookBills.Contains(t.ThingId)));
                unfueledStove = stoves.Where(t => workers.Any(w => w.CanRefuel && CanAssign(t.Kind, w.PawnId, t.ThingId)))
                    .Select(t => (int?)t.ThingId).Min() ?? stoves.Select(t => (int?)t.ThingId).Min();
            }

            if (meals + raw + corpses + crops < demand)
            {
                var activeHunts = colonists.Items.Select(p => p.CurJob)
                    .Where(job => job?.def == JobDefOf.Hunt).Select(job => job!.targetA.Thing).ToHashSet();
                foreach (var designation in map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.Hunt))
                    if (designation.target.Thing is Pawn prey && IsWildPrey(prey))
                        AddTarget(prey, FoodActionKind.HuntMarkedPrey, EstimateMeatNutrition(prey), marked: true,
                            huntInProgress: activeHunts.Contains(prey));

                if (allowDesignation)
                {
                    using var spawnedPawns = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.AllPawnsSpawned);
                    foreach (var prey in spawnedPawns)
                        if (CanAutoDesignate(prey, map) && IsAccessible(prey))
                            AddTarget(prey, FoodActionKind.AutoDesignateHunt, EstimateMeatNutrition(prey), safe: true);
                }
            }
        }

        var supply = new FoodSupplySnapshot(demand, meals, raw, corpses, crops, cookBill, operationalStove,
            unfueledStove.HasValue, unfueledStove, butcherBill, feasibleCookBill, feasibleButcherBill);
        var plan = FoodSupplyChainPlanner.Plan(supply, targets, workers, allowDesignation, optimalHunting,
            HorizonHours, CanAssign, WorkerPreference);
        component.ActiveFoodAlerts.Clear();
        component.ActiveFoodAlerts.AddRange(plan.Alerts);

        var orders = new List<DispatchOrder>();
        if (canQueue)
        {
            foreach (var action in plan.Actions)
            {
                if (action.ActionKind == FoodActionKind.AutoDesignateHunt)
                {
                    if (allowDesignation && things[action.TargetThingId] is Pawn prey && CanAutoDesignate(prey, map))
                        map.designationManager.AddDesignation(new Designation(prey, DesignationDefOf.Hunt));
                    continue;
                }

                var assignment = assignments[(action.ActionKind, action.WorkerPawnId, action.TargetThingId)];
                var target = new DispatchTargetKey(DispatchTargetKind.Thing, action.TargetThingId, action.CellX, action.CellZ);
                orders.Add(new DispatchOrder($"food:{action.TargetThingId}:{tick}", AutomationCategory.FoodAndRecovery,
                    action.Urgency, action.WorkerPawnId, action.WorkerName, assignment.Scanner.def.defName, target,
                    action.TargetLabel, action.Reason, AllowEmergencyPass: false, CreatedTick: tick,
                    ExpiresTick: tick + 2 * OptimalWorkMapComponent.ForecastIntervalTicks)
                {
                    FoodActionKind = action.ActionKind,
                    FoodBillLoadId = assignment.BillId
                });
            }
        }

        foreach (var previous in pendingFood.Values)
            if (!orders.Any(order => Matches(previous, order, mode)))
                claims.ReleaseClaim(previous.Order.OrderId, false, tick);

        foreach (var order in orders)
        {
            if (pendingFood.TryGetValue(order.PawnId, out var previous) && Matches(previous, order, mode))
                DispatchClaimCoordinator.RefreshPendingOrder(previous, order);
            else
                claims.TryCreateClaim(order, mode == AutomationMode.Auto, tick);
        }

        PendingWorkerPreference WorkerPreference(FoodActionKind kind, int pawnId, int thingId) =>
            pendingFood.TryGetValue(pawnId, out var claim) && claim.AutoAccepted == (mode == AutomationMode.Auto) &&
            claim.Order.Target.ThingId == thingId && claim.Order.FoodActionKind == kind &&
            assignments.TryGetValue((kind, pawnId, thingId), out var assignment) &&
            claim.Order.FoodBillLoadId == assignment.BillId &&
            claim.Order.WorkGiverDefName == assignment.Scanner.def.defName
                ? claim.WorkerPreference : PendingWorkerPreference.None;

        bool IsAccessible(Thing thing)
        {
            if (!thing.Spawned || thing.IsForbidden(Faction.OfPlayer))
                return false;

            foreach (var pawn in colonists)
                if (!pawn.Downed && CanAccess(pawn, thing))
                    return true;

            return false;
        }

        void AddTarget(Thing thing, FoodActionKind kind, double nutrition = 0, bool marked = false, bool safe = false,
            bool huntInProgress = false)
        {
            int id = thing.thingIDNumber;
            if (!targetKeys.Add((id, kind)))
                return;
            things[id] = thing;
            targets.Add(new(id, thing.LabelShort, thing.Position.x, thing.Position.z, kind, nutrition, marked, safe, huntInProgress,
                WorkerGuardrailSampler.SampleEnvironmentStress(map, thing.Position,
                    kind is FoodActionKind.ButcherCorpse or FoodActionKind.HuntMarkedPrey)));
        }

        bool CanAssign(FoodActionKind kind, int pawnId, int thingId)
        {
            var thing = things[thingId];
            var target = new DispatchTargetKey(DispatchTargetKind.Thing, thingId, thing.Position.x, thing.Position.z);
            return !occupiedTargets.Contains(thingId) && !claims.IsTargetSnoozed(target, tick) &&
                TryRememberAssignment(kind, pawnId, thing);
        }

        bool TryRememberAssignment(FoodActionKind kind, int pawnId, Thing thing)
        {
            var key = (kind, pawnId, thing.thingIDNumber);
            if (assignments.ContainsKey(key))
                return true;
            if (unavailableAssignments.Contains(key))
                return false;

            var (pawn, scanners) = workerScanners[pawnId];
            foreach (var scanner in scanners)
            {
                if (TryGetAssignment(kind, pawn, thing, scanner, out var billId))
                {
                    if (kind == FoodActionKind.RefuelStove &&
                        !FuelSupplyChainDispatcher.PreservesFuelCommitments(pawn, thing, component))
                        break;
                    assignments[key] = (scanner, billId);
                    return true;
                }
            }

            unavailableAssignments.Add(key);
            return false;
        }

        bool HasFeasibleBill(FoodActionKind kind, Building_WorkTable table, bool operational)
        {
            foreach (var pawn in colonists)
                if (pawn.CurJob is { bill: { } bill } job && job.targetA.Thing == table && IsRecipe(bill.recipe, kind))
                    return true;

            foreach (var claim in active)
            {
                var order = claim.Order;
                if (claim.Dispatched && order.Category == AutomationCategory.FoodAndRecovery &&
                    order.FoodActionKind == kind && order.Target.ThingId == table.thingIDNumber &&
                    component.FindDispatchPawn(order.PawnId) is { } pawn &&
                    WorkDispatchHook.GetTrackedDispatchedJob(pawn, claim) is { bill: { } bill } job &&
                    job.def == JobDefOf.DoBill && job.targetA.Thing == table &&
                    bill.GetUniqueLoadID() == order.FoodBillLoadId && IsRecipe(bill.recipe, kind))
                    return true;
            }

            return operational
                ? workers.Any(w => TryRememberAssignment(kind, w.PawnId, table))
                : workerScanners.Values.Any(entry => entry.Scanners.OfType<WorkGiver_DoBill>()
                    .Any(scanner => TryGetBillAssignment(kind, entry.Pawn, table, scanner, out _)));
        }
    }

    internal static Job? TryGetJob(Pawn pawn, Thing thing, DispatchOrder order, WorkGiver_Scanner scanner,
        OptimalWorkMapComponent component)
    {
        if (order.FoodActionKind is not FoodActionKind kind ||
            !TryGetAssignment(kind, pawn, thing, scanner, out var billId) ||
            billId != order.FoodBillLoadId)
            return null;

        var job = scanner.JobOnThing(pawn, thing, forced: false);
        if (job is not null &&
            ((billId is not null && job.bill?.GetUniqueLoadID() != billId) ||
             (kind == FoodActionKind.RefuelStove &&
              !FuelSupplyChainDispatcher.PreservesFuelCommitments(pawn, thing, component, job))))
        {
            JobMaker.ReturnToPool(job);
            return null;
        }
        return job;
    }

    private static bool TryGetAssignment(FoodActionKind kind, Pawn pawn, Thing thing, WorkGiver_Scanner scanner,
        out string? billId)
    {
        billId = null;
        switch (kind)
        {
            case FoodActionKind.HuntMarkedPrey when scanner is WorkGiver_HunterHunt && thing is Pawn prey:
                return !ModsConfig.IsActive(OptimalHuntingPackageId) && IsWildPrey(prey) && CanHunt(pawn) &&
                    pawn.Map.designationManager.DesignationOn(prey, DesignationDefOf.Hunt) is not null &&
                    WorkDispatchHook.IsEligibleTarget(pawn, prey, scanner, checkCandidateList: false, checkShouldSkip: false) &&
                    scanner.HasJobOnThing(pawn, prey, forced: false);
            case FoodActionKind.RefuelStove when scanner is WorkGiver_Refuel && thing is Building_WorkTable stove:
                return stove.Faction == Faction.OfPlayer && IsUnfueledStove(stove) &&
                    PowerGuard.IsPoweredForBills(pawn.Map, stove) &&
                    WorkDispatchHook.IsEligibleTarget(pawn, stove, scanner) &&
                    FuelSupplyChainDispatcher.IsRefuelReady(pawn, stove, scanner);
            case FoodActionKind.CookMeal or FoodActionKind.ButcherCorpse when
                scanner is WorkGiver_DoBill bills && thing is Building_WorkTable table:
                return table.Faction == Faction.OfPlayer && table.CurrentlyUsableForBills() &&
                    PowerGuard.IsPoweredForBills(pawn.Map, table) &&
                    TryGetBillAssignment(kind, pawn, table, bills, out billId);
            default:
                return false;
        }
    }

    private static bool TryGetBillAssignment(FoodActionKind kind, Pawn pawn, Building_WorkTable table,
        WorkGiver_DoBill scanner, out string? billId)
    {
        billId = null;
        if (!scanner.ThingIsUsableBillGiver(table) ||
            !WorkDispatchHook.IsEligibleTarget(pawn, table, scanner, checkCandidateList: false, checkShouldSkip: false))
            return false;

        var ingredients = new List<ThingCount>();
        int tick = Find.TickManager.TicksGame;
        foreach (var bill in table.BillStack.Bills)
        {
            if (!FuelSupplyChainDispatcher.HasEligibleBill(bill) ||
                !FuelSupplyChainDispatcher.CanRunBill(pawn, bill, scanner, tick))
                continue;

            ingredients.Clear();
            if (!FuelSupplyChainDispatcher.TryFindBillIngredients(bill, pawn, table, ingredients))
                continue;

            // Vanilla chooses the first runnable bill, using its live filter and ingredient radius.
            if (!IsRecipe(bill.recipe, kind) ||
                !ingredients.Any(i => kind == FoodActionKind.CookMeal
                    ? IsCookable(i.Thing.def)
                    : i.Thing is Corpse corpse && IsFreshAnimalCorpse(corpse)))
                return false;

            billId = bill.GetUniqueLoadID();
            return true;
        }
        return false;
    }

    private static bool IsPendingFood(ActiveDispatchClaim claim) =>
        !claim.Dispatched && claim.Order.Category == AutomationCategory.FoodAndRecovery && !claim.Order.CrisisActionKind.HasValue;

    private static bool Matches(ActiveDispatchClaim claim, DispatchOrder order, AutomationMode mode) =>
        claim.AutoAccepted == (mode == AutomationMode.Auto) && claim.Order.PawnId == order.PawnId &&
        claim.Order.Target.ThingId == order.Target.ThingId && claim.Order.FoodActionKind == order.FoodActionKind &&
        claim.Order.WorkGiverDefName == order.WorkGiverDefName && claim.Order.FoodBillLoadId == order.FoodBillLoadId;

    private static bool IsCookable(ThingDef def)
    {
        if (!CookableDefs.TryGetValue(def, out bool cookable))
        {
            cookable = FoodUtility.IsRawHumanFood(def) &&
                CookingRecipes.Value.Any(r => r.fixedIngredientFilter.Allows(def) &&
                    r.ingredients.Any(i => i.filter.Allows(def)));
            CookableDefs.Add(def, cookable);
        }
        return cookable;
    }

    private static bool IsMeal(ThingDef def) => def.ingestible is { HumanEdible: true } food &&
        (food.foodType & FoodTypeFlags.Meal) != 0;

    private static bool IsRecipe(RecipeDef recipe, FoodActionKind kind) => kind switch
    {
        FoodActionKind.CookMeal => recipe.products?.Any(p => IsMeal(p.thingDef)) == true,
        FoodActionKind.ButcherCorpse => recipe.specialProducts?.Contains(SpecialProductType.Butchery) == true,
        _ => false
    };

    private static bool IsUnfueledStove(Building_WorkTable table) =>
        table.GetComp<CompRefuelable>() is { HasFuel: false } && table.UsableForBillsAfterFueling();

    private static bool CanHunt(Pawn pawn) =>
        WorkGiver_HunterHunt.HasHuntingWeapon(pawn) && !WorkGiver_HunterHunt.HasShieldAndRangedWeapon(pawn);

    private static bool IsWildPrey(Pawn prey) =>
        prey.Spawned && !prey.Dead && prey.RaceProps.Animal && prey.Faction?.def.humanlikeFaction != true &&
        !PawnUtility.IsPrisonerInPrisonCell(prey) && !prey.InMentalState;

    private static bool CanAutoDesignate(Pawn prey, Map map) => prey.Map == map && IsSafePrey(prey) &&
        map.designationManager.DesignationOn(prey) is null;

    private static bool IsSafePrey(Pawn prey) => IsWildPrey(prey) && prey.Faction is null &&
        prey.RaceProps.manhunterOnDamageChance <= 0.001f && prey.RaceProps.DeathActionWorker?.DangerousInMelee != true;

    private static bool CanAccess(Pawn pawn, Thing thing) => !thing.IsForbidden(pawn) &&
        !thing.Position.IsForbidden(pawn) && pawn.CanReach(thing, PathEndMode.ClosestTouch, Danger.Some);

    private static bool IsFreshAnimalCorpse(Corpse corpse) =>
        corpse.InnerPawn.RaceProps.Animal && corpse.GetRotStage() == RotStage.Fresh;

    private static double EstimateMeatNutrition(Pawn pawn) => pawn.RaceProps.meatDef is { } meat &&
        IsCookable(meat)
        ? Math.Max(0, pawn.GetStatValue(StatDefOf.MeatAmount)) * meat.GetStatValueAbstract(StatDefOf.Nutrition)
        : 0;
}
