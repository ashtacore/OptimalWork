using System;
using System.Collections.Generic;
using System.Linq;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class FuelSupplyChainDispatcher
{
    internal static void EvaluateAndQueue(
        Map map, OptimalWorkMapComponent component, FuelPowerForecast forecast, AutomationMode mode, int tick)
    {
        var alerts = component.ActiveBlockerAlerts;
        alerts.Clear();
        var consumers = forecast.Consumers.Where(static p => p.IsCriticalThreat || p.Urgency >= DispatchUrgency.High)
            .ToDictionary(static p => p.ThingId);
        if (consumers.Count == 0)
            return;

        bool allowDesignation = mode == AutomationMode.Auto &&
            LoadedModManager.GetMod<OptimalWorkMod>()?.AllowAutoDesignateTrees == true;
        var shortfallFuels = consumers.Values.Where(static p => p.UncoveredShortfall > 0 && !p.AutoRefuelBlocked)
            .Select(static p => p.FuelDefName).ToHashSet(StringComparer.Ordinal);
        var woodFuels = shortfallFuels.Count == 0 ? new HashSet<string>(StringComparer.Ordinal) :
            DefDatabase<ThingDef>.AllDefsListForReading
            .Where(static d => d.plant is { IsTree: true, harvestTag: "Wood", harvestedThingDef: not null })
            .Select(static d => d.plant.harvestedThingDef.defName).Where(shortfallFuels.Contains)
            .ToHashSet(StringComparer.Ordinal);
        var targets = new Dictionary<int, Thing>();
        var trees = CollectTrees(map, woodFuels, allowDesignation, targets);
        shortfallFuels.ExceptWith(woodFuels);
        var refineries = CollectRefineries(map, shortfallFuels, targets);
        var claims = component.Claims;
        var activeClaims = claims.GetActiveClaims().ToDictionary(static c => c.Order.PawnId);
        var workers = new List<FuelWorkerSnapshot>();
        var scanners = new Dictionary<int, WorkGiver_Scanner[]>();
        var pawns = new Dictionary<int, Pawn>();

        foreach (var pawn in map.mapPawns.FreeColonistsSpawned)
        {
            if (!WorkDispatchHook.CanSelectWork(pawn) || pawn.CurJob?.playerForced == true ||
                pawn.workSettings is not { EverWork: true, Initialized: true } work)
                continue;

            var givers = work.WorkGiversInOrderNormal.OfType<WorkGiver_Scanner>()
                .Where(static g => g is WorkGiver_Refuel or WorkGiver_PlantsCut or WorkGiver_DoBill).ToArray();
            int id = pawn.thingIDNumber;
            pawns.Add(id, pawn);
            scanners.Add(id, givers);
            workers.Add(new(id, pawn.LabelShort, pawn.Position.x, pawn.Position.z,
                givers.Any(static g => g is WorkGiver_Refuel), givers.Any(static g => g is WorkGiver_PlantsCut),
                givers.Any(static g => g is WorkGiver_DoBill)));
        }

        var assignments = new Dictionary<(FuelChainActionKind, int, int, string), WorkGiver_Scanner?>();
        var plan = FuelSupplyChainPlanner.Plan(forecast, trees, refineries, workers, allowDesignation,
            CanAssign, woodFuels);
        alerts.AddRange(plan.Alerts);

        if (mode is not (AutomationMode.Recommend or AutomationMode.Auto))
            return;

        foreach (var action in plan.Actions)
        {
            var scanner = assignments[(action.ActionKind, action.WorkerPawnId, action.TargetThingId, action.FuelDefName)];
            if (scanner is null)
                continue;

            var target = new DispatchTargetKey(DispatchTargetKind.Thing, action.TargetThingId, action.CellX, action.CellZ);
            var order = new DispatchOrder($"fuel:{action.TargetThingId}:{tick}", AutomationCategory.FuelAndPower,
                action.Urgency, action.WorkerPawnId, action.WorkerName, scanner.def.defName, target, action.TargetLabel,
                action.Reason, AllowEmergencyPass: false, CreatedTick: tick,
                ExpiresTick: tick + OptimalWorkMapComponent.ForecastIntervalTicks * 2)
            {
                FuelDefName = action.FuelDefName,
                FuelConsumerThingId = action.ConsumerThingId
            };
            if (action.ActionKind == FuelChainActionKind.AutoDesignateTree &&
                (!allowDesignation || targets[action.TargetThingId] is not Plant plant ||
                 !CanDesignateTree(plant, pawns[action.WorkerPawnId])))
            {
                continue;
            }

            if (!claims.TryCreateClaim(order, autoAccepted: mode == AutomationMode.Auto, tick))
                continue;

            if (action.ActionKind == FuelChainActionKind.AutoDesignateTree)
                map.designationManager.AddDesignation(new Designation(targets[action.TargetThingId], DesignationDefOf.CutPlant));
        }

        bool CanAssign(FuelChainActionKind kind, int pawnId, int thingId, string fuel)
        {
            var key = (kind, pawnId, thingId, fuel);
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
            if (thing is not null)
            {
                var target = new DispatchTargetKey(DispatchTargetKind.Thing, thingId, thing.Position.x, thing.Position.z);
                if ((!activeClaims.TryGetValue(pawnId, out var claim) ||
                     (claim.Order.Category == AutomationCategory.FuelAndPower && claim.Order.Target.ThingId == thingId)) &&
                    !claims.IsTargetClaimedByOther(target, pawnId, tick) && !claims.IsTargetSnoozed(target, tick))
                {
                    scanner = scanners[pawnId].FirstOrDefault(g => kind switch
                    {
                        FuelChainActionKind.RefuelDevice => g is WorkGiver_Refuel &&
                            WorkDispatchHook.IsEligibleTarget(pawn, thing, g) && IsRefuelReady(pawn, thing, g),
                        FuelChainActionKind.CutMarkedTree => g is WorkGiver_PlantsCut &&
                            CanCutTree(pawn, thing) && WorkDispatchHook.IsEligibleTarget(pawn, thing, g),
                        FuelChainActionKind.AutoDesignateTree => g is WorkGiver_PlantsCut &&
                            thing is Plant tree && CanDesignateTree(tree, pawn) &&
                            WorkDispatchHook.IsEligibleTarget(pawn, thing, g,
                                checkCandidateList: false, checkShouldSkip: false),
                        FuelChainActionKind.RefineChemfuel => g is WorkGiver_DoBill bills &&
                            WorkDispatchHook.IsEligibleTarget(pawn, thing, g, checkShouldSkip: false) &&
                            IsRefineryReady(pawn, thing, bills, fuel),
                        _ => false
                    });
                }
            }

            assignments.Add(key, scanner);
            return scanner is not null;
        }
    }

    internal static bool IsRefuelReady(Pawn pawn, Thing thing, WorkGiver_Scanner scanner) =>
        thing.TryGetComp<CompRefuelable>() is { allowAutoRefuel: true, ShouldAutoRefuelNow: true } &&
        scanner.HasJobOnThing(pawn, thing, forced: false);

    internal static bool IsCurrentFuelOrder(OptimalWorkMapComponent component, DispatchOrder order, bool isRefuel)
    {
        var consumer = component.LastFuelPowerForecast?.Consumers.FirstOrDefault(p => p.ThingId == order.FuelConsumerThingId);
        if (consumer is null || consumer.FuelDefName != order.FuelDefName || consumer.AutoRefuelBlocked ||
            (!consumer.IsCriticalThreat && consumer.Urgency < DispatchUrgency.High) ||
            (isRefuel ? !consumer.ReadyForRefuelNow || consumer.AllocatedStock <= 0 : consumer.UncoveredShortfall <= 0))
            return false;

        var target = new DispatchTargetKey(DispatchTargetKind.Thing, consumer.ThingId, consumer.CellX, consumer.CellZ);
        return component.ResolveDispatchTarget(target).Thing?.TryGetComp<CompRefuelable>() is { allowAutoRefuel: true };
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

            // Plant.YieldNow rounds randomly. Use the lower bound of its growth and health estimate.
            var props = tree.def.plant;
            double growth = props.harvestMinGrowth == 1 ? 0 :
                Math.Clamp((tree.Growth - props.harvestMinGrowth) / (1d - props.harvestMinGrowth), 0, 1);
            double health = 0.5 + 0.5 * tree.HitPoints / tree.MaxHitPoints;
            double difficulty = props.harvestYieldAffectedByDifficulty ? Find.Storyteller.difficulty.cropYieldFactor : 1;
            int estimatedYield = (int)Math.Floor(props.harvestYield * (0.5 + 0.5 * growth) * health * difficulty);
            if (estimatedYield <= 0)
                return;

            targets.Add(tree.thingIDNumber, tree);
            trees.Add(new(tree.thingIDNumber, tree.LabelCap.ToString(), tree.Position.x, tree.Position.z, estimatedYield, marked)
                { FuelDefName = output.defName });
        }
    }

    private static List<RefineryCandidateSnapshot> CollectRefineries(
        Map map, HashSet<string> fuels, Dictionary<int, Thing> targets)
    {
        var candidates = new List<RefineryCandidateSnapshot>();
        if (fuels.Count == 0)
            return candidates;

        var reserved = new HashSet<Thing>(map.reservationManager.AllReservedThings());
        foreach (var building in map.listerBuildings.allBuildingsColonist)
        {
            if (building is not Building_WorkTable { Spawned: true } table || table.IsForbidden(Faction.OfPlayer))
                continue;

            foreach (string fuel in fuels)
            {
                var recipe = table.def.AllRecipes.FirstOrDefault(r => Output(r, fuel) > 0);
                if (recipe is null)
                    continue;

                bool powered = HasPower(table);
                bool eligible = false;
                bool hasStock = false;
                foreach (var bill in table.BillStack.Bills)
                {
                    if (Output(bill.recipe, fuel) <= 0 || !HasEligibleBill(bill))
                        continue;

                    recipe = bill.recipe;
                    eligible = true;
                    if (HasStock(map, table, bill, reserved))
                    {
                        hasStock = true;
                        break;
                    }
                }

                targets.TryAdd(table.thingIDNumber, table);
                double requiredWood = recipe.ingredients.Where(i => i.IsFixedIngredient && i.FixedIngredient == ThingDefOf.WoodLog)
                    .Sum(i => (double)i.CountRequiredOfFor(ThingDefOf.WoodLog, recipe, null));
                candidates.Add(new(table.thingIDNumber, table.LabelCap.ToString(), table.Position.x, table.Position.z,
                    fuel, Output(recipe, fuel), requiredWood, powered, eligible, hasStock, null));
            }
        }

        return candidates;
    }

    internal static bool IsRefineryReady(Pawn pawn, Thing thing, WorkGiver_DoBill scanner, string fuel)
    {
        if (thing is not Building_WorkTable table || !HasPower(table) || !table.CurrentlyUsableForBills() ||
            table.GetComp<CompRefuelable>() is { HasFuel: false } ||
            !scanner.ThingIsUsableBillGiver(table))
            return false;

        // Vanilla selects a bill in stack order. Leave mixed-output tables to vanilla if a competing
        // bill could run first or if the selected fuel bill fails vanilla ingredient/path checks.
        bool found = false;
        foreach (var bill in table.BillStack.Bills)
        {
            if (bill.suspended || bill.deleted ||
                (bill.recipe.requiredGiverWorkType is { } workType && workType != scanner.def.workType))
                continue;

            if (Output(bill.recipe, fuel) <= 0)
                return false;

            if (HasEligibleBill(bill) && bill.nextTickToSearchForIngredients <= Find.TickManager.TicksGame &&
                CanStartProductionBill(pawn, bill))
                found = true;
        }

        return found;
    }

    private static bool HasPower(Building_WorkTable table) =>
        table.GetComp<CompPowerTrader>() is not { PowerOn: false };

    private static bool HasEligibleBill(Bill bill) =>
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

    private static bool HasStock(Map map, Building_WorkTable table, Bill bill, HashSet<Thing> reserved)
    {
        var recipe = bill.recipe;
        var allocated = new Dictionary<Thing, int>();
        foreach (var ingredient in recipe.ingredients)
        {
            double demand = recipe.Worker.GetIngredientCount(ingredient, bill);
            if (demand <= 0)
                continue;

            foreach (var def in ingredient.filter.AllowedThingDefs)
            {
                double value = recipe.IngredientValueGetter.ValuePerUnitOf(def);
                if (value <= 0)
                    continue;

                int needed = recipe.allowMixingIngredients ? 0 : ingredient.CountRequiredOfFor(def, recipe, bill);
                var selected = recipe.allowMixingIngredients ? null : new List<(Thing Stack, int Count)>();
                foreach (var stack in map.listerThings.ThingsOfDef(def))
                {
                    if (!stack.Spawned || reserved.Contains(stack) || stack.IsForbidden(Faction.OfPlayer) ||
                        !stack.Position.InHorDistOf(table.Position, bill.ingredientSearchRadius) ||
                        !ingredient.filter.Allows(stack) || !bill.IsFixedOrAllowedIngredient(stack))
                        continue;

                    int available = stack.stackCount - allocated.GetValueOrDefault(stack);
                    if (recipe.allowMixingIngredients)
                    {
                        int take = Math.Min(available, (int)Math.Ceiling(demand / value));
                        allocated[stack] = allocated.GetValueOrDefault(stack) + take;
                        demand -= take * value;
                        if (demand <= 0.0001)
                            break;
                    }
                    else
                    {
                        int take = Math.Min(available, needed);
                        selected!.Add((stack, take));
                        needed -= take;
                        if (needed == 0)
                        {
                            foreach (var (chosen, units) in selected)
                                allocated[chosen] = allocated.GetValueOrDefault(chosen) + units;
                            demand = 0;
                            break;
                        }
                    }
                }

                if (demand <= 0.0001)
                    break;
            }

            if (demand > 0.0001)
                return false;
        }

        return true;
    }
}
