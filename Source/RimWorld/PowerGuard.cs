using RimWorld;
using Verse;

namespace OptimalWork.RimWorld;

internal static class PowerGuard
{
    // Game conditions can disable electricity before the next power-network tick.
    internal static bool IsPoweredForBills(Map map, Building_WorkTable table) =>
        table.CanWorkWithoutPower ||
        (table.GetComp<CompPowerTrader>() is { PowerOn: true } && !map.gameConditionManager.ElectricityDisabled(map));
}
