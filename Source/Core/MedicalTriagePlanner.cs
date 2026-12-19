using System;
using System.Collections.Generic;
using System.Linq;

namespace OptimalWork.Core;

public static class MedicalTriagePlanner
{
    public static IReadOnlyList<TriageAssignment> Plan(
        IReadOnlyList<PatientTriageSnapshot> patients, IReadOnlyList<DoctorCandidateSnapshot> doctors,
        IReadOnlyList<DoctorPatientEdge> edges, int maxMedicalWorkers = 0)
    {
        var assignedDoctors = doctors.Where(doctor => doctor.AlreadyOnMedicalDuty)
            .Select(doctor => doctor.PawnId).ToHashSet();
        var availableDoctors = doctors.Where(doctor => !assignedDoctors.Contains(doctor.PawnId))
            .ToLookup(doctor => doctor.PawnId);
        var edgesByPatient = edges.ToLookup(edge => edge.PatientId);
        var candidatesByPatient = new List<(PatientTriageSnapshot Patient, List<Candidate> Candidates, int BestSlack)>();

        foreach (var patient in patients)
        {
            if (patient.AlreadyCovered || (patient.NeedsRescueFirst && !patient.HasAvailableBed))
                continue;

            var candidates = new List<Candidate>();
            int bestSlack = int.MinValue;
            foreach (var edge in edgesByPatient[patient.PatientId])
            {
                if (!edge.CanReach)
                    continue;

                foreach (var doctor in availableDoctors[edge.DoctorId])
                {
                    bool self = doctor.PawnId == patient.PatientId;
                    bool emergency = patient.IsUrgentBleed &&
                        (self ? doctor.CanSelfTendEmergency : doctor.CanEmergencyTend);
                    bool ordinary = self ? doctor.CanSelfTendOrdinary : doctor.CanOrdinaryTend;
                    bool feasible = patient.NeedsRescueFirst ? !self && doctor.CanRescue :
                        (!self || patient.AllowsSelfTend) && (emergency || ordinary);
                    if (!feasible)
                        continue;

                    long slack = (long)patient.TicksUntilDeath -
                        edge.EstimatedTravelTicks - edge.EstimatedMedicinePickupTicks - edge.EstimatedTendTicks;
                    int slackTicks = (int)Math.Clamp(slack, int.MinValue, int.MaxValue);
                    candidates.Add(new(doctor, slackTicks, edge.EstimatedTravelTicks,
                        !patient.NeedsRescueFirst && emergency));
                    bestSlack = Math.Max(bestSlack, slackTicks);
                }
            }

            if (candidates.Count > 0)
                candidatesByPatient.Add((patient, candidates, bestSlack));
        }

        var assignments = new List<TriageAssignment>();
        var assignedPatients = new HashSet<int>();
        foreach (var (patient, candidates, _) in candidatesByPatient.OrderBy(entry => entry.BestSlack)
            .ThenBy(entry => entry.Patient.TicksUntilDeath).ThenBy(entry => entry.Patient.PatientId))
        {
            if (maxMedicalWorkers > 0 && assignedDoctors.Count >= maxMedicalWorkers)
                break;

            if (assignedPatients.Contains(patient.PatientId))
                continue;

            var candidate = candidates.Where(option => !assignedDoctors.Contains(option.Doctor.PawnId))
                .OrderByDescending(option => option.Slack > 0)
                .ThenByDescending(option => option.Slack > 0 ? option.Doctor.TendQualityScore : 0d)
                .ThenByDescending(option => option.Slack)
                .ThenBy(option => option.TravelTicks)
                .ThenBy(option => option.Doctor.PawnId)
                .FirstOrDefault();
            if (candidate is null)
                continue;

            assignedDoctors.Add(candidate.Doctor.PawnId);
            assignedPatients.Add(patient.PatientId);
            var action = patient.NeedsRescueFirst ? PatientActionKind.RescueFirst : PatientActionKind.DirectTend;
            var urgency = patient.TicksUntilDeath <= 15000 || candidate.Slack <= 2500 ? DispatchUrgency.LifeOrDeath :
                patient.IsUrgentBleed ? DispatchUrgency.Critical : DispatchUrgency.High;
            string task = patient.NeedsRescueFirst ? "Rescue to bed before tending" : "Tend bleeding";
            assignments.Add(new(patient.PatientId, patient.PatientName, candidate.Doctor.PawnId,
                candidate.Doctor.PawnName, action, candidate.Slack, patient.TicksUntilDeath, candidate.Emergency,
                urgency, $"{task} (estimated slack {candidate.Slack} ticks)"));
        }

        return assignments;
    }

    private sealed record Candidate(DoctorCandidateSnapshot Doctor, int Slack, int TravelTicks, bool Emergency);
}
