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
        var colonists = map.mapPawns.FreeColonistsSpawned;
        double demand = map.mapPawns.FreeColonistsAndPrisonersSpawned.Sum(pawn => pawn.needs.food is { } need
            ? (double)need.FoodFallPerTickAssumingCategory(HungerCategory.Fed, ignoreMalnutrition: true) * GenDate.TicksPerDay
            : 0);
        bool canQueue = mode is AutomationMode.Recommend or AutomationMode.Auto;
        bool allowDesignation = mode == AutomationMode.Auto &&
            LoadedModManager.GetMod<OptimalWorkMod>()?.AllowAutoDesignateHunts == true;
        bool optimalHunting = ModsConfig.IsActive(OptimalHuntingPackageId);

        var claims = component.Claims;
        var active = claims.GetActiveClaims();
        var pendingFood = active.Where(c => IsPendingFood(c)).ToDictionary(c => c.Order.PawnId);
        var occupiedPawns = active.Where(c => !IsPendingFood(c)).Select(c => c.Order.PawnId).ToHashSet();
        var occupiedTargets = active.Where(c => !IsPendingFood(c) && c.Order.Target.Kind == DispatchTargetKind.Thing)
            .Select(c => c.Order.Target.ThingId).ToHashSet();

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
                bills, bills, hunt, scanners.Any(g => g is WorkGiver_Refuel)));
            workerScanners.Add(pawn.thingIDNumber, (pawn, scanners));
        }

        double meals = 0;
        double raw = 0;
        foreach (var thing in map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree))
        {
            if (thing is Corpse || thing.def.ingestible is not { HumanEdible: true } || !thing.IngestibleNow)
                continue;
            bool meal = IsMeal(thing.def);
            if ((!meal && !IsCookable(thing.def)) || !IsAccessible(thing))
                continue;

            // Budget raw ingredients by their recipe nutrition, before any cooking yield.
            double nutrition = FoodUtility.NutritionForEater(null, thing) * (double)thing.stackCount;
            if (meal)
                meals += nutrition;
            else
                raw += nutrition;
        }

        var targets = new List<FoodTargetSnapshot>();
        var things = new Dictionary<int, Thing>();
        var targetKeys = new HashSet<(int ThingId, FoodActionKind Kind)>();
        var assignments = new Dictionary<(FoodActionKind Kind, int Pawn, int Thing), (WorkGiver_Scanner Scanner, string? BillId)>();
        double corpses = 0;
        double crops = 0;
        bool cookBill = false;
        bool butcherBill = false;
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
                if (properties.harvestedThingDef is not { } harvest || !IsCookable(harvest) ||
                    (!plant.sown && map.designationManager.DesignationOn(plant, DesignationDefOf.HarvestPlant) is null))
                    continue;

                // Estimate full maturity from the current growth rate and vanilla's 55% growing time per day.
                double growthPerDay = properties.growDays > 0 ? plant.GrowthRate * 0.55 / properties.growDays : 0;
                if ((plant.Growth >= 0.9999f || 1 - plant.Growth <= growthPerDay) && IsAccessible(plant))
                    crops += properties.harvestYield * harvest.GetStatValueAbstract(StatDefOf.Nutrition);
            }

            foreach (var table in map.listerThings.ThingsInGroup(ThingRequestGroup.PotentialBillGiver).OfType<Building_WorkTable>())
            {
                if (table.Faction != Faction.OfPlayer || table.IsForbidden(Faction.OfPlayer))
                    continue;

                bool operational = table.CurrentlyUsableForBills();
                bool cooks = table.def.AllRecipes.Any(r => IsRecipe(r, FoodActionKind.CookMeal));
                if (cooks)
                {
                    operationalStove |= operational;
                    if (!operational && IsUnfueledStove(table))
                        AddTarget(table, FoodActionKind.RefuelStove);
                }

                foreach (var bill in table.BillStack.Bills)
                {
                    if (!FuelSupplyChainDispatcher.HasEligibleBill(bill))
                        continue;

                    if (IsRecipe(bill.recipe, FoodActionKind.CookMeal))
                    {
                        cookBill = true;
                        if (operational)
                        {
                            operationalCookBill = true;
                            AddTarget(table, FoodActionKind.CookMeal);
                        }
                        else if (IsUnfueledStove(table))
                        {
                            AddTarget(table, FoodActionKind.RefuelStove);
                            unfueledCookBills.Add(table.thingIDNumber);
                        }
                    }
                    else if (IsRecipe(bill.recipe, FoodActionKind.ButcherCorpse))
                    {
                        butcherBill = true;
                        if (operational)
                            AddTarget(table, FoodActionKind.ButcherCorpse);
                    }
                }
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
                foreach (var designation in map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.Hunt))
                    if (designation.target.Thing is Pawn prey && IsWildPrey(prey) && IsAccessible(prey))
                        AddTarget(prey, FoodActionKind.HuntMarkedPrey, EstimateMeatNutrition(prey), marked: true);

                if (allowDesignation)
                    foreach (var prey in map.mapPawns.AllPawnsSpawned)
                        if (IsSafePrey(prey) && IsAccessible(prey) &&
                            map.designationManager.DesignationOn(prey, DesignationDefOf.Hunt) is null)
                            AddTarget(prey, FoodActionKind.AutoDesignateHunt, EstimateMeatNutrition(prey), safe: true);
            }
        }

        var supply = new FoodSupplySnapshot(demand, meals, raw, corpses, crops, cookBill, operationalStove,
            unfueledStove.HasValue, unfueledStove, butcherBill);
        var plan = FoodSupplyChainPlanner.Plan(supply, targets, workers, allowDesignation, optimalHunting,
            HorizonHours, CanAssign);
        component.ActiveFoodAlerts.Clear();
        component.ActiveFoodAlerts.AddRange(plan.Alerts);

        var orders = new List<DispatchOrder>();
        if (canQueue)
        {
            foreach (var action in plan.Actions)
            {
                if (action.ActionKind == FoodActionKind.AutoDesignateHunt)
                {
                    if (allowDesignation && things[action.TargetThingId] is Pawn prey && IsSafePrey(prey) &&
                        map.designationManager.DesignationOn(prey, DesignationDefOf.Hunt) is null)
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
            if (!pendingFood.TryGetValue(order.PawnId, out var previous) || !Matches(previous, order, mode))
                claims.TryCreateClaim(order, mode == AutomationMode.Auto, tick);

        bool IsAccessible(Thing thing) => thing.Spawned && !thing.IsForbidden(Faction.OfPlayer) &&
            colonists.Any(p => !p.Downed && !thing.IsForbidden(p) && !thing.Position.IsForbidden(p) &&
                p.CanReach(thing, PathEndMode.ClosestTouch, Danger.Some));

        void AddTarget(Thing thing, FoodActionKind kind, double nutrition = 0, bool marked = false, bool safe = false)
        {
            int id = thing.thingIDNumber;
            if (!targetKeys.Add((id, kind)))
                return;
            things[id] = thing;
            targets.Add(new(id, thing.LabelShort, thing.Position.x, thing.Position.z, kind, nutrition, marked, safe));
        }

        bool CanAssign(FoodActionKind kind, int pawnId, int thingId)
        {
            var key = (kind, pawnId, thingId);
            if (assignments.ContainsKey(key))
                return true;

            var thing = things[thingId];
            var target = new DispatchTargetKey(DispatchTargetKind.Thing, thingId, thing.Position.x, thing.Position.z);
            if (occupiedTargets.Contains(thingId) || claims.IsTargetSnoozed(target, tick))
                return false;

            var (pawn, scanners) = workerScanners[pawnId];
            foreach (var scanner in scanners)
            {
                if (TryGetAssignment(kind, pawn, thing, scanner, checkHuntJob: false, out var billId))
                {
                    assignments[key] = (scanner, billId);
                    return true;
                }
            }

            return false;
        }
    }

    internal static Job? TryGetJob(Pawn pawn, Thing thing, DispatchOrder order, WorkGiver_Scanner scanner)
    {
        if (order.FoodActionKind is not FoodActionKind kind ||
            !TryGetAssignment(kind, pawn, thing, scanner, checkHuntJob: true, out var billId) ||
            billId != order.FoodBillLoadId)
            return null;

        var job = scanner.JobOnThing(pawn, thing, forced: false);
        if (job is not null && billId is not null && job.bill?.GetUniqueLoadID() != billId)
        {
            JobMaker.ReturnToPool(job);
            return null;
        }
        return job;
    }

    private static bool TryGetAssignment(FoodActionKind kind, Pawn pawn, Thing thing, WorkGiver_Scanner scanner,
        bool checkHuntJob, out string? billId)
    {
        billId = null;
        switch (kind)
        {
            case FoodActionKind.HuntMarkedPrey when scanner is WorkGiver_HunterHunt && thing is Pawn prey:
                return !ModsConfig.IsActive(OptimalHuntingPackageId) && IsWildPrey(prey) && CanHunt(pawn) &&
                    pawn.Map.designationManager.DesignationOn(prey, DesignationDefOf.Hunt) is not null &&
                    WorkDispatchHook.IsEligibleTarget(pawn, prey, scanner, checkCandidateList: false, checkShouldSkip: false) &&
                    (!checkHuntJob || scanner.HasJobOnThing(pawn, prey, forced: false));
            case FoodActionKind.RefuelStove when scanner is WorkGiver_Refuel && thing is Building_WorkTable stove:
                return stove.Faction == Faction.OfPlayer && IsUnfueledStove(stove) && WorkDispatchHook.IsEligibleTarget(pawn, stove, scanner) &&
                    FuelSupplyChainDispatcher.IsRefuelReady(pawn, stove, scanner);
            case FoodActionKind.CookMeal or FoodActionKind.ButcherCorpse when
                scanner is WorkGiver_DoBill bills && thing is Building_WorkTable table:
                if (table.Faction != Faction.OfPlayer || !table.CurrentlyUsableForBills() || !bills.ThingIsUsableBillGiver(table) ||
                    !WorkDispatchHook.IsEligibleTarget(pawn, table, bills, checkShouldSkip: false))
                    return false;

                var ingredients = new List<ThingCount>();
                int tick = Find.TickManager.TicksGame;
                foreach (var bill in table.BillStack.Bills)
                {
                    if (!FuelSupplyChainDispatcher.HasEligibleBill(bill) ||
                        !FuelSupplyChainDispatcher.CanRunBill(pawn, bill, bills, tick))
                        continue;

                    ingredients.Clear();
                    if (!FuelSupplyChainDispatcher.TryFindBillIngredients(bill, pawn, table, ingredients))
                        continue;

                    // Respect the first runnable bill and its ingredient filters on a shared table.
                    if (!IsRecipe(bill.recipe, kind) ||
                        (kind == FoodActionKind.ButcherCorpse &&
                         !ingredients.Any(i => i.Thing is Corpse corpse && IsFreshAnimalCorpse(corpse))))
                        return false;

                    billId = bill.GetUniqueLoadID();
                    return true;
                }
                return false;
            default:
                return false;
        }
    }

    private static bool IsPendingFood(ActiveDispatchClaim claim) =>
        !claim.Dispatched && claim.Order.Category == AutomationCategory.FoodAndRecovery;

    private static bool Matches(ActiveDispatchClaim claim, DispatchOrder order, AutomationMode mode) =>
        claim.AutoAccepted == (mode == AutomationMode.Auto) && claim.Order.Urgency == order.Urgency &&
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

    private static bool IsSafePrey(Pawn prey) => IsWildPrey(prey) && prey.Faction is null && prey.RaceProps.manhunterOnDamageChance <= 0.001f;

    private static bool IsFreshAnimalCorpse(Corpse corpse) =>
        corpse.InnerPawn.RaceProps.Animal && corpse.GetRotStage() == RotStage.Fresh;

    private static double EstimateMeatNutrition(Pawn pawn) => pawn.RaceProps.meatDef is { } meat &&
        IsCookable(meat)
        ? Math.Max(0, pawn.GetStatValue(StatDefOf.MeatAmount)) * meat.GetStatValueAbstract(StatDefOf.Nutrition)
        : 0;
}
