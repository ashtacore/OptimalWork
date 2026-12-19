using System;
using System.Collections.Generic;
using OptimalWork.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalWork.RimWorld;

internal static class MedicalTriageCollector
{
    private const string Rescue = "DoctorRescue";
    private const string UrgentTend = "DoctorTendEmergency";
    private const string UrgentSelfTend = "DoctorTendToSelfEmergency";
    private const int ClaimLifetime = 600;
    private const int BaseTendTicks = 600;

    internal static void EvaluateAndQueue(
        Map map, DispatchClaimCoordinator claims, AutomationMode mode, int maxDoctors, int tick)
    {
        var occupiedDoctors = new HashSet<int>();
        var coveredPatients = new HashSet<int>();
        var pendingDoctors = new HashSet<int>();
        var claimedPatients = new HashSet<int>();
        var bleedingPatients = new List<Pawn>();
        var patientsById = new Dictionary<int, Pawn>();

        foreach (var pawn in map.mapPawns.AllPawnsSpawned)
        {
            if (pawn.CurJob is Job job && IsMedicalDuty(job))
            {
                if (pawn.IsFreeColonist)
                    occupiedDoctors.Add(pawn.thingIDNumber);
                if (job.targetA.Thing is Pawn patient && (job.def != JobDefOf.Rescue || !patient.InBed()))
                    coveredPatients.Add(patient.thingIDNumber);
            }

            if (IsBleedingPatient(pawn))
            {
                bleedingPatients.Add(pawn);
                patientsById.Add(pawn.thingIDNumber, pawn);
            }
        }

        foreach (var claim in claims.GetActiveClaims())
        {
            var order = claim.Order;
            if (order.Category == AutomationCategory.MedicalTriage)
            {
                if (!claim.Dispatched &&
                    (!patientsById.TryGetValue(order.Target.ThingId, out var patient) ||
                     coveredPatients.Contains(order.Target.ThingId) || !IsCurrentAction(patient, order)))
                {
                    claims.ReleaseClaim(order.OrderId, false, tick);
                    continue;
                }

                if (order.WorkGiverDefName == Rescue &&
                    patientsById.TryGetValue(order.Target.ThingId, out var rescued) && rescued.InBed())
                {
                    claims.ReleaseClaim(order.OrderId, false, tick);
                    continue;
                }

                occupiedDoctors.Add(order.PawnId);
            }

            pendingDoctors.Add(order.PawnId);
            if (order.Target.Kind == DispatchTargetKind.Thing)
                claimedPatients.Add(order.Target.ThingId);
        }

        if (bleedingPatients.Count == 0 || (maxDoctors > 0 && occupiedDoctors.Count >= maxDoctors))
            return;

        var doctors = new List<DoctorCandidateSnapshot>();
        var available = new List<DoctorWork>();
        foreach (var pawn in map.mapPawns.FreeColonistsSpawned)
        {
            if (occupiedDoctors.Contains(pawn.thingIDNumber))
            {
                doctors.Add(new(pawn.thingIDNumber, pawn.LabelShort, 0, false, false, false, false, false, true));
                continue;
            }

            if (pendingDoctors.Contains(pawn.thingIDNumber) || pawn.CurJob?.playerForced == true ||
                !WorkDispatchHook.CanSelectWork(pawn))
            {
                continue;
            }

            var work = new DoctorWork(pawn);
            var doctor = work.Snapshot;
            if (doctor.CanEmergencyTend || doctor.CanOrdinaryTend || doctor.CanSelfTendEmergency ||
                doctor.CanSelfTendOrdinary || doctor.CanRescue)
            {
                doctors.Add(doctor);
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
                var scanner = doctor.SelectGiver(patient, rescueFirst, urgent, allowsSelfTend);
                if (scanner is null || !WorkDispatchHook.IsMedicalWorkReady(doctor.Pawn, patient, scanner, out var bed))
                    continue;

                hasBed |= bed is not null;
                edges.Add(EstimateEdge(doctor, patient, bed));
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

    internal static bool IsCurrentAction(Pawn patient, DispatchOrder order) =>
        IsBleedingPatient(patient) && HealthAIUtility.ShouldBeTendedNowByPlayer(patient) &&
        NeedsRescueFirst(patient) == (order.WorkGiverDefName == Rescue) &&
        (!(order.WorkGiverDefName is UrgentTend or UrgentSelfTend) ||
         HealthAIUtility.ShouldBeTendedNowByPlayerUrgent(patient));

    private static bool IsBleedingPatient(Pawn pawn) =>
        pawn.Spawned && !pawn.Dead && (pawn.IsFreeColonist || pawn.IsPrisonerOfColony ||
            (pawn.RaceProps.Animal && pawn.Faction == Faction.OfPlayer)) &&
        pawn.health?.hediffSet?.BleedRateTotal > 0.001f;

    private static bool NeedsRescueFirst(Pawn pawn) => pawn.IsFreeColonist && pawn.Downed && !pawn.InBed();

    private static bool IsMedicalDuty(Job job) =>
        job.def == JobDefOf.TendPatient || job.def == JobDefOf.TendEntity || job.def == JobDefOf.Rescue ||
        job.def == JobDefOf.TakeWoundedPrisonerToBed || job.def == JobDefOf.TakeToBedToOperate ||
        (job.def == JobDefOf.DoBill && (job.bill is Bill_Medical || job.bill?.recipe?.IsSurgery == true));

    private static DispatchTargetKey Target(Pawn patient) =>
        new(DispatchTargetKind.Thing, patient.thingIDNumber, patient.Position.x, patient.Position.z);

    private static DoctorPatientEdge EstimateEdge(DoctorWork doctor, Pawn patient, Building_Bed? bed)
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
        var medicine = HealthAIUtility.FindBestMedicine(doctor.Pawn, patient, onlyUseInventory: false);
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
        private readonly WorkGiver_Scanner? rescue;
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
            rescue = Find(Rescue);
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
            rescue is not null, false);

        internal WorkGiver_Scanner? SelectGiver(Pawn patient, bool rescueFirst, bool urgent, bool allowsSelfTend)
        {
            if (rescueFirst)
                return patient == Pawn ? null : rescue;
            if (patient == Pawn)
                return allowsSelfTend ? (urgent ? urgentSelfEmergency ?? urgentSelfNormal ?? self : self) : null;

            var ordinary = patient.RaceProps.Humanlike ? humanlike : animal;
            return urgent ? urgentEmergency ?? urgentNormal ?? ordinary : ordinary;
        }

        private WorkGiver_Scanner? Find(string defName, bool emergency = false) =>
            WorkDispatchHook.FindScannerInPass(Pawn, defName, emergency);
    }
}
