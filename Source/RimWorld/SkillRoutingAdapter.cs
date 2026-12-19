using System;
using System.Collections.Generic;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class SkillRoutingAdapter
{
    internal delegate bool FindBillIngredients(Bill bill, Pawn pawn, Thing giver,
        List<ThingCount> chosen, List<IngredientCount> missing);

    internal static FindBillIngredients? FindIngredients { private get; set; }
    internal static Func<Recipe_RemoveBodyPart, bool>? SpawnsRemovedParts { private get; set; }

    internal static TaskStakes ClassifyFrame(Frame frame) => SkillStakesClassifier.Classify(new(
        HasCompQuality: frame.def.entityDefToBuild is ThingDef thingDef && thingDef.HasComp(typeof(CompQuality)),
        IsColonistCriticalSurgery: false, IsScarceOrganHarvest: false,
        UsesRareMaterial: frame.Stuff?.BaseMarketValue >= 5f, AwardsSkillXp: true, IsDeconstruction: false));

    internal static TaskStakes ClassifyBill(Bill bill, Map map)
    {
        var recipe = bill.recipe;
        bool quality = recipe.products?.Exists(product => product.thingDef.HasComp(typeof(CompQuality))) == true;
        bool colonistSurgery = recipe.IsSurgery && bill is Bill_Medical medical &&
            medical.GiverPawn.IsColonist;
        // On 1.7 the operation worker and the selected body part identify the harvested organ.
        var harvested = bill is Bill_Medical operation && recipe.Worker is Recipe_RemoveBodyPart removal &&
            SpawnsRemovedParts?.Invoke(removal) == true && operation.Part is { } part &&
            MedicalRecipesUtility.IsCleanAndDroppable(operation.GiverPawn, part)
            ? part.def.spawnThingOnRemoved : null;
        bool scarce = harvested is not null && map.listerThings.ThingsOfDef(harvested).Count == 0;
        return SkillStakesClassifier.Classify(new(quality, colonistSurgery, scarce, false,
            recipe.workSkill is not null && recipe.workSkillLearnFactor > 0f, false));
    }

    internal static bool ShouldDeferFrame(Pawn pawn, Frame frame, WorkGiver_ConstructFinishFrames scanner)
    {
        if (GetAutoComponent(frame, pawn) is not { } component || !frame.IsCompleted() ||
            GenConstruct.FirstBlockingThing(frame, pawn) is not null)
        {
            return false;
        }

        return ShouldDefer(pawn, frame, component, scanner, $"frame:{frame.thingIDNumber}",
            SkillDefOf.Construction, ClassifyFrame(frame), true, 0, 20, null,
            candidate => candidate.Faction == frame.Faction && GenConstruct.CanTouchTargetFromValidCell(frame, candidate) &&
                GenConstruct.FirstBlockingThing(frame, candidate) is null &&
                GenConstruct.CanConstruct(frame, candidate, true, false, null));
    }

    internal static bool ShouldDeferBill(Pawn pawn, Bill bill, Thing giver, WorkGiver_DoBill scanner)
    {
        if (GetAutoComponent(giver, pawn) is not { } component ||
            bill.recipe.workSkill is not { } skill || bill.PawnRestriction is not null ||
            bill is Bill_Autonomous || bill is Bill_ProductionWithUft { BoundUft: not null } ||
            bill.billStack?.billGiver is not { } billGiver || !billGiver.CurrentlyUsableForBills() ||
            FindIngredients is not { } findIngredients)
        {
            return false;
        }

        var recipe = bill.recipe;
        var skillRange = bill.allowedSkillRange;
        List<ThingCount>? ingredients = null;
        List<IngredientCount>? missing = null;
        bool CanStartBill(Pawn candidate)
        {
            if (!bill.PawnAllowedToStartAnew(candidate) || recipe.FirstSkillRequirementPawnDoesntSatisfy(candidate) is not null ||
                (giver.def.hasInteractionCell && !candidate.CanReserveSittableOrSpot(giver.InteractionCell, giver, false)))
            {
                return false;
            }

            if (bill is Bill_Medical medical &&
                (BillUtility.IsSurgeryViolationOnExtraFactionMember(medical, candidate) ||
                 !candidate.CanReserve(medical.GiverPawn)))
            {
                return false;
            }

            ingredients ??= new List<ThingCount>();
            missing ??= new List<IngredientCount>();
            ingredients.Clear();
            missing.Clear();
            return findIngredients(bill, candidate, giver, ingredients, missing);
        }

        return ShouldDefer(pawn, giver, component, scanner, $"bill:{bill.GetUniqueLoadID()}",
            skill, ClassifyBill(bill, giver.Map), recipe.workSkillLearnFactor > 0f, skillRange.min, skillRange.max,
            recipe.IsSurgery ? StatDefOf.MedicalSurgerySuccessChance : null, CanStartBill);
    }

    private static OptimalWorkMapComponent? GetAutoComponent(Thing target, Pawn pawn)
    {
        var component = target.Map?.GetComponent<OptimalWorkMapComponent>();
        return component?.GetEffectiveMode(AutomationCategory.SkillAndTraining) == AutomationMode.Auto &&
            CanConsiderPawn(pawn) ? component : null;
    }

    private static bool ShouldDefer(Pawn pawn, Thing target, OptimalWorkMapComponent component,
        WorkGiver_Scanner scanner, string key, SkillDef skill, TaskStakes stakes, bool awardsXp,
        int minSkill, int maxSkill, StatDef? effectivenessStat, Func<Pawn, bool> canStart)
    {
        var guards = component.SkillGuards;
        var retryTicks = component.SkillRoutingRetryTicks;
        int tick = Find.TickManager.TicksGame;
        var colonists = target.Map.mapPawns.FreeColonistsSpawned;
        bool CanTakeTask(Pawn candidate) =>
            candidate.Map == target.Map && CanConsiderPawn(candidate) &&
            (candidate == pawn || IsIdle(candidate)) &&
            candidate.skills?.GetSkill(skill) is { TotallyDisabled: false } record &&
            record.Level >= minSkill && record.Level <= maxSkill &&
            candidate.workSettings?.WorkIsActive(scanner.def.workType) == true &&
            scanner.MissingRequiredCapacity(candidate) is null && !scanner.ShouldSkip(candidate, false) &&
            !target.IsForbidden(candidate) &&
            candidate.CanReserveAndReach(target, scanner.PathEndMode, scanner.MaxPathDanger(candidate));

        if (guards.TryGetActiveGuard(key, tick) is { } active)
        {
            if (active.PreferredPawnId == pawn.thingIDNumber)
                return false;

            bool defer = guards.ShouldDeferPawn(key, pawn.thingIDNumber, tick, preferredId =>
                component.FindDispatchPawn(preferredId) is { } preferred && CanTakeTask(preferred) && canStart(preferred));
            if (!defer)
                retryTicks[key] = tick + OptimalWorkMapComponent.UrgentIntervalTicks;
            return defer;
        }

        if (retryTicks.TryGetValue(key, out int retryTick) && tick < retryTick)
            return false;

        var mod = LoadedModManager.GetMod<OptimalWorkMod>();
        var task = new ManagedSkillTask(key, skill.defName, stakes, awardsXp, minSkill, maxSkill,
            mod.BackupSkillTarget, mod.DesiredBackupCount);
        var workers = new List<SkillWorkerSnapshot>(colonists.Count);
        foreach (var candidate in colonists)
        {
            if (candidate.skills?.GetSkill(skill) is not { TotallyDisabled: false } record)
                continue;

            bool available = CanTakeTask(candidate);
            double effectiveness = available && effectivenessStat is not null
                ? candidate.GetStatValue(effectivenessStat) : record.Level;
            workers.Add(new(candidate.thingIDNumber, available ? candidate.LabelShort : string.Empty, record.Level,
                record.passion switch
                {
                    Passion.Major => PassionTier.Major,
                    Passion.Minor => PassionTier.Minor,
                    _ => PassionTier.None
                }, effectiveness, MeetsHardRequirement: available, IsAvailableNow: available,
                DistanceToTarget: (candidate.Position - target.Position).LengthHorizontalSquared));
        }

        var decision = SkillRoutingPlanner.SelectWorker(task, workers, tick);
        while (decision is not null)
        {
            int preferredId = decision.PreferredPawnId;
            var preferred = component.FindDispatchPawn(preferredId);
            if (preferred is not null && canStart(preferred))
                break;

            // Check expensive bill or frame prerequisites only for workers the planner would select.
            int index = workers.FindIndex(worker => worker.PawnId == preferredId);
            workers[index] = workers[index] with { IsAvailableNow = false };
            decision = SkillRoutingPlanner.SelectWorker(task, workers, tick);
        }
        // Leave a vanilla polling window after expiry, even when the map pruned the guard first.
        retryTicks[key] = (decision?.GuardExpiresTick ?? tick) + OptimalWorkMapComponent.UrgentIntervalTicks;
        if (decision is null)
            return false;

        guards.SetGuard(decision);
        // The selected pawn just passed the live checks.
        return guards.ShouldDeferPawn(key, pawn.thingIDNumber, tick, _ => true);
    }

    private static bool CanConsiderPawn(Pawn pawn) =>
        pawn.Spawned && !pawn.DeadOrDowned && !pawn.Drafted && !pawn.InMentalState && pawn.Awake() &&
        pawn.CurJob?.playerForced != true && pawn.jobs.jobQueue.Count == 0 &&
        !pawn.mindState.priorityWork.IsPrioritized;

    private static bool IsIdle(Pawn pawn) =>
        pawn.CurJob is not { } job || job.def == JobDefOf.Wait || job.def == JobDefOf.Wait_Wander ||
        job.def == JobDefOf.GotoWander;
}
