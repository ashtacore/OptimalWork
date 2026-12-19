using System.Linq;
using OptimalWork.Core;

namespace OptimalWork.Tests;

internal static class PrisonerMedicalTrainingTests
{
    private static readonly PrisonerPracticeColonySnapshot Colony = new(true, false, true, 5, 20);
    private static readonly PrisonerPracticeCandidate Prisoner = new(17, "Prisoner", true, true, false, false,
        false, [], 0, false, false, 0.80, false, true);

    internal static void PracticeRequiresOptInAndQueuesOnlyOneOperation()
    {
        RequireAction(Colony, Prisoner with { IsOptedIn = false }, PrisonerPracticeActionKind.None);
        RequireAction(Colony, Prisoner, PrisonerPracticeActionKind.QueueInstallPegLeg);
        RequireAction(Colony, Prisoner with { HasInstalledPegLeg = true }, PrisonerPracticeActionKind.QueueRemovePegLeg);
        RequireAction(Colony, Prisoner with { HasEligibleNaturalOrMissingLeg = false }, PrisonerPracticeActionKind.None);
        RequireAction(Colony, Prisoner with { HasActiveUnstartedManagedBill = true, UnstartedManagedBillIds = ["queued"] },
            PrisonerPracticeActionKind.None);
        RequireAction(Colony, Prisoner with { HasInProgressManagedBill = true }, PrisonerPracticeActionKind.None);
        RequireAction(Colony, Prisoner with { HasPlayerBill = true }, PrisonerPracticeActionKind.None);
    }

    internal static void PracticeRequiresOperationSpecificReserves()
    {
        var pegLeg = Prisoner with { HasInstalledPegLeg = true };
        RequireAction(Colony with { AvailableWoodCount = 19 }, Prisoner, PrisonerPracticeActionKind.None);
        RequireAction(Colony with { AvailableWoodCount = 19 }, pegLeg, PrisonerPracticeActionKind.QueueRemovePegLeg);
        RequireAction(Colony with { AvailableMedicineCount = 4 }, Prisoner, PrisonerPracticeActionKind.None);
        RequireAction(Colony with { AvailableMedicineCount = 4 }, pegLeg, PrisonerPracticeActionKind.None);
    }

    internal static void StopConditionsCancelOnlyUnstartedManagedBills()
    {
        var mixed = Prisoner with
        {
            HasActiveUnstartedManagedBill = true,
            HasInProgressManagedBill = true,
            HasPlayerBill = true,
            UnstartedManagedBillIds = ["queued"]
        };
        RequireCancellation(Colony with { HasActiveEmergency = true }, mixed);
        RequireCancellation(Colony with { AutoPracticeEnabled = false }, mixed);
        RequireCancellation(Colony with { HasApprenticeBelowTarget = false }, mixed);
        RequireCancellation(Colony with { AutoPracticeEnabled = false }, mixed with { IsOptedIn = false });
        RequireCancellation(Colony with { AutoPracticeEnabled = false }, mixed with { IsEligibleColonyPrisoner = false });

        RequireAction(Colony with { HasActiveEmergency = true }, Prisoner, PrisonerPracticeActionKind.None);
        RequireAction(Colony with { HasApprenticeBelowTarget = false }, Prisoner, PrisonerPracticeActionKind.None);
        RequireAction(Colony with { AutoPracticeEnabled = false }, Prisoner, PrisonerPracticeActionKind.None);
        RequireAction(Colony, Prisoner with { IsEligibleColonyPrisoner = false }, PrisonerPracticeActionKind.None);
        RequireAction(Colony with { HasActiveEmergency = true }, mixed with
        {
            HasActiveUnstartedManagedBill = false,
            UnstartedManagedBillIds = []
        }, PrisonerPracticeActionKind.None);
    }

    internal static void PatientMustRecoverBeforePracticeResumes()
    {
        PrisonerPracticeCandidate[] patients =
        [
            Prisoner with { BleedRate = MedicalTriagePlanner.MinBleedingRate * 2 },
            Prisoner with { HasInfectionOrComplication = true },
            Prisoner with { IsAnesthetizedOrRecovering = true },
            Prisoner with { HealthPercent = 0.79 }
        ];

        foreach (var patient in patients)
        {
            RequireAction(Colony, patient, PrisonerPracticeActionKind.None);
            RequireCancellation(Colony, patient with
            {
                HasActiveUnstartedManagedBill = true,
                UnstartedManagedBillIds = ["queued"]
            });
        }

        RequireAction(Colony, Prisoner with { BleedRate = MedicalTriagePlanner.MinBleedingRate },
            PrisonerPracticeActionKind.QueueInstallPegLeg);
    }

