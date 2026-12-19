using System.Linq;
using OptimalWork.Core;

namespace OptimalWork.Tests;

internal static class PrisonerMedicalTrainingTests
{
    private static readonly PrisonerPracticeColonySnapshot Colony = new(true, false, true, true, 20);
    private static readonly PrisonerPracticeCandidate Prisoner = new(17, "Prisoner", true, true, false,
        false, [], 5, 0, false, false, 0.80, false, true);

    internal static void PracticeRequiresOptInAndQueuesOnlyOneOperation()
    {
        RequireAction(Colony, Prisoner with { IsOptedIn = false }, PrisonerPracticeActionKind.None);
        RequireAction(Colony, Prisoner, PrisonerPracticeActionKind.QueueInstallPegLeg);
        RequireAction(Colony, Prisoner with { CanRemovePegLeg = true, CanInstallPegLeg = false }, PrisonerPracticeActionKind.QueueRemovePegLeg);
        RequireAction(Colony, Prisoner with { CanInstallPegLeg = false }, PrisonerPracticeActionKind.None);
        RequireAction(Colony, Prisoner with { UnstartedManagedBills = [new("queued", true)] },
            PrisonerPracticeActionKind.None);
        RequireAction(Colony, Prisoner with { HasInProgressManagedBill = true }, PrisonerPracticeActionKind.None);
        RequireAction(Colony, Prisoner with { HasPlayerBill = true }, PrisonerPracticeActionKind.None);
    }

    internal static void PracticeRequiresOperationSpecificReserves()
    {
        var pegLeg = Prisoner with { CanRemovePegLeg = true, CanInstallPegLeg = false };
        RequireAction(Colony with { AvailableWoodCount = 19 }, Prisoner, PrisonerPracticeActionKind.None);
        RequireAction(Colony with { AvailableWoodCount = 19 }, pegLeg, PrisonerPracticeActionKind.QueueRemovePegLeg);
        RequireAction(Colony, Prisoner with { AvailableMedicineCount = 4 }, PrisonerPracticeActionKind.None);
        RequireAction(Colony, pegLeg with { AvailableMedicineCount = 4 }, PrisonerPracticeActionKind.None);
    }

    internal static void StopConditionsCancelOnlyUnstartedManagedBills()
    {
        var mixed = Prisoner with
        {
            HasInProgressManagedBill = true,
            HasPlayerBill = true,
            UnstartedManagedBills = [new("queued", true)]
        };
        var pending = mixed with { HasPlayerBill = false };
        RequireCancellation(Colony with { HasActiveEmergency = true }, pending);
        RequireCancellation(Colony with { AutoPracticeEnabled = false }, pending);
        RequireCancellation(Colony with { NeedsInstallTraining = false }, pending);
        RequireCancellation(Colony, pending with { IsOptedIn = false });
        RequireCancellation(Colony, pending with { IsEligibleColonyPrisoner = false });
        RequireCancellation(Colony with { HasActiveEmergency = true }, mixed);

        RequireAction(Colony with { HasActiveEmergency = true }, Prisoner, PrisonerPracticeActionKind.None);
        RequireAction(Colony with { NeedsInstallTraining = false }, Prisoner, PrisonerPracticeActionKind.None);
        RequireAction(Colony with { AutoPracticeEnabled = false }, Prisoner, PrisonerPracticeActionKind.None);
        RequireAction(Colony, Prisoner with { IsEligibleColonyPrisoner = false }, PrisonerPracticeActionKind.None);
        RequireAction(Colony with { HasActiveEmergency = true }, mixed with
        {
            UnstartedManagedBills = []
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
                UnstartedManagedBills = [new("queued", true)]
            });
        }

