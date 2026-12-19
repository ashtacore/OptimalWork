using System;
using System.Collections.Generic;
using System.Globalization;

namespace OptimalWork.Core;

public sealed class PrisonerTrainingStore
{
    private readonly HashSet<int> optedIn = new();
    private readonly Dictionary<string, int> managedBills = new(StringComparer.Ordinal);

    public bool IsOptedIn(int pawnId) => optedIn.Contains(pawnId);

    public bool SetOptedIn(int pawnId, bool enabled) =>
        enabled ? optedIn.Add(pawnId) : optedIn.Remove(pawnId);

    public bool ToggleOptedIn(int pawnId)
    {
        if (optedIn.Add(pawnId))
            return true;

        optedIn.Remove(pawnId);
        return false;
    }

    public void TrackManagedBill(string billLoadId, int prisonerPawnId) =>
        managedBills.TryAdd(billLoadId, prisonerPawnId);

    public bool IsManagedBill(string billLoadId) => managedBills.ContainsKey(billLoadId);

    public bool IsManagedBill(string billLoadId, int prisonerPawnId) =>
        managedBills.TryGetValue(billLoadId, out int owner) && owner == prisonerPawnId;

    public IReadOnlyList<string> GetManagedBillsForPrisoner(int prisonerPawnId)
    {
        var ids = new List<string>();
        foreach (var (billId, owner) in managedBills)
        {
            if (owner == prisonerPawnId)
                ids.Add(billId);
        }
        return ids;
    }

    public void UntrackManagedBill(string billLoadId) => managedBills.Remove(billLoadId);

    public void ClearPrisoner(int prisonerPawnId)
    {
        optedIn.Remove(prisonerPawnId);
        foreach (string billId in GetManagedBillsForPrisoner(prisonerPawnId))
            UntrackManagedBill(billId);
    }

    internal HashSet<int> GetTrackedPrisonerIds()
    {
        var ids = new HashSet<int>(optedIn);
        ids.UnionWith(managedBills.Values);
        return ids;
    }

    public List<int> ExportOptedInPrisoners() => new(optedIn);

    public List<string> ExportManagedBills()
    {
        var entries = new List<string>(managedBills.Count);
        foreach (var (billId, pawnId) in managedBills)
            entries.Add(string.Create(CultureInfo.InvariantCulture, $"{pawnId}|{billId}"));
        return entries;
    }

    public void Import(IEnumerable<int>? optedInPrisoners, IEnumerable<string>? billEntries)
    {
        Clear();
        if (optedInPrisoners is not null)
        {
            foreach (int pawnId in optedInPrisoners)
            {
                if (pawnId > 0)
                    optedIn.Add(pawnId);
            }
        }

        if (billEntries is null)
            return;

        foreach (string entry in billEntries)
        {
            if (entry is null)
                continue;

            int separator = entry.IndexOf('|');
            if (separator < 1 || separator != entry.LastIndexOf('|') ||
                !int.TryParse(entry.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out int pawnId) ||
                pawnId <= 0)
            {
                continue;
            }

            string billId = entry[(separator + 1)..];
            if (!string.IsNullOrWhiteSpace(billId) && billId.Trim() == billId)
                TrackManagedBill(billId, pawnId);
        }
    }

    public void Clear()
    {
        optedIn.Clear();
        managedBills.Clear();
    }
}
