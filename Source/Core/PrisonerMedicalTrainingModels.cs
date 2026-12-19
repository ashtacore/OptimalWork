using System.Collections.Generic;

namespace OptimalWork.Core;

public sealed record PrisonerPracticeColonySnapshot(
    bool AutoPracticeEnabled,
    bool HasActiveEmergency,
    bool NeedsInstallTraining,
    bool NeedsRemovalTraining,
    int AvailableWoodCount,
    int MinMedicineReserve = 5,
    int MinWoodReserve = 20);

public sealed record PrisonerPracticeCandidate(
    int PawnId,
    string PawnName,
    bool IsOptedIn,
    bool IsEligibleColonyPrisoner,
    bool HasInProgressManagedBill,
    bool HasPlayerBill,
    IReadOnlyList<PrisonerPracticeBill> UnstartedManagedBills,
    int AvailableMedicineCount,
    double BleedRate,
    bool HasInfectionOrComplication,
    bool IsAnesthetizedOrRecovering,
    double HealthPercent,
    bool CanRemovePegLeg,
    bool CanInstallPegLeg);

public readonly record struct PrisonerPracticeBill(string Id, bool IsInstallOperation, bool HasValidTarget = true);

public readonly record struct PrisonerPracticeSurgeon(
    int SkillLevel, bool IsAssignedToSurgery, bool MeetsRecipeRequirements);

public enum PrisonerPracticeActionKind
{
    None,
    QueueInstallPegLeg,
    QueueRemovePegLeg,
    CancelUnstartedManagedBills
}

public sealed record PrisonerPracticeDecision(int PrisonerPawnId, PrisonerPracticeActionKind Action,
    IReadOnlyList<string> BillIdsToCancel, string Reason);