        RequireAction(Colony, Prisoner with { BleedRate = MedicalTriagePlanner.MinBleedingRate },
            PrisonerPracticeActionKind.QueueInstallPegLeg);
    }

    internal static void PendingOperationsRecheckLiveStopConditions()
    {
        var noWood = Colony with { AvailableWoodCount = 0 };
        foreach (bool install in new[] { true, false })
        {
            var prisoner = Prisoner with { UnstartedManagedBills = [new("queued", install)] };
            Program.Require(PrisonerMedicalTrainingPlanner.CanStartManagedOperation(Colony, prisoner, install),
                "A pending operation may start at the reserve thresholds.");
            CheckStop(Colony, prisoner with { AvailableMedicineCount = 4 }, install);
            CheckStop(Colony with { HasActiveEmergency = true }, prisoner, install);
            CheckStop(install ? Colony with { NeedsInstallTraining = false } : Colony with { NeedsRemovalTraining = false },
                prisoner, install);

            if (install)
                CheckStop(noWood, prisoner, install);
            else
            {
                Program.Require(PrisonerMedicalTrainingPlanner.CanStartManagedOperation(noWood, prisoner, install),
                    "A pending removal can start without wood.");
                RequireAction(noWood, prisoner, PrisonerPracticeActionKind.None);
            }
        }

        var mixed = Prisoner with { UnstartedManagedBills = [new("queued", true), new("remove", false)] };
        var decisions = PrisonerMedicalTrainingPlanner.Evaluate(noWood, [mixed]).Single();
        Program.Require(decisions.Action == PrisonerPracticeActionKind.CancelUnstartedManagedBills &&
            decisions.BillIdsToCancel.SequenceEqual(["queued"]),
            "Wood loss should retire only the unstarted install when a removal is also pending.");

        static void CheckStop(PrisonerPracticeColonySnapshot colony, PrisonerPracticeCandidate prisoner, bool install)
        {
            Program.Require(!PrisonerMedicalTrainingPlanner.CanStartManagedOperation(colony, prisoner, install),
                "The live stop condition should prevent starting the bill.");
            RequireCancellation(colony, prisoner);
            RequireAction(colony, prisoner with { UnstartedManagedBills = [], HasInProgressManagedBill = true },
                PrisonerPracticeActionKind.None);
            RequireAction(colony, prisoner with { UnstartedManagedBills = [], HasPlayerBill = true },
                PrisonerPracticeActionKind.None);
        }
    }

    internal static void SurgeryCoverageUsesTheOperatingWorkTypeAndItsTarget()
    {
        // The skill 12 doctor and the skill 6 surgeon have independent work assignments.
        PrisonerPracticeSurgeon[] doctor = [new(12, true, true), new(6, false, true)];
        PrisonerPracticeSurgeon[] surgeon = [new(12, false, true), new(6, true, true)];
        Program.Require(!PrisonerMedicalTrainingPlanner.NeedsPractice(doctor, 8, 1, 3),
            "Doctor coverage is already met.");
        Program.Require(PrisonerMedicalTrainingPlanner.NeedsPractice(surgeon, 8, 1, 3),
            "A trained doctor outside FSFSurgeon cannot satisfy surgeon coverage.");
        Program.Require(!PrisonerMedicalTrainingPlanner.NeedsPractice(surgeon, 6, 1, 3),
            "The surgery work type's target can satisfy surgery coverage independently.");
    }

    internal static void ManagedPracticeWaitsForAQualifiedApprentice()
    {
        PrisonerPracticeSurgeon[] coverage = [new(1, true, false), new(12, true, true)];
        bool needsInstall = PrisonerMedicalTrainingPlanner.NeedsPractice(coverage, 8, 2, 3);
        RequireAction(Colony with { NeedsInstallTraining = needsInstall }, Prisoner, PrisonerPracticeActionKind.None);
        coverage[0] = new(5, true, false);
        Program.Require(!PrisonerMedicalTrainingPlanner.NeedsPractice(coverage, 8, 2, 3),
            "Meeting the Medicine minimum alone does not qualify a pawn who fails another recipe requirement.");

        SkillWorkerSnapshot[] workers =
        [
            new(1, "Novice", 1, PassionTier.Major, 1, true, true, 1),
            new(2, "Specialist", 12, PassionTier.None, 1, true, true, 2)
        ];
        var playerBill = new ManagedSkillTask("surgery", "Medicine", TaskStakes.LowStakes, true, 3, 20, 8, 2);
        var practice = playerBill with { RequireApprenticeOnly = true };
        var playerRoute = SkillRoutingPlanner.SelectWorker(playerBill, workers, 0);
        Program.Require(playerRoute is { PreferredPawnId: 2 } &&
            !SkillRoutingPlanner.ShouldDeferWorker(playerBill, playerRoute, 2),
            "An ordinary bill can fall back to the specialist.");
        RequireSpecialistDeferral();
        workers[0] = workers[0] with { SkillLevel = 5, IsAvailableNow = false };
        RequireSpecialistDeferral();
        workers[0] = workers[0] with { IsAvailableNow = true };
        var apprentice = SkillRoutingPlanner.SelectWorker(practice, workers, 0);
        Program.Require(apprentice is { PreferredPawnId: 1, IsApprenticeRoute: true } &&
            SkillRoutingPlanner.ShouldDeferWorker(practice, apprentice, 2) &&
            !SkillRoutingPlanner.ShouldDeferWorker(practice, apprentice, 1),
            "Managed practice should admit the qualified apprentice and defer the specialist.");

        void RequireSpecialistDeferral()
        {
            var decision = SkillRoutingPlanner.SelectWorker(practice, workers, 0);
            Program.Require(decision is null && SkillRoutingPlanner.ShouldDeferWorker(practice, decision, 2),
                "A managed bill must wait when its apprentice is underqualified or busy.");
        }
    }

    internal static void OnePracticeOperationOccupiesTheMapUntilCompletion()
    {
        var second = Prisoner with { PawnId = 18 };
        var first = PrisonerMedicalTrainingPlanner.Evaluate(Colony, [Prisoner, second]).Single();
        Program.Require(first.PrisonerPawnId == Prisoner.PawnId &&
            first.Action == PrisonerPracticeActionKind.QueueInstallPegLeg, "Only one prisoner can queue an operation.");
        var pending = Prisoner with { UnstartedManagedBills = [new("queued", true)] };
        Program.Require(PrisonerMedicalTrainingPlanner.Evaluate(Colony, [second, pending]).Count == 0,
            "An existing pending operation blocks a second admission regardless of prisoner order.");
        var active = Prisoner with { HasInProgressManagedBill = true };
        Program.Require(PrisonerMedicalTrainingPlanner.Evaluate(Colony, [second, active]).Count == 0,
            "An active operation still occupies the map's practice slot.");

        var recovering = Prisoner with { IsAnesthetizedOrRecovering = true };
        var next = PrisonerMedicalTrainingPlanner.Evaluate(Colony, [recovering, second]).Single();
        Program.Require(next.PrisonerPawnId == second.PawnId &&
            next.Action == PrisonerPracticeActionKind.QueueInstallPegLeg, "Completion frees the slot for the second prisoner.");

        var revoked = PrisonerMedicalTrainingPlanner.Evaluate(Colony, [second, pending with { IsOptedIn = false }]);
        Program.Require(revoked.Count == 2 && revoked[0].Action == PrisonerPracticeActionKind.CancelUnstartedManagedBills &&
            revoked[0].BillIdsToCancel.SequenceEqual(["queued"]) && revoked[1].PrisonerPawnId == second.PawnId &&
            revoked[1].Action == PrisonerPracticeActionKind.QueueInstallPegLeg,
            "The forecast should retire revoked work before admitting a replacement.");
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
