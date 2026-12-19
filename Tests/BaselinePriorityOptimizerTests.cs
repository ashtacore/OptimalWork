using System.Collections.Generic;
using System.Linq;
using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class BaselinePriorityOptimizerTests
{
    private const string Growing = "Growing";
    private const string Cooking = "Cooking";

    public static void ApproachingHarvestKeepsGrowingActiveWithoutIdleDemotion()
    {
        var grower = Pawn(1, (Growing, Aptitude(9, 1)));
        var specialist = Pawn(2, (Growing, Aptitude(16, 0)));
        var demand = Demand(Growing, pressure: 0, upcoming: true, minimum: 0);

        var staffed = Evaluate([specialist, grower], [demand]);
        Require(staffed.Count == 0, "A quiet field with an active grower should keep its priorities while crops mature.");

        var unstaffed = Evaluate([specialist], [demand]);
        Require(unstaffed.Count == 1 && unstaffed[0].PawnId == 2 && unstaffed[0].ProposedPriority > 0,
            "Standing crops should get a grower even without a current backlog.");
    }

    public static void BestSpecialistReceivesTopPriorityOverLowSkillPawn()
    {
        var specialist = Pawn(10, (Cooking, Aptitude(12, 3, PassionTier.Major)));
        var novice = Pawn(2, (Cooking, Aptitude(3, 1, PassionTier.Minor)));
        var impairedExpert = Pawn(1, (Cooking, Aptitude(20, 3, capacity: 0.4)));

        var proposals = Evaluate([novice, impairedExpert, specialist], [Demand(Cooking)]);

        Require(proposals.Single(proposal => proposal.PawnId == 10).ProposedPriority == 1 &&
            proposals.Single(proposal => proposal.PawnId == 2).ProposedPriority > 1 &&
            proposals.All(proposal => proposal.PawnId == 10 || proposal.ProposedPriority > 1),
            "Current cooking work should favor the passionate, healthy specialist over the novice and the impaired expert.");
    }

    public static void CoverageInvariantAssignsBackupEvenWhenPawnHasHigherOtherSkill()
    {
        var primary = Pawn(1, (Cooking, Aptitude(15, 1)));
        var backup = Pawn(2, (Cooking, Aptitude(6, 0)), (Growing, Aptitude(18, 1)));
        var alternative = Pawn(3, (Cooking, Aptitude(2, 0)));
        var locks = new PriorityLockStore();
        locks.SetCellLock(1, Cooking, true);

        var proposals = Evaluate([alternative, backup, primary], [Demand(Cooking, minimum: 2), Demand(Growing)], locks);

        Require(proposals.Count == 1 && proposals[0].PawnId == 2 && proposals[0].WorkTypeDefName == Cooking &&
            proposals[0].ProposedPriority > 0,
            "A locked primary cook should count toward coverage, and the best backup should cover the second slot.");
    }

    public static void HysteresisAndCooldownBlockMarginalPriorityThrashing()
    {
        var primary = Pawn(1, (Cooking, Aptitude(12, 1)));
        var nearlyTied = Pawn(2, (Cooking, Aptitude(8, 1)));
        var weaker = Pawn(2, (Cooking, Aptitude(4, 1)));
        var demand = Demand(Cooking, pressure: 1);
        var changeTicks = new Dictionary<(int, string), int> { [(2, Cooking)] = 100 };

        Require(Evaluate([primary, nearlyTied], [demand]).Count == 0,
            "Crossing a priority boundary by a marginal aptitude difference should preserve the enabled priority.");
        Require(Evaluate([primary, weaker], [demand], changeTicks: changeTicks, tick: 2599).Count == 0,
            "A material change should wait for the full cooldown.");
        var eligible = Evaluate([primary, weaker], [demand], changeTicks: changeTicks, tick: 2600);
        Require(eligible.Count == 1 && eligible[0].PawnId == 2 && eligible[0].ProposedPriority > 1,
            "A material change should become eligible when the cooldown expires.");
    }

    public static void LockedIncapableDoctorLeavesCoverageForCapableBackup()
    {
        const string doctor = "Doctor";
        var incapable = Pawn(1, (doctor, Aptitude(18, 1, capacity: 0)));
        var backup = Pawn(2, (doctor, Aptitude(6, 0)));
        var locks = new PriorityLockStore();
        locks.SetCellLock(1, doctor, true);

        var proposals = Evaluate([incapable, backup], [Demand(doctor)], locks);
        Require(proposals.Count == 1 && proposals[0].PawnId == 2 &&
            proposals[0].WorkTypeDefName == doctor && proposals[0].ProposedPriority > 0,
            "A doctor who cannot tend must leave the coverage slot open for the capable backup.");
    }

    public static void LockedCellsAndLockedPawnsProduceZeroProposals()
    {
        var cellLocked = Pawn(1, (Cooking, Aptitude(18, 0)));
        var pawnLocked = Pawn(2, (Cooking, Aptitude(16, 0)));
        var locks = new PriorityLockStore();
        locks.SetCellLock(1, Cooking, true);
        locks.SetPawnLock(2, true);

        var proposals = Evaluate([cellLocked, pawnLocked], [Demand(Cooking, minimum: 2)], locks);
        Require(proposals.Count == 0, "Unfilled coverage must respect both cell locks and pawn locks.");
    }

    public static void DisabledWorkTypesAreNeverProposed()
    {
        var disabledExpert = Pawn(1, (Cooking, Aptitude(20, 1, disabled: true)));
        var availableNovice = Pawn(2, (Cooking, Aptitude(3, 0)));

        var proposals = Evaluate([disabledExpert, availableNovice], [Demand(Cooking)]);
        Require(proposals.Count == 1 && proposals[0].PawnId == 2 && proposals[0].ProposedPriority == 1,
            "A disabled expert cannot satisfy coverage or prevent an eligible novice from taking the role.");
    }

    private static WorkTypeAptitude Aptitude(int level, int priority, PassionTier passion = PassionTier.None,
        double capacity = 1, bool disabled = false) => new(disabled, priority, new(true, level, passion), capacity);

    private static PawnWorkSnapshot Pawn(int id, params (string Name, WorkTypeAptitude Aptitude)[] workTypes) =>
        new(id, $"Pawn {id}", workTypes.ToDictionary(cell => cell.Name, cell => cell.Aptitude));

    private static WorkTypeDemandSnapshot Demand(string name, int minimum = 1, double pressure = 3, bool upcoming = false) =>
        new(name, name, false, true, minimum, pressure, upcoming);

    private static IReadOnlyList<WorkPriorityProposal> Evaluate(IReadOnlyList<PawnWorkSnapshot> pawns,
        IReadOnlyList<WorkTypeDemandSnapshot> demands, PriorityLockStore? locks = null,
        IReadOnlyDictionary<(int, string), int>? changeTicks = null, int tick = 10000) =>
        BaselinePriorityOptimizer.Evaluate(pawns, demands, locks ?? new(), changeTicks ?? new Dictionary<(int, string), int>(), tick);
}
