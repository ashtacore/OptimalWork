using System;
using System.Collections.Generic;
using System.Linq;

namespace OptimalWork.Core;

public static class MedicalTriagePlanner
{
    public const float MinBleedingRate = 0.001f;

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
                    var urgency = GetUrgency(patient, slackTicks);
                    if ((doctor.HasPendingFuelClaim && urgency < DispatchUrgency.Critical) ||
                        (!WorkerGuardrailScorer.CanAssignNonMedicalWork(doctor.Needs) && urgency < DispatchUrgency.LifeOrDeath))
                        continue;

                    candidates.Add(new(doctor, slackTicks, edge.EstimatedTravelTicks,
                        !patient.NeedsRescueFirst && emergency));
                    bestSlack = Math.Max(bestSlack, slackTicks);
                }
            }

            if (candidates.Count > 0)
                candidatesByPatient.Add((patient, candidates, bestSlack));
        }

        var ordered = candidatesByPatient.OrderBy(entry => entry.BestSlack)
            .ThenBy(entry => entry.Patient.TicksUntilDeath).ThenBy(entry => entry.Patient.PatientId)
            .DistinctBy(entry => entry.Patient.PatientId).ToArray();
        var positiveEdges = ordered.ToDictionary(entry => entry.Patient.PatientId, entry => entry.Candidates
            .Where(option => option.Slack > 0)
            .OrderBy(option => !WorkerGuardrailScorer.CanAssignNonMedicalWork(option.Doctor.Needs))
            .ThenByDescending(option => option.Doctor.TendQualityScore)
            .ThenByDescending(option => option.Slack)
            .ThenBy(option => option.TravelTicks)
            .ThenBy(option => option.Doctor.PawnId).ToArray());
        int slots = maxMedicalWorkers > 0 ? maxMedicalWorkers - assignedDoctors.Count : int.MaxValue;
        var byPatient = new Dictionary<int, Candidate>();
        var byDoctor = new Dictionary<int, int>();
        var fixedPatients = new HashSet<int>();
        var visitedDoctors = new HashSet<int>();

        // Augment in urgency order to preserve the highest-priority feasible patients under the cap.
        foreach (var (patient, _, _) in ordered)
        {
            if (byPatient.Count >= slots)
                break;

            visitedDoctors.Clear();
            TryMatch(patient.PatientId);
        }

        var selected = ordered.Select(entry => entry.Patient.PatientId).Where(byPatient.ContainsKey).ToArray();
        byPatient.Clear();
        byDoctor.Clear();

        foreach (int patientId in selected)
        {
            visitedDoctors.Clear();
            TryMatch(patientId, restedOnly: true);
        }

        // Each augmentation adds one doctor while retaining every already assigned doctor.
        // Maximum rested coverage was exhausted above, so only uncovered patients can add sleepers.
        foreach (int patientId in selected)
        {
            if (byPatient.ContainsKey(patientId))
                continue;

            visitedDoctors.Clear();
            if (!TryMatch(patientId, preserveRestTier: true))
            {
                // Some patients can only use a rested doctor already matched to someone a sleeper can reach.
                visitedDoctors.Clear();
                TryMatch(patientId);
            }
        }

        // Improve quality in urgency order while keeping each patient's assigned rest tier.
        foreach (int patientId in selected)
        {
            byDoctor.Remove(byPatient[patientId].Doctor.PawnId);
            visitedDoctors.Clear();
            TryMatch(patientId, preserveRestTier: true); // The previous doctor is free.
            fixedPatients.Add(patientId);
        }

        assignedDoctors.UnionWith(byDoctor.Keys);
        foreach (var (patient, candidates, _) in ordered)
        {
            if (byPatient.Count >= slots)
                break;
            if (byPatient.ContainsKey(patient.PatientId))
                continue;

            var candidate = candidates.Where(option => option.Slack <= 0 &&
                    !assignedDoctors.Contains(option.Doctor.PawnId))
                .OrderByDescending(option => option.Slack)
                .ThenBy(option => option.TravelTicks)
                .ThenBy(option => option.Doctor.PawnId)
                .FirstOrDefault();
            if (candidate is null)
                continue;

            assignedDoctors.Add(candidate.Doctor.PawnId);
            byPatient.Add(patient.PatientId, candidate);
        }

        var assignments = new List<TriageAssignment>();
        foreach (var (patient, _, _) in ordered)
        {
            if (!byPatient.TryGetValue(patient.PatientId, out var candidate))
                continue;

            var action = patient.NeedsRescueFirst ? PatientActionKind.RescueFirst : PatientActionKind.DirectTend;
            var urgency = GetUrgency(patient, candidate.Slack);
            string task = patient.NeedsRescueFirst ? "Rescue to bed before tending" : "Tend bleeding";
            assignments.Add(new(patient.PatientId, patient.PatientName, candidate.Doctor.PawnId,
                candidate.Doctor.PawnName, action, candidate.Slack, patient.TicksUntilDeath, candidate.Emergency,
                urgency, $"{task} (estimated slack {candidate.Slack} ticks)"));
        }

        return assignments;

        bool TryMatch(int patientId, bool restedOnly = false, bool preserveRestTier = false)
        {
            bool wasRested = byPatient.TryGetValue(patientId, out var previous) &&
                WorkerGuardrailScorer.CanAssignNonMedicalWork(previous.Doctor.Needs);
            foreach (var candidate in positiveEdges[patientId])
            {
                bool rested = WorkerGuardrailScorer.CanAssignNonMedicalWork(candidate.Doctor.Needs);
                if ((restedOnly && !rested) || (preserveRestTier && rested != wasRested))
                    continue;

                int doctorId = candidate.Doctor.PawnId;
                if (!visitedDoctors.Add(doctorId) ||
                    (byDoctor.TryGetValue(doctorId, out int previousPatient) &&
                     (fixedPatients.Contains(previousPatient) || !TryMatch(previousPatient, restedOnly, preserveRestTier))))
                {
                    continue;
                }

                byDoctor[doctorId] = patientId;
                byPatient[patientId] = candidate;
                return true;
            }

            return false;
        }
    }

    private static DispatchUrgency GetUrgency(PatientTriageSnapshot patient, int slack) =>
        patient.TicksUntilDeath <= 15000 || slack <= 2500 ? DispatchUrgency.LifeOrDeath :
        patient.IsUrgentBleed ? DispatchUrgency.Critical : DispatchUrgency.High;

    private sealed record Candidate(DoctorCandidateSnapshot Doctor, int Slack, int TravelTicks, bool Emergency);
}
