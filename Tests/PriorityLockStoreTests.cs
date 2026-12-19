using OptimalWork.Core;
using static OptimalWork.Tests.Program;

namespace OptimalWork.Tests;

internal static class PriorityLockStoreTests
{
    public static void CellLockProtectsOnlyItsPawnAndWorkType()
    {
        var locks = new PriorityLockStore();
        locks.SetCellLock(10, "Growing", true);
        Require(locks.IsLocked(10, "Growing") && !locks.IsLocked(10, "Cooking") && !locks.IsLocked(11, "Growing"),
            "A cell lock must protect just the named work type for one pawn.");
    }

    public static void PawnLockProtectsAllCellsAndPreservesIndividualLocks()
    {
        var locks = new PriorityLockStore();
        locks.SetCellLock(10, "Growing", true);
        locks.SetPawnLock(10, true);
        Require(locks.IsLocked(10, "Cooking") && !locks.IsCellLocked(10, "Cooking") && !locks.IsLocked(11, "Cooking"),
            "A pawn-wide lock must protect the whole row without individually locking its cells.");

        locks.SetPawnLock(10, false);
        Require(locks.IsLocked(10, "Growing") && !locks.IsLocked(10, "Cooking"),
            "Removing a pawn-wide lock must preserve any independent cell lock.");
    }

    public static void TogglesReturnNewExplicitLockState()
    {
        var locks = new PriorityLockStore();
        Require(locks.TogglePawnLock(10) && locks.IsPawnLocked(10), "The first toggle must lock the pawn.");
        Require(locks.ToggleCellLock(10, "Growing") && locks.IsCellLocked(10, "Growing"),
            "A cell toggle must use the cell's own state even under a pawn-wide lock.");
        Require(!locks.ToggleCellLock(10, "Growing") && !locks.IsCellLocked(10, "Growing") && locks.IsLocked(10, "Growing"),
            "Unlocking a cell must preserve protection from the pawn-wide lock.");
        Require(!locks.TogglePawnLock(10) && !locks.IsLocked(10, "Growing"), "The second pawn toggle must unlock the row.");
    }

    public static void ImportRestoresLocksAndSkipsMalformedCells()
    {
        var original = new PriorityLockStore();
        original.SetPawnLock(10, true);
        original.SetCellLock(11, "ModdedGrowing", true);
        var savedCells = original.ExportLockedCells();
        Require(savedCells.Count == 1 && savedCells[0] == "11|ModdedGrowing", "Cell locks must export under the stable save format.");
        savedCells.AddRange([null!, "", "10", "not-an-id|Growing", "2147483648|Growing", "12|", "13| ", "14|Growing|Cooking", "11|ModdedGrowing", "15|Cooking"]);

        var restored = new PriorityLockStore();
        restored.SetPawnLock(20, true);
        restored.SetCellLock(20, "Cooking", true);
        restored.Import(original.ExportLockedPawns(), savedCells);
        Require(restored.IsLocked(10, "Cooking") && restored.IsLocked(11, "ModdedGrowing") &&
            restored.IsLocked(15, "Cooking") && restored.ExportLockedCells().Count == 2 && !restored.IsLocked(20, "Cooking"),
            "Import must replace prior locks, recover valid entries after malformed entries, and deduplicate cells.");

        restored.Import(null, null);
        Require(!restored.IsLocked(10, "Cooking") && !restored.IsLocked(11, "ModdedGrowing"),
            "Loading a save without lock data must clear previously loaded locks.");
    }
}
