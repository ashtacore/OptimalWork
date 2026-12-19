using System;
using System.Collections.Generic;

namespace OptimalWork.Core;

public static class PrisonerMedicalTrainingPlanner
{
    public static IReadOnlyList<PrisonerPracticeDecision> Evaluate(
        PrisonerPracticeColonySnapshot colony, IReadOnlyList<PrisonerPracticeCandidate> prisoners)
    {
        var decisions = new List<PrisonerPracticeDecision>();
        bool operationPending = false;
        foreach (var prisoner in prisoners)
        {
            operationPending |= prisoner.HasInProgressManagedBill;
            List<string>? cancellations = null;
            string? reason = null;
            foreach (var bill in prisoner.UnstartedManagedBills)
            {
                string? stop = GetStopReason(colony, prisoner, bill.IsInstallOperation);
                if (stop is null && !bill.HasValidTarget)
                    stop = "The practice operation no longer has a safe target.";
                if (stop is null)
                {
                    operationPending = true;
                    continue;
                }

                (cancellations ??= new List<string>()).Add(bill.Id);
                reason ??= stop;
            }

            if (cancellations is not null && reason is not null)
                decisions.Add(new(prisoner.PawnId, PrisonerPracticeActionKind.CancelUnstartedManagedBills, cancellations, reason));
        }

        if (operationPending)
            return decisions;

        foreach (var prisoner in prisoners)
        {
            if (prisoner.UnstartedManagedBills.Count > 0)
                continue;

            if (prisoner.CanRemovePegLeg && CanStartManagedOperation(colony, prisoner, isInstallOperation: false))
            {
                decisions.Add(new(prisoner.PawnId, PrisonerPracticeActionKind.QueueRemovePegLeg,
                    Array.Empty<string>(), "Remove the installed peg leg for medical practice."));
                break;
            }
            if (prisoner.CanInstallPegLeg && CanStartManagedOperation(colony, prisoner, isInstallOperation: true))
            {
                decisions.Add(new(prisoner.PawnId, PrisonerPracticeActionKind.QueueInstallPegLeg,
                    Array.Empty<string>(), "Install a peg leg for medical practice."));
                break;
            }
        }

        return decisions;
    }

    public static bool CanStartManagedOperation(PrisonerPracticeColonySnapshot colony,
        PrisonerPracticeCandidate prisoner, bool isInstallOperation) =>
        GetStopReason(colony, prisoner, isInstallOperation) is null;

    public static bool NeedsPractice(IEnumerable<PrisonerPracticeSurgeon> surgeons,
        int backupSkillTarget, int desiredBackupCount, int recipeMinSkill)
    {
        int trained = 0;
        bool hasApprentice = false;
        foreach (var surgeon in surgeons)
        {
            if (!surgeon.IsAssignedToSurgery)
                continue;

            if (surgeon.SkillLevel >= backupSkillTarget)
                trained++;
            else if (surgeon.SkillLevel >= recipeMinSkill && surgeon.MeetsRecipeRequirements)
                hasApprentice = true;
        }

        return hasApprentice && trained < desiredBackupCount;
    }

    private static string? GetStopReason(PrisonerPracticeColonySnapshot colony, PrisonerPracticeCandidate prisoner,
        bool isInstallOperation)
    {
        if (!prisoner.IsOptedIn || !prisoner.IsEligibleColonyPrisoner)
            return "The prisoner is no longer opted in or eligible.";
        if (!colony.AutoPracticeEnabled)
            return "Automatic medical practice is disabled.";
        if (colony.HasActiveEmergency)
            return "The colony has an active emergency.";
        if (!(isInstallOperation ? colony.NeedsInstallTraining : colony.NeedsRemovalTraining))
            return "The colony has sufficient coverage or no eligible apprentice for this operation.";
        if (prisoner.HasPlayerBill)
            return "The prisoner has a player-ordered bill.";
        if (prisoner.BleedRate > MedicalTriagePlanner.MinBleedingRate || prisoner.HasInfectionOrComplication ||
            prisoner.IsAnesthetizedOrRecovering || prisoner.HealthPercent < 0.80)
        {
            return "The prisoner needs to recover before medical practice can continue.";
        }
        if (prisoner.AvailableMedicineCount < colony.MinMedicineReserve ||
            (isInstallOperation && colony.AvailableWoodCount < colony.MinWoodReserve))
        {
            return "The colony lacks reserves for this operation.";
        }

        return null;
    }
}