    internal static void SavedOptInControlsApprenticeRoutingAndKeepsScarceOrganWithSpecialist()
    {
        var store = new PrisonerTrainingStore();
        var task = new ManagedSkillTask("prisoner surgery", "Medicine", TaskStakes.LowStakes, true, 0, 20, 8, 2);
        SkillWorkerSnapshot[] workers =
        [
            new(1, "Specialist", 16, PassionTier.None, 1.3, true, true, 1),
            new(2, "Apprentice", 5, PassionTier.Major, 0.6, true, true, 2)
        ];

        SkillRoutingDecision? Route(TaskStakes stakes) => SkillRoutingPlanner.SelectWorker(task with
        {
            Stakes = stakes,
            AllowLowStakesRouting = store.IsOptedIn(Prisoner.PawnId)
        }, workers, 0);

        Program.Require(Route(TaskStakes.LowStakes) is null, "An unconsented operation should use vanilla routing.");
        Program.Require(Route(TaskStakes.HighStakes) is { PreferredPawnId: 1, IsApprenticeRoute: false },
            "Without opt-in, scarce organ harvest still routes to the specialist.");
        store.Import([Prisoner.PawnId], null);
        Program.Require(Route(TaskStakes.LowStakes) is { PreferredPawnId: 2, IsApprenticeRoute: true },
            "A saved opt-in should allow apprentice surgery routing.");
        Program.Require(Route(TaskStakes.HighStakes) is { PreferredPawnId: 1, IsApprenticeRoute: false },
            "Opting in must preserve the scarce organ specialist route.");
    }

    internal static void StoreRoundTripsOptInAndBillOwnershipIndependently()
    {
        var store = new PrisonerTrainingStore();
        Program.Require(store.SetOptedIn(17, true) && !store.SetOptedIn(17, true), "Report only opt-in changes.");
        store.TrackManagedBill("Bill_4", 17);
        store.TrackManagedBill("Bill_5", 18);

        var loaded = new PrisonerTrainingStore();
        loaded.Import(store.ExportOptedInPrisoners().Concat([-1]), store.ExportManagedBills().Concat(
            ["bad", "abc|Bill_9", "-1|Bill_10", "17|", "17|too|many", "17| ", "17| padded", "99|Bill_4"]));
        Program.Require(loaded.ExportOptedInPrisoners().SequenceEqual([17]) &&
            loaded.GetManagedBillsForPrisoner(17).SequenceEqual(["Bill_4"]) &&
            loaded.GetManagedBillsForPrisoner(18).SequenceEqual(["Bill_5"]) &&
            loaded.ExportManagedBills().Count == 2 && !loaded.IsManagedBill("Bill_6"),
            "Loading should preserve opt-in and both owners while rejecting malformed and conflicting entries.");

        Program.Require(!loaded.ToggleOptedIn(17) && loaded.IsManagedBill("Bill_4", 17),
            "Revocation must retain bill ownership for cleanup.");
        loaded.ClearPrisoner(17);
        Program.Require(!loaded.IsOptedIn(17) && !loaded.IsManagedBill("Bill_4") && loaded.IsManagedBill("Bill_5"),
            "Removing one prisoner must preserve the other prisoner's bill ownership.");
        loaded.UntrackManagedBill("Bill_5");
        Program.Require(loaded.ExportManagedBills().Count == 0, "Completed bills can be forgotten.");
    }

    private static void RequireAction(PrisonerPracticeColonySnapshot colony, PrisonerPracticeCandidate prisoner,
        PrisonerPracticeActionKind expected)
    {
        var decisions = PrisonerMedicalTrainingPlanner.Evaluate(colony, [prisoner]);
        Program.Require(expected == PrisonerPracticeActionKind.None
            ? decisions.Count == 0
            : decisions.Count == 1 && decisions[0].Action == expected && decisions[0].PrisonerPawnId == prisoner.PawnId,
            $"Expected {expected} for prisoner {prisoner.PawnId}.");
    }

    private static void RequireCancellation(PrisonerPracticeColonySnapshot colony, PrisonerPracticeCandidate prisoner)
    {
        var decision = PrisonerMedicalTrainingPlanner.Evaluate(colony, [prisoner]).Single();
        Program.Require(decision.Action == PrisonerPracticeActionKind.CancelUnstartedManagedBills &&
            decision.PrisonerPawnId == prisoner.PawnId && decision.BillIdsToCancel.SequenceEqual(["queued"]),
            "Cancellation should name only the unstarted managed bill.");
    }
}
