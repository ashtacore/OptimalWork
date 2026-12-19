using System.Collections.Generic;
using RimWorld;
using Verse;

namespace OptimalWork.RimWorld;

internal static class PrisonerTrainingGizmoPatch
{
    internal static void Postfix(Pawn __instance, bool __runOriginal, ref IEnumerable<Gizmo> __result)
    {
        if (__runOriginal && __instance.IsPrisonerOfColony &&
            __instance.Map?.GetComponent<OptimalWorkMapComponent>() is { } component)
        {
            __result = AppendToggle(__result, __instance, component);
        }
    }

    private static IEnumerable<Gizmo> AppendToggle(IEnumerable<Gizmo> gizmos, Pawn prisoner,
        OptimalWorkMapComponent component)
    {
        foreach (var gizmo in gizmos)
            yield return gizmo;

        yield return new Command_Toggle
        {
            defaultLabel = "Medical training",
            defaultDesc = "Allow OptimalWork to route low-stakes surgery on this prisoner to medical trainees. " +
                "Automatic peg-leg practice requires the separate mod setting and Auto skill and training mode. " +
                "The vanilla prisoner interaction mode stays as set.",
            icon = ThingDefOf.MedicineIndustrial?.uiIcon ?? BaseContent.BadTex,
            isActive = () => component.PrisonerTraining.IsOptedIn(prisoner.thingIDNumber),
            toggleAction = () =>
            {
                if (!component.PrisonerTraining.ToggleOptedIn(prisoner.thingIDNumber))
                    PrisonerMedicalTrainingDispatcher.CancelUnstartedManagedBills(prisoner, component);
            }
        };
    }
}
