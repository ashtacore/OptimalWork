using System.Collections.Generic;
using System.Linq;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class PrisonerMedicalTrainingDispatcher
{
    internal static void EvaluateAndApply(Map map, OptimalWorkMapComponent component, int tick)
    {
        var store = component.PrisonerTraining;
        var trackedPawns = store.GetTrackedPrisonerIds();
        if (trackedPawns.Count == 0)
            return;

        var mod = LoadedModManager.GetMod<OptimalWorkMod>();
        bool auto = mod?.AllowAutoPrisonerTrainingBills == true &&
            component.GetEffectiveMode(AutomationCategory.SkillAndTraining) == AutomationMode.Auto;
        bool emergency = auto && HasEmergency(map, component, tick);
        bool needsTraining = auto && !emergency && mod is not null && NeedsTraining(map, mod);
        int wood = needsTraining
            ? CountUsable(map.listerThings.ThingsOfDef(ThingDefOf.WoodLog)) : 0;
        var colony = new PrisonerPracticeColonySnapshot(auto, emergency, needsTraining, 0, wood);
        var medicineByCare = new Dictionary<MedicalCareCategory, int>();
        var install = DefDatabase<RecipeDef>.GetNamedSilentFail("InstallPegLeg");
        var remove = RecipeDefOf.RemoveBodyPart;
        var protectedBills = GetProtectedBills(map);

        void EvaluatePawn(Pawn pawn)
        {
            if (!trackedPawns.Remove(pawn.thingIDNumber))
                return;

            EvaluatePrisoner(pawn, map, store, colony, install, remove, medicineByCare,
                pawn.MapHeld == map ? protectedBills : GetProtectedBills(pawn.MapHeld));
        }

        foreach (var pawn in map.mapPawns.AllPawns)
            EvaluatePawn(pawn);

        if (trackedPawns.Count > 0)
        {
            foreach (var pawn in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead)
                EvaluatePawn(pawn);

            foreach (var thing in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
            {
                if (thing is Corpse corpse)
                    EvaluatePawn(corpse.InnerPawn);
            }
        }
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
        if (!store.IsOptedIn(prisoner.thingIDNumber) ||
            LoadedModManager.GetMod<OptimalWorkMod>()?.AllowAutoPrisonerTrainingBills != true ||
            component.GetEffectiveMode(AutomationCategory.SkillAndTraining) != AutomationMode.Auto ||
            prisoner.Map is not { } map || !IsEligible(prisoner, map, GetCare(prisoner)) ||
            prisoner.BillStack.Bills.Exists(other => !store.IsManagedBill(other.GetUniqueLoadID(), prisoner.thingIDNumber)))
        {
            return false;
        }

        var health = prisoner.health;
        var hediffs = health.hediffSet;
        return !IsRecovering(prisoner) && health.summaryHealth.SummaryHealthPercent >= 0.80 &&
            hediffs.BleedRateTotal <= MedicalTriagePlanner.MinBleedingRate &&
            !hediffs.hediffs.Any(IsComplication) && IsPracticeBillTargetValid(bill, prisoner);
    }

    private static void EvaluatePrisoner(Pawn prisoner, Map map, PrisonerTrainingStore store,
        PrisonerPracticeColonySnapshot colony, RecipeDef? install, RecipeDef? remove,
        Dictionary<MedicalCareCategory, int> medicineByCare, HashSet<Bill> protectedBills)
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
                !protectedBills.Any(bill => bill.GetUniqueLoadID() == id))
            {
                store.UntrackManagedBill(id);
            }
        }

        var unstarted = new List<string>();
        List<string>? invalidTargets = null;
        bool playerBill = false;
        bool inProgress = protectedBills.Any(bill => store.IsManagedBill(bill.GetUniqueLoadID(), pawnId));
        if (bills is not null)
        {
            foreach (var bill in bills)
            {
                string id = bill.GetUniqueLoadID();
                if (!store.IsManagedBill(id, pawnId))
                    playerBill = true;
                else if (!protectedBills.Contains(bill))
                {
                    unstarted.Add(id);
                    if (eligible && bill is Bill_Medical medical && !IsPracticeBillTargetValid(medical, prisoner))
                        (invalidTargets ??= new List<string>()).Add(id);
                }
            }
        }

        bool optedIn = store.IsOptedIn(pawnId);
        bool canConsiderOperation = eligible && optedIn && colony.HasApprenticeBelowTarget &&
            !playerBill && !inProgress && unstarted.Count == 0;
        var health = prisoner.health;
        var hediffs = health.hediffSet;
        var pegLeg = install?.addsHediff;
        bool hasPegLeg = false;
        BodyPartRecord? installPart = null;
        BodyPartRecord? removePart = null;
        int medicine = 0;
        if (canConsiderOperation && pegLeg is not null && install is not null)
        {
            hasPegLeg = hediffs.HasHediff(pegLeg);
            if (hasPegLeg && remove?.Worker is Recipe_RemoveBodyPart)
                removePart = FindPracticePart(prisoner, remove, pegLeg, removing: true);
            else if (!hasPegLeg && install.Worker is Recipe_InstallArtificialBodyPart)
                installPart = FindPracticePart(prisoner, install, pegLeg, removing: false);

            if ((installPart is not null || removePart is not null) && !medicineByCare.TryGetValue(care, out medicine))
            {
                medicine = CountUsable(map.listerThings.ThingsInGroup(ThingRequestGroup.Medicine), care);
                medicineByCare.Add(care, medicine);
            }
        }

        var candidate = new PrisonerPracticeCandidate(pawnId, prisoner.LabelShort, optedIn, eligible,
            unstarted.Count > 0, inProgress, playerBill, unstarted, hediffs.BleedRateTotal,
            hediffs.hediffs.Any(IsComplication), IsRecovering(prisoner),
            health.summaryHealth.SummaryHealthPercent, hasPegLeg, installPart is not null);

        foreach (var decision in PrisonerMedicalTrainingPlanner.Evaluate(colony with { AvailableMedicineCount = medicine }, [candidate]))
        {
            switch (decision.Action)
            {
                case PrisonerPracticeActionKind.CancelUnstartedManagedBills:
                    CancelUnstartedManagedBills(prisoner, store, decision.BillIdsToCancel, protectedBills);
                    break;
                case PrisonerPracticeActionKind.QueueInstallPegLeg when install is not null && installPart is not null:
                    QueueBill(prisoner, store, install, installPart);
                    break;
                case PrisonerPracticeActionKind.QueueRemovePegLeg when remove is not null && removePart is not null:
                    QueueBill(prisoner, store, remove, removePart);
                    break;
            }
        }

        if (invalidTargets is not null)
            CancelUnstartedManagedBills(prisoner, store, invalidTargets, protectedBills);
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
        map.mapPawns.FreeColonistsSpawned.Any(pawn =>
            pawn.health.hediffSet.BleedRateTotal > MedicalTriagePlanner.MinBleedingRate) ||
        component.LastFuelPowerForecast?.Consumers.Any(consumer => consumer.IsCriticalThreat) == true ||
        component.ActiveFuelAlerts.Any(alert => alert.IsCritical) ||
        component.ActiveFoodAlerts.Any(alert => alert.IsCritical) ||
        component.ActiveCrisisAlerts.Any(alert => alert.IsCritical) ||
        GenHostility.AnyHostileActiveThreatToPlayer(map, false, false);

    private static bool NeedsTraining(Map map, OptimalWorkMod mod)
    {
        var doctor = WorkTypeDefOf.Doctor;
        int target = mod.ResolveBackupSkillTarget(doctor.defName);
        int trained = 0;
        bool hasApprentice = false;
        foreach (var pawn in map.mapPawns.FreeColonistsSpawned)
        {
            if (pawn.workSettings?.WorkIsActive(doctor) != true || pawn.WorkTypeIsDisabled(doctor) ||
                pawn.skills?.GetSkill(SkillDefOf.Medicine) is not { TotallyDisabled: false } medicine)
            {
                continue;
            }

            if (medicine.Level < target)
                hasApprentice = true;
            else
                trained++;
        }
        return hasApprentice && trained < mod.DesiredBackupCount;
    }

    private static HashSet<Bill> GetProtectedBills(Map? map)
    {
        var bills = new HashSet<Bill>();
        if (map is null)
            return bills;

        foreach (var pawn in map.mapPawns.AllPawnsSpawned)
        {
            if (pawn.CurJob is { bill: { } active } job && job.def == JobDefOf.DoBill)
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
