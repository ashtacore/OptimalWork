using System.Linq;
using OptimalWork.Core;

namespace OptimalWork.Tests;

internal static class MedicalTriagePlannerTests
{
    internal static void NearbyBackupDoctorSelectedWhenDistantSpecialistCannotArriveInTime()
    {
        var assignment = MedicalTriagePlanner.Plan([Patient(1)], [Doctor(2, 30), Doctor(3, 10)],
            [Edge(2, 1, 9200), Edge(3, 1, 1000)]).Single();

        Program.Require(assignment.DoctorId == 3 && assignment.EstimatedSlackTicks == 8200 &&
            assignment.Urgency == DispatchUrgency.LifeOrDeath,
            "The nearby backup should finish in time when the specialist has exactly zero slack.");
    }

    internal static void TwoDoctorsAreNeverAssignedToSamePatient()
    {
        var assignments = MedicalTriagePlanner.Plan([Patient(1), Patient(4, 6000)], [Doctor(2, 30), Doctor(3, 10)],
            [Edge(2, 1, 500), Edge(3, 1, 500), Edge(2, 4, 500), Edge(3, 4, 500)]);

        Program.Require(assignments.Count == 2 && assignments[0].PatientId == 4 && assignments[0].DoctorId == 2 &&
            assignments[1].PatientId == 1 && assignments[1].DoctorId == 3,
            "The more critical patient should get the specialist and the second patient should get the backup.");
    }

    internal static void SpecialistPreferredWhenBothDoctorsCanArriveWithSafeSlack()
    {
        var assignment = MedicalTriagePlanner.Plan([Patient(1, 20000)], [Doctor(2, 30), Doctor(3, 10)],
            [Edge(2, 1, 5000), Edge(3, 1, 1000)]).Single();

        Program.Require(assignment.DoctorId == 2 && assignment.UseEmergencyPass &&
            assignment.Urgency == DispatchUrgency.Critical,
            "With time for either doctor, the higher-quality specialist should tend in the emergency pass.");
    }

    internal static void PositiveSlackCoverageTakesPrecedenceOverSpecialistQuality()
    {
        var assignments = MedicalTriagePlanner.Plan([Patient(1), Patient(4)], [Doctor(2, 30), Doctor(3, 10)],
            [Edge(2, 1, 8700), Edge(3, 1, 8800), Edge(2, 4, 8200), Edge(3, 4, 9400)]);

        Program.Require(assignments.Count == 2 &&
            assignments[0].PatientId == 1 && assignments[0].DoctorId == 3 && assignments[0].EstimatedSlackTicks == 400 &&
            assignments[1].PatientId == 4 && assignments[1].DoctorId == 2 && assignments[1].EstimatedSlackTicks == 1000,
            "Give A the backup and B the specialist when that is the only way both patients can receive timely care.");
    }

    internal static void TwoPatientsUseRestedMatchingBeforeWakingLowRestDoctor()
    {
        PatientTriageSnapshot[] patients = [Patient(1, 6000), Patient(4, 8000)];
        var a = Doctor(2, 30);
        var b = Doctor(3, 10);
        var s = Doctor(5, 25) with { Needs = new(RestLevel: 0.15, IsAsleep: true) };
        DoctorPatientEdge[] edges = [Edge(2, 1, 500), Edge(3, 1, 500), Edge(2, 4, 500), Edge(5, 4, 500)];

        var assignments = MedicalTriagePlanner.Plan(patients, [a, b, s], edges);
        Program.Require(assignments.Count == 2 &&
            assignments.Single(x => x.PatientId == 1).DoctorId == b.PawnId &&
            assignments.Single(x => x.PatientId == 4).DoctorId == a.PawnId,
            "Assign B to P and A to Q to cover both patients without waking S for a quality upgrade.");

        assignments = MedicalTriagePlanner.Plan(patients, [a, s], [..edges, Edge(5, 1, 500)]);
        Program.Require(assignments.Count == 2 &&
            assignments.Single(x => x.PatientId == 1).DoctorId == a.PawnId &&
            assignments.Single(x => x.PatientId == 4).DoctorId == s.PawnId,
            "Without B, wake S to save the patient that rested coverage leaves unassigned.");
    }

    internal static void SingleSlotGoesToPatientWithLessSlackDespiteLaterDeath()
    {
        var assignment = MedicalTriagePlanner.Plan([Patient(1, 5000), Patient(4, 6000)], [Doctor(2, 30)],
            [Edge(2, 1, 200), Edge(2, 4, 4700)], maxMedicalWorkers: 1).Single();

        Program.Require(assignment.PatientId == 4 && assignment.EstimatedSlackTicks == 500,
            "The single slot goes to the patient with 500 ticks of slack over the patient with 4000 ticks of slack.");
    }

    internal static void SingleSlotGoesToUrgentPatientWhoNeedsLowRestSleeper()
    {
        var sleeper = Doctor(2, 10) with { Needs = new(RestLevel: 0.15, IsAsleep: true) };
        var assignment = MedicalTriagePlanner.Plan([Patient(1), Patient(4)], [sleeper, Doctor(3, 30)],
            [Edge(2, 1, 8700), Edge(3, 4, 500)], maxMedicalWorkers: 1).Single();

        Program.Require(assignment.PatientId == 1 && assignment.DoctorId == sleeper.PawnId &&
            assignment.EstimatedSlackTicks == 500,
            "Spend the only slot on the patient with 500 ticks of slack, even when only the sleeper can help. The other patient has 8700 ticks of slack.");
    }

