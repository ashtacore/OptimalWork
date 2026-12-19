using System.Collections.Generic;
using System.Text;
using OptimalWork.Core;
using RimWorld;
using Verse;

namespace OptimalWork.RimWorld;

public sealed class Alert_OptimalWorkBlockers : Alert
{
    private readonly List<ColonyBlockerAlert> blockers = new();

    public override AlertPriority Priority =>
        blockers.Count > 0 && blockers[0].IsCritical ? AlertPriority.Critical : AlertPriority.High;

    public override string GetLabel() => blockers.Count switch
    {
        0 => "OptimalWork supply blockers",
        1 => blockers[0].Label,
        _ => $"{blockers[0].Label} (+{blockers.Count - 1})"
    };

    public override TaggedString GetExplanation()
    {
        var explanation = new StringBuilder();
        foreach (var blocker in blockers)
        {
            if (explanation.Length > 0)
                explanation.AppendLine().AppendLine();
            explanation.Append(blocker.Label).AppendLine().Append(blocker.Explanation);
        }

        return explanation.ToString();
    }

    public override AlertReport GetReport()
    {
        blockers.Clear();
        var culprits = new List<Thing>();
        var seen = new HashSet<Thing>();
        foreach (var map in Find.Maps)
        {
            if (!map.IsPlayerHome || map.GetComponent<OptimalWorkMapComponent>() is not { } component)
                continue;

            var policy = component.EffectivePolicy;
            if (policy.IsEnabled(AutomationCategory.FuelAndPower))
                AddBlockers(component.ActiveFuelAlerts);
            if (policy.IsEnabled(AutomationCategory.FoodAndRecovery))
            {
                AddBlockers(component.ActiveFoodAlerts);
                AddBlockers(component.ActiveCrisisAlerts);
            }

            void AddBlockers(List<ColonyBlockerAlert> source)
            {
                foreach (var blocker in source)
                {
                    blockers.Add(blocker);
                    if (blocker.FocusThingId is int id &&
                        component.ResolveDispatchTarget(new DispatchTargetKey(DispatchTargetKind.Thing, id, -1, -1)).Thing
                            is Thing thing && seen.Add(thing))
                        culprits.Add(thing);
                }
            }
        }

        blockers.Sort(static (a, b) => b.IsCritical.CompareTo(a.IsCritical));
        return blockers.Count == 0 ? AlertReport.Inactive :
            culprits.Count > 0 ? AlertReport.CulpritsAre(culprits) : AlertReport.Active;
    }
}
