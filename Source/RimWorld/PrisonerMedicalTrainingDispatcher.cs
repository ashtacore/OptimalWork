using System.Collections.Generic;
using System.Linq;
using OptimalWork.Core;
using RimWorld;
using Verse;

namespace OptimalWork.RimWorld;

internal static class PrisonerMedicalTrainingDispatcher
{
    private static bool HooksReady =>
        OptimalWorkBootstrap.SkillRoutingReady && OptimalWorkBootstrap.PrisonerTrainingGizmoReady;

    internal static void RetireUnstartedManagedBillsIfHooksUnavailable(Map map, OptimalWorkMapComponent component)
    {
        if (HooksReady)
            return;

        var store = component.PrisonerTraining;
        var trackedPawns = store.GetTrackedPrisonerIds();
        if (trackedPawns.Count == 0)
            return;

        using var pawns = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.AllPawns);
        var protectedBills = GetProtectedBills(pawns);
        foreach (var pawn in pawns)
        {
            if (trackedPawns.Contains(pawn.thingIDNumber))
            {
                CancelUnstartedManagedBills(pawn, store, store.GetManagedBillsForPrisoner(pawn.thingIDNumber),
                    protectedBills);
            }
        }
    }

    internal static void EvaluateAndApply(Map map, OptimalWorkMapComponent component, int tick)
    {
        var store = component.PrisonerTraining;
        var trackedPawns = store.GetTrackedPrisonerIds();
        if (trackedPawns.Count == 0)
            return;

        var install = DefDatabase<RecipeDef>.GetNamedSilentFail("InstallPegLeg");
        var remove = RecipeDefOf.RemoveBodyPart;
        var colony = ReadColony(map, component, tick, install, remove);
        var medicineByCare = new Dictionary<MedicalCareCategory, int>();
        using var pawns = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.AllPawns);
        var protectedBills = GetProtectedBills(pawns);
        var candidates = new List<PrisonerPracticeCandidate>(trackedPawns.Count);
        var targets = new Dictionary<int, (Pawn Pawn, BodyPartRecord? InstallPart, BodyPartRecord? RemovePart,
            HashSet<Bill> ProtectedBills)>();

        void CollectPawn(Pawn pawn)
        {
            if (!trackedPawns.Remove(pawn.thingIDNumber))
                return;

            var pawnProtectedBills = pawn.MapHeld is { } heldMap && heldMap != map
                ? GetProtectedBills(heldMap) : protectedBills;
            if (pawnProtectedBills != protectedBills)
                pawnProtectedBills.UnionWith(protectedBills);
            var candidate = ReadCandidate(pawn, map, store, colony, install, remove, medicineByCare,
                protectedBills, pawnProtectedBills, out var installPart, out var removePart);
            candidates.Add(candidate);
            targets.Add(candidate.PawnId, (pawn, installPart, removePart, pawnProtectedBills));
        }

        foreach (var pawn in pawns)
            CollectPawn(pawn);

        if (trackedPawns.Count > 0)
        {
            foreach (var pawn in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead)
                CollectPawn(pawn);

            foreach (var thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
            {
                if (thing is Corpse corpse)
                    CollectPawn(corpse.InnerPawn);
            }
        }

        foreach (var decision in PrisonerMedicalTrainingPlanner.Evaluate(colony, candidates))
        {
            var (pawn, installPart, removePart, pawnProtectedBills) = targets[decision.PrisonerPawnId];
            switch (decision.Action)
            {
                case PrisonerPracticeActionKind.CancelUnstartedManagedBills:
                    CancelUnstartedManagedBills(pawn, store, decision.BillIdsToCancel, pawnProtectedBills);
                    break;
                case PrisonerPracticeActionKind.QueueInstallPegLeg when install is not null && installPart is not null:
                    QueueBill(pawn, store, install, installPart);
                    break;
                case PrisonerPracticeActionKind.QueueRemovePegLeg when remove is not null && removePart is not null:
                    QueueBill(pawn, store, remove, removePart);
                    break;
            }
        }
    }

    private static PrisonerPracticeColonySnapshot ReadColony(Map map, OptimalWorkMapComponent component, int tick,
        RecipeDef? install, RecipeDef? remove)
    {
        var mod = LoadedModManager.GetMod<OptimalWorkMod>();
        bool auto = HooksReady &&
            mod?.AllowAutoPrisonerTrainingBills == true &&
            component.GetEffectiveMode(AutomationCategory.SkillAndTraining) == AutomationMode.Auto;
        bool emergency = auto && HasEmergency(map, component, tick);
        if (!auto || emergency || mod is null ||
            DefDatabase<WorkGiverDef>.GetNamedSilentFail("DoBillsMedicalHumanOperation")?.Worker is not WorkGiver_DoBill scanner ||
            scanner.def.workType is not { } workType)
        {
            return new(auto, emergency, false, false, 0);
        }

        int target = mod.ResolveBackupSkillTarget(workType.defName);
        bool needsInstall = NeedsTraining(map, scanner, workType, install, target, mod.DesiredBackupCount);
        bool needsRemoval = NeedsTraining(map, scanner, workType, remove, target, mod.DesiredBackupCount);
        int wood = needsInstall ? CountUsable(map.listerThings.ThingsOfDef(ThingDefOf.WoodLog)) : 0;
        return new(auto, emergency, needsInstall, needsRemoval, wood);
    }

    internal static void CancelUnstartedManagedBills(Pawn prisoner, OptimalWorkMapComponent component)
    {
        var store = component.PrisonerTraining;
        CancelUnstartedManagedBills(prisoner, store, store.GetManagedBillsForPrisoner(prisoner.thingIDNumber),
            GetProtectedBills(prisoner.MapHeld));
    }

    internal static bool CanStartManagedBill(Bill_Medical bill, Pawn prisoner, OptimalWorkMapComponent component)
    {
        var store = component.PrisonerTraining;
        int pawnId = prisoner.thingIDNumber;
        var care = GetCare(prisoner);
        if (prisoner.Map is not { } map || !store.IsOptedIn(pawnId) || !IsEligible(prisoner, map, care) ||
            !IsPracticeBillTargetValid(bill, prisoner))
        {
            return false;
        }

        bool playerBill = prisoner.BillStack.Bills.Exists(other => !store.IsManagedBill(other.GetUniqueLoadID(), pawnId));
        bool isInstall = bill.recipe != RecipeDefOf.RemoveBodyPart;
        var colony = ReadColony(map, component, Find.TickManager.TicksGame,
            isInstall ? bill.recipe : null, isInstall ? null : bill.recipe);
        int medicine = (isInstall ? colony.NeedsInstallTraining : colony.NeedsRemovalTraining)
            ? CountUsable(map.listerThings.ThingsInGroup(ThingRequestGroup.Medicine), care) : 0;
        var candidate = SnapshotPrisoner(prisoner, optedIn: true, eligible: true, inProgress: false,
            playerBill, [], medicine, canRemove: false, canInstall: false);
        return PrisonerMedicalTrainingPlanner.CanStartManagedOperation(colony, candidate, isInstall);
    }

    private static PrisonerPracticeCandidate ReadCandidate(Pawn prisoner, Map map, PrisonerTrainingStore store,
        PrisonerPracticeColonySnapshot colony, RecipeDef? install, RecipeDef? remove,
        Dictionary<MedicalCareCategory, int> medicineByCare, HashSet<Bill> mapProtectedBills,
        HashSet<Bill> pawnProtectedBills, out BodyPartRecord? installPart, out BodyPartRecord? removePart)
    {
        int pawnId = prisoner.thingIDNumber;
        if (prisoner.Dead || !prisoner.IsPrisonerOfColony)
            store.SetOptedIn(pawnId, false);

        var care = GetCare(prisoner);
        bool eligible = IsEligible(prisoner, map, care);
        var bills = prisoner.BillStack?.Bills;
        foreach (string id in store.GetManagedBillsForPrisoner(pawnId))
        {
            if (bills?.Exists(bill => bill.GetUniqueLoadID() == id) != true &&
                !pawnProtectedBills.Any(bill => bill.GetUniqueLoadID() == id))
            {
                store.UntrackManagedBill(id);
            }
        }

        var unstarted = new List<PrisonerPracticeBill>();
        bool playerBill = false;
        bool inProgress = mapProtectedBills.Any(bill => store.IsManagedBill(bill.GetUniqueLoadID(), pawnId));
        if (bills is not null)
        {
            foreach (var bill in bills)
            {
                string id = bill.GetUniqueLoadID();
                if (bill is not Bill_Medical medical || medical.GiverPawn != prisoner || !store.IsManagedBill(id, pawnId))
                    playerBill = true;
                else if (!pawnProtectedBills.Contains(bill))
                {
                    unstarted.Add(new(id, bill.recipe != remove, eligible && IsPracticeBillTargetValid(medical, prisoner)));
                }
            }
        }

        bool optedIn = store.IsOptedIn(pawnId);
        installPart = null;
        removePart = null;
        if (eligible && optedIn && !playerBill && !inProgress && unstarted.Count == 0 &&
            install?.addsHediff is { } pegLeg)
        {
            if (prisoner.health.hediffSet.HasHediff(pegLeg))
            {
                if (colony.NeedsRemovalTraining && remove is { Worker: Recipe_RemoveBodyPart })
                    removePart = FindPracticePart(prisoner, remove, pegLeg, removing: true);
            }
            else if (colony.NeedsInstallTraining && install is { Worker: Recipe_InstallArtificialBodyPart })
                installPart = FindPracticePart(prisoner, install, pegLeg, removing: false);
        }

        int medicine = 0;
        if (eligible && (unstarted.Count > 0 || installPart is not null || removePart is not null) &&
            !medicineByCare.TryGetValue(care, out medicine))
        {
            medicine = CountUsable(map.listerThings.ThingsInGroup(ThingRequestGroup.Medicine), care);
            medicineByCare.Add(care, medicine);
        }

        return SnapshotPrisoner(prisoner, optedIn, eligible, inProgress, playerBill, unstarted,
            medicine, removePart is not null, installPart is not null);
    }

    private static PrisonerPracticeCandidate SnapshotPrisoner(Pawn prisoner, bool optedIn, bool eligible,
        bool inProgress, bool playerBill, IReadOnlyList<PrisonerPracticeBill> unstarted, int medicine,
        bool canRemove, bool canInstall)
    {
        var health = prisoner.health;
        var hediffs = health.hediffSet;
        return new(prisoner.thingIDNumber, prisoner.LabelShort, optedIn, eligible, inProgress, playerBill,
            unstarted, medicine, hediffs.BleedRateTotal, hediffs.hediffs.Any(IsComplication), IsRecovering(prisoner),
            health.summaryHealth.SummaryHealthPercent, canRemove, canInstall);
    }

    private static MedicalCareCategory GetCare(Pawn prisoner) =>
        prisoner.playerSettings?.medCare ?? MedicalCareCategory.NoCare;

    private static bool IsEligible(Pawn prisoner, Map map, MedicalCareCategory care)
    {
        var mode = prisoner.guest?.ExclusiveInteractionMode;
        return prisoner.Spawned && prisoner.Map == map && !prisoner.Dead && prisoner.IsPrisonerOfColony &&
            mode != PrisonerInteractionModeDefOf.Release && mode != PrisonerInteractionModeDefOf.Execution &&
            care != MedicalCareCategory.NoCare &&
            (RestUtility.CurrentBed(prisoner) is { ForPrisoners: true } ||
                prisoner.ownership?.OwnedBed is { ForPrisoners: true, Spawned: true } ownedBed && ownedBed.Map == map);
    }

    private static bool IsRecovering(Pawn prisoner) =>
        prisoner.Downed || prisoner.health.hediffSet.HasHediff(HediffDefOf.Anesthetic);

    private static bool IsPracticeBillTargetValid(Bill_Medical bill, Pawn prisoner)
    {
        var install = DefDatabase<RecipeDef>.GetNamedSilentFail("InstallPegLeg");
        var pegLeg = install?.addsHediff;
        if (pegLeg is null || bill.Part is not { } part)
            return false;

        bool removing = bill.recipe == RecipeDefOf.RemoveBodyPart && bill.recipe.Worker is Recipe_RemoveBodyPart;
        return (removing || bill.recipe == install && bill.recipe.Worker is Recipe_InstallArtificialBodyPart) &&
            IsSafePart(prisoner, part, pegLeg, removing) &&
            (removing || !prisoner.health.hediffSet.HasHediff(pegLeg));
    }

    private static BodyPartRecord? FindPracticePart(Pawn prisoner, RecipeDef recipe, HediffDef pegLeg, bool removing)
    {
        if (!prisoner.def.AllRecipes.Contains(recipe))
            return null;

        var hediffs = prisoner.health.hediffSet;
        BodyPartRecord? naturalPart = null;
        foreach (var part in recipe.Worker.GetPartsToApplyOn(prisoner, recipe))
        {
            if (!recipe.AvailableOnNow(prisoner, part) || !IsSafePart(prisoner, part, pegLeg, removing))
                continue;

            if (removing || hediffs.PartIsMissing(part))
                return part;

            naturalPart ??= part;
        }

        return naturalPart;
    }

    private static bool IsSafePart(Pawn prisoner, BodyPartRecord part, HediffDef pegLeg, bool removing)
    {
        var hediffs = prisoner.health.hediffSet;
        return (!removing || hediffs.GetDirectlyAddedPartFor(part)?.def == pegLeg) &&
            !hediffs.AncestorHasDirectlyAddedParts(part) &&
            !hediffs.hediffs.Any(h => h.def.addedPartProps is not null && IsOnPartOrDescendant(h.Part, part) &&
                (!removing || h.def != pegLeg || h.Part != part));
    }

    private static bool IsOnPartOrDescendant(BodyPartRecord? part, BodyPartRecord target)
    {
        for (; part is not null; part = part.parent)
        {
            if (part == target)
                return true;
        }
        return false;
    }

    private static bool IsComplication(Hediff hediff) =>
        hediff.def == HediffDefOf.WoundInfection ||
        hediff.TryGetComp<HediffComp_Immunizable>() is { FullyImmune: false } ||
        hediff.def.lethalSeverity > 0f && hediff.TendableNow();

    private static int CountUsable(List<Thing> stacks, MedicalCareCategory? care = null)
    {
        int count = 0;
        foreach (var stack in stacks)
        {
            if (!stack.IsForbidden(Faction.OfPlayer) && (care is null || care.Value.AllowsMedicine(stack.def)))
                count += stack.stackCount;
        }
        return count;
    }

    private static bool HasEmergency(Map map, OptimalWorkMapComponent component, int tick) =>
        component.Claims.GetActiveClaims().Any(claim => claim.Order.ExpiresTick > tick &&
            (claim.Order.Category == AutomationCategory.MedicalTriage || claim.Order.Urgency >= DispatchUrgency.Critical)) ||
        HasBleedingColonist(map) ||
        component.LastFuelPowerForecast?.Consumers.Any(consumer => consumer.IsCriticalThreat) == true ||
        component.ActiveFuelAlerts.Any(alert => alert.IsCritical) ||
        component.ActiveFoodAlerts.Any(alert => alert.IsCritical) ||
        component.ActiveCrisisAlerts.Any(alert => alert.IsCritical) ||
        GenHostility.AnyHostileActiveThreatToPlayer(map, false, false);

    private static bool HasBleedingColonist(Map map)
    {
        using var colonists = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.FreeColonistsSpawned);
        foreach (var pawn in colonists)
            if (pawn.health.hediffSet.BleedRateTotal > MedicalTriagePlanner.MinBleedingRate)
                return true;

        return false;
    }

    private static bool NeedsTraining(Map map, WorkGiver_DoBill scanner, WorkTypeDef workType,
        RecipeDef? recipe, int target, int desiredBackupCount)
    {
        if (recipe is null || recipe.workSkill != SkillDefOf.Medicine || recipe.workSkillLearnFactor <= 0f)
            return false;

        IEnumerable<PrisonerPracticeSurgeon> GetSurgeons()
        {
            using var colonists = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.FreeColonistsSpawned);
            foreach (var pawn in colonists)
            {
                if (WorkDispatchHook.IsAssignedToScanner(pawn, scanner, workType) &&
                    pawn.skills?.GetSkill(SkillDefOf.Medicine) is { TotallyDisabled: false } medicine)
                {
                    yield return new(medicine.Level, true, medicine.Level >= target ||
                        recipe.FirstSkillRequirementPawnDoesntSatisfy(pawn) is null);
                }
            }
        }

        return PrisonerMedicalTrainingPlanner.NeedsPractice(GetSurgeons(), target, desiredBackupCount,
            GetRecipeMinimumSkill(recipe, SkillDefOf.Medicine));
    }

    internal static int GetRecipeMinimumSkill(RecipeDef recipe, SkillDef skill)
    {
        int minimum = 0;
        if (recipe.skillRequirements is { } requirements)
        {
            foreach (var requirement in requirements)
            {
                if (requirement.skill == skill && requirement.minLevel > minimum)
                    minimum = requirement.minLevel;
            }
        }

        return minimum;
    }

    private static HashSet<Bill> GetProtectedBills(Map? map)
    {
        using var pawns = SnapshotListPool<Pawn>.RentCopy(map?.mapPawns.AllPawns);
        return GetProtectedBills(pawns);
    }

    private static HashSet<Bill> GetProtectedBills(SnapshotListPool<Pawn>.Snapshot pawns)
    {
        var bills = new HashSet<Bill>();
        foreach (var pawn in pawns)
        {
            if (pawn.CurJob?.bill is { } active)
                bills.Add(active);

            // A suspended operation or a player order can still hold a reference to its bill.
            if (pawn.jobs?.jobQueue is { Count: > 0 } queue)
            {
                foreach (var queued in queue)
                {
                    if (queued.job?.bill is { } bill)
                        bills.Add(bill);
                }
            }
        }
        return bills;
    }

    private static void CancelUnstartedManagedBills(Pawn prisoner, PrisonerTrainingStore store,
        IReadOnlyList<string> ids, HashSet<Bill> protectedBills)
    {
        if (prisoner.BillStack is not { } stack)
            return;

        foreach (string id in ids)
        {
            if (!store.IsManagedBill(id, prisoner.thingIDNumber))
                continue;

            var bill = stack.Bills.Find(candidate => candidate.GetUniqueLoadID() == id);
            if (bill is not null && protectedBills.Contains(bill))
                continue;

            if (bill is Bill_Medical medical && medical.GiverPawn == prisoner)
                stack.Delete(bill);

            if (bill is null or Bill_Medical)
                store.UntrackManagedBill(id);
        }
    }

    private static void QueueBill(Pawn prisoner, PrisonerTrainingStore store, RecipeDef recipe, BodyPartRecord part)
    {
        var bill = new Bill_Medical(recipe, null) { Part = part };
        prisoner.BillStack.AddBill(bill);
        store.TrackManagedBill(bill.GetUniqueLoadID(), prisoner.thingIDNumber);
    }
}