    internal static void DownedDoctorReleasesOnlySlotForBackupInSameCycle()
    {
        var claims = new DispatchClaimCoordinator();
        var patient = Patient(1);
        var target = new DispatchTargetKey(DispatchTargetKind.Thing, patient.PatientId, 0, 0);
        var primary = new DispatchOrder("primary", AutomationCategory.MedicalTriage, DispatchUrgency.Critical,
            2, "Primary", "DoctorTendEmergency", target, patient.PatientName, "Tend bleeding", true, 100, 700);
        Program.Require(claims.TryCreateClaim(primary, true, 100), "The primary doctor should hold the only slot.");
        var claim = claims.GetActiveClaims().Single();
        DoctorPatientEdge[] backupEdges = [Edge(3, 1, 1000)];

        var occupied = Doctor(2, 30) with { AlreadyOnMedicalDuty = true };
        Program.Require(MedicalTriagePlanner.Plan([patient], [occupied, Doctor(3, 10)], backupEdges,
            maxMedicalWorkers: 1).Count == 0, "A pending primary claim would fill the staffing cap.");

        // Live pawn validation supplies false when the primary doctor becomes downed.
        Program.Require(!claims.ValidateClaimEligibility(claim, isEligible: false, currentTick: 101),
            "The downed doctor's claim must be released.");
        var assignment = MedicalTriagePlanner.Plan([patient], [Doctor(3, 10)], backupEdges, maxMedicalWorkers: 1).Single();
        var backup = primary with { OrderId = "backup", PawnId = assignment.DoctorId, PawnName = assignment.DoctorName };
        Program.Require(backup.PawnId == 3 && claims.TryCreateClaim(backup, true, 101),
            "The backup can take the only slot and claim the same patient in the same cycle.");
    }

    internal static void DownedPatientOutsideBedGetsRescueFirstThenDirectTendAfterBedDelivery()
    {
        var outside = Patient(1) with { NeedsRescueFirst = true, HasAvailableBed = true };
        var rescuer = Doctor(2, 10) with { CanEmergencyTend = false };
        var specialist = Doctor(3, 30) with { CanRescue = false };
        DoctorCandidateSnapshot[] doctors = [rescuer, specialist];
        DoctorPatientEdge[] edges = [Edge(2, 1, 500), Edge(3, 1, 700)];

        var rescue = MedicalTriagePlanner.Plan([outside], doctors, edges).Single();
        Program.Require(rescue.DoctorId == 2 && rescue.ActionKind == PatientActionKind.RescueFirst &&
            !rescue.UseEmergencyPass, "The rescuer should take the patient to bed in the normal pass.");
        Program.Require(MedicalTriagePlanner.Plan([outside with { HasAvailableBed = false }], doctors, edges).Count == 0,
            "A patient awaiting rescue should receive no assignment without a destination bed.");

        var tend = MedicalTriagePlanner.Plan([outside with { NeedsRescueFirst = false }], doctors, edges).Single();
        Program.Require(tend.DoctorId == 3 && tend.ActionKind == PatientActionKind.DirectTend && tend.UseEmergencyPass,
            "Once the patient is in bed, the higher-quality specialist should take over.");
    }

    internal static void SelfTendBlockedWhenPatientDisallowsSelfTend()
    {
        var patient = Patient(1);
        DoctorCandidateSnapshot[] doctors = [Doctor(1, 30)];
        DoctorPatientEdge[] edges = [Edge(1, 1, 0)];
        Program.Require(MedicalTriagePlanner.Plan([patient], doctors, edges).Count == 0,
            "A doctor who disallows self-tend must never be assigned to themselves.");

        var assignment = MedicalTriagePlanner.Plan([patient with { AllowsSelfTend = true }], doctors, edges).Single();
        Program.Require(assignment.DoctorId == 1 && assignment.UseEmergencyPass,
            "An urgent patient who enables self-tend and has the emergency giver should be able to self-tend.");
    }

    internal static void EmergencyDoctorCapLimitsNewAssignmentsWithoutBlockingExistingCare()
    {
        var onDuty = Doctor(4, 40) with { AlreadyOnMedicalDuty = true };
        PatientTriageSnapshot[] patients = [Patient(1), Patient(5, 6000), Patient(6, 2000) with { AlreadyCovered = true }];
        DoctorCandidateSnapshot[] doctors = [Doctor(2, 30), Doctor(3, 10), onDuty, onDuty];
        DoctorPatientEdge[] edges =
            [Edge(2, 1, 500), Edge(3, 1, 500), Edge(2, 5, 500), Edge(3, 5, 500), Edge(4, 5, 500), Edge(2, 6, 500)];

        var assignment = MedicalTriagePlanner.Plan(patients, doctors, edges, maxMedicalWorkers: 2).Single();
        Program.Require(assignment.PatientId == 5 && assignment.DoctorId == 2,
            "One doctor already on duty should leave one slot for the most urgent uncovered patient.");
        Program.Require(MedicalTriagePlanner.Plan(patients, doctors, edges, maxMedicalWorkers: 1).Count == 0,
            "An occupied cap should prevent new assignments without reallocating the doctor on duty.");
        Program.Require(MedicalTriagePlanner.Plan(patients, doctors, edges).Count == 2,
            "With no cap, both available doctors should be assigned to uncovered patients.");
    }

    private static PatientTriageSnapshot Patient(int id, int ticksUntilDeath = 10000) =>
        new(id, $"Patient {id}", 0, 0, ticksUntilDeath, true, false, false, false, false, true);

    private static DoctorCandidateSnapshot Doctor(int id, double quality) =>
        new(id, $"Doctor {id}", quality, true, true, true, true, true, false);

    private static DoctorPatientEdge Edge(int doctorId, int patientId, int travelTicks) =>
        new(doctorId, patientId, true, travelTicks, 200, 600);
}
