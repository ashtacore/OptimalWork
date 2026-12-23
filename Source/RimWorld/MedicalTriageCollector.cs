using System;
using System.Collections.Generic;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class MedicalTriageCollector
{
    private const string UrgentTend = "DoctorTendEmergency";
    private const string UrgentSelfTend = "DoctorTendToSelfEmergency";
    private const int ClaimLifetime = 600;
    private const int BaseTendTicks = 600;

    internal static void EvaluateAndQueue(
        Map map, OptimalWorkMapComponent component, AutomationMode mode, int tick)
    {
        var claims = component.Claims;
        claims.PruneExpired(tick);
        int maxDoctors = MaxEmergencyDoctors;
        var occupiedDoctors = new HashSet<int>();
        var coveredPatients = new HashSet<int>();
        var pendingDoctors = new HashSet<int>();
        var doctorsWithFuelProposals = new HashSet<int>();
        var claimedPatients = new HashSet<int>();
        var bleedingPatients = new List<Pawn>();
        var patientsById = new Dictionary<int, Pawn>();

        using var spawnedPawns = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.AllPawnsSpawned);
        foreach (var pawn in spawnedPawns)
        {
            if (pawn.CurJob is Job job)
            {
                if (job.def == JobDefOf.Rescue && job.targetA.Thing is Pawn rescuePatient)
                    component.TrackRescuePatient(rescuePatient, pawn);

                if (IsActiveMedicalDuty(job))
                {
                    occupiedDoctors.Add(pawn.thingIDNumber);
                    if (job.targetA.Thing is Pawn patient)
                        coveredPatients.Add(patient.thingIDNumber);
                }
            }

            if (IsBleedingPatient(pawn))
            {
                bleedingPatients.Add(pawn);
                patientsById.Add(pawn.thingIDNumber, pawn);
                if (NeedsRescueFirst(pawn))
                    component.TrackRescuePatient(pawn);
            }
        }

        foreach (var claim in claims.GetActiveClaims())
        {
            var order = claim.Order;
            if (order.Category == AutomationCategory.MedicalTriage)
            {
                var pawn = component.FindDispatchPawn(order.PawnId);
                bool eligible = claim.Dispatched
                    ? pawn is not null && WorkDispatchHook.GetTrackedDispatchedJob(pawn, claim) is Job job &&
                      IsActiveMedicalDuty(job)
                    : pawn is not null && !occupiedDoctors.Contains(order.PawnId) &&
                      pawn.CurJob?.playerForced != true && WorkDispatchHook.CanSelectWork(pawn) &&
                      patientsById.TryGetValue(order.Target.ThingId, out var patient) &&
                      !coveredPatients.Contains(order.Target.ThingId) &&
                      WorkDispatchHook.FindScannerInPass(pawn, order.WorkGiverDefName, order.AllowEmergencyPass) is { } scanner &&
                      IsCurrentAction(patient, scanner) && WorkDispatchHook.IsMedicalWorkReady(pawn, patient, scanner, out _);
                if (!claims.ValidateClaimEligibility(claim, eligible, tick))
                    continue;

                occupiedDoctors.Add(order.PawnId);
            }

            if (DispatchClaimCoordinator.CanYieldToMedicalTriage(claim))
            {
                doctorsWithFuelProposals.Add(order.PawnId);
                continue;
            }

            pendingDoctors.Add(order.PawnId);
            if (order.Target.Kind == DispatchTargetKind.Thing)
                claimedPatients.Add(order.Target.ThingId);
        }

        if (bleedingPatients.Count == 0 || (maxDoctors > 0 && occupiedDoctors.Count >= maxDoctors))
            return;

        var doctors = new List<DoctorCandidateSnapshot>();
        foreach (int id in occupiedDoctors)
            doctors.Add(new(id, "", 0, false, false, false, false, false, true));

        var available = new List<DoctorWork>();
        using var colonists = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.FreeColonistsSpawned);
        foreach (var pawn in colonists)
        {
            if (occupiedDoctors.Contains(pawn.thingIDNumber) || pendingDoctors.Contains(pawn.thingIDNumber) ||
                pawn.CurJob?.playerForced == true ||
                !WorkDispatchHook.CanSelectWork(pawn))
            {
                continue;
            }

            var work = new DoctorWork(pawn);
            var doctor = work.Snapshot;
            if (doctor.CanEmergencyTend || doctor.CanOrdinaryTend || doctor.CanSelfTendEmergency ||
                doctor.CanSelfTendOrdinary || doctor.CanRescue)
            {
                doctors.Add(doctor with { HasPendingFuelClaim = doctorsWithFuelProposals.Contains(pawn.thingIDNumber) });
                available.Add(work);
            }
        }

        if (available.Count == 0)
            return;

        var patients = new List<PatientTriageSnapshot>();
        var edges = new List<DoctorPatientEdge>();
        var givers = new Dictionary<(int DoctorId, int PatientId), string>();
        foreach (var patient in bleedingPatients)
        {
            int id = patient.thingIDNumber;
            if (coveredPatients.Contains(id) || claimedPatients.Contains(id) ||
                claims.IsTargetSnoozed(Target(patient), tick) || !HealthAIUtility.ShouldBeTendedNowByPlayer(patient))
            {
                continue;
            }

            bool rescueFirst = NeedsRescueFirst(patient);
            bool urgent = HealthAIUtility.ShouldBeTendedNowByPlayerUrgent(patient);
            bool allowsSelfTend = patient.playerSettings?.selfTend == true;
            bool hasBed = false;
            foreach (var doctor in available)
            {
                var scanner = doctor.SelectReadyGiver(patient, rescueFirst, urgent, allowsSelfTend, out var bed);
                if (scanner is null)
                    continue;

                hasBed |= bed is not null;
                edges.Add(EstimateEdge(doctor, patient, bed, scanner is WorkGiver_TendSelfEmergency));
                givers.Add((doctor.Pawn.thingIDNumber, id), scanner.def.defName);
            }

            patients.Add(new(id, patient.LabelShort, patient.Position.x, patient.Position.z,
                HealthUtility.TicksUntilDeathDueToBloodLoss(patient), urgent, rescueFirst, hasBed, false,
                allowsSelfTend, patient.RaceProps.Humanlike));
        }

        foreach (var assignment in MedicalTriagePlanner.Plan(patients, doctors, edges, maxDoctors))
        {
            var target = Target(patientsById[assignment.PatientId]);
            var order = new DispatchOrder($"medical:{assignment.PatientId}:{tick}", AutomationCategory.MedicalTriage,
                assignment.Urgency, assignment.DoctorId, assignment.DoctorName,
                givers[(assignment.DoctorId, assignment.PatientId)], target, assignment.PatientName,
                assignment.Reason, assignment.UseEmergencyPass, tick, tick + ClaimLifetime);
            claims.TryCreateClaim(order, autoAccepted: mode == AutomationMode.Auto, tick);
        }
    }

    internal static bool IsCurrentAction(Pawn patient, WorkGiver_Scanner scanner) =>
        IsBleedingPatient(patient) && HealthAIUtility.ShouldBeTendedNowByPlayer(patient) &&
        NeedsRescueFirst(patient) == (scanner is WorkGiver_RescueDowned) &&
        (!(scanner is WorkGiver_TendSelfEmergency || scanner.def.defName == UrgentTend) ||
         HealthAIUtility.ShouldBeTendedNowByPlayerUrgent(patient));

    internal static bool IsBleedingPatient(Pawn pawn) =>
        pawn.Spawned && !pawn.Dead && (pawn.IsFreeColonist || pawn.IsPrisonerOfColony ||
            (pawn.RaceProps.Animal && pawn.Faction == Faction.OfPlayer)) &&
        pawn.health?.hediffSet?.BleedRateTotal > MedicalTriagePlanner.MinBleedingRate;

    private static bool NeedsRescueFirst(Pawn pawn) => pawn.IsFreeColonist && pawn.Downed && !pawn.InBed();

    private static int MaxEmergencyDoctors => LoadedModManager.GetMod<OptimalWorkMod>()?.MaxEmergencyDoctors ?? 0;

    internal static bool HasMedicalStaffingCapacity(Map map, int candidatePawnId)
    {
        int limit = MaxEmergencyDoctors;
        if (limit <= 0)
            return true;

        // AllPawnsSpawned contains each worker once, regardless of job or claim ownership.
        int workers = 0;
        using var spawnedPawns = SnapshotListPool<Pawn>.RentCopy(map.mapPawns.AllPawnsSpawned);
        foreach (var pawn in spawnedPawns)
            if (pawn.thingIDNumber != candidatePawnId && pawn.CurJob is Job job &&
                IsActiveMedicalDuty(job) && ++workers >= limit)
                return false;

        return true;
    }

    private static bool IsActiveMedicalDuty(Job job) =>
        (job.def == JobDefOf.Rescue && !(job.targetA.Thing is Pawn patient && patient.Spawned && patient.InBed())) ||
        job.def == JobDefOf.TendPatient || job.def == JobDefOf.TendEntity ||
        job.def == JobDefOf.TakeWoundedPrisonerToBed || job.def == JobDefOf.TakeToBedToOperate ||
        (job.def == JobDefOf.DoBill && (job.bill is Bill_Medical || job.bill?.recipe?.IsSurgery == true));

    private static DispatchTargetKey Target(Pawn patient) =>
        new(DispatchTargetKind.Thing, patient.thingIDNumber, patient.Position.x, patient.Position.z);

    private static DoctorPatientEdge EstimateEdge(
        DoctorWork doctor, Pawn patient, Building_Bed? bed, bool medicineFree)
    {
        var start = doctor.Pawn.Position;
        var destination = bed?.Position ?? patient.Position;
        double directDistance = (destination - start).LengthHorizontal;
        double travelDistance = directDistance;
        if (bed is not null)
        {
            travelDistance = (patient.Position - start).LengthHorizontal +
                (destination - patient.Position).LengthHorizontal;
        }

        double pickupDistance = 0;
        var medicine = medicineFree ? null : HealthAIUtility.FindBestMedicine(doctor.Pawn, patient, onlyUseInventory: false);
        if (medicine is not null && medicine.SpawnedParentOrMe != doctor.Pawn && medicine.PositionHeld.IsValid)
        {
            var medicineCell = medicine.PositionHeld;
            var pickupStart = bed is null ? start : destination;
            double distanceWithoutPickup = bed is null ? directDistance : 0;
            pickupDistance = Math.Max(0, (medicineCell - pickupStart).LengthHorizontal +
                (destination - medicineCell).LengthHorizontal - distanceWithoutPickup);
        }

        return new(doctor.Pawn.thingIDNumber, patient.thingIDNumber, true,
            (int)Math.Ceiling(travelDistance * doctor.TicksPerCell),
            (int)Math.Ceiling(pickupDistance * doctor.TicksPerCell), doctor.TendTicks);
    }

    private sealed class DoctorWork
    {
        private readonly List<WorkGiver_RescueDowned> rescueGivers = new();
        private readonly WorkGiver_Scanner? humanlike;
        private readonly WorkGiver_Scanner? animal;
        private readonly WorkGiver_Scanner? self;
        private readonly WorkGiver_Scanner? urgentEmergency;
        private readonly WorkGiver_Scanner? urgentNormal;
        private readonly WorkGiver_Scanner? urgentSelfEmergency;
        private readonly WorkGiver_Scanner? urgentSelfNormal;

        internal DoctorWork(Pawn pawn)
        {
            Pawn = pawn;
            if (pawn.workSettings is { EverWork: true, Initialized: true } settings)
                foreach (var worker in settings.WorkGiversInOrderNormal)
                    if (worker is WorkGiver_RescueDowned rescue)
                        rescueGivers.Add(rescue);
            humanlike = Find("DoctorTendToHumanlikes");
            animal = Find("DoctorTendToAnimals");
            self = Find("DoctorTendToSelf");
            urgentEmergency = Find(UrgentTend, true);
            urgentNormal = Find(UrgentTend);
            urgentSelfEmergency = Find(UrgentSelfTend, true);
            urgentSelfNormal = Find(UrgentSelfTend);
        }

        internal Pawn Pawn { get; }
        private double? ticksPerCell;
        private int? tendTicks;
        internal double TicksPerCell => ticksPerCell ??= 60d / Math.Max(0.1d, Pawn.GetStatValue(StatDefOf.MoveSpeed));
        internal int TendTicks => tendTicks ??= (int)Math.Ceiling(
            BaseTendTicks / Math.Max(0.01d, Pawn.GetStatValue(StatDefOf.MedicalTendSpeed)));

        internal DoctorCandidateSnapshot Snapshot => new(Pawn.thingIDNumber, Pawn.LabelShort,
            Pawn.GetStatValue(StatDefOf.MedicalTendQuality), urgentEmergency is not null,
            humanlike is not null || animal is not null || urgentNormal is not null,
            urgentSelfEmergency is not null, self is not null || urgentSelfNormal is not null,
            rescueGivers.Count > 0, false, Needs: WorkerGuardrailSampler.SampleWorkerNeeds(Pawn));

        internal WorkGiver_Scanner? SelectReadyGiver(
            Pawn patient, bool rescueFirst, bool urgent, bool allowsSelfTend, out Building_Bed? bed)
        {
            bed = null;
            if (rescueFirst)
            {
                if (patient != Pawn)
                    foreach (var rescue in rescueGivers)
                        if (WorkDispatchHook.IsMedicalWorkReady(Pawn, patient, rescue, out bed))
                            return rescue;

                return null;
            }

            WorkGiver_Scanner? giver;
            if (patient == Pawn)
                giver = allowsSelfTend ? (urgent ? urgentSelfEmergency ?? urgentSelfNormal ?? self : self) : null;
            else
            {
                var ordinary = patient.RaceProps.Humanlike ? humanlike : animal;
                giver = urgent ? urgentEmergency ?? urgentNormal ?? ordinary : ordinary;
            }

            return giver is not null && WorkDispatchHook.IsMedicalWorkReady(Pawn, patient, giver, out bed) ? giver : null;
        }

        private WorkGiver_Scanner? Find(string defName, bool emergency = false) =>
            WorkDispatchHook.FindScannerInPass(Pawn, defName, emergency);
    }
}
