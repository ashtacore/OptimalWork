using System;
using System.Collections.Generic;

namespace OptimalWork.Core;

public static class PrisonerMedicalTrainingPlanner
{
    public static IReadOnlyList<PrisonerPracticeDecision> Evaluate(
        PrisonerPracticeColonySnapshot colony, IReadOnlyList<PrisonerPracticeCandidate> prisoners)
    {
        var decisions = new List<PrisonerPracticeDecision>();
        foreach (var prisoner in prisoners)
        {
            string? stopReason = GetStopReason(colony, prisoner);
            if (stopReason is not null)
            {
                if (prisoner.UnstartedManagedBillIds.Count > 0)
                {
                    decisions.Add(new(prisoner.PawnId, PrisonerPracticeActionKind.CancelUnstartedManagedBills,
                        prisoner.UnstartedManagedBillIds, stopReason));
                }
                continue;
            }

            if (prisoner.HasPlayerBill || prisoner.HasInProgressManagedBill ||
                prisoner.HasActiveUnstartedManagedBill || prisoner.UnstartedManagedBillIds.Count > 0 ||
                colony.AvailableMedicineCount < colony.MinMedicineReserve)
            {
                continue;
            }

            if (prisoner.HasInstalledPegLeg)
            {
                decisions.Add(new(prisoner.PawnId, PrisonerPracticeActionKind.QueueRemovePegLeg,
                    Array.Empty<string>(), "Remove the installed peg leg for medical practice."));
            }
            else if (prisoner.HasEligibleNaturalOrMissingLeg && colony.AvailableWoodCount >= colony.MinWoodReserve)
            {
                decisions.Add(new(prisoner.PawnId, PrisonerPracticeActionKind.QueueInstallPegLeg,
                    Array.Empty<string>(), "Install a peg leg for medical practice."));
            }
        }

        return decisions;
    }

    private static string? GetStopReason(PrisonerPracticeColonySnapshot colony, PrisonerPracticeCandidate prisoner)
    {
        if (!prisoner.IsOptedIn || !prisoner.IsEligibleColonyPrisoner)
            return "The prisoner is no longer opted in or eligible.";
        if (!colony.AutoPracticeEnabled)
            return "Automatic medical practice is disabled.";
        if (colony.HasActiveEmergency)
            return "The colony has an active emergency.";
        if (!colony.HasApprenticeBelowTarget)
            return "The colony does not need another trained doctor.";
        if (prisoner.BleedRate > MedicalTriagePlanner.MinBleedingRate || prisoner.HasInfectionOrComplication ||
            prisoner.IsAnesthetizedOrRecovering || prisoner.HealthPercent < 0.80)
        {
            return "The prisoner needs to recover before medical practice can continue.";
        }

        return null;
    }
}
