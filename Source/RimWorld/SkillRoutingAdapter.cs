using System;
using System.Collections.Generic;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class SkillRoutingAdapter
{
    private const int MaxStartProbesPerEvaluation = 3;

    [ThreadStatic]
    private static bool skillRoutingSuppressed;

    internal static SuppressionScope BeginSuppression()
    {
        var scope = new SuppressionScope(skillRoutingSuppressed);
        skillRoutingSuppressed = true;
        return scope;
    }

    internal readonly struct SuppressionScope(bool wasSuppressed) : IDisposable
    {
        public void Dispose() => skillRoutingSuppressed = wasSuppressed;
    }

    internal delegate bool FindBillIngredients(Bill bill, Pawn pawn, Thing giver,
        List<ThingCount> chosen, List<IngredientCount> missing);

    internal static FindBillIngredients? FindIngredients { private get; set; }
    internal static Func<Recipe_RemoveBodyPart, bool>? SpawnsRemovedParts { private get; set; }

    internal static TaskStakes ClassifyFrame(Frame frame)
    {
        bool quality = frame.def.entityDefToBuild is ThingDef thingDef && thingDef.HasComp(typeof(CompQuality));
        bool rareMaterial = false;
        if (!quality && frame.TotalMaterialCost() is { Count: > 0 } costs)
        {
            var resources = frame.Map?.resourceCounter;
            var materials = new MaterialCostSnapshot[costs.Count];
            for (int i = 0; i < costs.Count; i++)
            {
                var cost = costs[i];
                materials[i] = new(cost.count, cost.thingDef.BaseMarketValue, resources?.GetCount(cost.thingDef) ?? 0);
            }
            rareMaterial = SkillStakesClassifier.EvaluateRareMaterial(materials);
        }

        return SkillStakesClassifier.Classify(new(quality, false, false, rareMaterial, true, false));
    }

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
        string billLoadId = bill.GetUniqueLoadID();
        bool requireApprenticeOnly = false;
        if (bill is Bill_Medical { GiverPawn: { } patient } medicalBill &&
            giver.Map?.GetComponent<OptimalWorkMapComponent>() is { } mapComponent &&
            mapComponent.PrisonerTraining.IsManagedBill(billLoadId, patient.thingIDNumber))
        {
            if (!PrisonerMedicalTrainingDispatcher.CanStartManagedBill(medicalBill, patient, mapComponent))
                return true;

            requireApprenticeOnly = true;
        }

        if (GetAutoComponent(giver, pawn) is not { } component ||
            bill.recipe.workSkill is not { } skill || bill.PawnRestriction is not null ||
            bill is Bill_Autonomous || bill is Bill_ProductionWithUft { BoundUft: not null } ||
            bill.billStack?.billGiver is not { } billGiver || !billGiver.CurrentlyUsableForBills() ||
            FindIngredients is not { } findIngredients)
        {
            return requireApprenticeOnly;
        }

        if (!requireApprenticeOnly && component.Claims.HasAcceptedBillClaim(pawn.thingIDNumber,
            new(DispatchTargetKind.Thing, giver.thingIDNumber, 0, 0), billLoadId, Find.TickManager.TicksGame))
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

            if (bill is Bill_Medical medical)
            {
                if (BillUtility.IsSurgeryViolationOnExtraFactionMember(medical, candidate) ||
                    !candidate.CanReserve(medical.GiverPawn))
                {
                    return false;
                }

                if (medical.uniqueRequiredIngredients is { Count: > 0 } uniqueIngredients)
                {
                    foreach (var thing in uniqueIngredients)
                    {
                        if (thing is null || !thing.Spawned || thing.Destroyed || thing.Map != giver.Map ||
                            thing.IsForbidden(candidate) ||
                            !candidate.CanReserveAndReach(thing, PathEndMode.OnCell, Danger.Deadly))
                        {
                            return false;
                        }
                    }
                }
            }

            ingredients ??= new List<ThingCount>();
            missing ??= new List<IngredientCount>();
            ingredients.Clear();
            missing.Clear();
            return findIngredients(bill, candidate, giver, ingredients, missing);
        }

        int minSkill = requireApprenticeOnly
            ? Math.Max(skillRange.min, PrisonerMedicalTrainingDispatcher.GetRecipeMinimumSkill(recipe, skill))
            : skillRange.min;
        return ShouldDefer(pawn, giver, component, scanner, $"bill:{billLoadId}",
            skill, ClassifyBill(bill, component.map), recipe.workSkillLearnFactor > 0f, minSkill, skillRange.max,
            recipe.IsSurgery ? StatDefOf.MedicalSurgerySuccessChance : null, CanStartBill,
            allowLowStakesRouting: bill is not Bill_Medical { GiverPawn: { IsPrisoner: true } prisoner } ||
                component.PrisonerTraining.IsOptedIn(prisoner.thingIDNumber),
            requireApprenticeOnly: requireApprenticeOnly);
    }

    internal static bool ShouldDeferTend(Pawn pawn, Pawn patient, WorkGiver_Tend scanner, bool forced)
    {
        if (forced || GetAutoComponent(patient, pawn) is not { } component)
            return false;

        var hediffSet = patient.health.hediffSet;
        if (!SkillRoutingPlanner.CanRouteMinorTend(forced, pawn == patient, patient.RaceProps.Humanlike,
            scanner.def.emergency, hediffSet.BleedRateTotal,
            HealthAIUtility.ShouldBeTendedNowByPlayerUrgent(patient) || HasRiskyTendableCondition(patient),
            component.Claims.HasActiveClaim(new(DispatchTargetKind.Thing, patient.thingIDNumber, 0, 0),
                AutomationCategory.MedicalTriage, Find.TickManager.TicksGame)))
        {
            return false;
        }

        using var suppression = BeginSuppression();
        return ShouldDefer(pawn, patient, component, scanner, $"tend:{patient.thingIDNumber}", SkillDefOf.Medicine,
            TaskStakes.LowStakes, true, 0, 20, StatDefOf.MedicalTendQuality,
            candidate => candidate != patient && scanner.HasJobOnThing(candidate, patient, false));
    }

    private static bool HasRiskyTendableCondition(Pawn patient)
    {
        foreach (var hediff in patient.health.hediffSet.hediffs)
        {
            if (hediff.TendableNow() && (hediff.def.lethalSeverity > 0f ||
                hediff.TryGetComp<HediffComp_Immunizable>() is
                    { FullyImmune: false }))
            {
                return true;
            }
        }
        return false;
    }

    private static OptimalWorkMapComponent? GetAutoComponent(Thing target, Pawn pawn)
    {
        if (skillRoutingSuppressed)
            return null;

        var component = target.Map?.GetComponent<OptimalWorkMapComponent>();
        return component?.GetEffectiveMode(AutomationCategory.SkillAndTraining) == AutomationMode.Auto &&
            CanConsiderPawn(pawn) ? component : null;
    }

    private static bool ShouldDefer(Pawn pawn, Thing target, OptimalWorkMapComponent component,
        WorkGiver_Scanner scanner, string key, SkillDef skill, TaskStakes stakes, bool awardsXp,
        int minSkill, int maxSkill, StatDef? effectivenessStat, Func<Pawn, bool> canStart,
        bool allowLowStakesRouting = true, bool requireApprenticeOnly = false)
    {
        if (!SkillRoutingPlanner.CanRouteTask(stakes, allowLowStakesRouting))
            return requireApprenticeOnly;

        var guards = component.SkillGuards;
        var retryTicks = component.SkillRoutingRetryTicks;
        int tick = Find.TickManager.TicksGame;
        var workType = scanner.def.workType;
        bool IsAssigned(Pawn candidate) => WorkDispatchHook.IsAssignedToScanner(candidate, scanner, workType);

        bool CanTakeTask(Pawn candidate) =>
            candidate.Map == target.Map && CanConsiderPawn(candidate) &&
            (candidate == pawn || IsIdle(candidate)) && !scanner.ShouldSkip(candidate, false) &&
            !target.IsForbidden(candidate) &&
            candidate.CanReserveAndReach(target, scanner.PathEndMode, scanner.MaxPathDanger(candidate));

        if (!requireApprenticeOnly && guards.TryGetActiveGuard(key, tick) is { } active)
        {
            if (active.PreferredPawnId == pawn.thingIDNumber)
                return false;

            bool defer = guards.ShouldDeferPawn(key, pawn.thingIDNumber, tick, preferredId =>
                component.FindDispatchPawn(preferredId) is { } preferred && IsAssigned(preferred) &&
                preferred.skills?.GetSkill(skill) is { TotallyDisabled: false } record &&
                record.Level >= minSkill && record.Level <= maxSkill && CanTakeTask(preferred) && canStart(preferred));
            if (!defer)
                retryTicks[key] = tick + OptimalWorkMapComponent.UrgentIntervalTicks;
            return defer;
        }

        if (!requireApprenticeOnly && (guards.TryConsumePendingFallback(key, pawn.thingIDNumber, tick) ||
            (retryTicks.TryGetValue(key, out int retryTick) && tick < retryTick)))
            return false;

        var mod = LoadedModManager.GetMod<OptimalWorkMod>();
        var task = new ManagedSkillTask(key, skill.defName, stakes, awardsXp, minSkill, maxSkill,
            mod.ResolveBackupSkillTarget(workType.defName), mod.DesiredBackupCount, allowLowStakesRouting,
            requireApprenticeOnly,
            stakes == TaskStakes.LowStakes ? WorkerGuardrailSampler.SampleEnvironmentStress(target.Map, target.Position) : default);
        if (requireApprenticeOnly && (pawn.skills?.GetSkill(skill) is not { TotallyDisabled: false } pollingSkill ||
            pollingSkill.Level < minSkill || pollingSkill.Level > maxSkill || pollingSkill.Level >= task.BackupSkillTarget))
        {
            return true;
        }
        using var colonists = SnapshotListPool<Pawn>.RentCopy(target.Map.mapPawns.FreeColonistsSpawned);
        var workers = new List<SkillWorkerSnapshot>(colonists.Count);
        foreach (var candidate in colonists)
        {
            if (candidate.skills?.GetSkill(skill) is not { TotallyDisabled: false } record)
                continue;

            bool assigned = IsAssigned(candidate);
            bool meetsSkillRange = record.Level >= minSkill && record.Level <= maxSkill;
            bool available = assigned && meetsSkillRange &&
                (!requireApprenticeOnly || record.Level < task.BackupSkillTarget) && CanTakeTask(candidate);
            double effectiveness = available && effectivenessStat is not null
                ? candidate.GetStatValue(effectivenessStat) : record.Level;
            MoodRiskLevel moodRisk = available && task.EnvironmentStress.HasStress
                ? WorkerGuardrailSampler.SampleMoodRisk(candidate) : MoodRiskLevel.Stable;
            workers.Add(new(candidate.thingIDNumber, available ? candidate.LabelShort : string.Empty, record.Level,
                record.passion switch
                {
                    Passion.Major => PassionTier.Major,
                    Passion.Minor => PassionTier.Minor,
                    _ => PassionTier.None
                }, effectiveness, MeetsHardRequirement: meetsSkillRange, IsAvailableNow: available,
                DistanceToTarget: (candidate.Position - target.Position).LengthHorizontalSquared,
                IsAssignedToWorkType: assigned,
                LearningRateFactor: available && awardsXp && stakes == TaskStakes.LowStakes &&
                    record.Level < task.BackupSkillTarget ? record.LearnRateFactor(false) : 1.0,
                MoodRisk: moodRisk,
                Needs: available ? WorkerGuardrailSampler.SampleWorkerNeeds(candidate) : default));
        }

        var decision = SkillRoutingPlanner.SelectVerifiedWorker(task, workers, tick,
            id => component.FindDispatchPawn(id) is { } preferred && canStart(preferred),
            MaxStartProbesPerEvaluation, out _);
        if (!requireApprenticeOnly)
        {
            if (decision is null)
                retryTicks[key] = tick + OptimalWorkMapComponent.UrgentIntervalTicks;
            else
                guards.SetGuard(decision);
        }

        return SkillRoutingPlanner.ShouldDeferWorker(task, decision, pawn.thingIDNumber);
    }

    private static bool CanConsiderPawn(Pawn pawn) =>
        pawn.Spawned && !pawn.DeadOrDowned && !pawn.Drafted && !pawn.InMentalState && pawn.Awake() &&
        pawn.CurJob?.playerForced != true && pawn.jobs.jobQueue.Count == 0 &&
        !pawn.mindState.priorityWork.IsPrioritized;

    private static bool IsIdle(Pawn pawn) =>
        pawn.CurJob is not { } job || job.def == JobDefOf.Wait || job.def == JobDefOf.Wait_Wander ||
        job.def == JobDefOf.GotoWander;
}
