using System;
using System.Collections.Generic;
using System.Globalization;

namespace OptimalWork.Core;

public sealed class PriorityLockStore
{
    private readonly HashSet<int> pawns = new();
    private readonly HashSet<(int PawnId, string WorkTypeDefName)> cells = new();

    public bool IsPawnLocked(int pawnId) => pawns.Contains(pawnId);

    public bool IsCellLocked(int pawnId, string workTypeDefName) => cells.Contains((pawnId, workTypeDefName));

    public bool IsLocked(int pawnId, string workTypeDefName) =>
        IsPawnLocked(pawnId) || IsCellLocked(pawnId, workTypeDefName);

    public bool TogglePawnLock(int pawnId)
    {
        bool locked = !IsPawnLocked(pawnId);
        SetPawnLock(pawnId, locked);
        return locked;
    }

    public bool ToggleCellLock(int pawnId, string workTypeDefName)
    {
        bool locked = !IsCellLocked(pawnId, workTypeDefName);
        SetCellLock(pawnId, workTypeDefName, locked);
        return locked;
    }

    public void SetPawnLock(int pawnId, bool locked)
    {
        if (locked)
            pawns.Add(pawnId);
        else
            pawns.Remove(pawnId);
    }

    public void SetCellLock(int pawnId, string workTypeDefName, bool locked)
    {
        if (locked)
            cells.Add((pawnId, workTypeDefName));
        else
            cells.Remove((pawnId, workTypeDefName));
    }

    public void Clear()
    {
        pawns.Clear();
        cells.Clear();
    }

    public List<int> ExportLockedPawns() => new(pawns);

    public List<string> ExportLockedCells()
    {
        var exported = new List<string>(cells.Count);
        foreach (var (pawnId, workTypeDefName) in cells)
            exported.Add(string.Create(CultureInfo.InvariantCulture, $"{pawnId}|{workTypeDefName}"));
        return exported;
    }

    public void Import(IEnumerable<int>? lockedPawns, IEnumerable<string>? lockedCells)
    {
        Clear();
        if (lockedPawns is not null)
            pawns.UnionWith(lockedPawns);

        if (lockedCells is null)
            return;

        foreach (string entry in lockedCells)
        {
            if (entry is null)
                continue;

            int separator = entry.IndexOf('|');
            if (separator < 1 || separator != entry.LastIndexOf('|') ||
                !int.TryParse(entry.AsSpan(0, separator), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int pawnId))
            {
                continue;
            }

            string workTypeDefName = entry[(separator + 1)..];
            if (!string.IsNullOrWhiteSpace(workTypeDefName) && workTypeDefName.Trim() == workTypeDefName)
                cells.Add((pawnId, workTypeDefName));
        }
    }
}
