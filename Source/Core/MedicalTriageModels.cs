namespace OptimalWork.Core;

public enum PatientActionKind { DirectTend = 0, RescueFirst = 1 }

public sealed record PatientTriageSnapshot(
    int PatientId, string PatientName, int CellX, int CellZ, int TicksUntilDeath, bool IsUrgentBleed,
    bool NeedsRescueFirst, bool HasAvailableBed, bool AlreadyCovered, bool AllowsSelfTend, bool IsHumanlike);

public sealed record DoctorCandidateSnapshot(
    int PawnId, string PawnName, double TendQualityScore, bool CanEmergencyTend, bool CanOrdinaryTend,
    bool CanSelfTendEmergency, bool CanSelfTendOrdinary, bool CanRescue, bool AlreadyOnMedicalDuty,
    bool HasPendingFuelClaim = false, WorkerNeedState Needs = default);

public sealed record DoctorPatientEdge(
    int DoctorId, int PatientId, bool CanReach, int EstimatedTravelTicks, int EstimatedMedicinePickupTicks,
    int EstimatedTendTicks);

public sealed record TriageAssignment(
    int PatientId, string PatientName, int DoctorId, string DoctorName, PatientActionKind ActionKind,
    int EstimatedSlackTicks, int TicksUntilDeath, bool UseEmergencyPass, DispatchUrgency Urgency, string Reason);
