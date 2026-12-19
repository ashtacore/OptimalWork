using System.Collections.Generic;
using RimWorld;
using Verse;

namespace OptimalWork.RimWorld;

internal static class CriticalLoadGizmoPatch
{
    internal static void Postfix(Building __instance, bool __runOriginal, ref IEnumerable<Gizmo> __result)
    {
        if (!__runOriginal || !__instance.Spawned || __instance.Faction != Faction.OfPlayer ||
            (__instance.GetComp<CompRefuelable>() is null && __instance.GetComp<CompPowerTrader>() is null) ||
            __instance.Map.GetComponent<OptimalWorkMapComponent>() is not { } component)
        {
            return;
        }

        __result = AppendToggle(__result, component, __instance.thingIDNumber);
    }

    private static IEnumerable<Gizmo> AppendToggle(
        IEnumerable<Gizmo> gizmos, OptimalWorkMapComponent component, int thingId)
    {
        foreach (var gizmo in gizmos)
            yield return gizmo;

        yield return new Command_Toggle
        {
            defaultLabel = "Critical Load",
            defaultDesc = "Mark this building as critical for OptimalWork's fuel and power forecast.",
            icon = TexCommand.DesirePower,
            isActive = () => component.IsMarkedCriticalLoad(thingId),
            toggleAction = () => component.ToggleCriticalLoad(thingId)
        };
    }
}
