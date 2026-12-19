using System.Collections.Generic;

namespace OptimalWork.Core;

public sealed record PrisonerPracticeColonySnapshot(
    bool AutoPracticeEnabled,
    bool HasActiveEmergency,
    bool HasApprenticeBelowTarget,
    int AvailableMedicineCount,
    int AvailableWoodCount,
    int MinMedicineReserve = 5,
    int MinWoodReserve = 20);

public sealed record PrisonerPracticeCandidate(
    int PawnId,
    string PawnName,
    bool IsOptedIn,
    bool IsEligibleColonyPrisoner,
    bool HasActiveUnstartedManagedBill,
    bool HasInProgressManagedBill,
    bool HasPlayerBill,
    IReadOnlyList<string> UnstartedManagedBillIds,
    double BleedRate,
    bool HasInfectionOrComplication,
    bool IsAnesthetizedOrRecovering,
    double HealthPercent,
    bool HasInstalledPegLeg,
    bool HasEligibleNaturalOrMissingLeg);

public enum PrisonerPracticeActionKind
{
    None,
    QueueInstallPegLeg,
    QueueRemovePegLeg,
    CancelUnstartedManagedBills
}

public sealed record PrisonerPracticeDecision(int PrisonerPawnId, PrisonerPracticeActionKind Action,
    IReadOnlyList<string> BillIdsToCancel, string Reason);
