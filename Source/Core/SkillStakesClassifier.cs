using System.Collections.Generic;

namespace OptimalWork.Core;

public static class SkillStakesClassifier
{
    public static bool EvaluateRareMaterial(IReadOnlyList<MaterialCostSnapshot> materials)
    {
        double totalValue = 0;
        for (int i = 0; i < materials.Count; i++)
            totalValue += materials[i].RequiredCount * materials[i].UnitMarketValue;

        if (totalValue >= 35)
            return true;

        for (int i = 0; i < materials.Count; i++)
        {
            var material = materials[i];
            if (material.AvailableStock < material.RequiredCount && material.UnitMarketValue >= 1 &&
                (material.UnitMarketValue >= 5 ||
                 (totalValue >= 20 && material.RequiredCount * material.UnitMarketValue >= 15)))
            {
                return true;
            }
        }

        return false;
    }

    public static TaskStakes Classify(TaskStakesInput input) =>
        input.HasCompQuality || input.IsColonistCriticalSurgery || input.IsScarceOrganHarvest ||
        (input.UsesRareMaterial && !input.IsDeconstruction)
            ? TaskStakes.HighStakes : TaskStakes.LowStakes;
}
