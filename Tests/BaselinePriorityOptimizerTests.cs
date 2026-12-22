using System.Collections.Generic;
using System.Linq;
using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class BaselinePriorityOptimizerTests
{
    private const string Growing = "Growing";
    private const string Cooking = "Cooking";
    private const string Construction = "Construction";
    private const string Mining = "Mining";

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

    public static void MarginalPriorityChangeDoesNotAllocateAnExtraPrimary()
    {
        var primary = Pawn(1, (Cooking, Aptitude(12, 1)));
        var backup = Pawn(2, (Cooking, Aptitude(8, 2)));

        var proposals = Evaluate([primary, backup], [Demand(Cooking, pressure: 2)]);

        Require(proposals.All(p => p.PawnId != 2 || p.WorkTypeDefName != Cooking),
            "An extra cook should stay at priority 2 when the aptitude gain is within the default hysteresis margin.");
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

    public static void ScarceMountainMinerKeepsMiningAheadOfConstruction()
    {
        var miner = Pawn(1, (Mining, Aptitude(10, 1)), (Construction, Aptitude(8, 1)));
        var builder = Pawn(2, (Mining, Aptitude(2, 3)), (Construction, Aptitude(12, 3)));
        WorkTypeDemandSnapshot[] demands =
        [
            Demand(Construction, pressure: 5) with { NaturalPriority = 900 },
            Demand(Mining, pressure: 4) with { NaturalPriority = 700 }
        ];

        var proposals = Evaluate([miner, builder], demands, config: new(HysteresisMargin: 3));
        Require(proposals.Any(p => p is { PawnId: 2, WorkTypeDefName: Construction, ProposedPriority: 1 }) &&
            proposals.Any(p => p is { PawnId: 1, WorkTypeDefName: Construction, CurrentPriority: 1, ProposedPriority: 2 or 3 }) &&
            proposals.All(p => p.PawnId != 1 || p.WorkTypeDefName != Mining),
            "The sole skilled miner should keep Mining at 1 and demote conflicting Construction even with high hysteresis.");
    }

    public static void SharedWorkersReceiveProportionalPrimaryAssignments()
    {
        var pawns = Enumerable.Range(1, 4)
            .Select(id => Pawn(id, (Construction, Aptitude(10, 3)), (Mining, Aptitude(10, 3))))
            .ToArray();

        var proposals = Evaluate(pawns,
            [Demand(Construction, pressure: 3) with { NaturalPriority = 900 },
             Demand(Mining, pressure: 1) with { NaturalPriority = 700 }]);
        var primaries = proposals.Where(p => p.ProposedPriority == 1).ToArray();
        Require(primaries.Count(p => p.WorkTypeDefName == Construction) == 3 &&
            primaries.Count(p => p.WorkTypeDefName == Mining) == 1 &&
            primaries.Select(p => p.PawnId).Distinct().Count() == 4,
            "A 3:1 backlog should give four interchangeable workers a 3:1 split of dedicated jobs.");
    }

    public static void ScarcityReservesTheOnlySkilledMinerBeforeTheLargerBacklog()
    {
        var dualSpecialist = Pawn(1, (Mining, Aptitude(12, 3)), (Construction, Aptitude(12, 3)));
        var builder = Pawn(2, (Mining, Aptitude(2, 3)), (Construction, Aptitude(10, 3)));

        var proposals = Evaluate([dualSpecialist, builder], [Demand(Construction, pressure: 5), Demand(Mining, pressure: 1)]);

        Require(proposals.Any(p => p is { PawnId: 1, WorkTypeDefName: Mining, ProposedPriority: 1 }) &&
            proposals.Any(p => p is { PawnId: 2, WorkTypeDefName: Construction, ProposedPriority: 1 }),
            "The only skilled miner should stay on Mining even when they are also the best builder and Construction has more work.");
    }

    public static void LockedCookDoesNotInflateMiningScarcityPool()
    {
        var pawnA = Pawn(1, (Mining, Aptitude(12, 3)), (Construction, Aptitude(12, 3)));
        var pawnB = Pawn(2, (Mining, Aptitude(2, 3)), (Construction, Aptitude(10, 3)));
        var pawnC = Pawn(3, (Mining, Aptitude(10, 3)), (Cooking, Aptitude(10, 1)));
        var locks = new PriorityLockStore();
        locks.SetCellLock(3, Cooking, true);
        var construction = Demand(Construction, pressure: 5);
        var mining = Demand(Mining, pressure: 2);
        var cooking = Demand(Cooking);

        var proposals = Evaluate([pawnA, pawnB, pawnC], [construction, mining, cooking], locks);
        var primaries = proposals.Where(p => p.ProposedPriority == 1).ToArray();

        Require(primaries.Length == 2 &&
            primaries.Any(p => p is { PawnId: 1, WorkTypeDefName: Mining }) &&
            primaries.Any(p => p is { PawnId: 2, WorkTypeDefName: Construction }) &&
            proposals.All(p => p is not { PawnId: 3, WorkTypeDefName: Cooking }),
            "Pawn C should keep locked Cooking while pawn A mines and pawn B builds.");

        var shortStaffed = Evaluate([pawnA, pawnC], [construction, mining with { BacklogPressure = 6 }, cooking], locks);
        Require(shortStaffed.Any(p => p is { PawnId: 1, WorkTypeDefName: Mining, ProposedPriority: 1 }) &&
            shortStaffed.All(p => p.WorkTypeDefName != Construction || p.ProposedPriority > 1),
            "With one movable worker for both jobs, the larger Mining backlog should win the scarcity tie.");
    }

    public static void UncoveredSecondaryFollowsLiveWorkTabOrder()
    {
        const string specialty = "ModSpecialty";
        const string secondary = "ModSupport";
        var pawn = Pawn(1, (specialty, Aptitude(10, 1)), (secondary, Aptitude(8, 1)));
        var locks = new PriorityLockStore();
        locks.SetCellLock(1, specialty, true);

        foreach (int secondaryOrder in new[] { 700, 900, 1100 })
        {
            var proposals = Evaluate([pawn],
                [Demand(specialty) with { NaturalPriority = 900 }, Demand(secondary) with { NaturalPriority = secondaryOrder }],
                locks, config: new(HysteresisMargin: 3));

            Require(secondaryOrder < 900 ? proposals.Count == 0 :
                proposals is [{ PawnId: 1, WorkTypeDefName: secondary, CurrentPriority: 1, ProposedPriority: 2 }],
                "An uncovered secondary can tie a primary to its left, but must yield if their order ties or reverses.");
        }
    }

    public static void OverlappingBacklogsReassignSeedsForDedicatedCoverage()
    {
        var pawnA = Pawn(1, (Mining, Aptitude(12, 3)), (Construction, Aptitude(10, 3)), (Cooking, Aptitude(10, 3)));
        var pawnB = Pawn(2, (Construction, Aptitude(10, 3)), (Cooking, Aptitude(10, 3)));
        var pawnC = Pawn(3, (Mining, Aptitude(10, 3)));

        var proposals = Evaluate([pawnA, pawnB, pawnC],
            [Demand(Mining, pressure: 5), Demand(Construction, pressure: 4), Demand(Cooking, pressure: 2)]);
        var primaries = proposals.Where(p => p.ProposedPriority == 1).ToArray();

        Require(primaries.Length == 3 &&
            primaries.Any(p => p is { PawnId: 3, WorkTypeDefName: Mining }) &&
            primaries.Any(p => p is { PawnId: 2, WorkTypeDefName: Construction }) &&
            primaries.Any(p => p is { PawnId: 1, WorkTypeDefName: Cooking }),
            "Moving Mining to pawn C should free pawn A to cook while pawn B keeps Construction.");
    }

    public static void CompetitiveAugmentingPathKeepsTheSkilledMiner()
    {
        var pawnA = Pawn(1, (Mining, Aptitude(12, 3)), (Construction, Aptitude(12, 3)));
        var pawnB = Pawn(2, (Mining, Aptitude(2, 3)), (Cooking, Aptitude(10, 3)));
        var pawnC = Pawn(3, (Cooking, Aptitude(12, 3)), (Construction, Aptitude(10, 3)));

        var proposals = Evaluate([pawnA, pawnB, pawnC],
            [Demand(Mining, pressure: 5), Demand(Cooking, pressure: 4), Demand(Construction, pressure: 2)]);
        var primaries = proposals.Where(p => p.ProposedPriority == 1).ToArray();

        Require(primaries.Length == 3 &&
            primaries.Any(p => p is { PawnId: 1, WorkTypeDefName: Mining }) &&
            primaries.Any(p => p is { PawnId: 2, WorkTypeDefName: Cooking }) &&
            primaries.Any(p => p is { PawnId: 3, WorkTypeDefName: Construction }),
            "Moving Cooking to pawn B should free pawn C for Construction and keep pawn A on Mining.");
    }

    public static void MultipleLockedPrioritiesStaffOnlyOneDedicatedBacklog()
    {
        var pawnA = Pawn(1, (Construction, Aptitude(10, 1)), (Mining, Aptitude(10, 1)));
        var pawnB = Pawn(2, (Construction, Aptitude(10, 3)), (Mining, Aptitude(10, 3)));
        WorkTypeDemandSnapshot[] demands =
        [
            Demand(Construction, pressure: 5) with { NaturalPriority = 900 },
            Demand(Mining, pressure: 2) with { NaturalPriority = 600 }
        ];
        var cellLocks = new PriorityLockStore();
        cellLocks.SetCellLock(1, Construction, true);
        cellLocks.SetCellLock(1, Mining, true);
        var pawnLock = new PriorityLockStore();
        pawnLock.TogglePawnLock(1);

        foreach (var locks in new[] { cellLocks, pawnLock })
        {
            var proposals = Evaluate([pawnA, pawnB], demands, locks);
            Require(proposals.Any(p => p is { PawnId: 2, WorkTypeDefName: Mining, ProposedPriority: 1 }) &&
                proposals.All(p => p.PawnId == 2 && (p.WorkTypeDefName != Construction || p.ProposedPriority >= 2)),
                "With either lock type, pawn A should keep both locked cells and pawn B should prioritize Mining.");
        }
    }

    public static void LockedPrimaryCountsTowardBacklogAndPreventsSecondaryPromotion()
    {
        var miner = Pawn(1, (Mining, Aptitude(10, 1)), (Construction, Aptitude(10, 2)));
        var builders = Enumerable.Range(2, 3)
            .Select(id => Pawn(id, (Mining, Aptitude(10, 3)), (Construction, Aptitude(10, 3))));
        var locks = new PriorityLockStore();
        locks.SetCellLock(1, Mining, true);

        var proposals = Evaluate([miner, .. builders],
            [Demand(Construction, pressure: 3) with { NaturalPriority = 900 },
             Demand(Mining, pressure: 1) with { NaturalPriority = 700 }], locks);

        Require(proposals.Count(p => p.WorkTypeDefName == Construction && p.ProposedPriority == 1) == 3 &&
            proposals.All(p => p.PawnId != 1 || (p.WorkTypeDefName != Mining && p.ProposedPriority > 1)) &&
            proposals.All(p => p.WorkTypeDefName != Mining || p.ProposedPriority > 1),
            "A locked miner should fill the Mining share and keep earlier Construction below their locked priority.");
    }

    private static WorkTypeAptitude Aptitude(int level, int priority, PassionTier passion = PassionTier.None,
        double capacity = 1, bool disabled = false) => new(disabled, priority, new(true, level, passion), capacity);

    private static PawnWorkSnapshot Pawn(int id, params (string Name, WorkTypeAptitude Aptitude)[] workTypes) =>
        new(id, $"Pawn {id}", workTypes.ToDictionary(cell => cell.Name, cell => cell.Aptitude));

    private static WorkTypeDemandSnapshot Demand(string name, int minimum = 1, double pressure = 3, bool upcoming = false) =>
        new(name, name, false, true, minimum, pressure, upcoming);

    private static IReadOnlyList<WorkPriorityProposal> Evaluate(IReadOnlyList<PawnWorkSnapshot> pawns,
        IReadOnlyList<WorkTypeDemandSnapshot> demands, PriorityLockStore? locks = null,
        IReadOnlyDictionary<(int, string), int>? changeTicks = null, int tick = 10000,
        BaselineOptimizerConfig? config = null) =>
        BaselinePriorityOptimizer.Evaluate(pawns, demands, locks ?? new(), changeTicks ?? new Dictionary<(int, string), int>(),
            tick, config);
}
